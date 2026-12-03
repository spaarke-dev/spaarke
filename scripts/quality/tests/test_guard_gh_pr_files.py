"""Must-fire / must-not-fire controls for scripts/quality/guard-gh-pr-files.py (FAILURE-MODES G-29).

Run: python -m unittest discover -s scripts/quality/tests
"""
import json
import os
import subprocess
import sys
import time
import unittest

HOOK = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "guard-gh-pr-files.py")


def run(command, tool="Bash", raw=None):
    payload = raw if raw is not None else json.dumps({"tool_name": tool, "tool_input": {"command": command}})
    out = subprocess.run([sys.executable, HOOK], input=payload, capture_output=True, text=True, timeout=20)
    return out.returncode, out.stdout.strip()


def denied(stdout):
    return bool(stdout) and json.loads(stdout)["hookSpecificOutput"]["permissionDecision"] == "deny"


class MustFire(unittest.TestCase):
    CASES = [
        "gh pr view 3579 --json files --jq '.files[].path'",
        "gh pr view 1 --json number,files",
        "gh pr view 1 --json files,title",
        "gh pr list --state open --json number,title,headRefName,files",
        'gh pr view 1 --json "number,files"',
        "gh pr view 1 --json='files'",
        "gh pr view 1 --json=files",
        "gh pr view 1 -R spaarke-dev/spaarke --json files",
        "cd /c/code_files/spaarke && gh pr view 1 --json files",
        "x=$(gh pr view 1 --json files --jq '.files | length')",
        "gh.exe pr view 1 --json files",
        "git fetch; gh pr list --json number,files",
        # A substitution inside double quotes still runs (PR #3590 review).
        'files="$(gh pr view 3579 --json files)"',
        "echo \"n=$(gh pr view 1 --json files --jq '.files | length')\"",
        'echo "n=`gh pr view 1 --json files`"',
    ]

    def test_bash_commands_denied(self):
        for cmd in self.CASES:
            with self.subTest(cmd=cmd):
                code, out = run(cmd)
                self.assertEqual(code, 0)
                self.assertTrue(denied(out), out)

    def test_powershell_forms_denied(self):
        for cmd in ["gh pr view 1 --json files", "$f = gh pr view 1 --json files", "& gh pr list --json number,files",
                    'Write-Output "files: $(gh pr view 1 --json files)"']:
            with self.subTest(cmd=cmd):
                self.assertTrue(denied(run(cmd, tool="PowerShell")[1]), cmd)

    def test_reason_names_the_fix(self):
        _, out = run("gh pr view 1 --json files")
        reason = json.loads(out)["hookSpecificOutput"]["permissionDecisionReason"]
        self.assertIn("gh api --paginate repos/{owner}/{repo}/pulls/<number>/files", reason)
        self.assertIn("G-29", reason)


class MustNotFire(unittest.TestCase):
    CASES = [
        "gh pr view 1 --json number,title",
        "gh pr view 1 --json changedFiles,additions",
        "gh pr list --state open --json number,title,headRefName",
        "gh api --paginate repos/{owner}/{repo}/pulls/1/files --jq '.[].filename'",
        "gh pr diff 1 --name-only",
        'git commit -m "docs: gh pr view 1 --json files is capped at 100"',
        "git commit -m 'gh pr list --json number,files misses files'",
        "echo gh pr view --json files",
        "cat > notes.md <<'EOF'\ngh pr view 1 --json files\nEOF",
        "# gh pr view 1 --json files",
        "gh issue view 1 --json title,body",
        # Single quotes run nothing, even around a substitution.
        "git commit -m 'note: $(gh pr view 1 --json files) is capped'",
        'files="$(gh pr view 3579 --json number,title)"',
        "ls files",
        "",
    ]

    def test_text_mentions_and_other_fields_allowed(self):
        for cmd in self.CASES:
            with self.subTest(cmd=cmd):
                code, out = run(cmd)
                self.assertEqual(code, 0)
                self.assertEqual(out, "", cmd)

    def test_powershell_here_string_allowed(self):
        self.assertEqual(run("$b = @'\ngh pr view 1 --json files\n'@\nWrite-Output $b", tool="PowerShell")[1], "")

    def test_other_tools_and_bad_input_allowed(self):
        self.assertEqual(run("gh pr view 1 --json files", tool="Read")[1], "")
        self.assertEqual(run("", raw="not json")[1], "")
        self.assertEqual(run("", raw=json.dumps({"tool_name": "Bash", "tool_input": {}}))[1], "")


class Budget(unittest.TestCase):
    def test_fast(self):
        start = time.time()
        run("gh pr view 1 --json files")
        self.assertLess(time.time() - start, 3.0)


if __name__ == "__main__":
    unittest.main()
