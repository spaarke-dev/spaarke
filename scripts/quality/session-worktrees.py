"""SessionStart, UserPromptSubmit and PostToolUse hook: remind a session of the merged worktrees it left on disk.

Sessions create temporary worktrees for a task, a review or a deploy and forget them; on 2026-12-24 this PC had about
290 and C: was filling up. This hook lists the ones THIS session created whose work is merged. It is advisory: it never
deletes, never blocks, and every path exits 0. Removal is `scripts/worktree/Remove-WorktreeSafe.ps1`, run by the
session; the steps are in docs/procedures/parallel-claude-sessions.md "Remove your temporary worktrees".

Which session created a worktree. Git does not record it, so this hook does: after a Bash or PowerShell command that
contains `git ... worktree add` it writes the session id to `spaarke-session.json` in the worktree's git admin folder
(<common>/worktrees/<name>/), which git deletes together with the worktree. A worktree is claimed only when
  - it has no owner yet, was added in the last CLAIM_WINDOW_SECONDS, and is not a home folder the desktop app made, and
  - it is the path argument of that `worktree add`: the same path, or, when the argument starts with a variable or the
    shell had changed folder, the only such worktree whose path ends in the rest of it (one short name is not enough).
Anything else stays unclaimed and is never listed. Not claimed: a worktree added by a script file, in a background
command that had not finished, or through a variable whose value the command does not show. The nightly cleanup
(scripts/worktree/Clean-DevMachine.ps1) is the net for those. A session id is kept on resume and shared by sub-agents.

What is listed: an owned worktree whose HEAD is exactly the commit a merge on origin/master brought in, that is, the
head its pull request merged at (a review checkout of that head included). A worktree still on a master commit, or with commits made after the merge, is not
listed; nor is a squash-merged branch, which local refs cannot show. Never listed: the session's own folder, a locked worktree,
a project's long-lived worktree (folder `spaarke-wt-*` or branch `work/*`).

Speed: no network. A tool call that matches neither pattern costs one regex. A report reads small files and, only
when this session owns a worktree, starts one git process (two when a branch ref is packed), all inside BUDGET_SECONDS;
when they do not finish it says nothing. Outside SessionStart each worktree is mentioned at most once per REMIND_AFTER_SECONDS.

Test: scripts/quality/tests/test_session_worktrees.py
"""

import json
import os
import re
import subprocess
import sys
import time

CLAIM_WINDOW_SECONDS = 15 * 60
REMIND_AFTER_SECONDS = 4 * 60 * 60
BUDGET_SECONDS = 3.5
MARKER = "spaarke-session.json"
APP_MARKER = "claude-desktop-worktree"
NO_WINDOW = 0x08000000 if os.name == "nt" else 0
WORKTREE_ADD = re.compile(r"\bgit(?:\.exe)?\b[^|;&\n]*?\bworktree\s+add\b")
# Commands after which origin/master may have moved, so a merge may just have become visible.
MASTER_MOVED = re.compile(r"\bgh(?:\.exe)?\s+pr\s+merge\b|\bgit(?:\.exe)?\b[^|;&\n]*?\s(?:fetch|pull)\b")


def read(path):
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            return f.read().strip()
    except OSError:
        return ""


def to_native(path):
    """Git Bash spells C:\\x as /c/x."""
    m = re.match(r"^/([a-zA-Z])(/.*)?$", path) if os.name == "nt" else None
    return f"{m.group(1)}:{m.group(2) or '/'}" if m else path


def norm(path):
    return os.path.normcase(os.path.abspath(to_native(path)))


def under(child, parent):
    return child == parent or child.startswith(parent.rstrip(os.sep) + os.sep)


def common_dir(folder):
    """The shared .git folder of the repository that holds `folder`, without starting git; None outside one."""
    here = os.path.abspath(folder)
    while True:
        dot = os.path.join(here, ".git")
        if os.path.isdir(dot):
            return dot
        pointer = read(dot)
        if pointer.startswith("gitdir:"):
            admin = os.path.join(here, pointer[7:].strip())
            rel = read(os.path.join(admin, "commondir"))
            return os.path.normpath(os.path.join(admin, rel)) if rel else None
        parent = os.path.dirname(here)
        if parent == here:
            return None
        here = parent


