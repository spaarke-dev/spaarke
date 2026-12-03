#!/usr/bin/env python
"""PreToolUse hook: do not take a pull request's file list from `gh pr view|list --json files`.

`gh pr view <n> --json files` and `gh pr list --json ...,files` read the files through GraphQL with a fixed page of
100. A pull request with more files comes back cut to 100, with no warning and no "more" marker. On 2026-12-02 a
project wrap-up review built its scope this way and missed 23 files of a 123-file pull request (#2681); see
.claude/FAILURE-MODES.md G-29. `gh api --paginate repos/{owner}/{repo}/pulls/<n>/files` returns every file.

This hook denies a Bash or PowerShell command that runs `gh pr view` or `gh pr list` with `files` in its `--json`
field list, and names the paginated call instead. `changedFiles` (a count) and other fields are fine. Text that is
not executed is ignored (quoted strings, heredoc and here-string bodies, comments), using the same parser as
guard-python3-stub.py. A `--json` field list written in quotes (`--json "number,files"`) is still checked.

Known limits (misses, never false denies): the call inside a quoted `bash -c "..."` / `pwsh -Command "..."` string or
a script file; a field list built from a variable (`--json $fields`); GraphQL queries that ask for `files(first:100)`
directly. Fails open: unreadable input or any internal error lets the call through silently.
Enforced by: this hook; controls in scripts/quality/tests/test_guard_gh_pr_files.py.
"""
import importlib.util
import json
import os
import re
import sys

_HERE = os.path.dirname(os.path.abspath(__file__))


def _load_parser():
    spec = importlib.util.spec_from_file_location("guard_python3_stub", os.path.join(_HERE, "guard-python3-stub.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


# `--json "a,b"` / `--json='a,b'` -> `--json a,b`, so the field list survives the removal of quoted strings.
QUOTED_JSON_FIELDS = re.compile(r"--json(\s*=\s*|\s+)(['\"])([A-Za-z0-9_,\s]*)\2")
GH_PR_JSON = r"gh(?:\.exe)?\s+pr\s+(?:view|list)\b[^\n;|&]*?--json(?:\s*=\s*|\s+)([A-Za-z0-9_,]+)"


def asks_for_files(command, tool_name, parser):
    code = parser.strip_unexecuted(QUOTED_JSON_FIELDS.sub(lambda m: "--json " + m.group(3).replace(" ", ""), command))
    patterns = [parser.COMMAND_START + parser.ENV_ASSIGN + parser.PREFIX_WORDS + GH_PR_JSON]
    if tool_name == "PowerShell":
        # The right side of a PowerShell assignment runs as a command: `$f = gh pr view 1 --json files`.
        patterns.append(r"\$[A-Za-z_][\w:]*\s*=\s*(?:&\s*)?" + GH_PR_JSON)
    for pattern in patterns:
        for m in re.finditer(pattern, code, re.IGNORECASE | re.MULTILINE):
            if "files" in [f.strip().lower() for f in m.group(1).split(",")]:
                return True
    return False


def main():
    try:
        event = json.load(sys.stdin)
    except Exception:
        return 0
    try:
        tool_name = event.get("tool_name")
        if tool_name not in ("Bash", "PowerShell"):
            return 0
        command = (event.get("tool_input") or {}).get("command")
        if not isinstance(command, str):
            return 0
        lowered = command.lower()
        if "gh" not in lowered or "--json" not in lowered or "files" not in lowered:
            return 0
        if not asks_for_files(command, tool_name, _load_parser()):
            return 0
        reason = ("`gh pr view|list --json files` returns at most 100 files per pull request and does not say when it "
                  "cut the list (FAILURE-MODES G-29). Take each pull request's files from the paginated REST call "
                  "instead: `gh api --paginate repos/{owner}/{repo}/pulls/<number>/files --jq '.[].filename'`. "
                  "For several pull requests, list them with `gh pr list --json number,title,headRefName` first.")
    except Exception:
        return 0
    print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse",
                                             "permissionDecision": "deny",
                                             "permissionDecisionReason": reason}}))
    return 0


if __name__ == "__main__":
    sys.exit(main())
