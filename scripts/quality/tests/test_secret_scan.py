"""Must-fire / must-not-fire controls for secret scanning (ci-self-hosting-r1 task 021).

Run: python -m unittest discover -s scripts/quality/tests -p test_secret_scan.py

Covers scripts/quality/secret-scan.sh, .gitleaks.toml and the two husky hooks, each in a throwaway repo. The fake key
is generated at run time, so no matching value is ever committed. Cases that need gitleaks are skipped without it,
unless SECRET_SCAN_REQUIRE_GITLEAKS=1 (the Router's `secret-scan` job), where a missing binary is a failure.
"""
import os
import re
import secrets
import shutil
import subprocess
import tempfile
import tomllib
import unittest

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))))
SH = shutil.which("sh") or shutil.which("bash")
GITLEAKS = os.environ.get("GITLEAKS") or shutil.which("gitleaks")
REQUIRED = os.environ.get("SECRET_SCAN_REQUIRE_GITLEAKS") == "1"
ZERO = "0" * 40
NEEDS_GITLEAKS = unittest.skipUnless(GITLEAKS or REQUIRED, "gitleaks is not installed")
HOOKS_PRESENT = os.path.isfile(os.path.join(ROOT, ".husky", "pre-commit"))
NO_BINARY = "no-such-gitleaks-binary"


def fake_line():
    # 16 different characters: gitleaks ignores a key whose entropy is 3 or less, which about 1 in 7,500 random keys has.
    key = "AKIA" + "".join(secrets.SystemRandom().sample("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567", 16))
    return key, f'aws_key = "{key}"\n'


def json_line(name, *words):
    return f'"{name}": "{"-".join(words)}"\n'


# Assembled at run time, like fake_line, so that a scan of this file finds nothing.
FIXTURE_KEY = 'apiKey = "{}"\n'.format("testkey" + "1234567890" * 4 + "12")
RECORD_KEY = ("patent", "annuity", "4th", "year", "grace")
# (a file inside the paths of a path-scoped entry of .gitleaks.toml, a made-up value that entry allows)
ALLOWED_BY_PATH = (
    ("tests/a.cs", FIXTURE_KEY),
    ("src/server/services/Sprk.Provisioning.ControlPlane.Tests/a.cs", FIXTURE_KEY),
    ("content/docketing/golden/a.json", json_line("key", *RECORD_KEY)),
    ("content/docketing/rules/a.json", json_line("ruleKey", "US", "TM", "SECTION8", "DECL", "6Y")),
    ("scripts/demo-data/demo-records.json", json_line("key", *RECORD_KEY)),
    ("projects/ebilling-r1/notes/evaluation-set/guidelines/reference-data/RS-01.json",
     json_line("key", "rs", "01", "blended", "hourly", "rate", "cap")),
)