def admin_dirs(common):
    try:
        return [e.path for e in os.scandir(os.path.join(common, "worktrees")) if e.is_dir()]
    except OSError:
        return []


def worktree_path(admin):
    pointer = read(os.path.join(admin, "gitdir"))
    return os.path.dirname(os.path.normpath(os.path.join(admin, pointer))) if pointer else ""


def owner(admin):
    try:
        data = json.loads(read(os.path.join(admin, MARKER)) or "{}")
        return data if isinstance(data, dict) else {}
    except ValueError:
        return {}


def save_owner(admin, data):
    try:
        with open(os.path.join(admin, MARKER), "w", encoding="utf-8") as f:
            json.dump(data, f)
    except OSError:
        pass


def added_paths(command):
    """(path argument, `git -C` folder or "") of every `git worktree add` in the command, as written."""
    command = re.sub(r"[\\`]\r?\n", " ", command)  # a line continued with \ or a backtick
    for m in WORKTREE_ADD.finditer(command):
        rest = re.split(r"[;&|\n)]", command[m.end():], maxsplit=1)[0]
        tokens = iter(re.findall(r"\"[^\"]*\"|'[^']*'|\S+", rest))
        for token in tokens:
            if token == "--reason" or re.fullmatch(r"-[A-Za-z]*[bB]", token):  # -b, -B, -qb, -fB: a value follows
                next(tokens, None)
            elif not token.startswith("-"):
                folder = re.search(r"\s-C\s+(\"[^\"]*\"|'[^']*'|\S+)", m[0])
                yield token.strip("\"'"), folder[1].strip("\"'") if folder else ""
                break


def pick(written, command, cwd, candidates):
    """The one candidate path that `written` names, or None. candidates: normalized absolute paths."""
    whole = re.fullmatch(r"\$\{?(\w+)\}?", written)
    if whole:  # wt=C:/x; git worktree add $wt
        value = re.search(r"(?<!\w)" + whole[1] + r"\s*=\s*(\"[^\"$]+\"|'[^']+'|[^\s;&|\"'$]+)", command)
        if not value:
            return None
        written = value[1].strip("\"'")
    written = written.replace("\\", "/")
    if "$" not in written:
        exact = norm(os.path.join(cwd, to_native(os.path.expanduser(written))))
        if exact in candidates:
            return exact
        if os.path.isabs(to_native(written)):
            return None
    tail = re.sub(r"^(?:.*\$(?:\{[^}]*\}|[\w:.]+)|\.{1,2}(?=/))", "", written)   # drop up to the last variable
    tail = re.sub(r"^(?:/?\.{1,2}(?=/))+", "", tail).strip("/")
    if "$" in tail or ("/" not in tail and len(tail) < 4):
        return None
    ending = os.path.normcase("/" + tail).replace("/", os.sep)
    fits = [c for c in candidates if c.endswith(ending)]
    return fits[0] if len(fits) == 1 else None


def claim(common, command, cwd, session, now):
    recent = {}
    for admin in admin_dirs(common):
        if os.path.exists(os.path.join(admin, MARKER)) or os.path.exists(os.path.join(admin, APP_MARKER)):
            continue
        try:
            added = os.path.getmtime(os.path.join(admin, "commondir"))  # written once, by `git worktree add`
        except OSError:
            continue
        path = worktree_path(admin)
        if path and now - added <= CLAIM_WINDOW_SECONDS:
            recent[norm(path)] = (admin, path)
    for written, folder in added_paths(command):
        hit = pick(written, command, os.path.join(cwd, to_native(folder)), list(recent))
        if hit:
            admin, path = recent.pop(hit)
            save_owner(admin, {"session": session, "path": path, "claimedAt": int(now)})


