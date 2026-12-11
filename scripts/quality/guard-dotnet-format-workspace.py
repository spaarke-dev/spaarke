#!/usr/bin/env python
"""PreToolUse hook: format C# with `dotnet format whitespace <dir> --folder`, not the MSBuild workspace mode.

`dotnet format <project>` (and `whitespace`, `style` or `analyzers` without `--folder`) loads the MSBuild workspace
through a separate BuildHost process (`Microsoft.CodeAnalysis.Workspaces.MSBuild.BuildHost.dll`). That takes 30 s on
an idle machine and minutes under load. When the run ends normally the BuildHost exits with it. When the run is cut
off (a tool-call timeout, `timeout N`, which kills only the direct child, or a kill under load) the BuildHost is left
behind with no parent: five on 2026-11-26, three more on 2026-12-09, each found later by the system monitor
(FAILURE-MODES G-26). `whitespace --folder` formats from .editorconfig without a workspace, in seconds, and starts no
BuildHost. It is also exactly what CI checks (Tier 1 `Format (changed C# files)`, Tier 2 `Format (dotnet format)`)
and what the pre-commit hook and the Stop gate run.

This hook denies a Bash or PowerShell command that runs `dotnet format` unless the same command line has both
`whitespace` and `--folder`. Help (`-h`, `-?`, `--help`) and `--version` are allowed. Text that is not executed is
ignored (quoted strings, heredoc and here-string bodies, comments), using the parser of guard-python3-stub.py and
the double-quoted-substitution reader of guard-gh-pr-files.py.

Known limits (misses, never false denies): the call inside a quoted `bash -c "..."` / `pwsh -Command "..."` string or
a script file; `dotnet` reached through a variable. A real need for style or analyzer fixes is rare: ask the user to
run it in a terminal. Fails open: unreadable input or any internal error lets the call through silently.
Enforced by: this hook; controls in scripts/quality/tests/test_guard_dotnet_format_workspace.py.
"""
import importlib.util
import json
import os
import re
import sys

_HERE = os.path.dirname(os.path.abspath(__file__))


def _load(name, filename):
    spec = importlib.util.spec_from_file_location(name, os.path.join(_HERE, filename))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


# `dotnet format` at the start of a simple command; group 1 is the rest of that statement.
DOTNET_FORMAT = r"dotnet(?:\.exe)?\s+format(?=$|[\s;&|)`])([^\n;&|)`]*)"
HELP_OR_VERSION = re.compile(r"(?:^|\s)(?:-h|-\?|--help|--version)(?=$|\s)", re.IGNORECASE)
WHITESPACE = re.compile(r"(?:^|\s)whitespace(?=$|\s)", re.IGNORECASE)
FOLDER = re.compile(r"(?:^|\s)--folder(?=$|\s)", re.IGNORECASE)


def runs_workspace_format(command, tool_name, parser, quoting):
    """True when an executed `dotnet format` on this command line would load the MSBuild workspace."""
    # A command substitution inside double quotes still runs (Bash and PowerShell `"$(...)"`).
    code = "\n".join([parser.strip_unexecuted(command)] + quoting.executed_in_double_quotes(command))
    patterns = [parser.COMMAND_START + parser.ENV_ASSIGN + parser.PREFIX_WORDS + DOTNET_FORMAT]
    if tool_name == "PowerShell":
        # The right side of a PowerShell assignment runs as a command: `$out = dotnet format x.csproj`.
        patterns.append(r"\$[A-Za-z_][\w:]*\s*=\s*(?:&\s*)?" + DOTNET_FORMAT)
    for pattern in patterns:
        for m in re.finditer(pattern, code, re.IGNORECASE | re.MULTILINE):
            rest = m.group(1)
            if HELP_OR_VERSION.search(rest):
                continue
            if WHITESPACE.search(rest) and FOLDER.search(rest):
                continue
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
        if "dotnet" not in lowered or "format" not in lowered:
            return 0
        if not runs_workspace_format(command, tool_name, _load("guard_python3_stub", "guard-python3-stub.py"),
                                     _load("guard_gh_pr_files", "guard-gh-pr-files.py")):
            return 0
        reason = ("Use `dotnet format whitespace <dir> --folder --include <files>` (for example "
                  "`dotnet format whitespace . --folder --verify-no-changes --include src/a.cs tests/b.cs`). "
                  "`dotnet format <project>` and any mode without `--folder` load the MSBuild workspace through a "
                  "BuildHost process: 30 s idle, minutes under load, and a run that is cut off leaves the BuildHost "
                  "running with no parent (FAILURE-MODES G-26). `whitespace --folder` takes seconds and is exactly "
                  "what CI, the pre-commit hook and the Stop gate check. If style or analyzer fixes are really "
                  "needed, ask the user to run them in a terminal.")
    except Exception:
        return 0
    print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse",
                                             "permissionDecision": "deny",
                                             "permissionDecisionReason": reason}}))
    return 0


if __name__ == "__main__":
    sys.exit(main())
