"""Must-fire / must-not-fire controls for scripts/quality/runaway-processes.py.

Snapshots are synthetic (the --snapshot seam), so these run anywhere, including Linux CI.
Run: python -m unittest discover -s scripts/quality/tests
"""
import argparse
import datetime as dt
import importlib.util
import io
import json
import os
import subprocess
import sys
import tempfile
import time
import unittest
from contextlib import redirect_stdout
from unittest import mock

SCRIPT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "runaway-processes.py")


def load():
    spec = importlib.util.spec_from_file_location("runaway_processes", SCRIPT)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


rp = load()

SID = "3b2fb0d4-90fd-4d45-a4c8-6d2a27fc0bbc"
OTHER_SID = "11111111-2222-3333-4444-555555555555"
CLAUDE_EXE = r"C:\Users\u\AppData\Roaming\Claude\claude-code\2.1.330\x\claude.exe"
APP_EXE = r'"C:\Program Files\WindowsApps\Claude_6.1_x64__abc\app\Claude.exe"'
BASH_TOOL = ('"C:\\Program Files\\Git\\bin\\bash.exe" -c "source /c/Users/u/.claude/shell-snapshots/snapshot-bash-1.sh '
             '2>/dev/null || true && eval \'%s\' < /dev/null"')
WORKTREE = "C:\\code_files\\spaarke-wt-demo"
SAMPLE = 15
HOUR = 3600


def iso(epoch):
    return dt.datetime.fromtimestamp(epoch, dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ")


class Snap:
    """Builds a two-sample snapshot. rate = cores used during the sample; avg = cores over the process's life."""

    def __init__(self):
        self.now = time.time()
        self.t0 = self.now - SAMPLE
        self.rows = []
        self.add(1, 0, "explorer.exe", "C:\\WINDOWS\\Explorer.EXE", age=100 * HOUR)
        self.add(2, 1, "claude.exe", APP_EXE, age=99 * HOUR)
        self.add(3, 2, "claude.exe", APP_EXE + " --type=utility", age=99 * HOUR)

    def add(self, pid, ppid, name, cmd, age, rate=0.0, avg=None, mb=0):
        created = self.now - age
        total = (avg if avg is not None else rate) * age
        self.rows.append(dict(pid=pid, ppid=ppid, name=name, cmd=cmd, created=iso(created), mem=mb * 2 ** 20,
                              cpu2=int(total * 1e7), cpu1=int(max(total - rate * SAMPLE, 0) * 1e7)))
        return self

    def session(self, pid, sid=SID, age=50 * HOUR, mb=0, ppid=3):
        cmd = CLAUDE_EXE + " --output-format stream-json" + (" --resume=%s" % sid if sid else "")
        return self.add(pid, ppid, "claude.exe", cmd, age=age, mb=mb)

    def build(self):
        def one(r, cpu):
            return dict(pid=r["pid"], ppid=r["ppid"], name=r["name"], cmd=r["cmd"], created=r["created"], cpu=cpu,
                        mem=r["mem"])
        return {"t0": iso(self.t0), "t1": iso(self.now),
                "first": [one(r, r["cpu1"]) for r in self.rows], "second": [one(r, r["cpu2"]) for r in self.rows]}


def touch(path, age_s):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    if not os.path.exists(path):
        open(path, "w").close()
    t = time.time() - age_s
    os.utime(path, (t, t))


class Base(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.projects = os.path.join(self.dir.name, "projects")
        self.tasks = os.path.join(self.dir.name, "tasks")
        os.makedirs(os.path.join(self.projects, "C--code-files-spaarke-wt-demo"))
        self.cache = os.path.join(self.dir.name, "report.json")

    def tearDown(self):
        self.dir.cleanup()

    def transcript(self, sid=SID, idle_s=0, cwd=WORKTREE, titles=()):
        path = os.path.join(self.projects, "C--code-files-spaarke-wt-demo", sid + ".jsonl")
        with open(path, "w", encoding="utf-8") as f:
            f.write(json.dumps({"type": "user", "cwd": cwd}) + "\n")
            f.write(json.dumps({"type": "assistant", "cwd": cwd + "\\src"}) + "\n")
            for t in titles:
                f.write(json.dumps({"type": "custom-title", "customTitle": t, "sessionId": sid}) + "\n")
        touch(path, idle_s)

    def classify(self, snap, hot=None):
        return rp.classify(snap.build(), self.projects, hot or {}, tasks_dir=self.tasks)

    def verdicts(self, report):
        return {e["root_pid"]: e["verdict"] for e in report["entries"]}


class MustFire(Base):
    def test_orphan_python_stdin_spinning_is_safe_to_stop_listed_once_at_top(self):
        s = Snap()
        s.add(100, 999, "bash.exe", BASH_TOOL % "python - <<'EOF'", age=40 * HOUR)
        s.add(101, 100, "python.exe", "C:\\Python313\\python.exe -", age=40 * HOUR, rate=1.0)
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "safe-to-stop"})
        member = report["entries"][0]["processes"][0]
        self.assertEqual(member["pid"], 101)
        self.assertIn("leak pattern: python-stdin", member["reasons"])
        self.assertEqual(report["entries"][0]["tree_pids"], [101, 100])

    def test_orphan_spinning_without_pattern_is_likely_leaked(self):
        s = Snap().add(100, 999, "node.exe", "node build.js %s\\x" % WORKTREE, age=2 * HOUR, rate=1.0)
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "likely-leaked"})
        self.assertEqual(report["entries"][0]["owner"]["worktree_hint"], WORKTREE)

    def test_orphan_of_ended_idle_session_is_stoppable(self):
        self.transcript(idle_s=5 * HOUR)                                  # no claude.exe for SID: session ended
        s = Snap().add(100, 999, "python.exe",
                       "python - C:\\Users\\u\\AppData\\Local\\Temp\\claude\\f\\%s\\scratchpad\\in.txt" % SID,
                       age=5 * HOUR, rate=1.0)
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "safe-to-stop"})
        self.assertEqual(report["entries"][0]["owner"]["session_id"], SID)

    def test_orphan_idle_emulator_tree_is_one_idle_leftover(self):
        s = Snap()
        s.add(200, 999, "bash.exe", "bash.exe /c/nvm4w/nodejs/npx --yes -p azurite azurite-table", age=68 * HOUR)
        s.add(201, 200, "node.exe", "node npx-cli.js azurite-table", age=68 * HOUR)
        s.add(202, 201, "cmd.exe", "cmd.exe /d /s /c azurite-table", age=68 * HOUR)
        s.add(203, 202, "node.exe", "node azurite/dist/src/table/main.js", age=68 * HOUR)
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {200: "idle-leftover"})
        self.assertEqual(sorted(m["pid"] for m in report["entries"][0]["processes"]), [200, 201, 202, 203])

    def test_recently_hot_process_flagged_once_seen_hot_15_min_earlier(self):
        s = Snap().add(100, 999, "node.exe", "node x.js", age=10 * HOUR, rate=1.0, avg=0.05)
        first = self.classify(s)
        self.assertEqual(self.verdicts(first), {})                      # first sighting: could be a burst
        key = list(first["hot"])[0]
        self.assertEqual(self.verdicts(self.classify(s, hot={key: s.now - 20 * 60})), {100: "likely-leaked"})

    def test_cmd_orphan_with_claude_marker_counts(self):
        s = Snap().add(100, 999, "cmd.exe",
                       "cmd /c C:\\Users\\u\\AppData\\Local\\Temp\\claude\\abc\\%s\\scratchpad\\loop.cmd" % OTHER_SID,
                       age=2 * HOUR, rate=1.0)
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "likely-leaked"})
        self.assertEqual(report["entries"][0]["owner"]["session_id"], OTHER_SID)