def git_lines(common, deadline, *args):
    """Output lines, or None when git failed or the time budget ran out."""
    left = deadline - time.monotonic()
    if left <= 0:
        return None
    try:
        r = subprocess.run(["git", "--git-dir", common, *args], stdin=subprocess.DEVNULL, capture_output=True, text=True,
                           timeout=left, encoding="utf-8", errors="replace", creationflags=NO_WINDOW)
    except (OSError, subprocess.SubprocessError):
        return None
    return r.stdout.splitlines() if r.returncode == 0 else None


def merged_worktrees(common, session, homes, deadline):
    """[(admin folder, worktree path)] of this session's merged worktrees that are still on disk."""
    found, refs = [], []
    for admin in admin_dirs(common):
        if owner(admin).get("session") != session:
            continue
        path = worktree_path(admin)
        if not path or not os.path.isdir(path) or os.path.exists(os.path.join(admin, "locked")):
            continue
        head = read(os.path.join(admin, "HEAD"))
        ref = head[4:].strip() if head.startswith("ref:") else head
        if not ref or ref.startswith("refs/heads/work/") or os.path.basename(path).lower().startswith("spaarke-wt-"):
            continue
        if any(under(home, norm(path)) for home in homes):
            continue
        found.append((admin, path))
        loose = read(os.path.join(common, *ref.split("/"))) if ref.startswith("refs/") else ref
        refs.append(loose or ref)
    if not found:
        return []
    if any(r.startswith("refs/") for r in refs):
        refs = git_lines(common, deadline, "rev-parse", *refs)
        if refs is None or len(refs) != len(found):
            return []
    # "<commit> <first parent> <second parent>...": every parent after the first is a head that was merged in
    line = git_lines(common, deadline, "rev-list", "--first-parent", "--parents", "refs/remotes/origin/master")
    merged = {sha for entry in line or [] for sha in entry.split()[2:]}
    return [f for f, head in zip(found, refs) if head in merged]


def message(paths):
    listed = "\n".join(f"- {p}" for p in paths)
    return (f"{len(paths)} worktree(s) this session created are merged into master and still on disk:\n{listed}\n"
            "Remove each one you no longer need, one path per call, after checking that its ignored files are only build "
            "output (`git -C <path> status --short --ignored`): "
            "`pwsh scripts/worktree/Remove-WorktreeSafe.ps1 -Path <path>`, without -Force. Keep one that a sub-agent or a "
            "running command still uses. Rules: docs/procedures/parallel-claude-sessions.md "
            '"Remove your temporary worktrees".')


def main():
    payload = json.loads(sys.stdin.read() or "{}")
    event = payload.get("hook_event_name", "")
    session = str(payload.get("session_id") or "")
    cwd = payload.get("cwd") or os.environ.get("CLAUDE_PROJECT_DIR") or os.getcwd()
    if not session or event not in ("SessionStart", "UserPromptSubmit", "PostToolUse"):
        return
    now = time.time()
    if event == "PostToolUse":
        command = str((payload.get("tool_input") or {}).get("command", ""))
        adds, moved = WORKTREE_ADD.search(command), MASTER_MOVED.search(command)
        if not (adds or moved):
            return
    common = common_dir(cwd)
    if not common:
        return
    if event == "PostToolUse":
        if adds:
            claim(common, command, cwd, session, now)
        if not moved:
            return
    homes = [norm(p) for p in (cwd, os.environ.get("CLAUDE_PROJECT_DIR")) if p]
    found = merged_worktrees(common, session, homes, time.monotonic() + BUDGET_SECONDS)
    if event != "SessionStart":
        found = [(a, p) for a, p in found if now - float(owner(a).get("remindedAt") or 0) >= REMIND_AFTER_SECONDS]
    if not found:
        return
    for admin, _ in found:
        save_owner(admin, {**owner(admin), "remindedAt": int(now)})
    print(json.dumps({"hookSpecificOutput": {"hookEventName": event,
                                             "additionalContext": message([p for _, p in found])}}))


if __name__ == "__main__":
    try:
        main()
    except Exception as e:  # a hook must never fail the session
        print(f"session-worktrees: {e}", file=sys.stderr)
    sys.exit(0)