class Repo:
    def __init__(self, gitleaks=GITLEAKS):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.path = os.path.join(self.tmp.name, "repo")
        os.makedirs(self.path)
        self.env = dict(os.environ, CI="", GITLEAKS=gitleaks or NO_BINARY, SECRET_SCAN_LOCATIONS="")
        for name in ("GIT_DIR", "GIT_INDEX_FILE", "GIT_WORK_TREE"):
            self.env.pop(name, None)
        self.git("init", "-q", "-b", "main")
        for name, value in (("user.name", "t"), ("user.email", "t@t"), ("core.autocrlf", "false"),
                            ("core.hooksPath", os.devnull), ("commit.gpgsign", "false")):
            self.git("config", name, value)
        for relative in (".gitleaks.toml", "scripts/quality/secret-scan.sh",
                         "scripts/quality/check-project-archive-prefix.sh"):
            self.copy(relative)
        self.base = self.commit("README.md", "base\n")

    def copy(self, relative):
        target = os.path.join(self.path, relative)
        os.makedirs(os.path.dirname(target), exist_ok=True)
        shutil.copyfile(os.path.join(ROOT, relative), target)

    def run(self, *command, stdin=None, **env):
        done = subprocess.run(command, cwd=self.path, env=dict(self.env, **env), input=stdin, capture_output=True,
                              text=True, encoding="utf-8", errors="replace", timeout=300)
        return done.returncode, done.stdout + done.stderr

    def git(self, *args, check=True, **env):
        code, out = self.run("git", *args, **env)
        if check and code != 0:
            raise AssertionError(f"git {' '.join(args)} failed: {out}")
        return out.strip() if check else (code, out)

    def scan(self, *args, stdin=None, **env):
        return self.run(SH, "scripts/quality/secret-scan.sh", *args, stdin=stdin, **env)

    def write(self, relative, text):
        target = os.path.join(self.path, relative)
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with open(target, "w", encoding="utf-8", newline="\n") as f:
            f.write(text)

    def stage(self, relative, text):
        self.write(relative, text)
        self.git("add", "-A")

    def commit(self, relative, text):
        self.stage(relative, text)
        self.git("commit", "-qm", relative)
        return self.git("rev-parse", "HEAD")

    def merge_resolution(self, files):
        """A merge in which every file in {path: text} conflicts and is resolved by typing the text."""
        for branch in ("side", "feature"):
            self.git("checkout", "-qb", branch, self.base)
            for relative in files:
                self.write(relative, branch + "\n")
            self.git("add", "-A")
            self.git("commit", "-qm", branch)
        self.git("merge", "-q", "side", check=False)
        for relative, text in files.items():
            self.write(relative, text)
        self.git("add", "-A")
        self.git("commit", "-qm", "resolved")
        return self.git("rev-parse", "HEAD")


class Base(unittest.TestCase):
    def repo(self, **kwargs):
        repo = Repo(**kwargs)
        self.addCleanup(repo.tmp.cleanup)
        return repo

    def assertReported(self, result, key, location):
        code, out = result
        self.assertEqual(code, 1, out)
        self.assertIn(f"{location} rule=aws-access-token", out)
        self.assertNotIn(key, out)
        self.assertNotIn(key[4:], out)