class LiveSessionsAreNeverStoppable(Base):
    """A live claude.exe may be waiting on its own work, so its processes are at most `check`."""

    def test_child_of_idle_live_session_is_check_even_with_leak_pattern(self):
        self.transcript(idle_s=2 * HOUR)
        s = Snap().session(10)
        s.add(100, 10, "bash.exe", BASH_TOOL % "until grep -q done out.txt; do sleep 5; done", age=3 * HOUR)
        s.add(102, 100, "node.exe", "node spin.js", age=3 * HOUR, rate=1.0)
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "check"})
        owner = report["entries"][0]["owner"]
        self.assertEqual(owner["session_id"], SID)
        self.assertEqual(owner["cwd"], WORKTREE)                         # where it started, not the later cd

    def test_session_waiting_on_background_task_is_active(self):
        self.transcript(idle_s=2 * HOUR)
        touch(os.path.join(self.tasks, "f", SID, "tasks", "b1.output"), 60)
        s = Snap().session(10)
        s.add(100, 10, "bash.exe", BASH_TOOL % "dotnet test", age=3 * HOUR)
        s.add(101, 100, "testhost.exe", "testhost.exe", age=3 * HOUR, rate=2.0)
        self.assertEqual(self.verdicts(self.classify(s)), {100: "busy"})

    def test_session_waiting_on_subagent_is_active(self):
        self.transcript(idle_s=2 * HOUR)
        touch(os.path.join(self.projects, "C--code-files-spaarke-wt-demo", SID, "subagents", "agent-1.jsonl"), 60)
        s = Snap().session(10)
        s.add(100, 10, "bash.exe", BASH_TOOL % "npm test", age=3 * HOUR)
        s.add(101, 100, "node.exe", "node jest.js", age=3 * HOUR, rate=1.0)
        self.assertEqual(self.verdicts(self.classify(s)), {100: "busy"})

    def test_session_without_resume_is_named_from_its_childrens_paths(self):
        self.transcript(idle_s=2 * HOUR)
        s = Snap().session(10, sid=None)
        s.add(100, 10, "bash.exe", BASH_TOOL % ("cat > C:/Users/u/AppData/Local/Temp/claude/f/%s/scratchpad/a.txt"
                                                % SID), age=1 * HOUR)
        s.add(101, 100, "node.exe", "node spin.js", age=1 * HOUR, rate=1.0)
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "check"})
        self.assertEqual(report["entries"][0]["owner"]["session_id"], SID)

    def test_live_session_without_any_id_is_check(self):
        s = Snap().session(10, sid=None)
        s.add(100, 10, "bash.exe", BASH_TOOL % "node spin.js", age=1 * HOUR)
        s.add(101, 100, "node.exe", "node spin.js", age=1 * HOUR, rate=1.0)
        self.assertEqual(self.verdicts(self.classify(s)), {100: "check"})

    def test_orphan_in_live_sessions_worktree_belongs_to_that_session(self):
        self.transcript(idle_s=2 * HOUR)
        s = Snap().session(10)
        s.add(100, 999, "node.exe", "node %s\\server.js" % WORKTREE, age=8 * HOUR, rate=1.0)
        s.add(110, 999, "node.exe", "node %s\\dev.js --port 5173" % WORKTREE, age=8 * HOUR)   # idle server
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "check"})          # not likely-leaked, and 110 not listed
        self.transcript(idle_s=60)
        self.assertEqual(self.verdicts(self.classify(s)), {100: "busy"})

    def test_one_member_linked_to_a_live_session_makes_the_tree_check(self):
        self.transcript(idle_s=2 * HOUR)
        s = Snap().session(10)
        s.add(100, 999, "node.exe", "node runner.js", age=8 * HOUR, rate=1.0)              # no evidence: leaked
        s.add(101, 100, "python.exe", "python %s\\job.py" % WORKTREE, age=8 * HOUR, rate=1.0)  # the session's
        self.assertEqual(self.verdicts(self.classify(s)), {100: "check"})

    def test_quiet_member_of_an_active_session_makes_the_tree_busy(self):
        self.transcript(idle_s=60)
        s = Snap().session(10)
        s.add(100, 999, "node.exe", "node runner.js", age=8 * HOUR, rate=1.0)              # spinning, no evidence
        s.add(101, 100, "python.exe", "python %s\\job.py" % WORKTREE, age=0.1 * HOUR)      # quiet, the session's
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "busy"})
        self.assertIn("python.exe 101: its session is active", report["entries"][0]["protected"])

    def test_quiet_member_of_an_idle_live_session_makes_the_tree_check(self):
        self.transcript(idle_s=2 * HOUR)
        s = Snap().session(10)
        s.add(100, 999, "node.exe", "node runner.js", age=8 * HOUR, rate=1.0)
        s.add(101, 100, "python.exe", "python %s\\job.py" % WORKTREE, age=8 * HOUR)        # quiet
        self.assertEqual(self.verdicts(self.classify(s)), {100: "check"})

    def test_quiet_unlinked_member_leaves_the_tree_stoppable(self):
        self.transcript(idle_s=60)
        s = Snap().session(10)
        s.add(100, 999, "node.exe", "node runner.js", age=8 * HOUR, rate=1.0)
        s.add(101, 100, "python.exe", "python C:\\elsewhere\\job.py", age=8 * HOUR)        # quiet, no evidence
        self.assertEqual(self.verdicts(self.classify(s)), {100: "likely-leaked"})

    def test_worktree_match_respects_path_boundaries(self):
        self.transcript(idle_s=2 * HOUR, cwd="C:\\code_files\\spaarke")    # main checkout, not the -wt- folder
        s = Snap().session(10)
        s.add(100, 999, "node.exe", "node %s\\server.js" % WORKTREE, age=8 * HOUR, rate=1.0)
        self.assertEqual(self.verdicts(self.classify(s)), {100: "likely-leaked"})

    def test_detached_job_of_active_session_is_busy(self):
        self.transcript(idle_s=60)
        s = Snap()
        s.add(100, 999, "bash.exe",
              "bash.exe /c/Users/u/AppData/Local/Temp/claude/55e/%s/scratchpad/shards.sh" % SID, age=1 * HOUR)
        s.add(101, 100, "testhost.exe", "testhost.exe --runtimeconfig x", age=0.3 * HOUR, rate=1.7, avg=2.0)
        self.assertEqual(self.verdicts(self.classify(s)), {100: "busy"})

    def test_child_of_active_session_is_busy(self):
        self.transcript(idle_s=60)
        s = Snap().session(10)
        s.add(100, 10, "bash.exe", BASH_TOOL % "python - <<'EOF'", age=1 * HOUR)
        s.add(101, 100, "python.exe", "python -", age=1 * HOUR, rate=1.0)
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "busy"})
        self.assertIn("its session is active", report["entries"][0]["processes"][0]["reasons"])


