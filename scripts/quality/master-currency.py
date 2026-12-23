"""SessionStart (startup, resume) and UserPromptSubmit hook: tell the session when its branch is behind master.

Every project works in its own worktree on its own branch. A branch that falls behind origin/master builds on
stale code, collides at merge time and deploys from a base nobody tested. Skills ask sessions to merge master
(worktree-sync, project-continue), but nothing checked it. This hook does: it compares HEAD with the local
`origin/master` ref and, when the branch is behind, returns one line of context telling the agent to merge
master before it starts new work.

Speed: never waits on the network. It reads local refs only. When the last fetch is older than
FETCH_AFTER_SECONDS it starts a detached `git fetch origin master`, whose result the next run sees.

Events (owner, 2026-12-23: "tied to an event where a project should ensure it has the latest before it pushes"):
- PreToolUse on Bash/PowerShell: before `gh pr create` it fetches origin/master (up to FETCH_TIMEOUT_SECONDS) and
  DENIES the call when the branch is URGENT_COMMITS merges or URGENT_AGE_SECONDS behind, naming the merge to do
  first. A branch that is only a little behind is let through: GitHub tests the merge result anyway.
- PostToolUse on Bash/PowerShell: after `git push`, `gh pr create` or `gh pr merge` it fetches and, when the branch
  is behind at all, says so. After a merge this is the moment master has just moved, so the session is told to
  bring master into its branch before it continues.
- SessionStart and UserPromptSubmit: as below.
A command that is none of these three costs one regex and no git call.

Noise: on UserPromptSubmit it speaks at most once per REMIND_AFTER_SECONDS per worktree (state file in the
worktree's git dir). SessionStart always speaks when the branch is behind. Nothing is printed when the branch
is current, on master itself, or on a detached HEAD.

It never blocks and never fails the session: every path exits 0.

Test: --repo <path> points at a fixture repository; --no-fetch skips the background fetch; --event sets the
hook event (default: read from the hook's stdin JSON, else SessionStart).
"""

import argparse
import importlib.util
import json
import os
import re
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
FETCH_TIMEOUT_SECONDS = 6
PR_CREATE = re.compile(r"\bgh(?:\.exe)?\s+pr\s+create\b")
PR_MERGE = re.compile(r"\bgh(?:\.exe)?\s+pr\s+merge\b")
GIT_PUSH = re.compile(r"\bgit(?:\.exe)?\s+(?:-C\s+\S+\s+)?push\b")


def executed(command: str) -> str:
    """The command without quoted strings, heredoc bodies and comments (the shared guard parser); on any
    problem the raw text, which can only make this hook speak once too often."""
    try:
        here = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("guard_python3_stub", os.path.join(here, "guard-python3-stub.py"))
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        return mod.strip_unexecuted(command)
    except Exception:
        return command


def fetch_now(repo: str) -> None:
    try:
        subprocess.run(["git", "-C", repo, "fetch", "--quiet", "origin", "master"], capture_output=True,
                       timeout=FETCH_TIMEOUT_SECONDS, creationflags=NO_WINDOW, stdin=subprocess.DEVNULL)
    except (OSError, subprocess.SubprocessError):
        pass  # offline or slow: judge by the refs already here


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


def is_urgent(behind: int, oldest: float) -> bool:
    return behind >= URGENT_COMMITS or oldest >= URGENT_AGE_SECONDS


CHANGE_DIR = re.compile(r"""(?:^|[;&|\n({]\s*)(?:cd|pushd|chdir|Set-Location|sl)\s+(?:-(?:Literal)?Path\s+)?"""
                        r"""(?:"([^"]+)"|'([^']+)'|([^\s;&|)}]+))""", re.IGNORECASE)
GIT_DASH_C = re.compile(r"""\bgit(?:\.exe)?\s+-C\s+(?:"([^"]+)"|'([^']+)'|(\S+))\s+push\b""")