@NEEDS_GITLEAKS
class Scan(Base):
    def setUp(self):
        self.assertTrue(GITLEAKS, "SECRET_SCAN_REQUIRE_GITLEAKS=1 but gitleaks is not on PATH")

    def test_staged_must_fire(self):
        repo, (key, line) = self.repo(), fake_line()
        repo.stage("src/config.txt", line)
        self.assertReported(repo.scan("staged"), key, "src/config.txt:1")

    def test_range_must_fire_in_a_markdown_file(self):
        repo, (key, line) = self.repo(), fake_line()
        head = repo.commit("docs/notes.md", line)
        self.assertReported(repo.scan("range", repo.base, head), key, "docs/notes.md:1")

    def test_range_must_fire_on_a_secret_added_then_removed(self):
        repo, (key, line) = self.repo(), fake_line()
        repo.commit("a.txt", line)
        head = repo.commit("a.txt", "gone\n")
        self.assertReported(repo.scan("range", repo.base, head), key, "a.txt:1")

    def test_range_must_fire_on_a_secret_typed_into_a_merge_resolution(self):
        repo, (key, line) = self.repo(), fake_line()
        repo.git("checkout", "-qb", "side")
        repo.commit("f.txt", "side\n")
        repo.git("checkout", "-qb", "feature", repo.base)
        repo.commit("f.txt", "feature\n")
        repo.git("merge", "-q", "side", check=False)
        head = repo.commit("f.txt", line)
        code, out = repo.scan("range", repo.base, head)
        self.assertEqual(code, 1, out)
        self.assertIn("rule=aws-access-token", out)
        self.assertNotIn(key, out)

    def test_range_must_fire_despite_an_inline_allow_comment(self):
        repo, (key, line) = self.repo(), fake_line()
        head = repo.commit("a.txt", line.rstrip("\n") + " # gitleaks:allow\n")
        self.assertReported(repo.scan("range", repo.base, head), key, "a.txt:1")

    def test_fixtures_folder_must_not_fire(self):
        repo, (_, line) = self.repo(), fake_line()
        repo.stage("tests/fixtures/secret-scanning/leak.md", line)
        code, out = repo.scan("staged")
        self.assertEqual(code, 0, out)
        repo.git("commit", "-qm", "fixture")
        code, out = repo.scan("range", repo.base, "HEAD")
        self.assertEqual(code, 0, out)

    def test_path_scoped_entries_hold_in_a_merge_resolution(self):
        repo, (_, line) = self.repo(), fake_line()
        files = dict(ALLOWED_BY_PATH)
        files["tests/fixtures/secret-scanning/leak.md"] = line
        head = repo.merge_resolution(files)
        code, out = repo.scan("range", repo.base, head)
        self.assertEqual(code, 0, out)

    def test_values_of_path_scoped_entries_fire_elsewhere(self):
        repo = self.repo()
        for number, (_, text) in enumerate(ALLOWED_BY_PATH):
            repo.write(f"other/{number}.json", text)
        repo.git("add", "-A")
        code, out = repo.scan("staged")
        self.assertEqual(code, 1, out)
        for number in range(len(ALLOWED_BY_PATH)):
            self.assertIn(f"other/{number}.json:1 rule=generic-api-key", out)

    def test_git_colour_settings_cannot_hide_a_key(self):
        for setting in ("color.ui", "color.diff", "git -c"):
            with self.subTest(setting=setting):
                repo, (key, line), env = self.repo(), fake_line(), {}
                if setting == "git -c":  # what `git -c color.ui=always commit` hands to its hooks
                    env["GIT_CONFIG_PARAMETERS"] = "'color.ui=always'"
                else:
                    repo.git("config", setting, "always")
                repo.stage("src/config.txt", line)
                self.assertReported(repo.scan("staged", **env), key, "src/config.txt:1")
                repo.git("commit", "-qm", "seeded")
                self.assertReported(repo.scan("range", repo.base, "HEAD", **env), key, "src/config.txt:1")

    def test_git_attributes_cannot_hide_a_key(self):
        """`-diff` or `binary` in a .gitattributes makes git print no content, so gitleaks would see none."""
        for attributes in ("*.txt -diff\n", "*.txt binary\n"):
            with self.subTest(attributes=attributes.strip()):
                repo = self.repo()
                repo.commit(".gitattributes", attributes)
                key, line = fake_line()
                repo.stage("notes.txt", line)
                self.assertReported(repo.scan("staged"), key, "notes.txt:1")
                repo.git("commit", "-qm", "seeded")
                self.assertReported(repo.scan("range", repo.base, "HEAD"), key, "notes.txt:1")

    def test_git_prefix_settings_cannot_change_reported_paths(self):
        for setting, value in (("diff.noprefix", "true"), ("diff.mnemonicPrefix", "true"), ("diff.dstPrefix", "y/")):
            with self.subTest(setting=setting):
                repo, (key, line) = self.repo(), fake_line()
                repo.git("config", setting, value)
                repo.stage("tests/fixtures/secret-scanning/leak.md", line)
                code, out = repo.scan("staged")
                self.assertEqual(code, 0, out)
                head = repo.merge_resolution({"tests/fixtures/secret-scanning/leak.md": line})
                code, out = repo.scan("range", repo.base, head)
                self.assertEqual(code, 0, out)
                repo.stage("src/config.txt", line)
                self.assertReported(repo.scan("staged"), key, "src/config.txt:1")

    def assertRefused(self, result, key):
        code, out = result
        self.assertEqual(code, 2, out)
        self.assertIn(".gitleaksignore", out)
        self.assertNotIn(key, out)

    def test_an_ignore_file_fails_every_mode(self):
        repo, (key, line) = self.repo(), fake_line()
        head = repo.commit("a.txt", line)
        repo.write(".gitleaksignore", f"{head}:a.txt:aws-access-token:1\na.txt:aws-access-token:1\n")
        for tracked in (False, True):
            if tracked:
                repo.git("add", "-A")
            for args in (("staged",), ("push",), ("range", repo.base, head), ("history",)):
                with self.subTest(tracked=tracked, mode=args[0]):
                    pushed = f"refs/heads/main {head} refs/heads/main {ZERO}\n"
                    self.assertRefused(repo.scan(*args, stdin=pushed), key)

    def test_a_tracked_ignore_file_in_any_folder_fails(self):
        repo, (key, _) = self.repo(), fake_line()
        repo.stage("docs/.gitleaksignore", "x\n")
        self.assertRefused(repo.scan("staged"), key)

    def test_an_ignore_file_in_the_scanned_commits_fails(self):
        repo, (key, _) = self.repo(), fake_line()
        repo.git("checkout", "-qb", "other")
        added = repo.commit(".gitleaksignore", "x\n")
        repo.git("rm", "-q", ".gitleaksignore")
        repo.git("commit", "-qm", "removed again")
        removed = repo.git("rev-parse", "HEAD")
        repo.git("checkout", "-q", "main")
        for head in (added, removed):
            with self.subTest(head="added" if head == added else "added then removed"):
                self.assertRefused(repo.scan("range", repo.base, head), key)
                self.assertRefused(repo.scan("push", stdin=f"refs/heads/other {head} refs/heads/other {ZERO}\n"), key)
        code, out = repo.scan("range", added, removed)  # a change that only removes one is the fix, not a finding
        self.assertEqual(code, 0, out)

    def test_clean_range_must_not_fire(self):
        repo = self.repo()
        head = repo.commit("a.txt", "clientId = 1e40baad-e065-4aea-a8d4-4b7ab273458c\n")
        code, out = repo.scan("range", repo.base, head)
        self.assertEqual(code, 0, out)

    def test_empty_or_unresolvable_range_fails(self):
        repo = self.repo()
        for base, head in ((repo.base, repo.base), (ZERO, "HEAD"), ("", "HEAD"), ("f" * 40, "HEAD")):
            with self.subTest(base=base, head=head):
                code, out = repo.scan("range", base, head)
                self.assertEqual(code, 2, out)

    def test_push_scans_only_what_is_new_to_the_remote(self):
        repo, (key, line) = self.repo(), fake_line()
        head = repo.commit("a.txt", line)
        new_branch = f"refs/heads/main {head} refs/heads/main {ZERO}\n"
        self.assertReported(repo.scan("push", stdin=new_branch), key, "a.txt:1")
        code, out = repo.scan("push", stdin=f"(delete) {ZERO} refs/heads/main {head}\n")
        self.assertEqual(code, 0, out)
        repo.git("update-ref", "refs/remotes/origin/main", head)
        later = repo.commit("b.txt", "clean\n")
        code, out = repo.scan("push", stdin=f"refs/heads/main {later} refs/heads/main {head}\n")
        self.assertEqual(code, 0, out)

    def test_history_must_fire_on_a_secret_typed_into_a_merge_resolution(self):
        repo, (key, line) = self.repo(), fake_line()
        repo.merge_resolution({"f.txt": line})
        repo.commit("f.txt", "gone\n")
        code, out = repo.scan("history", SECRET_SCAN_LOCATIONS="true")
        self.assertEqual(code, 1, out)
        self.assertIn("rule=aws-access-token", out)
        self.assertNotIn(key, out)

    def test_history_withholds_locations_unless_asked(self):
        repo, (key, line) = self.repo(), fake_line()
        repo.commit("docs/notes.md", line)
        code, out = repo.scan("history")
        self.assertEqual(code, 1, out)
        self.assertIn("1 finding(s) in history", out)
        self.assertNotIn("docs/notes.md", out)
        self.assertNotIn("aws-access-token", out)
        self.assertReported(repo.scan("history", SECRET_SCAN_LOCATIONS="true"), key, "docs/notes.md:1")


