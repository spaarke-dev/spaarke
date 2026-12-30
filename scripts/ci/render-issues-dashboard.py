#!/usr/bin/env python3
"""Render and publish the "Issues & Quality Dashboard" issue.

Used by .github/workflows/issues-dashboard.yml (needs GH_TOKEN and GH_REPO in the env,
the `gh` CLI on PATH). Finds the dashboard issue by label `dashboard` + exact title (never
creates a second one), regenerates its BODY (edit in place, never a comment, so it causes
no notification noise), reopens it if it was closed, and pins it once.

  --dry-run   print the body and what would be done; write nothing
"""
import argparse
import json
import os
import re
import subprocess
import sys
from datetime import datetime, timedelta, timezone

TITLE = "📊 Issues & Quality Dashboard"
LABEL = "dashboard"
ALERT_LABEL = "quality-alert"
NIGHTLIES = [
    "nightly-health.yml",
    "client-tests.yml",
    "mutation-nightly.yml",
    "pcf-build-prod-nightly.yml",
    "report-workflow-health.yml",
]
NOW = datetime.now(timezone.utc)
REPO = os.environ.get("GH_REPO") or os.environ.get("GITHUB_REPOSITORY", "")
SERVER = os.environ.get("GITHUB_SERVER_URL", "https://github.com")
RUN_URL = (
    f"{SERVER}/{REPO}/actions/runs/{os.environ['GITHUB_RUN_ID']}"
    if os.environ.get("GITHUB_RUN_ID")
    else ""
)
LIST_LIMIT = 1000


def gh(*args, check=True):
    p = subprocess.run(["gh", *args], capture_output=True, text=True, encoding="utf8")
    if check and p.returncode != 0:
        raise RuntimeError(f"gh {' '.join(args[:3])} failed: {p.stderr.strip()}")
    return p


def gh_json(*args, default=None):
    p = gh(*args, check=False)
    if p.returncode != 0:
        print(f"::warning::gh {' '.join(args[:3])} failed: {p.stderr.strip()[:200]}")
        return default
    return json.loads(p.stdout or "null")


def ts(s):
    return datetime.fromisoformat(s.replace("Z", "+00:00"))


def day(s):
    return ts(s).strftime("%Y-%m-%d")


def cell(text, limit=90):
    text = " ".join((text or "").split())
    if len(text) > limit:
        text = text[: limit - 1] + "…"
    return text.replace("|", "\\|").replace("<", "&lt;").replace(">", "&gt;")


def link(issue):
    return f"[#{issue['number']}]({issue['url']})"


def who(issue):
    names = [a["login"] for a in issue.get("assignees", [])]
    return ", ".join(f"`{n}`" for n in names) if names else "_unassigned_"


def labels(issue):
    names = [l["name"] for l in issue.get("labels", []) if l["name"] != "quality-alert"]
    return ", ".join(f"`{n}`" for n in names[:4]) or ""


# ---- triage status of an alert -------------------------------------------------------------------------------------
# Who is fixing an open alert, read from what the triage process already writes on GitHub (docs/procedures/
# ci-cd-workflow.md, "Quality alerts"): a claim comment carrying CLAIM_MARKER, then a fix PR that names the alert
# ("#<n>" in its title, a fixes/closes/resolves "#<n>" in its body, or a branch fix/<n>-...). Only activity since the
# alert last started failing counts: an alert that reopens is untriaged again until someone claims it.
CLAIM_MARKER = "<!-- quality-alert-claim -->"
REOPEN_MARKER = "Failing again (reopened)"
TRIAGE_DUE_HOURS = 24      # an alert failing this long with no claim or PR is flagged
PR_IDLE_HOURS = 48         # an open fix PR not updated for this long is flagged
TRIAGE_TASK_DUE_HOURS = 36  # no claim on any open alert for this long: the daily triage may not be running
FAILING = {"FAILURE", "CANCELLED", "TIMED_OUT", "ACTION_REQUIRED", "STARTUP_FAILURE", "ERROR"}
PENDING = {"PENDING", "QUEUED", "IN_PROGRESS", "WAITING", "REQUESTED", "EXPECTED"}


def episode_start(alert, comments):
    """When the alert last started failing: opened, or its latest "Failing again (reopened)" comment."""
    start = ts(alert["createdAt"])
    for c in comments:
        if REOPEN_MARKER in (c.get("body") or ""):
            start = max(start, ts(c["createdAt"]))
    return start


def latest_claim(comments, since=None):
    """(time, branch or "") of the newest claim comment at or after `since`, or None."""
    best = None
    for c in comments:
        body = c.get("body") or ""
        if CLAIM_MARKER not in body:
            continue
        at = ts(c["createdAt"])
        if since is not None and at < since:
            continue
        if best is None or at > best[0]:
            m = re.search(r"branch\s+`?([\w./-]+)", body)
            best = (at, m.group(1).rstrip(".") if m else "")
    return best


