"""SessionStart (startup, resume) and UserPromptSubmit hook: tell the session when its branch is behind master.

Every project works in its own worktree on its own branch. A branch that falls behind origin/master builds on
stale code, collides at merge time and deploys from a base nobody tested. Skills ask sessions to merge master
(worktree-sync, project-continue), but nothing checked it. This hook does: it compares HEAD with the local
`origin/master` ref and, when the branch is behind, returns one line of context telling the agent to merge
master before it starts new work.

Speed: never waits on the network. It reads local refs only. When the last fetch is older than
FETCH_AFTER_SECONDS it starts a detached `git fetch origin master`, whose result the next run sees.

Noise: on UserPromptSubmit it speaks at most once per REMIND_AFTER_SECONDS per worktree (state file in the
worktree's git dir). SessionStart always speaks when the branch is behind. Nothing is printed when the branch
is current, on master itself, or on a detached HEAD.

It never blocks and never fails the session: every path exits 0.

Test: --repo <path> points at a fixture repository; --no-fetch skips the background fetch; --event sets the
hook event (default: read from the hook's stdin JSON, else SessionStart).
"""

import argparse
import json
import os
import subprocess
import sys
import time

FETCH_AFTER_SECONDS = 30 * 60
REMIND_AFTER_SECONDS = 4 * 60 * 60
# Behind by at least this many commits, or by a commit this old, is "merge before any new work".
URGENT_COMMITS = 40
URGENT_AGE_SECONDS = 2 * 24 * 60 * 60
STATE_FILE = "spaarke-master-currency.json"
NO_WINDOW = 0x08000000 if os.name == "nt" else 0


def git(repo: str, *args: str) -> str:
    try:
        r = subprocess.run(["git", "-C", repo, *args], capture_output=True, text=True, timeout=4,
                           encoding="utf-8", errors="replace", creationflags=NO_WINDOW)
    except (OSError, subprocess.SubprocessError):
        return ""
    return r.stdout.strip() if r.returncode == 0 else ""


def start_fetch(repo: str) -> None:
    flags = (0x00000008 | NO_WINDOW) if os.name == "nt" else 0  # DETACHED_PROCESS
    try:
        subprocess.Popen(["git", "-C", repo, "fetch", "--quiet", "origin", "master"],
                         stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                         creationflags=flags, close_fds=True)
    except OSError:
        pass


def fetch_age(repo: str, now: float) -> float:
    """Seconds since origin/master was last fetched; a large number when unknown."""
    common = git(repo, "rev-parse", "--git-common-dir")
    if not common:
        return float("inf")
    if not os.path.isabs(common):
        common = os.path.join(repo, common)
    newest = 0.0
    for name in ("FETCH_HEAD", os.path.join("refs", "remotes", "origin", "master")):
        try:
            newest = max(newest, os.path.getmtime(os.path.join(common, name)))
        except OSError:
            pass
    return now - newest if newest else float("inf")


def assess(repo: str, now: float):
    """Returns None when there is nothing to say, else (behind, oldest_age_seconds, branch)."""
    branch = git(repo, "rev-parse", "--abbrev-ref", "HEAD")
    if not branch or branch in ("HEAD", "master", "main"):
        return None
    if not git(repo, "rev-parse", "--verify", "--quiet", "origin/master"):
        return None
    # --first-parent: count what landed on master (one per merged PR), not every commit inside those merges.
    count = git(repo, "rev-list", "--count", "--first-parent", "HEAD..origin/master")
    if not count.isdigit() or int(count) == 0:
        return None
    # The oldest master commit this branch lacks says how long it has been behind.
    stamps = git(repo, "log", "--first-parent", "--format=%ct", "--reverse", "HEAD..origin/master").splitlines()
    oldest = now - int(stamps[0]) if stamps and stamps[0].isdigit() else 0.0
    return int(count), oldest, branch


def message(behind: int, oldest: float, branch: str) -> str:
    days = oldest / 86400
    age = f"{days:.0f} days" if days >= 2 else f"{oldest / 3600:.0f} hours"
    urgent = behind >= URGENT_COMMITS or oldest >= URGENT_AGE_SECONDS
    lead = (f"Branch `{branch}` is {behind} merges behind origin/master; the oldest of them landed {age} ago.")
    if urgent:
        return (lead + " Merge master before any new work: `git fetch origin master` then `git merge origin/master` "
                "(the worktree-sync skill, Update Only mode). Commit or set aside uncommitted work first; resolve "
                "conflicts in this session. Do not build, open a PR or ask for a deploy from this base.")
    return (lead + " Merge master at the next natural break and before opening a PR "
            "(`git fetch origin master`, `git merge origin/master`; the worktree-sync skill, Update Only mode).")


def should_speak(repo: str, event: str, now: float) -> bool:
    if event != "UserPromptSubmit":
        return True
    gitdir = git(repo, "rev-parse", "--absolute-git-dir")
    if not gitdir:
        return True
    path = os.path.join(gitdir, STATE_FILE)
    try:
        with open(path, encoding="utf-8") as f:
            last = float(json.load(f).get("lastReminder", 0))
    except (OSError, ValueError, TypeError):
        last = 0.0
    if now - last < REMIND_AFTER_SECONDS:
        return False
    try:
        with open(path, "w", encoding="utf-8") as f:
            json.dump({"lastReminder": now}, f)
    except OSError:
        pass
    return True


def main() -> None:
    try:
        ap = argparse.ArgumentParser()
        ap.add_argument("--repo", default=os.environ.get("CLAUDE_PROJECT_DIR") or os.getcwd())
        ap.add_argument("--event", default="")
        ap.add_argument("--no-fetch", action="store_true")
        a = ap.parse_args()
        event = a.event
        if not event and not sys.stdin.isatty():
            try:
                event = json.loads(sys.stdin.read() or "{}").get("hook_event_name", "")
            except ValueError:
                event = ""
        event = event or "SessionStart"
        now = time.time()
        if not a.no_fetch and fetch_age(a.repo, now) > FETCH_AFTER_SECONDS:
            start_fetch(a.repo)
        found = assess(a.repo, now)
        if not found or not should_speak(a.repo, event, now):
            return
        print(json.dumps({"hookSpecificOutput": {"hookEventName": event,
                                                  "additionalContext": message(*found)}}, ensure_ascii=False))
    except Exception as e:  # a hook must never fail the session
        print(f"master-currency: {e}", file=sys.stderr)


if __name__ == "__main__":
    main()
    sys.exit(0)
