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

    def test_not_a_repository_exits_zero_silently(self):
        code, out = run_hook(self.tmp)
        self.assertEqual((code, out), (0, ""))


if __name__ == "__main__":
    unittest.main()