def to_native(path: str) -> str:
    """Git Bash spells C:\\x as /c/x; git itself needs the drive form on Windows."""
    m = re.match(r"^/([a-zA-Z])(/.*)?$", path) if os.name == "nt" else None
    return f"{m.group(1).upper()}:{m.group(2) or '/'}" if m else path


def effective_dir(cwd: str, command: str) -> str:
    """The directory the pull-request or push command runs in: the hook payload's cwd is where the shell
    starts, and `cd <worktree> && gh pr create` acts on another worktree. Follows each cd / pushd /
    Set-Location before the command, then `git -C <dir> push`. A target that is not an existing directory
    (a variable, a typo) is ignored, so the answer is never worse than the starting directory."""
    here = cwd
    hit = PR_CREATE.search(command) or PR_MERGE.search(command) or GIT_PUSH.search(command)
    before = command[:hit.start()] if hit else command
    targets = [next(g for g in m.groups() if g) for m in CHANGE_DIR.finditer(before)]
    dash_c = GIT_DASH_C.search(command)
    if dash_c:
        targets.append(next(g for g in dash_c.groups() if g))
    for target in targets:
        candidate = os.path.normpath(os.path.join(here, os.path.expanduser(to_native(target))))
        if os.path.isdir(candidate):
            here = candidate
    return here


def tool_event(repo: str, event: str, command: str, no_fetch: bool):
    """PreToolUse / PostToolUse on a shell command. Returns the JSON to print, or None."""
    if not (PR_CREATE.search(command) or PR_MERGE.search(command) or GIT_PUSH.search(command)):
        return None
    code = executed(command)
    create, merge, push = PR_CREATE.search(code), PR_MERGE.search(code), GIT_PUSH.search(code)
    if not (create or merge or push):
        return None
    if event == "PreToolUse" and not create:
        return None
    repo = effective_dir(repo, command)
    if not no_fetch:
        fetch_now(repo)
    found = assess(repo, time.time())
    if not found:
        return None
    behind, oldest, branch = found
    if event == "PreToolUse":
        if not is_urgent(behind, oldest):
            return None
        reason = (f"Branch `{branch}` is {behind} merges behind origin/master. Bring master in before opening the "
                  "pull request: `git merge origin/master` (already fetched), resolve conflicts, re-run the checks "
                  "you rely on, push, then run this command again. (Hook: scripts/quality/master-currency.py.)")
        return {"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny",
                                       "permissionDecisionReason": reason}}
    lead = f"Branch `{branch}` is {behind} merges behind origin/master (fetched just now)."
    if merge:
        text = (lead + " A merge to master just changed it. Before you continue work on this branch, bring master "
                "in: `git merge origin/master` (the worktree-sync skill, Update Only mode).")
    else:
        text = (lead + " Merge it in before the next push or before asking for a merge or deploy: "
                "`git merge origin/master`.")
    return {"hookSpecificOutput": {"hookEventName": "PostToolUse", "additionalContext": text}}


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
        ap.add_argument("--repo", default=None)
        ap.add_argument("--event", default="")
        ap.add_argument("--no-fetch", action="store_true")
        a = ap.parse_args()
        a.repo_given = a.repo is not None
        a.repo = a.repo or os.environ.get("CLAUDE_PROJECT_DIR") or os.getcwd()
        event = a.event
        payload = {}
        if not sys.stdin.isatty():
            try:
                payload = json.loads(sys.stdin.read() or "{}")
            except ValueError:
                payload = {}
        event = event or payload.get("hook_event_name", "") or "SessionStart"
        if event in ("PreToolUse", "PostToolUse"):
            repo = a.repo if a.repo_given else (payload.get("cwd") or a.repo)
            out = tool_event(repo, event, str((payload.get("tool_input") or {}).get("command", "")), a.no_fetch)
            if out:
                print(json.dumps(out, ensure_ascii=False))
            return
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