class MustNotFire(Base):
    def test_build_server_git_and_deploy_are_protected(self):
        s = Snap()
        s.add(100, 999, "VBCSCompiler.exe", "VBCSCompiler.exe -pipename:x", age=6 * HOUR, rate=8.0, avg=3.0)
        s.add(110, 999, "dotnet.exe", "dotnet MSBuild.dll /nologo /nodemode:1 /nodeReuse:true", age=2 * HOUR,
              rate=1.0)
        s.add(120, 999, "git.exe", "git.exe gc --aggressive", age=1 * HOUR, rate=1.0)
        s.add(130, 999, "bash.exe", BASH_TOOL % "az webapp deploy --name x", age=1 * HOUR)
        s.add(131, 130, "python.exe", "python az.py", age=1 * HOUR, rate=1.0)
        self.assertEqual(self.verdicts(self.classify(s)), {100: "busy", 110: "busy", 120: "busy", 130: "busy"})

    def test_idle_protected_descendant_makes_the_tree_busy(self):
        s = Snap()
        s.add(100, 999, "bash.exe", BASH_TOOL % "dotnet test", age=10 * HOUR)
        s.add(101, 100, "dotnet.exe", "dotnet test", age=10 * HOUR, rate=1.0)
        s.add(102, 101, "VBCSCompiler.exe", "VBCSCompiler.exe -pipename:y", age=10 * HOUR)   # idle, shared
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "busy"})
        self.assertTrue(any("VBCSCompiler" in p or "vbcscompiler" in p for p in report["entries"][0]["protected"]))

    def test_tree_with_a_claude_session_inside_is_busy(self):
        s = Snap()
        s.add(100, 999, "pwsh.exe", "pwsh -NoExit -WorkingDirectory %s" % WORKTREE, age=10 * HOUR)
        s.add(101, 100, "claude.exe", CLAUDE_EXE, age=9 * HOUR)
        report = self.classify(s)
        self.assertEqual(self.verdicts(report), {100: "busy"})

    def test_idle_build_server_is_not_a_leftover(self):
        s = Snap().add(100, 999, "VBCSCompiler.exe", "VBCSCompiler.exe -pipename:x", age=30 * HOUR)
        self.assertEqual(self.verdicts(self.classify(s)), {})

    def test_mcp_server_of_idle_session_is_protected(self):
        self.transcript(idle_s=5 * HOUR)
        s = Snap().session(10)
        s.add(100, 10, "node.exe", "node C:\\mcp\\server.js --stdio", age=40 * HOUR, rate=1.0)
        self.assertEqual(self.verdicts(self.classify(s)), {100: "busy"})

    def test_vendor_cmd_orphan_without_claude_evidence_is_ignored(self):
        s = Snap()
        s.add(100, 999, "cmd.exe", '"C:\\WINDOWS\\system32\\cmd.exe" /C "C:\\Program Files\\AMD\\AMDRSServ.exe"',
              age=70 * HOUR)
        s.add(101, 999, "cmd.exe", "", age=50 * HOUR, rate=1.0)              # unreadable command line
        self.assertEqual(self.verdicts(self.classify(s)), {})

    def test_user_terminal_and_desktop_app_processes_are_ignored(self):
        s = Snap()
        s.add(100, 1, "WindowsTerminal.exe", "wt.exe", age=10 * HOUR)
        s.add(101, 100, "pwsh.exe", "pwsh", age=10 * HOUR)
        s.add(102, 101, "node.exe", "node server.js", age=10 * HOUR, rate=1.0)
        s.add(103, 3, "node.exe", "node app-helper.js", age=10 * HOUR, rate=1.0)
        self.assertEqual(self.verdicts(self.classify(s)), {})

    def test_young_or_quiet_processes_are_not_spinning(self):
        s = Snap()
        s.add(100, 999, "node.exe", "node young.js", age=5 * 60, rate=1.0)
        s.add(110, 999, "node.exe", "node burst-earlier.js", age=2 * HOUR, rate=0.0, avg=0.9)
        self.assertEqual(self.verdicts(self.classify(s)), {})

    def test_reused_parent_pid_does_not_make_an_orphan_a_session_child(self):
        self.transcript(idle_s=60)                                        # an ACTIVE session now owns pid 10
        s = Snap()
        s.add(10, 3, "claude.exe", CLAUDE_EXE + " --resume=" + SID, age=1 * HOUR)
        s.add(100, 10, "python.exe", "python -", age=20 * HOUR, rate=1.0)  # older than its "parent"
        self.assertEqual(self.verdicts(self.classify(s)), {100: "safe-to-stop"})

    def test_scanner_excludes_its_own_tree(self):
        s = Snap()
        s.add(100, 999, "python.exe", "python runaway-processes.py", age=1 * HOUR, rate=1.0)
        s.add(101, 100, "pwsh.exe", "pwsh -EncodedCommand x", age=1 * HOUR, rate=1.0)
        report = rp.classify(s.build(), self.projects, {}, exclude_root=100)
        self.assertEqual(self.verdicts(report), {})


