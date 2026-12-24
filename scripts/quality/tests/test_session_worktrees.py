"""Must-fire / must-not-fire controls for scripts/quality/session-worktrees.py.

Each test works in a throwaway repository with a bare `origin`: no network, and no real worktree is touched.

Run: python -m unittest discover -s scripts/quality/tests -p test_session_worktrees.py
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
import uuid

HOOK = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "session-worktrees.py")
ENV = dict(os.environ, GIT_AUTHOR_NAME="t", GIT_AUTHOR_EMAIL="t@example.invalid",
           GIT_COMMITTER_NAME="t", GIT_COMMITTER_EMAIL="t@example.invalid")
ENV.pop("CLAUDE_PROJECT_DIR", None)
ME, OTHER = "session-me", "session-other"


def git(cwd, *args):
    subprocess.run(["git", "-C", cwd, *args], check=True, capture_output=True, env=ENV)


class SessionWorktreesTests(unittest.TestCase):
    def setUp(self):
        self.tmp = os.path.realpath(tempfile.mkdtemp(prefix="swt-"))
        self.repo = os.path.join(self.tmp, "main")
        origin = os.path.join(self.tmp, "origin.git")
        subprocess.run(["git", "init", "-q", "--bare", "-b", "master", origin], check=True, env=ENV)
        subprocess.run(["git", "init", "-q", "-b", "master", self.repo], check=True, env=ENV)
        git(self.repo, "remote", "add", "origin", origin)
        git(self.repo, "commit", "-q", "--allow-empty", "-m", "base")
        git(self.repo, "push", "-q", "origin", "master")

    def tearDown(self):
        def writable(func, path, _):
            os.chmod(path, stat.S_IWRITE)
            func(path)
        shutil.rmtree(self.tmp, onerror=writable)

    # --- helpers ---------------------------------------------------------------------------------------------------
    def hook(self, event, command=None, session=ME, cwd=None):
        payload = {"hook_event_name": event, "session_id": session, "cwd": cwd or self.repo}
        if command is not None:
            payload.update(tool_name="Bash", tool_input={"command": command})
        r = subprocess.run([sys.executable, HOOK], input=json.dumps(payload), capture_output=True, text=True,
                           encoding="utf-8", env=ENV)
        self.assertEqual((r.returncode, r.stderr), (0, ""))
        return json.loads(r.stdout)["hookSpecificOutput"]["additionalContext"] if r.stdout.strip() else ""

    def add(self, name, branch=None, session=ME, command=None):
        """Create a worktree the way a session does, then let the hook see the command."""
        path = os.path.normpath(os.path.join(self.tmp, name))
        git(self.repo, "worktree", "add", "-q", "-b", branch or "task/" + name, path)
        self.hook("PostToolUse", command or f'git worktree add -b x "{path}"', session)
        return path

    def commit(self, path):
        # a unique message: two empty commits made in the same second would otherwise be one and the same commit
        git(path, "commit", "-q", "--allow-empty", "-m", f"work {uuid.uuid4()}")

    def merge(self, *names, branch=None):
        for name in names:
            git(self.repo, "merge", "-q", "--no-ff", "--no-edit", branch or "task/" + name)
        git(self.repo, "push", "-q", "origin", "master")

    def merged(self, name, **kwargs):
        path = self.add(name, **kwargs)
        self.commit(path)
        self.merge(name, branch=kwargs.get("branch"))
        return path

    def admin(self, name):
        return os.path.join(self.repo, ".git", "worktrees", name)

    # --- must fire -------------------------------------------------------------------------------------------------
    def test_lists_a_merged_worktree_this_session_created(self):
        path = self.merged("mine")
        for event in ("SessionStart", "UserPromptSubmit"):
            with self.subTest(event):
                self.assertIn(path, self.hook(event))
                os.remove(os.path.join(self.admin("mine"), "spaarke-session.json"))
                self.hook("PostToolUse", f"git worktree add {path}")
        self.assertTrue(os.path.isdir(path), "the hook never deletes")

    def test_lists_it_right_after_a_command_that_can_move_master(self):
        for name, command in (("aaaa", "gh pr merge 12 --merge"), ("bbbb", "git fetch -q origin master"),
                              ("cccc", "git -C x pull")):
            with self.subTest(command):
                path = self.merged(name)
                self.assertIn(path, self.hook("PostToolUse", command))

    def test_lists_a_detached_checkout_of_a_merged_pull_request(self):
        self.merged("feature")
        git(self.repo, "pack-refs", "--all")                    # the branch ref is no longer a loose file
        self.assertIn("feature", self.hook("SessionStart"))
        review = os.path.join(self.tmp, "review")
        git(self.repo, "worktree", "add", "-q", "--detach", review, "task/feature")
        self.hook("PostToolUse", f"git worktree add --detach {review} task/feature")
        self.assertIn(review, self.hook("SessionStart"))

    def test_claims_the_spellings_sessions_use(self):
        for name, command in (
                ("one-a", "git worktree add ../one-a -b x"),
                ("two-b", "git -C C:/somewhere worktree add --detach \"$root\\two-b\" origin/master"),
                ("three", "cd /x && git worktree add -q " + os.path.join(self.tmp, "three").replace("\\", "/")),
                ("wt-var", f'wt="{os.path.join(self.tmp, "wt-var")}"; git worktree add --detach "$wt" x'),
                ("cont", "git worktree add --detach \\\n  ../cont origin/master"),
                ("tick", "git worktree add --detach `\r\n  ../tick origin/master"),
                ("m", f"git worktree add -q {os.path.join(self.tmp, 'm')}")):
            with self.subTest(command):
                path = self.merged(name, command=command)
                self.assertIn(path, self.hook("SessionStart"))

    # --- must not fire ---------------------------------------------------------------------------------------------
    def test_says_nothing_about_another_sessions_worktree(self):
        self.merged("theirs", session=OTHER)
        self.hook("PostToolUse", "git worktree add ../theirs")   # a later claim does not take it over
        self.assertEqual(self.hook("SessionStart"), "")
        self.assertIn("theirs", self.hook("SessionStart", session=OTHER))

    def test_does_not_claim_a_worktree_the_command_does_not_name(self):
        for name, command in (("unnamed", "git worktree add $wt"), ("abc", "git worktree add $s/abc"),
                              ("prefix", "git worktree add ../prefix-two"), ("quiet", "git worktree list quiet")):
            with self.subTest(command):
                self.merged(name, command=command)
                self.assertEqual(self.hook("SessionStart"), "")

    def test_does_not_claim_a_folder_that_only_shares_a_name(self):
        for i, command in enumerate(("git worktree add -b t2 ../a/review", "git worktree add C:/wt1 -b task/review",
                                     "git worktree add -b review ../zzzz review", "git worktree add $x/a/review",
                                     "cd review && git worktree add ../zzzz")):
            with self.subTest(command):
                self.merged(f"b{i}/review", command=command)
                self.assertEqual(self.hook("SessionStart"), "")

    def test_a_branch_name_after_combined_flags_is_not_the_path(self):
        self.merged("z/feature", command="git status")
        path = self.merged("wt-1", command="git worktree add -qb feature ../wt-1")
        text = self.hook("SessionStart")
        self.assertIn(path, text)
        self.assertNotIn("feature", text)

    def test_a_relative_path_is_resolved_from_the_git_c_folder(self):
        self.merged("same", command="git status")                # what ../same means from the session's own folder
        path = self.merged("other/same", command=f'git -C "{os.path.join(self.tmp, "other", "x")}" worktree add ../same')
        text = self.hook("SessionStart")
        self.assertIn(path, text)
        self.assertNotIn(os.path.join(self.tmp, "same"), text)

    def test_claims_nothing_when_two_worktrees_fit(self):
        self.merged("p/same", command="git status")
        self.merged("q/same", command="git worktree add $root/same")
        self.assertEqual(self.hook("SessionStart"), "")

    def test_does_not_claim_an_older_worktree_or_an_app_home_folder(self):
        for name in ("older", "apphome"):
            path = self.merged(name, command="git status")
            if name == "older":
                then = time.time() - 3600
                os.utime(os.path.join(self.admin(name), "commondir"), (then, then))
            else:
                open(os.path.join(self.admin(name), "claude-desktop-worktree"), "w").close()
            self.hook("PostToolUse", f"git worktree add {path}")
        self.assertEqual(self.hook("SessionStart"), "")

    def test_says_nothing_about_unmerged_work_or_a_worktree_without_work(self):
        self.commit(self.add("open"))
        self.add("fresh")                                       # at master's tip
        self.add("behind")                                      # at a commit master has since moved past
        self.merged("noise", session=OTHER)
        later = self.merged("later")
        self.commit(later)                                      # new commits after its pull request merged
        self.assertEqual(self.hook("SessionStart"), "")

    def test_says_nothing_about_long_lived_locked_or_own_folders(self):
        self.merged("spaarke-wt-demo")
        self.merged("project", branch="work/project")
        self.merged("locked")
        git(self.repo, "worktree", "lock", os.path.join(self.tmp, "locked"))
        self.assertEqual(self.hook("SessionStart"), "")
        home = self.merged("home")
        self.assertEqual(self.hook("SessionStart", cwd=home), "")
        self.assertIn(home, self.hook("SessionStart"))

    def test_says_nothing_after_the_worktree_is_removed(self):
        path = self.merged("gone")
        git(self.repo, "worktree", "remove", path)
        self.assertEqual(self.hook("SessionStart"), "")
        self.assertFalse(os.path.exists(self.admin("gone")), "the owner record goes with the worktree")

    def test_does_not_repeat_itself_on_every_prompt(self):
        first = self.merged("first")
        self.assertIn(first, self.hook("UserPromptSubmit"))
        self.assertEqual(self.hook("UserPromptSubmit"), "")
        second = self.merged("second")
        text = self.hook("UserPromptSubmit")
        self.assertIn(second, text)
        self.assertNotIn(first, text)

    def test_ignores_other_commands_and_folders_outside_a_repository(self):
        self.merged("mine")
        self.assertEqual(self.hook("PostToolUse", "git status && dotnet build"), "")
        self.assertEqual(self.hook("SessionStart", cwd=self.tmp), "")


if __name__ == "__main__":
    unittest.main()