class AllowListPaths(unittest.TestCase):
    def test_every_anchored_path_accepts_the_merge_pass_prefix(self):
        with open(os.path.join(ROOT, ".gitleaks.toml"), "rb") as f:
            allowlists = tomllib.load(f)["allowlists"]
        anchored = [p for a in allowlists for p in a.get("paths", []) if p.startswith("^")]
        self.assertTrue(anchored)
        self.assertEqual([p for p in anchored if not p.startswith("^(?:b/)?")], [])


class WithoutGitleaks(Base):
    def test_hook_modes_print_the_install_command_and_pass(self):
        repo = self.repo(gitleaks=None)
        for mode in ("staged", "push"):
            with self.subTest(mode=mode):
                code, out = repo.scan(mode, stdin="")
                self.assertEqual(code, 0, out)
                self.assertEqual(len(out.strip().splitlines()), 1, out)
                self.assertIn("scripts/quality/install-gitleaks.ps1", out)

    def test_ci_modes_fail(self):
        repo = self.repo(gitleaks=None)
        for args in (("range", repo.base, repo.base), ("history",)):
            with self.subTest(args=args[0]):
                code, out = repo.scan(*args)
                self.assertEqual(code, 2, out)


WORKFLOWS = [os.path.join(ROOT, ".github", "workflows", name) for name in ("ci-router.yml", "nightly-health.yml")]


