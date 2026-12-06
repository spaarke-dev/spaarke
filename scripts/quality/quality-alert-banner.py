"""SessionStart hook (matchers: startup, resume): show open quality alerts at the start of every session.

Quality alerts are GitHub issues labelled `quality-alert`. The nightly workflows open and auto-close them
through .github/actions/quality-alert (docs/procedures/ci-cd-workflow.md, "Quality alerts"). An open alert
means a nightly check is failing now. This banner puts that in front of the owner and the agent at session
start, so nobody has to remember to look at the issue list.

Speed: hooks must stay well under 5 s, so this never waits on the network. It reads a cache file and, when
the cache is older than 30 minutes, starts a detached `gh` refresh whose result the NEXT session shows.
It never fails the session: every path exits 0 and errors go to stderr.

Ownership: the daily desktop scheduled task `quality-alert-triage` fixes alerts. Before it starts on one it
posts a claim comment (a body containing CLAIM_MARKER) on the alert issue. The banner shows, per alert, the open
PRs that name it (`#<n>` in the PR title or body) and a claim newer than CLAIM_FRESH_SECONDS, so a session asked to
fix an alert can see that someone is already on it (2026-12-05: three duplicate fixes in one day).

Test: --cache <path> points at a fixture; --no-refresh skips the background refresh.
"""

import argparse
import datetime
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time

REFRESH_AFTER_SECONDS = 30 * 60
# -v2: the cache now carries `prs` and `claimedAt`. The ~290 worktrees each run their own copy of this hook, and a
# copy from before that change would overwrite a shared file without them; its own name keeps them apart.
DEFAULT_CACHE = os.path.join(tempfile.gettempdir(), "spaarke-quality-alerts-v2.json")
CLAIM_MARKER = "<!-- quality-alert-claim -->"
CLAIM_FRESH_SECONDS = 24 * 60 * 60

# Runs detached. Writes to a per-process temp file and renames it, so a reader never sees a half-written
# cache, concurrent refreshes cannot collide, and a failed `gh` call leaves the previous cache in place.
# gh emits UTF-8, so decode it explicitly (the console code page would turn emoji into mojibake) and give the
# gh child CREATE_NO_WINDOW (the detached parent has no console, so Windows would otherwise open one).
REFRESH_SCRIPT = r"""
import json, os, re, shutil, subprocess, sys
cache = sys.argv[1]
marker = "<!-- quality-alert-claim -->"
tmp = "%s.%d.tmp" % (cache, os.getpid())
flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
gh = shutil.which("gh") or "gh"


def call(args):
    return subprocess.run([gh] + args + ["--repo", "spaarke-dev/spaarke"], capture_output=True, text=True,
                          encoding="utf-8", errors="replace", timeout=60, creationflags=flags)


try:
    r = call(["issue", "list", "--label", "quality-alert", "--state", "open", "--json",
              "number,title,updatedAt,comments"])
    if r.returncode == 0:
        alerts = json.loads(r.stdout)
        # Open PRs that name an alert; None when the list could not be read (the banner then shows no PR).
        p = call(["pr", "list", "--state", "open", "--limit", "200", "--json", "number,title,body"])
        prs = json.loads(p.stdout) if p.returncode == 0 else None
        for a in alerts:
            claims = [c for c in (a.pop("comments", None) or []) if marker in (c.get("body") or "")]
            a["claimedAt"] = max((c.get("createdAt") or "" for c in claims), default="") or None
            if prs is None:
                a["prs"] = None
            else:
                pat = re.compile(r"#%d(?!\d)" % a["number"])
                a["prs"] = sorted(x["number"] for x in prs
                                  if pat.search((x.get("title") or "") + "\n" + (x.get("body") or "")))
        with open(tmp, "w", encoding="utf-8", newline="") as f:
            json.dump(alerts, f, ensure_ascii=False)
        os.replace(tmp, cache)
finally:
    try:
        os.remove(tmp)
    except OSError:
        pass
"""


def start_refresh(cache: str) -> None:
    if shutil.which("gh") is None:
        return
    flags = 0
    if os.name == "nt":
        flags = subprocess.DETACHED_PROCESS | subprocess.CREATE_NEW_PROCESS_GROUP
    subprocess.Popen(
        [sys.executable, "-c", REFRESH_SCRIPT, cache],
        stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        creationflags=flags, close_fds=True,
    )


def describe(alert: dict, now: float) -> str:
    """One banner line: the alert, then an open fix PR or a fresh claim (someone is already on it)."""
    line = f"  #{alert['number']} {alert['title']}"
    prs = alert.get("prs") or []
    if prs:
        return line + " — fix PR " + ", ".join(f"#{n}" for n in prs) + " open"
    claimed = alert.get("claimedAt")
    if claimed:
        try:
            at = datetime.datetime.fromisoformat(claimed.replace("Z", "+00:00")).timestamp()
        except ValueError:
            return line
        if now - at <= CLAIM_FRESH_SECONDS:
            return line + f" — claimed {claimed[:16].replace('T', ' ')}Z by the quality-alert task"
    return line


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--cache", default=DEFAULT_CACHE)
    ap.add_argument("--no-refresh", action="store_true")
    args = ap.parse_args()

    try:
        stale = not os.path.exists(args.cache) or time.time() - os.path.getmtime(args.cache) > REFRESH_AFTER_SECONDS
        if stale and not args.no_refresh:
            start_refresh(args.cache)

        if not os.path.exists(args.cache):
            return
        with open(args.cache, encoding="utf-8") as f:
            alerts = json.load(f)
        if not alerts:
            return

        as_of = time.strftime("%Y-%m-%d %H:%M", time.localtime(os.path.getmtime(args.cache)))
        now = time.time()
        lines = [describe(a, now) for a in sorted(alerts, key=lambda a: a["number"])]
        msg = (f"⚠️ {len(alerts)} open quality alert(s) (as of {as_of}):\n" + "\n".join(lines)
               + "\nList: gh issue list --label quality-alert")
        out = {
            "systemMessage": msg,
            "hookSpecificOutput": {
                "hookEventName": "SessionStart",
                "additionalContext": msg + "\nThese are failing nightly quality checks. The daily desktop scheduled "
                                           "task `quality-alert-triage` fixes them. Mention them to the user at a "
                                           "natural point; do not start fixing them unless asked. If asked, first "
                                           "check the alert for an open fix PR or a claim comment from the last 24 "
                                           "hours (the banner shows both, up to 30 minutes old); if there is one, "
                                           "say so instead of starting a second fix.",
            },
        }
        sys.stdout.reconfigure(encoding="utf-8")
        print(json.dumps(out, ensure_ascii=False))
    except Exception as e:  # never fail the session
        print(f"quality-alert-banner: {e}", file=sys.stderr)


if __name__ == "__main__":
    main()
    sys.exit(0)
