"""Must-fire / must-not-fire controls for scripts/quality/master-currency.py.

Each test builds a throwaway repository with a bare `origin`, so nothing touches the network or this checkout.

Run: python -m unittest discover -s scripts/quality/tests
"""
import json
import os
import shutil
import stat
import subprocess
import sys
import tempfile
import time
import unittest

HOOK = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "master-currency.py")
ENV = dict(os.environ, GIT_AUTHOR_NAME="t", GIT_AUTHOR_EMAIL="t@example.invalid",
           GIT_COMMITTER_NAME="t", GIT_COMMITTER_EMAIL="t@example.invalid")
ENV.pop("CLAUDE_PROJECT_DIR", None)


def git(cwd, *args, date=None):
    env = dict(ENV)
    if date is not None:
        env["GIT_AUTHOR_DATE"] = env["GIT_COMMITTER_DATE"] = f"{int(date)} +0000"
    subprocess.run(["git", "-C", cwd, *args], check=True, capture_output=True, env=env)


def run_hook(repo, event="SessionStart"):
    r = subprocess.run([sys.executable, HOOK, "--repo", repo, "--event", event, "--no-fetch"],
                       capture_output=True, text=True, encoding="utf-8", env=ENV, stdin=subprocess.DEVNULL)
    return r.returncode, r.stdout.strip()


def run_tool(repo, event, command):
    payload = json.dumps({"hook_event_name": event, "tool_name": "Bash", "cwd": repo,
                          "tool_input": {"command": command}})
    r = subprocess.run([sys.executable, HOOK, "--no-fetch"], input=payload, capture_output=True, text=True,
                       encoding="utf-8", env=ENV)
    return r.returncode, r.stdout.strip()


def context(out):
    return json.loads(out)["hookSpecificOutput"]["additionalContext"]


class MasterCurrencyTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="mcur-")
        self.origin = os.path.join(self.tmp, "origin.git")
        self.repo = os.path.join(self.tmp, "work")
        subprocess.run(["git", "init", "-q", "--bare", "-b", "master", self.origin], check=True, env=ENV)
        subprocess.run(["git", "init", "-q", "-b", "master", self.repo], check=True, env=ENV)
        git(self.repo, "remote", "add", "origin", self.origin)
        git(self.repo, "commit", "-q", "--allow-empty", "-m", "base", date=time.time() - 30 * 86400)
        git(self.repo, "push", "-q", "origin", "master")
        git(self.repo, "checkout", "-q", "-b", "work/demo")

    def tearDown(self):
        def force(func, path, _):
            os.chmod(path, stat.S_IWRITE)
            func(path)
        shutil.rmtree(self.tmp, onerror=force)

    def advance_master(self, commits, age_seconds):
        git(self.repo, "checkout", "-q", "master")
        for i in range(commits):
            git(self.repo, "commit", "-q", "--allow-empty", "-m", f"m{i}", date=time.time() - age_seconds)
        git(self.repo, "push", "-q", "origin", "master")
        git(self.repo, "checkout", "-q", "work/demo")

    def test_current_branch_says_nothing(self):
        code, out = run_hook(self.repo)
        self.assertEqual((code, out), (0, ""))

    def test_branch_ahead_only_says_nothing(self):
        git(self.repo, "commit", "-q", "--allow-empty", "-m", "mine")
        self.assertEqual(run_hook(self.repo), (0, ""))

    def test_behind_fires_with_count_and_merge_instruction(self):
        self.advance_master(3, age_seconds=3600)
        code, out = run_hook(self.repo)
        self.assertEqual(code, 0)
        text = context(out)
        self.assertIn("3 merges behind origin/master", text)
        self.assertIn("`work/demo`", text)
        self.assertIn("git merge origin/master", text)
        self.assertNotIn("before any new work", text)

    def test_old_gap_is_urgent(self):
        self.advance_master(1, age_seconds=5 * 86400)
        text = context(run_hook(self.repo)[1])
        self.assertIn("before any new work", text)
        self.assertIn("5 days", text)

    def test_many_commits_is_urgent(self):
        self.advance_master(40, age_seconds=600)
        self.assertIn("before any new work", context(run_hook(self.repo)[1]))

    def test_on_master_says_nothing(self):
        self.advance_master(2, age_seconds=3600)
        git(self.repo, "checkout", "-q", "master")
        git(self.repo, "reset", "-q", "--hard", "HEAD~2")
        self.assertEqual(run_hook(self.repo), (0, ""))

    def test_detached_head_says_nothing(self):
        self.advance_master(2, age_seconds=3600)
        git(self.repo, "checkout", "-q", "--detach", "work/demo")
        self.assertEqual(run_hook(self.repo), (0, ""))

    def test_prompt_reminder_is_rate_limited_but_session_start_is_not(self):
        self.advance_master(2, age_seconds=3600)
        self.assertNotEqual(run_hook(self.repo, "UserPromptSubmit")[1], "")
        self.assertEqual(run_hook(self.repo, "UserPromptSubmit")[1], "")
        self.assertNotEqual(run_hook(self.repo, "SessionStart")[1], "")

    def test_merging_master_clears_it(self):
        self.advance_master(2, age_seconds=3600)
        git(self.repo, "merge", "-q", "origin/master")
        self.assertEqual(run_hook(self.repo), (0, ""))

    def test_pr_create_is_denied_when_far_behind(self):
        self.advance_master(40, age_seconds=600)
        code, out = run_tool(self.repo, "PreToolUse", 'gh pr create --base master --title "x"')
        self.assertEqual(code, 0)
        decision = json.loads(out)["hookSpecificOutput"]
        self.assertEqual(decision["permissionDecision"], "deny")
        self.assertIn("git merge origin/master", decision["permissionDecisionReason"])

    def test_pr_create_passes_when_a_little_behind_or_current(self):
        self.assertEqual(run_tool(self.repo, "PreToolUse", "gh pr create --fill"), (0, ""))
        self.advance_master(2, age_seconds=600)
        self.assertEqual(run_tool(self.repo, "PreToolUse", "gh pr create --fill"), (0, ""))

    def test_push_and_merge_are_never_denied(self):
        self.advance_master(40, age_seconds=600)
        self.assertEqual(run_tool(self.repo, "PreToolUse", "git push -u origin work/demo"), (0, ""))
        self.assertEqual(run_tool(self.repo, "PreToolUse", "gh pr merge 12 --merge"), (0, ""))

    def test_after_push_create_and_merge_the_session_is_told(self):
        self.advance_master(2, age_seconds=600)
        for command in ("git push", "gh pr create --fill", "gh pr merge 12 --merge"):
            code, out = run_tool(self.repo, "PostToolUse", command)
            self.assertEqual(code, 0)
            self.assertIn("2 merges behind origin/master", context(out), command)
        self.assertIn("just changed", context(run_tool(self.repo, "PostToolUse", "gh pr merge 12 --merge")[1]))

    def test_after_push_on_a_current_branch_says_nothing(self):
        self.assertEqual(run_tool(self.repo, "PostToolUse", "git push"), (0, ""))

    def test_other_commands_and_quoted_text_say_nothing(self):
        self.advance_master(40, age_seconds=600)
        self.assertEqual(run_tool(self.repo, "PostToolUse", "git status"), (0, ""))
        self.assertEqual(run_tool(self.repo, "PreToolUse", "git commit -m 'then gh pr create later'"), (0, ""))
        self.assertEqual(run_tool(self.repo, "PostToolUse", 'echo "git push"'), (0, ""))

    def second_worktree_current_with_master(self):
        """A second worktree of the same repository on a branch cut from the advanced origin/master."""
        fresh = os.path.join(self.tmp, "fresh")
        git(self.repo, "fetch", "-q", "origin")
        git(self.repo, "worktree", "add", "-q", "-b", "work/fresh", fresh, "origin/master")
        return fresh

    def test_cd_into_a_current_worktree_is_not_denied_for_the_stale_starting_one(self):
        self.advance_master(40, age_seconds=600)
        fresh = self.second_worktree_current_with_master()
        for command in (f'cd "{fresh}" && gh pr create --fill',
                        f"cd {fresh.replace(os.sep, '/')} && gh pr create --fill",
                        f'Set-Location -Path "{fresh}"; gh pr create --fill'):
            self.assertEqual(run_tool(self.repo, "PreToolUse", command), (0, ""), command)

    def test_cd_into_a_stale_worktree_is_denied_from_a_current_starting_one(self):
        self.advance_master(40, age_seconds=600)
        fresh = self.second_worktree_current_with_master()
        code, out = run_tool(fresh, "PreToolUse", f'cd "{self.repo}" && gh pr create --fill')
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["hookSpecificOutput"]["permissionDecision"], "deny")

    def test_git_dash_c_push_reports_on_the_named_worktree(self):
        self.advance_master(2, age_seconds=600)
        fresh = self.second_worktree_current_with_master()
        self.assertEqual(run_tool(self.repo, "PostToolUse", f'git -C "{fresh}" push'), (0, ""))
        code, out = run_tool(fresh, "PostToolUse", f'git -C "{self.repo}" push')
        self.assertIn("merges behind origin/master", context(out))

    def test_cd_to_a_missing_or_variable_directory_keeps_the_starting_one(self):
        self.advance_master(40, age_seconds=600)
        for command in ('cd "$SOMEWHERE" && gh pr create --fill', "cd /no/such/dir/anywhere && gh pr create --fill"):
            code, out = run_tool(self.repo, "PreToolUse", command)
            self.assertEqual(json.loads(out)["hookSpecificOutput"]["permissionDecision"], "deny", command)

    def test_not_a_repository_exits_zero_silently(self):
        code, out = run_hook(self.tmp)
        self.assertEqual((code, out), (0, ""))


if __name__ == "__main__":
    unittest.main()