class Banner(Base):
    def run_banner(self, hook_input=""):
        out = subprocess.run([sys.executable, SCRIPT, "--cache", self.cache, "banner", "--no-refresh"],
                             input=hook_input, capture_output=True, text=True, encoding="utf-8", timeout=30)
        return out.returncode, out.stdout.strip()

    def scan_to_cache(self, snap):
        path = os.path.join(self.dir.name, "snap.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump(snap.build(), f)
        out = subprocess.run([sys.executable, SCRIPT, "--cache", self.cache, "--projects-dir", self.projects,
                              "--tasks-dir", self.tasks, "--snapshot", path, "scan"],
                             capture_output=True, text=True, encoding="utf-8", timeout=30)
        self.assertEqual(out.returncode, 0, out.stderr)
        return out.stdout

    def leak(self):
        s = Snap()
        s.add(100, 999, "bash.exe", BASH_TOOL % "python - <<'EOF'", age=40 * HOUR)
        s.add(101, 100, "python.exe", "python -", age=40 * HOUR, rate=1.0)
        return s

    def test_flagged_processes_reach_user_and_agent(self):
        text = self.scan_to_cache(self.leak())
        self.assertIn("SAFE TO STOP  pid 100", text)
        self.assertIn("kill 100", text)
        code, out = self.run_banner()
        self.assertEqual(code, 0)
        payload = json.loads(out)
        self.assertIn("1 safe to stop", payload["systemMessage"])
        self.assertIn("pid 100 bash.exe", payload["systemMessage"])
        self.assertNotIn("stale", payload["systemMessage"])
        self.assertIn("only after the user says yes", payload["hookSpecificOutput"]["additionalContext"])

    def test_stale_report_is_dated_and_marked(self):
        self.scan_to_cache(self.leak())
        report = rp.read_cache(self.cache)
        report["scanned_at"] = iso(time.time() - 50 * HOUR)
        rp.write_cache(self.cache, report)
        payload = json.loads(self.run_banner()[1])
        self.assertIn("50 h old", payload["systemMessage"])
        self.assertIn("stale", payload["systemMessage"])

    def test_failed_scan_is_shown(self):
        rp.write_cache(self.cache, {"error": "process snapshot failed: timeout", "failed_at": iso(time.time())})
        payload = json.loads(self.run_banner()[1])
        self.assertIn("scan failed", payload["systemMessage"])
        self.assertIn("timeout", payload["systemMessage"])

    def test_failed_scan_records_error_and_keeps_report(self):
        self.scan_to_cache(self.leak())
        bad = os.path.join(self.dir.name, "bad.json")
        with open(bad, "w") as f:
            f.write("not json")
        out = subprocess.run([sys.executable, SCRIPT, "--cache", self.cache, "--snapshot", bad, "scan"],
                             capture_output=True, text=True, encoding="utf-8", timeout=30)
        self.assertEqual(out.returncode, 1)
        report = rp.read_cache(self.cache)
        self.assertIn("error", report)
        self.assertEqual(len(report["entries"]), 1)

    def test_only_busy_prints_nothing(self):
        self.scan_to_cache(Snap().add(100, 999, "VBCSCompiler.exe", "VBCSCompiler.exe", age=6 * HOUR, rate=8.0,
                                      avg=3.0))
        self.assertEqual(self.run_banner(), (0, ""))

    def test_missing_or_corrupt_cache_never_fails_the_session(self):
        self.assertEqual(self.run_banner(), (0, ""))
        with open(self.cache, "w") as f:
            f.write("not json")
        self.assertEqual(self.run_banner(), (0, ""))

    def test_only_one_background_scan_at_a_time(self):
        with mock.patch.object(rp.subprocess, "Popen") as popen:
            self.assertTrue(rp.start_background_scan(self.cache))
            self.assertFalse(rp.start_background_scan(self.cache))     # lock held
            self.assertEqual(popen.call_count, 1)
            lock = self.cache + ".lock"
            touch(lock, rp.LOCK_STALE + 60)                              # a crashed scan's lock expires
            self.assertTrue(rp.start_background_scan(self.cache))
            self.assertEqual(popen.call_count, 2)


class Notify(Base):
    """cmd_notify (the scheduled task) scans (take_snapshot replaced) and toasts once per new spinning tree."""

    def notify(self, snap, toast_fails=False, blocked=None):
        args = argparse.Namespace(cache=self.cache, projects_dir=self.projects, tasks_dir=self.tasks, snapshot=None)
        toasts = []

        def fake_toast(title, body):
            if toast_fails:
                raise RuntimeError("no notifier")
            toasts.append((title, body))

        with mock.patch.object(rp, "take_snapshot", return_value=snap.build()), \
                mock.patch.object(rp, "show_toast", side_effect=fake_toast), \
                mock.patch.object(rp, "notifications_blocked", return_value=blocked):
            rc = rp.cmd_notify(args)
        return rc, toasts

    def banner(self):
        raw = io.BytesIO()
        out = io.TextIOWrapper(raw, encoding="utf-8")            # cmd_banner reconfigures stdout to UTF-8
        with mock.patch.object(rp.sys, "stdout", out), mock.patch.object(rp, "hook_session_id", return_value=None):
            rp.cmd_banner(argparse.Namespace(cache=self.cache, no_refresh=True))
        out.flush()
        text = raw.getvalue().decode("utf-8").strip()
        return json.loads(text) if text else None

    def test_blocked_notifications_are_held_and_shown_in_the_banner(self):
        s = self.leak()
        rc, toasts = self.notify(s, blocked="Windows notifications are turned off")
        self.assertEqual((rc, toasts), (0, []))
        report = rp.read_cache(self.cache)
        self.assertEqual(report["notified"], [])                         # held, not lost
        self.assertIn("turned off", report["notify_blocked"]["reason"])
        msg = self.banner()["systemMessage"]
        self.assertIn("notifications cannot reach you: Windows notifications are turned off", msg)
        self.assertIn("this banner is the only warning", msg)
        rc, toasts = self.notify(s)                                       # switched back on
        self.assertEqual(len(toasts), 1)
        self.assertNotIn("notify_blocked", rp.read_cache(self.cache))
        self.assertNotIn("cannot reach you", self.banner()["systemMessage"])

    def test_blocked_is_shown_with_nothing_flagged(self):
        self.notify(Snap(), blocked="Windows notifications are turned off")
        payload = self.banner()
        self.assertIn("cannot reach you", payload["systemMessage"])
        self.assertNotIn("kill <pid>", payload["hookSpecificOutput"]["additionalContext"])

    def test_nothing_flagged_and_notifications_on_prints_nothing(self):
        self.notify(Snap())
        self.assertIsNone(self.banner())

    def test_banner_scan_keeps_the_blocked_record(self):
        s = self.leak()
        self.notify(s, blocked="Windows notifications are turned off")
        before = rp.read_cache(self.cache)["notify_blocked"]
        with mock.patch.object(rp, "take_snapshot", return_value=s.build()):
            rp.scan_and_cache(argparse.Namespace(cache=self.cache, projects_dir=self.projects,
                                                 tasks_dir=self.tasks, snapshot=None))
        self.assertEqual(rp.read_cache(self.cache)["notify_blocked"], before)

    def test_a_toast_failure_clears_on_the_next_clean_run(self):
        s = self.leak()
        self.notify(s, toast_fails=True)
        self.assertIn("notification failed", self.banner()["systemMessage"])
        self.notify(Snap())                                               # tree gone, nothing to send
        self.assertNotIn("notify_error", rp.read_cache(self.cache))
        self.assertIsNone(self.banner())

    def test_malformed_blocked_record_keeps_the_rest_of_the_banner(self):
        self.notify(self.leak(), blocked="off")
        report = rp.read_cache(self.cache)
        report["notify_blocked"]["at"] = "not a time"
        rp.write_cache(self.cache, report)
        msg = self.banner()["systemMessage"]
        self.assertIn("safe to stop", msg)
        self.assertNotIn("cannot reach you", msg)

    def test_old_blocked_record_is_not_shown(self):
        self.notify(Snap(), blocked="Windows notifications are turned off")
        report = rp.read_cache(self.cache)
        report["notify_blocked"]["at"] = iso(time.time() - 3 * HOUR)    # the task stopped running
        rp.write_cache(self.cache, report)
        self.assertIsNone(self.banner())

    def test_notifications_blocked_reads_both_switches(self):
        values = {}

        class Key:
            def __init__(self, path):
                self.path = path

            def __enter__(self):
                return self

            def __exit__(self, *a):
                return False

        fake = mock.Mock(HKEY_CURRENT_USER=1)
        fake.OpenKey.side_effect = lambda hive, path: Key(path)

        def query(key, name):
            if (key.path, name) not in values:
                raise OSError("missing")
            return values[(key.path, name)], 4
        fake.QueryValueEx.side_effect = query
        shortcut = os.path.join(self.dir.name, "Spaarke runaway processes.lnk")
        with mock.patch.dict(sys.modules, {"winreg": fake}), mock.patch.object(rp.os, "name", "nt"), \
                mock.patch.object(rp, "shortcut_path", return_value=shortcut):
            self.assertIn("shortcut", rp.notifications_blocked())            # no shortcut: Windows drops them
            open(shortcut, "w").close()
            self.assertIsNone(rp.notifications_blocked())                    # shortcut, no settings: allowed
            values[(rp.NOTIFICATIONS_KEY, "ToastEnabled")] = 1
            values[(rp.APP_NOTIFICATIONS_KEY, "Enabled")] = 1
            self.assertIsNone(rp.notifications_blocked())
            values[(rp.APP_NOTIFICATIONS_KEY, "Enabled")] = 0
            self.assertIn("Spaarke runaway processes are turned off", rp.notifications_blocked())
            values[(rp.NOTIFICATIONS_KEY, "ToastEnabled")] = 0
            self.assertIn("top switch", rp.notifications_blocked())

    def test_register_script_and_scanner_agree_on_the_app_id(self):
        ps1 = os.path.join(os.path.dirname(SCRIPT), "Register-RunawayScan.ps1")
        with open(ps1, encoding="utf-8") as f:
            text = f.read()
        self.assertIn("$AppId = '%s'" % rp.TOAST_APP, text)
        self.assertIn(rp.SHORTCUT_NAME, text)

    def leak(self, pid=100):
        s = Snap()
        s.add(pid, 999, "bash.exe", BASH_TOOL % "python - <<'EOF'", age=40 * HOUR)
        s.add(pid + 1, pid, "python.exe", "python -", age=40 * HOUR, rate=1.0)
        return s

    def test_new_spinning_tree_is_notified_once(self):
        s = self.leak()
        rc, toasts = self.notify(s)
        self.assertEqual(rc, 0)
        self.assertEqual(len(toasts), 1)
        self.assertIn("1 spinning", toasts[0][0])
        self.assertIn("pid 100 bash.exe", toasts[0][1])
        self.assertEqual(self.notify(s), (0, []))                       # same tree next run: no repeat

    def test_a_further_tree_is_notified_and_only_it_is_named(self):
        s = self.leak()
        self.notify(s)
        s.add(200, 999, "node.exe", "node spin.js", age=2 * HOUR, rate=1.0)
        rc, toasts = self.notify(s)
        self.assertEqual(len(toasts), 1)
        self.assertIn("2 spinning", toasts[0][0])
        self.assertIn("pid 200", toasts[0][1])
        self.assertNotIn("pid 100", toasts[0][1])

    def test_plain_scan_keeps_the_notified_set(self):
        s = self.leak()
        self.notify(s)
        with mock.patch.object(rp, "take_snapshot", return_value=s.build()):     # a banner's background scan
            rp.scan_and_cache(argparse.Namespace(cache=self.cache, projects_dir=self.projects,
                                                 tasks_dir=self.tasks, snapshot=None))
        self.assertEqual(self.notify(s), (0, []))

    def test_kill_keeps_the_notified_set(self):
        s = self.leak()
        s.add(200, 999, "node.exe", "node spin.js", age=2 * HOUR, rate=1.0)
        self.notify(s)
        args = argparse.Namespace(cache=self.cache, projects_dir=self.projects, tasks_dir=self.tasks, snapshot=None,
                                  pids=[200], force=False)
        with mock.patch.object(rp, "take_snapshot", return_value=s.build()), \
                mock.patch.object(rp.subprocess, "run",
                                  return_value=subprocess.CompletedProcess([], 0, "SUCCESS", "")), \
                redirect_stdout(io.StringIO()):
            self.assertEqual(rp.cmd_kill(args), 0)
        self.assertEqual(self.notify(s), (0, []))                          # pid 100 is not toasted again

    def test_toast_names_three_trees_and_counts_the_rest(self):
        s = Snap()
        for i in range(5):
            s.add(100 + i, 999, "node.exe", "node spin%d.js" % i, age=2 * HOUR, rate=1.0)
        rc, toasts = self.notify(s)
        title, body = toasts[0]
        self.assertIn("5 spinning", title)
        self.assertEqual(body.count("pid "), 3)
        self.assertIn("and 2 more", body)

    def test_toast_xml_is_escaped(self):
        with mock.patch.object(rp.subprocess, "run",
                               return_value=subprocess.CompletedProcess([], 0, "", "")) as run:
            rp.show_toast("a <b> & c", 'node "x" <y>')
        xml = run.call_args.kwargs["env"]["RUNAWAY_TOAST_XML"]
        self.assertIn("a &lt;b&gt; &amp; c", xml)
        self.assertIn("node \"x\" &lt;y&gt;", xml)
        self.assertNotIn("<b>", xml)

    def test_idle_leftovers_and_busy_trees_are_not_notified(self):
        s = Snap()
        s.add(200, 999, "tail.exe", "tail -f /dev/null", age=20 * HOUR)
        s.add(300, 999, "VBCSCompiler.exe", "VBCSCompiler.exe", age=6 * HOUR, rate=8.0, avg=3.0)
        rc, toasts = self.notify(s)
        self.assertEqual((rc, toasts), (0, []))
        self.assertEqual(self.verdicts(rp.read_cache(self.cache)), {200: "idle-leftover", 300: "busy"})

    def test_failed_toast_is_retried_next_run(self):
        s = self.leak()
        rc, _ = self.notify(s, toast_fails=True)
        self.assertEqual(rc, 1)
        self.assertIn("no notifier", rp.read_cache(self.cache)["notify_error"])
        self.assertEqual(len(self.notify(s)[1]), 1)

    def test_skips_while_another_scan_holds_the_lock(self):
        self.assertTrue(rp.acquire_lock(self.cache))
        with mock.patch.object(rp, "take_snapshot") as snap:
            self.assertEqual(rp.cmd_notify(argparse.Namespace(cache=self.cache, projects_dir=self.projects,
                                                              tasks_dir=self.tasks, snapshot=None)), 0)
            snap.assert_not_called()
        self.assertTrue(os.path.exists(self.cache + ".lock"))             # not released: not ours

    def test_releases_the_lock_after_a_failed_scan(self):
        with mock.patch.object(rp, "take_snapshot", side_effect=RuntimeError("wmi down")):
            rc = rp.cmd_notify(argparse.Namespace(cache=self.cache, projects_dir=self.projects,
                                                  tasks_dir=self.tasks, snapshot=None))
        self.assertEqual(rc, 1)
        self.assertFalse(os.path.exists(self.cache + ".lock"))
        self.assertIn("wmi down", rp.read_cache(self.cache)["error"])


class OpenSessions(Base):
    """Open sessions are totalled and the idle ones listed by name for the user to close; never flagged or stopped."""
    run_banner = Banner.run_banner
    scan_to_cache = Banner.scan_to_cache

    def sessions(self, report):
        return {s["session_id"]: s for s in report["sessions"]}

    def test_memory_is_the_session_and_what_it_started_and_a_nested_session_counts_for_itself(self):
        self.transcript()
        self.transcript(sid=OTHER_SID)
        s = Snap().session(10, mb=500)
        s.add(100, 10, "bash.exe", BASH_TOOL % "npm test", age=HOUR, mb=100)
        s.add(101, 100, "node.exe", "node jest.js", age=HOUR, mb=200)
        s.session(11, sid=OTHER_SID, mb=300, ppid=100)                    # a session started inside another
        s.add(110, 11, "node.exe", "node mcp.js", age=HOUR, mb=50)
        s.add(4, 2, "claude.exe", APP_EXE + " --type=renderer", age=99 * HOUR, mb=1000)   # the app: not a session
        got = self.sessions(self.classify(s))
        self.assertEqual(got[SID]["mem_mb"], 800)
        self.assertEqual(got[OTHER_SID]["mem_mb"], 350)
        self.assertEqual(got[SID]["claude_pids"], [10])

    def test_session_idle_4_h_is_listed_by_its_last_title_and_an_active_one_is_not(self):
        self.transcript(idle_s=5 * HOUR, titles=["New session", "ebilling-r1"])
        self.transcript(sid=OTHER_SID, idle_s=HOUR)
        s = Snap().session(10, mb=700).session(11, sid=OTHER_SID, mb=900)
        report = self.classify(s)
        self.assertEqual([x["session_id"] for x in rp.idle_sessions(report)], [SID])
        self.assertEqual(self.sessions(report)[SID]["title"], "ebilling-r1")
        self.assertNotIn("title", self.sessions(report)[OTHER_SID])
        self.assertEqual(self.verdicts(report), {})                     # never an entry, so never stoppable
        text = rp.render(report)
        self.assertIn("2 open Claude session(s) hold 1.6 GB", text)
        self.assertIn("ebilling-r1 (3b2fb0d4)", text)
        self.assertIn("idle   5 h", text)
        self.assertNotIn("(11111111)", text)

    def test_untitled_session_is_named_by_its_folder(self):
        self.transcript(idle_s=5 * HOUR, titles=["New session"])
        report = self.classify(Snap().session(10, mb=100))
        self.assertIsNone(self.sessions(report)[SID]["title"])
        self.assertIn("spaarke-wt-demo (3b2fb0d4)", rp.render(report))

    def test_banner_lists_idle_sessions_with_nothing_flagged_but_not_its_own_session(self):
        self.transcript(idle_s=5 * HOUR, titles=["ebilling-r1"])
        self.transcript(sid=OTHER_SID, idle_s=6 * HOUR, titles=["acclerator-r1"])
        self.scan_to_cache(Snap().session(10, mb=700).session(11, sid=OTHER_SID, mb=300))
        payload = json.loads(self.run_banner()[1])
        msg = payload["systemMessage"]
        self.assertIn("2 Claude session(s) idle 4 h or longer hold 1.0 GB", msg)
        self.assertIn("ebilling-r1 (3b2fb0d4) idle 5 h, 0.7 GB", msg)
        self.assertIn("never stop a claude.exe", payload["hookSpecificOutput"]["additionalContext"])
        own = json.loads(self.run_banner(json.dumps({"session_id": SID, "hook_event_name": "SessionStart"}))[1])
        self.assertNotIn("ebilling-r1", own["systemMessage"])
        self.assertIn("1 Claude session(s) idle", own["systemMessage"])
        self.assertEqual(self.run_banner(json.dumps({"session_id": SID}))[0], 0)

    def test_no_idle_session_and_nothing_flagged_prints_nothing(self):
        self.transcript(idle_s=HOUR)
        self.scan_to_cache(Snap().session(10, mb=700))
        self.assertEqual(self.run_banner(), (0, ""))

    def test_report_without_sessions_still_renders(self):                 # a cache written before this field
        report = self.classify(Snap())
        report.pop("sessions")
        self.assertIn("Nothing flagged.", rp.render(report))
        self.assertEqual(rp.idle_session_lines(report), [])

    def test_kill_refuses_a_session(self):
        self.transcript(idle_s=20 * HOUR)
        path = os.path.join(self.dir.name, "snap.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump(Snap().session(10, mb=700).build(), f)
        out = subprocess.run([sys.executable, SCRIPT, "--cache", self.cache, "--projects-dir", self.projects,
                              "--tasks-dir", self.tasks, "--snapshot", path, "kill", "--force", "10"],
                             capture_output=True, text=True, encoding="utf-8", timeout=30,
                             env=dict(os.environ, PYTHONIOENCODING="utf-8"))
        self.assertEqual(out.returncode, 1)
        self.assertIn("refused", out.stdout)

    def test_title_in_any_key_order_wins_last_and_control_characters_are_removed(self):
        self.transcript(idle_s=5 * HOUR, titles=["old name"])
        path = os.path.join(self.projects, "C--code-files-spaarke-wt-demo", SID + ".jsonl")
        with open(path, "a", encoding="utf-8") as f:
            f.write('{"customTitle": "new\\u001b[31m \\"name\\"\\nx", "sessionId": "%s", "type": "custom-title"}\n' % SID)
        touch(path, 5 * HOUR)
        self.assertEqual(rp.session_title(SID, self.projects), 'new [31m "name" x')

    def test_stale_report_marks_the_idle_list(self):
        self.transcript(idle_s=5 * HOUR, titles=["ebilling-r1"])
        report = self.classify(Snap().session(10, mb=700))
        report["scanned_at"] = iso(time.time() - 50 * HOUR)
        lines = rp.idle_session_lines(report)
        self.assertIn("50 h old", lines[0])
        self.assertIn("stale", lines[1])

    def test_banner_does_not_wait_on_a_stdin_that_never_closes(self):
        self.transcript(idle_s=5 * HOUR, titles=["ebilling-r1"])
        self.scan_to_cache(Snap().session(10, mb=700))
        p = subprocess.Popen([sys.executable, SCRIPT, "--cache", self.cache, "banner", "--no-refresh"],
                             stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        try:
            rc = p.wait(timeout=20)                                   # stdin left open on purpose
            out, err = p.stdout.read().decode("utf-8"), p.stderr.read().decode("utf-8", "replace")
        finally:
            p.stdin.close()
            if p.poll() is None:
                p.kill()
            p.stdout.close()
            p.stderr.close()
        self.assertEqual(rc, 0, err)
        self.assertNotIn("Fatal", err)
        self.assertIn("ebilling-r1", json.loads(out)["systemMessage"])


class Kill(Base):
    """cmd_kill rescans (take_snapshot replaced) and names every PID it stops (taskkill replaced)."""

    def leak_and_server(self):
        s = Snap()
        s.add(100, 999, "bash.exe", BASH_TOOL % "python - <<'EOF'", age=40 * HOUR)
        s.add(101, 100, "python.exe", "python -", age=40 * HOUR, rate=1.0)
        s.add(200, 999, "VBCSCompiler.exe", "VBCSCompiler.exe", age=6 * HOUR, rate=8.0, avg=3.0)
        return s

    def kill(self, pids, snap, force=False):
        args = argparse.Namespace(cache=self.cache, projects_dir=self.projects, tasks_dir=self.tasks, snapshot=None,
                                  pids=pids, force=force)
        calls = []

        def fake_run(cmd, **kw):
            calls.append(cmd)
            return subprocess.CompletedProcess(cmd, 0, "SUCCESS", "")

        buf = io.StringIO()
        with mock.patch.object(rp, "take_snapshot", return_value=snap.build()), \
                mock.patch.object(rp.subprocess, "run", side_effect=fake_run), redirect_stdout(buf):
            rc = rp.cmd_kill(args)
        return rc, calls, buf.getvalue()

    def test_stoppable_tree_is_stopped_by_explicit_pids_children_first(self):
        rc, calls, _ = self.kill([100], self.leak_and_server())
        self.assertEqual(rc, 0)
        self.assertEqual(calls, [["taskkill", "/PID", "101", "/PID", "100", "/F"]])   # no /T

    def test_protected_and_unlisted_pids_are_refused(self):
        rc, calls, out = self.kill([200, 101], self.leak_and_server())
        self.assertEqual((rc, calls), (1, []))
        self.assertIn("busy (protected)", out)
        self.assertIn("does not list it", out)

    def test_verdict_is_rechecked_now_not_read_from_the_cache(self):
        s = self.leak_and_server()
        rp.write_cache(self.cache, rp.classify(s.build(), self.projects, {}, tasks_dir=self.tasks))
        self.transcript(idle_s=60)                    # since the scan, a live session took the worktree...
        s.session(10)
        s.rows = [r for r in s.rows if r["pid"] not in (100, 101)]
        s.add(100, 10, "bash.exe", BASH_TOOL % "python - <<'EOF'", age=40 * HOUR)   # ...and owns pid 100
        s.add(101, 100, "python.exe", "python -", age=40 * HOUR, rate=1.0)
        rc, calls, out = self.kill([100], s)
        self.assertEqual((rc, calls), (1, []))
        self.assertIn("busy", out)

    def test_reused_root_pid_is_refused(self):
        s = Snap()
        s.add(100, 999, "bash.exe", "bash.exe new shell", age=60)          # pid 100 now a 1-minute-old process
        s.add(101, 100, "python.exe", "python -", age=40 * HOUR, rate=1.0)  # the old leak, now its own top
        rc, calls, out = self.kill([100], s)
        self.assertEqual((rc, calls), (1, []))
        self.assertIn("does not list it", out)

    def test_check_needs_force(self):
        self.transcript(idle_s=2 * HOUR)
        s = Snap().session(10)
        s.add(100, 10, "bash.exe", BASH_TOOL % "node spin.js", age=3 * HOUR)
        s.add(101, 100, "node.exe", "node spin.js", age=3 * HOUR, rate=1.0)
        rc, calls, out = self.kill([100], s)
        self.assertEqual((rc, calls), (1, []))
        self.assertIn("check with session", out)
        rc, calls, _ = self.kill([100], s, force=True)
        self.assertEqual((rc, calls), (0, [["taskkill", "/PID", "101", "/PID", "100", "/F"]]))

    def test_tree_with_a_quiet_member_of_an_active_session_is_refused(self):
        self.transcript(idle_s=60)
        s = Snap().session(10)
        s.add(100, 999, "node.exe", "node runner.js", age=8 * HOUR, rate=1.0)
        s.add(101, 100, "python.exe", "python %s\\job.py" % WORKTREE, age=0.1 * HOUR)
        rc, calls, out = self.kill([100], s)
        self.assertEqual((rc, calls), (1, []))
        self.assertIn("busy", out)

    def test_force_never_stops_an_unlisted_pid(self):
        s = self.leak_and_server().add(400, 1, "notepad.exe", "notepad.exe notes.txt", age=2 * HOUR)
        rc, calls, out = self.kill([400, 101], s, force=True)
        self.assertEqual((rc, calls), (1, []))
        self.assertEqual(out.count("does not list it"), 2)

    def test_claude_session_or_tree_holding_one_is_refused_even_with_force(self):
        s = self.leak_and_server().session(10)
        s.add(300, 999, "pwsh.exe", "pwsh %s" % WORKTREE, age=10 * HOUR)
        s.add(301, 300, "claude.exe", CLAUDE_EXE, age=9 * HOUR)
        rc, calls, out = self.kill([10, 300], s, force=True)
        self.assertEqual((rc, calls), (1, []))
        self.assertEqual(out.count("Claude session"), 2)


if __name__ == "__main__":
    unittest.main()
