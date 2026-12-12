"""Must-fire / must-not-fire controls for scripts/quality/guard-dotnet-format-workspace.py (FAILURE-MODES G-26).

Run: python -m unittest discover -s scripts/quality/tests
"""
import json
import os
import subprocess
import sys
import unittest

HOOK = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "guard-dotnet-format-workspace.py")


def run(command, tool="Bash", raw=None):
    payload = raw if raw is not None else json.dumps({"tool_name": tool, "tool_input": {"command": command}})
    out = subprocess.run([sys.executable, HOOK], input=payload, capture_output=True, text=True, timeout=20)
    return out.returncode, out.stdout.strip()


def denied(stdout):
    return bool(stdout) and json.loads(stdout)["hookSpecificOutput"]["permissionDecision"] == "deny"


class MustFire(unittest.TestCase):
    # The first five are the shapes sub-agents ran on 2026-12-09 (session transcripts), before the leftovers.
    CASES = [
        "cd /c/code_files/spaarke-worktrees/ths-p0-001 && d=tests/unit/Sprk.Bff.Api.Tests && "
        "dotnet format $d/Sprk.Bff.Api.Tests.csproj --verify-no-changes --no-restore --include tests/unit/x.cs",
        "cd /c/tmp/wt-3780pr && timeout 300 dotnet format src/server/services/X.Tests/X.Tests.csproj --include src/server",
        "dotnet format tests/Spaarke.ArchTests/Spaarke.ArchTests.csproj --verify-no-changes --include tests/a.cs",
        "dotnet format",
        "dotnet format .",
        "dotnet format whitespace src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj",
        "dotnet format whitespace . --verify-no-changes",
        "dotnet format style --verify-no-changes",
        "dotnet format analyzers src/x.csproj",
        "dotnet.exe format x.sln",
        "DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet format x.csproj",
        "git add -A; dotnet format x.csproj",
        "dotnet build x.csproj && dotnet format x.csproj",
        "out=$(dotnet format x.csproj --verify-no-changes)",
        "for f in a.cs b.cs; do dotnet format x.csproj --include $f; done",
        # `--folder` belongs to a different statement than the format call.
        "dotnet format x.csproj; echo whitespace --folder",
    ]

    def test_bash_commands_denied(self):
        for cmd in self.CASES:
            with self.subTest(cmd=cmd):
                code, out = run(cmd)
                self.assertEqual(code, 0)
                self.assertTrue(denied(out), out)

    def test_powershell_forms_denied(self):
        for cmd in ["Set-Location C:\\wt155; dotnet format tests/unit/Sprk.Bff.Api.Tests/Sprk.Bff.Api.Tests.csproj "
                    "--verify-no-changes --include tests/a.cs",
                    "$r = dotnet format x.csproj --verify-no-changes",
                    "& dotnet format x.csproj",
                    'Write-Output "result: $(dotnet format x.csproj)"']:
            with self.subTest(cmd=cmd):
                self.assertTrue(denied(run(cmd, tool="PowerShell")[1]), cmd)

    def test_reason_names_the_fix(self):
        _, out = run("dotnet format x.csproj")
        reason = json.loads(out)["hookSpecificOutput"]["permissionDecisionReason"]
        self.assertIn("dotnet format whitespace <dir> --folder --include <files>", reason)
        self.assertIn("G-26", reason)


class MustNotFire(unittest.TestCase):
    CASES = [
        # The form the pre-commit hook, the Stop gate and CI run.
        "dotnet format whitespace . --folder --verify-no-changes --include src/a.cs tests/b.cs",
        'dotnet format whitespace "C:/code_files/spaarke" --folder --verbosity quiet --include "src/a.cs"',
        "cd /c/wt && timeout 60 dotnet format whitespace . --folder --include src/a.cs",
        "dotnet format --folder whitespace . --include a.cs",
        "dotnet format -h",
        "dotnet format whitespace --help",
        "dotnet format --version",
        "dotnet build src/server/api/Sprk.Bff.Api/",
        "dotnet test tests/Spaarke.ArchTests/ --no-build",
        # Not executed: quoted text, commit messages, heredoc bodies, comments, echo of the words.
        'git commit -m "fix: dotnet format x.csproj left a BuildHost"',
        "git commit -m 'docs: never run dotnet format x.csproj'",
        "cat > notes.md <<'EOF'\ndotnet format x.csproj\nEOF",
        "# dotnet format x.csproj",
        "grep -rn 'dotnet format' scripts/",
        "echo use dotnet format whitespace --folder",
        "Select-String -Path CLAUDE.md -Pattern 'dotnet format'",
        "dotnet-format --version",
        "python scripts/quality/runaway-processes.py kill 67856",
        "bash scripts/quality/check-changed-cs-format.sh origin/master",
    ]

    def test_commands_allowed(self):
        for cmd in self.CASES:
            with self.subTest(cmd=cmd):
                code, out = run(cmd)
                self.assertEqual(code, 0)
                self.assertEqual(out, "", cmd)

    def test_powershell_here_string_allowed(self):
        cmd = "git commit -m @'\nfix: dotnet format x.csproj leaked\n'@"
        self.assertEqual(run(cmd, tool="PowerShell")[1], "")

    def test_other_tools_and_bad_input_fail_open(self):
        self.assertEqual(run(None, raw=json.dumps({"tool_name": "Read", "tool_input": {"file_path": "x"}}))[1], "")
        self.assertEqual(run(None, raw="not json"), (0, ""))
        self.assertEqual(run(None, raw=json.dumps({"tool_name": "Bash", "tool_input": {}}))[1], "")


if __name__ == "__main__":
    unittest.main()