@unittest.skipUnless(all(map(os.path.isfile, WORKFLOWS)), "needs .github (not in a sparse checkout)")
class PinnedRelease(unittest.TestCase):
    def test_installer_and_workflows_pin_the_same_release(self):
        def read(path, pattern):
            with open(path, encoding="utf-8") as f:
                return re.search(pattern, f.read()).group(1)

        installer = os.path.join(ROOT, "scripts", "quality", "install-gitleaks.ps1")
        versions = {read(installer, r"\$version = '([\d.]+)'")}
        versions.update(read(path, r"GITLEAKS_VERSION: '([\d.]+)'") for path in WORKFLOWS)
        self.assertEqual(len(versions), 1, versions)
        checksums = {read(path, r"GITLEAKS_SHA256: '([0-9a-f]{64})'") for path in WORKFLOWS}
        self.assertEqual(len(checksums), 1, checksums)


@unittest.skipUnless(HOOKS_PRESENT and shutil.which("git-lfs"), "needs .husky (not in a sparse checkout) and git-lfs")
class Hooks(Base):
    def hooked_repo(self, **kwargs):
        repo = self.repo(**kwargs)
        hooks = os.path.join(repo.tmp.name, "hooks")
        stubs = os.path.join(repo.tmp.name, "bin")
        os.makedirs(hooks)
        os.makedirs(stubs)
        repo.copy("tests/Spaarke.ArchTests/ProjectFolderArchivePrefix.baseline.txt")  # the pre-commit guard reads it
        for name in ("pre-commit", "pre-push"):
            repo.copy(f".husky/{name}")
            self.executable(os.path.join(hooks, name), f'#!/bin/sh\nexec sh -e ".husky/{name}" "$@"\n')
        self.executable(os.path.join(stubs, "npx"), "#!/bin/sh\nexit 0\n")  # lint-staged is not under test
        repo.env["PATH"] = stubs + os.pathsep + repo.env["PATH"]
        remote = os.path.join(repo.tmp.name, "remote.git")
        repo.git("init", "-q", "--bare", remote)
        repo.git("remote", "add", "origin", remote)
        repo.git("push", "-q", "origin", "main")
        repo.git("config", "core.hooksPath", hooks)
        return repo

    @staticmethod
    def executable(path, text):
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(text)
        os.chmod(path, 0o755)

    @NEEDS_GITLEAKS
    def test_pre_commit_and_pre_push_refuse_a_seeded_key(self):
        repo, (key, line) = self.hooked_repo(), fake_line()
        repo.stage("src/config.txt", line)
        code, out = repo.git("commit", "-qm", "seeded", check=False)
        self.assertNotEqual(code, 0, out)
        self.assertIn("src/config.txt:1 rule=aws-access-token", out)
        self.assertNotIn(key, out)

        repo.git("commit", "-qm", "seeded", "--no-verify")
        code, out = repo.git("push", "origin", "main", check=False)
        self.assertNotEqual(code, 0, out)
        self.assertIn("src/config.txt:1 rule=aws-access-token", out)
        self.assertNotIn(key, out)

    def test_hooks_pass_without_gitleaks(self):
        repo, (_, line) = self.hooked_repo(gitleaks=None), fake_line()
        repo.stage("src/config.txt", line)
        code, out = repo.git("commit", "-qm", "seeded", check=False)
        self.assertEqual(code, 0, out)
        self.assertIn("scripts/quality/install-gitleaks.ps1", out)
        code, out = repo.git("push", "origin", "main", check=False)
        self.assertEqual(code, 0, out)


if __name__ == "__main__":
    unittest.main()