def names_alert(pr, number):
    n = re.escape(str(number))
    if re.search(rf"(?<![\w#])#{n}(?!\d)", pr.get("title") or ""):
        return True
    if re.search(rf"\b(fix(?:e[sd])?|close[sd]?|resolve[sd]?)\b\s*:?\s+#{n}(?!\d)", pr.get("body") or "", re.I):
        return True
    return (pr.get("headRefName") or "").startswith(f"fix/{number}-")


def checks_summary(rollup):
    """'✅ checks pass' / '⏳ n pending' / '❌ n failing' from a PR's statusCheckRollup (None: unknown)."""
    if rollup is None:
        return "checks unknown"
    failing = pending = 0
    for c in rollup:
        state = (c.get("conclusion") or c.get("state") or "").upper()
        status = (c.get("status") or "").upper()
        if state in FAILING:
            failing += 1
        elif state in PENDING or (status and status != "COMPLETED"):
            pending += 1
    if failing:
        return f"❌ {failing} check(s) failing"
    if pending:
        return f"⏳ {pending} check(s) pending"
    return "✅ checks pass" if rollup else "⏳ no checks yet"


def hours(delta):
    return int(delta.total_seconds() // 3600)


def age_text(h):
    return f"{h // 24}d" if h >= 48 else f"{h}h"


def triage_status(alert, comments, open_prs, merged_prs, now):
    """(status, fix PR cell) for one open alert. open_prs need checks: a 'rollup' key (list or None)."""
    number = alert["number"]
    start = episode_start(alert, comments)
    mine_open = sorted((p for p in open_prs if names_alert(p, number)), key=lambda p: p["number"])
    if mine_open:
        cells, worst = [], ""
        for p in mine_open:
            summary = checks_summary(p.get("rollup"))
            idle = hours(now - ts(p["updatedAt"]))
            flag = f" ⚠️ idle {age_text(idle)}" if idle >= PR_IDLE_HOURS else ""
            cells.append(f"[#{p['number']}]({p['url']}){' (draft)' if p.get('isDraft') else ''}: {summary}{flag}")
            worst = worst or flag
        return ("🔧 fix PR open" + (" ⚠️ stalled" if worst else ""), "<br>".join(cells))
    mine_merged = [p for p in merged_prs if names_alert(p, number) and p.get("mergedAt") and ts(p["mergedAt"]) >= start]
    if mine_merged:
        p = max(mine_merged, key=lambda p: p["mergedAt"])
        return (f"✅ fix merged {day(p['mergedAt'])}: waits for the check's next run", f"[#{p['number']}]({p['url']}) merged")
    claim = latest_claim(comments, since=start)
    if claim:
        at, branch = claim
        waited = hours(now - at)
        where = f" (`{branch}`)" if branch else ""
        if waited >= TRIAGE_DUE_HOURS:
            return (f"⚠️ claimed {at.strftime('%m-%d %H:%M')}{where}, no PR after {age_text(waited)}", "")
        return (f"🔍 claimed {at.strftime('%m-%d %H:%M')}{where}: being fixed", "")
    failing = hours(now - start)
    if failing >= TRIAGE_DUE_HOURS:
        return (f"⚠️ untriaged for {age_text(failing)}", "")
    return ("🆕 not triaged yet", "")


def table(header, rows, empty):
    if not rows:
        return [empty]
    out = ["| " + " | ".join(header) + " |", "|" + "|".join("---" for _ in header) + "|"]
    out += ["| " + " | ".join(r) + " |" for r in rows]
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()

    fields = "number,title,url,labels,assignees,createdAt,updatedAt,state,body"
    open_issues = gh_json("issue", "list", "--state", "open", "--limit", str(LIST_LIMIT), "--json", fields, default=[])
    open_issues = [i for i in open_issues if i["title"] != TITLE]
    capped = len(open_issues) >= LIST_LIMIT - 1
    plus = "+" if capped else ""

    md = [f"# {TITLE}", ""]
    stamp = NOW.strftime("%Y-%m-%d %H:%M UTC")
    md.append(
        f"_Updated {stamp}" + (f" · [run]({RUN_URL})" if RUN_URL else "")
        + ". Regenerated every 6 hours and on issue events. This issue is edited in place: it never gets comments._"
    )
    md.append("")

    # 1. Open quality alerts
    alerts = [i for i in open_issues if any(l["name"] == ALERT_LABEL for l in i["labels"])]
    md.append(f"## 🔴 Open quality alerts ({len(alerts)})")
    md.append("")
    open_prs, merged_prs = [], []
    if alerts:
        pr_fields = "number,title,body,url,headRefName,updatedAt,isDraft"
        open_prs = gh_json("pr", "list", "--state", "open", "--limit", str(LIST_LIMIT), "--json", pr_fields, default=None)
        since14 = (NOW - timedelta(days=14)).strftime("%Y-%m-%d")
        merged_prs = gh_json("pr", "list", "--state", "merged", "--search", f"merged:>={since14}", "--limit", "300",
                             "--json", pr_fields + ",mergedAt", default=None)
        if open_prs is None or merged_prs is None:
            md.append("⚠️ Could not list pull requests: the fix status below may miss a fix PR.")
            md.append("")
            open_prs, merged_prs = open_prs or [], merged_prs or []
        alert_numbers = [a["number"] for a in alerts]
        for p in open_prs:
            if any(names_alert(p, n) for n in alert_numbers):
                view = gh_json("pr", "view", str(p["number"]), "--json", "statusCheckRollup", default=None)
                p["rollup"] = view.get("statusCheckRollup") if view else None
    rows = []
    newest_claim = None
    for i in sorted(alerts, key=lambda x: x["number"]):
        m = re.search(r"first-seen=(\d{4}-\d{2}-\d{2})", i.get("body") or "")
        since = m.group(1) if m else day(i["createdAt"])
        view = gh_json("issue", "view", str(i["number"]), "--json", "comments", default=None)
        if view is None:
            status, fix = "⚠️ could not read the alert's comments", ""
        else:
            comments = view.get("comments") or []
            status, fix = triage_status(i, comments, open_prs, merged_prs, NOW)
            claim = latest_claim(comments)
            if claim and (newest_claim is None or claim[0] > newest_claim):
                newest_claim = claim[0]
        rows.append([link(i), cell(i["title"].replace("🔴 Quality alert: ", "")), since, status, fix or "—",
                     who(i), day(i["updatedAt"])])
    md += table(["Alert", "Check", "Failing since", "Fix status", "Fix PR", "Assignee", "Last updated"], rows,
                "✅ None open: every alerting check passed its last run.")
    if alerts:
        md.append("")
        last = newest_claim.strftime("%Y-%m-%d %H:%M UTC") if newest_claim else "none on any open alert"
        if newest_claim is None or hours(NOW - newest_claim) >= TRIAGE_TASK_DUE_HOURS:
            md.append(f"⚠️ **No triage claim in {TRIAGE_TASK_DUE_HOURS}h+** (latest: {last}). "
                      "Is the daily `quality-alert-triage` task running?")
            md.append("")
        md.append(f"_Latest triage claim: {last}. Fix status reads the alert's claim comment "
                  "(`quality-alert-claim` marker) and the PRs that name it (`#n` in the title, fixes/closes `#n` "
                  "in the body, or branch `fix/n-…`), counting only activity since the alert last started failing. "
                  f"⚠️ marks an alert untriaged, or claimed with no PR, after {TRIAGE_DUE_HOURS}h, and a fix PR "
                  f"idle for {PR_IDLE_HOURS}h._")
    md.append("")

    # 2. Nightly checks
    md.append("## Nightly checks")
    md.append("")
    default_branch = "master"
    info = gh_json("repo", "view", "--json", "defaultBranchRef", default=None)
    if info and info.get("defaultBranchRef"):
        default_branch = info["defaultBranchRef"]["name"]
    rows = []
    for wf in NIGHTLIES:
        runs = gh_json("run", "list", "--workflow", wf, "--branch", default_branch, "--limit", "10",
                       "--json", "conclusion,status,createdAt,url,event", default=None)
        if runs is None:
            rows.append([f"`{wf}`", "⚠️ could not query run history (transient API error or workflow not on " + default_branch + " yet)", "", ""])
            continue
        done = [r for r in runs if r["status"] == "completed"]
        if not done:
            rows.append([f"`{wf}`", "⚠️ no completed run on " + default_branch, "", ""])
            continue
        r = done[0]
        c = r["conclusion"]
        icon = {"success": "✅", "failure": "❌", "timed_out": "❌", "startup_failure": "❌"}.get(c, "⚠️")
        note = ""
        if c == "cancelled":
            note = " (cancelled counts as not-passing: usually a job hit its timeout)"
        age = (NOW - ts(r["createdAt"])).days
        stale = f" ⚠️ {age}d old" if age >= 2 else ""
        rows.append([f"`{wf}`", f"{icon} {c}{note}", f"[{day(r['createdAt'])}]({r['url']}){stale}", r["event"]])
    md += table(["Workflow", "Last run", "When", "Trigger"], rows, "_no workflows_")
    md.append("")

    # 3. Opened in the last 7 days
    since7 = (NOW - timedelta(days=7)).strftime("%Y-%m-%d")
    recent = gh_json("issue", "list", "--state", "all", "--search", f"created:>={since7}", "--limit", "200",
                     "--json", fields, default=[]) or []
    recent = [i for i in recent if i["title"] != TITLE]
    md.append(f"## Issues opened in the last 7 days ({len(recent)})")
    md.append("")
    rows = [[link(i), cell(i["title"]), labels(i), who(i), i["state"].lower()]
            for i in sorted(recent, key=lambda x: x["createdAt"], reverse=True)[:60]]
    md += table(["#", "Title", "Labels", "Assignee", "State"], rows, "_None._")
    if len(recent) > 60:
        md.append(f"_…and {len(recent) - 60} more._")
    md.append("")

    # 4. Stale
    cutoff = NOW - timedelta(days=30)
    stale = sorted(
        (i for i in open_issues if ts(i["updatedAt"]) < cutoff and not any(l["name"] == ALERT_LABEL for l in i["labels"])),
        key=lambda x: x["updatedAt"],
    )
    md.append(f"## Open issues with no activity for 30+ days: {len(stale)}{plus}")
    md.append("")
    rows = [[link(i), cell(i["title"]), day(i["updatedAt"]), who(i)] for i in stale[:10]]
    md += table(["#", "Title (10 oldest)", "Last activity", "Assignee"], rows, "_None._")
    md.append("")

    # 5. Totals
    prs = gh_json("pr", "list", "--state", "open", "--limit", str(LIST_LIMIT), "--json", "number", default=None)
    unassigned = sum(1 for i in open_issues if not i["assignees"])
    md.append("## Totals")
    md.append("")
    md.append("| Open issues | Open PRs | Open issues with no assignee |")
    md.append("|---:|---:|---:|")
    md.append(f"| {len(open_issues)}{plus} | {len(prs) if prs is not None else 'n/a'} | {unassigned}{plus} |")
    md.append("")
    md.append("_Generated by `.github/workflows/issues-dashboard.yml`. Alerts are opened and closed by `.github/actions/quality-alert`; "
              "see `docs/procedures/ci-cd-workflow.md`, \"Quality alerts\"._")
    body = "\n".join(md) + "\n"

    if args.dry_run:
        print(body)
        print("[dry-run] would create/update the dashboard issue and pin it")
        return 0

    # Find (never duplicate) the dashboard issue.
    found = gh_json("issue", "list", "--label", LABEL, "--state", "all", "--limit", "50",
                    "--json", "number,title,state,id", default=None)
    if found is None:
        print("::error::could not look up the dashboard issue; not creating a possible duplicate")
        return 1
    mine = sorted((i for i in found if i["title"] == TITLE), key=lambda x: x["number"])
    path = "dashboard-body.md"
    with open(path, "w", encoding="utf8") as f:
        f.write(body)

    if not mine:
        gh("label", "create", LABEL, "--color", "0E8A16", "--description",
           "Auto-maintained dashboard issue (do not comment)", check=False)
        out = gh("issue", "create", "--title", TITLE, "--body-file", path, "--label", LABEL).stdout.strip()
        number = int(out.rstrip("/").split("/")[-1])
        print(f"Created dashboard issue #{number}")
    else:
        number = mine[0]["number"]
        if mine[0]["state"] == "CLOSED":
            gh("issue", "reopen", str(number))
        gh("issue", "edit", str(number), "--body-file", path)
        print(f"Updated dashboard issue #{number}")

    pin(number)
    return 0


def pin(number):
    q = gh("api", "graphql", "-f", "query=query($o:String!,$n:String!,$i:Int!){repository(owner:$o,name:$n){issue(number:$i){id isPinned}}}",
           "-f", f"o={REPO.split('/')[0]}", "-f", f"n={REPO.split('/')[1]}", "-F", f"i={number}", check=False)
    if q.returncode != 0:
        print(f"::warning::could not read the pin state of #{number}: {q.stderr.strip()[:200]}. Pin it manually (Issue page > Pin issue).")
        return
    issue = json.loads(q.stdout)["data"]["repository"]["issue"]
    if issue["isPinned"]:
        print(f"#{number} is already pinned.")
        return
    p = gh("api", "graphql", "-f", "query=mutation($id:ID!){pinIssue(input:{issueId:$id}){issue{number}}}",
           "-f", f"id={issue['id']}", check=False)
    if p.returncode != 0:
        print(f"::warning::GITHUB_TOKEN could not pin issue #{number} ({p.stderr.strip()[:200]}). "
              "Owner: pin it manually (open the issue > Pin issue).")
    else:
        print(f"Pinned #{number}.")


if __name__ == "__main__":
    sys.exit(main())
