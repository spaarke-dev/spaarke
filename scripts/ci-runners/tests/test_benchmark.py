"""Tests for benchmark_lib.py and analyze_benchmark.py (ci-self-hosting-r1 task 032). No network, VM or .NET.

    python3 -m unittest discover -s scripts/ci-runners/tests

The plan is read from the real workflow files, so a renamed shard, step or filter fails here before it fails on a VM.
"""
import copy
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import yaml

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import analyze_benchmark as analysis  # noqa: E402
import benchmark_lib as lib  # noqa: E402

WORKFLOWS = HERE.parents[2] / ".github" / "workflows"
HOSTED = json.loads((HERE.parent / "hosted-medians.json").read_text(encoding="utf-8"))["commands"]


def spec(name):
    return next(s for s in lib.JOBS if s["name"].startswith(name))


def workflow(name):
    return yaml.safe_load((WORKFLOWS / name).read_text(encoding="utf-8"))


class WorkflowFiles(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.commands = lib.read_commands(WORKFLOWS)

    def test_commands_are_the_ones_with_a_hosted_median(self):
        lib.check_names(self.commands, HOSTED)
        self.assertEqual(sum(name.startswith("shard-") for name in self.commands), 3)
        self.assertEqual(sum(name.startswith("office-") for name in self.commands), 5)
        self.assertEqual(sum(name.startswith("arch-") for name in self.commands), 3)

    def test_shard_filter_and_checkout_are_the_workflows(self):
        rows = workflow("ci-tier2-advisory.yml")["jobs"]["full-unit-tests-shard"]["strategy"]["matrix"]["include"]
        for row in rows:
            job = self.commands[f"shard-{row['shard']}"]
            self.assertIn(f'--filter "{row["filter"]}"', job["steps"][-1]["run"])
            self.assertEqual((job["lfs"], job["fetch_depth"], job["tests"]), (True, 0, True))
            self.assertEqual(job["steps"][1]["run"], "dotnet build -c Debug --no-restore")

    def test_office_legs_and_seam_get_their_filter_from_the_environment(self):
        for row in workflow("office-addins-tests.yml")["jobs"]["server-tests"]["strategy"]["matrix"]["include"]:
            env = self.commands[f"office-{row['leg']}"]["steps"][0]["env"]
            self.assertEqual((env["TEST_FILTER"], env["MIN_SELECTED_TESTS"]), (row["filter"], row["min_selected"]))
        seam = self.commands["bff-seam-tests"]["steps"]
        self.assertTrue(seam[0]["run"].startswith("dotnet build tests/unit/"))
        self.assertIn("Tests.Seam.", seam[1]["env"]["SEAM_FILTER"])
        self.assertEqual(seam[1]["env"]["Redis__AllowInMemoryFallback"], "true")

    def test_nothing_measured_retries_a_failure(self):
        for job in self.commands.values():
            for step in job["steps"]:
                self.assertNotIn("RETRY_FILTER", step["run"])

    def test_a_renamed_shard_is_reported(self):
        commands = dict(self.commands)
        commands["shard-new"] = commands.pop("shard-rest")
        with self.assertRaisesRegex(lib.PlanError, "shard-new.*shard-rest"):
            lib.check_names(commands, HOSTED)

    def test_a_shard_without_an_include_entry_is_reported(self):
        job = workflow("ci-tier2-advisory.yml")["jobs"]["full-unit-tests-shard"]
        job["strategy"]["matrix"]["shard"].append("extra")
        with self.assertRaisesRegex(lib.PlanError, "extra"):
            lib.matrix_rows(job, "shard", "test")

    def test_a_shard_without_a_filter_is_reported(self):
        job = workflow("ci-tier2-advisory.yml")["jobs"]["full-unit-tests-shard"]
        del job["strategy"]["matrix"]["include"][0]["filter"]
        with self.assertRaisesRegex(lib.PlanError, "no filter"):
            lib.matrix_rows(job, "shard", "test")

    def test_changed_steps_actions_and_expressions_are_reported(self):
        original = workflow("ci-tier1-blocking.yml")

        def read(change):
            changed = copy.deepcopy(original)
            change(changed["jobs"]["arch-tests"]["steps"])
            return lib.read_job(spec("arch-"), changed, {"shard": "i", "filter": "x"})

        self.assertEqual(len(read(lambda steps: None)["steps"]), 3)
        for change, message in (
                (lambda steps: steps[-2].update(name="Renamed"), "missing: .*this part of the arch-test.*Renamed"),
                (lambda steps: steps.append({"name": "Added", "run": "true"}), "not known.*Added"),
                (lambda steps: steps.append({"uses": "actions/download-artifact@v6"}), "download-artifact"),
                (lambda steps: steps[-2].update(run="echo ${{ github.sha }}"), "cannot evaluate")):
            with self.assertRaisesRegex(lib.PlanError, message):
                read(change)


class Passes(unittest.TestCase):
    hosted = {"client-lint": {"minutes": 1}, "build": {"minutes": 2}, "shard-a": {"minutes": 9}, "shard-b": {"minutes": 5}}

    def test_order_and_cache_fillers(self):
        passes = lib.make_passes(self.hosted, [], [1, 2])
        self.assertEqual([(p["parallel"], p["cache"], p["commands"]) for p in passes], [
            (1, "cold", ["client-lint", "build"]), (1, "warm", ["client-lint", "shard-a", "shard-b", "build"]),
            (2, "cold", ["client-lint", "shard-a", "shard-b", "build"]), (2, "warm", ["client-lint", "shard-a", "shard-b", "build"])])
        # A subset still fills the NuGet folder first.
        self.assertEqual(lib.make_passes(self.hosted, ["shard-a"], [1])[0]["commands"], ["build"])

    def test_estimate(self):
        # Plus 1 minute a run. Two slots: lint 0-2 and a 0-10; b 2-8; build 8-11.
        self.assertEqual(lib.estimate(lib.make_passes(self.hosted, [], [1, 2]), self.hosted), [5, 21, 11, 11])

    def test_one_and_unknown(self):
        self.assertEqual(lib.make_passes(self.hosted, [], [1], "shard-b"), [{"parallel": 1, "cache": "cold", "commands": ["shard-b"]}])
        with self.assertRaises(lib.PlanError):
            lib.make_passes(self.hosted, ["shard-c"], [1])

    def test_the_default_benchmark_is_estimated_under_six_hours(self):
        self.assertLess(lib.SETUP_MINUTES + sum(lib.estimate(lib.make_passes(HOSTED, [], [1, 4, 6, 8]), HOSTED)), 360)


TRX = """<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>
<UnitTestResult testId="1" testName="Adds two" outcome="Passed" />
<UnitTestResult testId="2" testName="Fails here" outcome="Failed"><Output><ErrorInfo>
<Message>Expected 1</Message><StackTrace>at X</StackTrace></ErrorInfo></Output></UnitTestResult>
<UnitTestResult testId="3" testName="Later" outcome="NotExecuted" /></Results>
<TestDefinitions><UnitTest id="2" name="Fails here"><TestMethod className="A.B" name="Fails" /></UnitTest></TestDefinitions>
<ResultSummary outcome="Failed">%s</ResultSummary></TestRun>"""


class Trx(unittest.TestCase):
    def read(self, text):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "x.trx"
            path.write_text(text, encoding="utf-8")
            return lib.read_trx(path)

    def test_counts_and_messages(self):
        result = self.read(TRX % "")
        self.assertEqual((result["passed"], result["failed"], result["skipped"], result["errors"]), (1, 1, 1, []))
        self.assertEqual(result["failures"], [{"test": "Fails here", "message": "Expected 1", "stack": "at X", "method": "A.B.Fails"}])

    def test_a_crashed_test_host_and_a_cut_off_file_are_errors(self):
        crash = '<RunInfos><RunInfo outcome="Error"><Text>Test host process crashed</Text></RunInfo></RunInfos>'
        self.assertEqual(self.read(TRX % crash)["errors"], ["Test host process crashed"])
        self.assertIn("not complete", self.read((TRX % "")[:500])["errors"][0])


class Job(unittest.TestCase):
    """One run with real git and bash, a local repository and stand-in hooks."""

    def setUp(self):
        # ignore_cleanup_errors: git's read-only files on Windows.
        folder = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        source = self.root / "source"
        git = ["git", "-C", str(source), "-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false"]
        subprocess.run(["git", "init", "-q", "-b", "master", str(source)], check=True)
        (source / "sub").mkdir()
        (source / "sub" / "file.txt").write_text("x")
        subprocess.run([*git, "add", "."], check=True)
        for message in ("one", "two"):
            subprocess.run([*git, "commit", "-q", "--allow-empty", "-m", message], check=True)
        self.sha = subprocess.run([*git, "rev-parse", "HEAD"], check=True, capture_output=True, text=True).stdout.strip()
        subprocess.run(["git", "clone", "-q", "--bare", str(source), str(self.root / "mirror.git")], check=True)
        (self.root / "hooks").mkdir()
        self.hook("job-started", "exit 0")
        self.hook("job-completed", "exit 0")
        if os.name == "nt":  # CreateProcess finds the WSL bash of System32 first
            real = subprocess.run
            patch = mock.patch.object(lib.subprocess, "run", lambda argv, **kw: real([shutil.which(argv[0]), *argv[1:]], **kw))
            patch.start()
            self.addCleanup(patch.stop)

    def hook(self, name, text):
        (self.root / "hooks" / f"{name}.sh").write_bytes(text.encode())

    def run_job(self, *steps, tests=False, depth=1):
        job = {"job": "j", "lfs": False, "fetch_depth": depth, "node": None, "tests": tests, "steps": [
            {"name": f"s{i}", "run": run, "shell": "bash", "cwd": "sub", "env": {"FOO": "bar"}} for i, run in enumerate(steps)]}
        work = tempfile.mkdtemp(dir=self.root)  # a runner cleans the slot between runs
        with open(self.root / "log.txt", "w") as log, mock.patch.object(sys, "stderr", log):
            return lib.run_job(job, self.sha, "ci-heavy-1", work, self.root / "mirror.git",
                               (self.root / "hooks").as_posix(), lib.Meter())

    def test_steps_run_in_a_checkout_as_the_action_leaves_it(self):
        result = self.run_job('test "$FOO-$CI" = bar-true && test -f file.txt && test "$(git log --oneline | wc -l)" -eq 1 && '
                              'test "$(git rev-parse HEAD origin/master | uniq)" = "$GITHUB_SHA" && '
                              'test "$(git remote get-url origin)" = https://github.com/spaarke-dev/spaarke')
        self.assertEqual((result["status"], result["exit_code"], result["notes"]), ("passed", 0, []))
        self.assertGreater(result["job_wall_s"], result["wall_s"])  # both are read by analyze_benchmark.py

    def test_full_history(self):
        self.assertEqual(self.run_job('test "$(git log --oneline | wc -l)" -eq 2', depth=0)["status"], "passed")

    def test_a_failure_stops_the_steps_and_the_completed_hook_still_runs(self):
        self.hook("job-completed", f"touch '{(self.root / 'completed').as_posix()}'")
        result = self.run_job("false | true", "exit 9")
        self.assertEqual((result["status"], result["failed_step"], result["exit_code"]), ("failed", "s0", 1))
        self.assertTrue((self.root / "completed").exists())

    def test_a_refusing_hook_is_an_error_and_runs_nothing(self):
        self.hook("job-started", "exit 1")
        result = self.run_job("true")
        self.assertEqual((result["status"], [s["name"] for s in result["steps"]]), ("error", ["job-started hook", "job-completed hook"]))

    def test_test_results_are_read_and_their_absence_is_no_pass(self):
        trx = self.root / "x.trx"
        trx.write_text(TRX % "", encoding="utf-8")
        result = self.run_job(f"mkdir -p ../TestResults/a && cp '{trx.as_posix()}' ../TestResults/a/", tests=True)
        self.assertEqual((result["status"], result["tests"]), ("failed", {"passed": 1, "failed": 1, "skipped": 1}))
        result = self.run_job("true", tests=True)
        self.assertEqual((result["status"], result["notes"]), ("failed", ["no test result was found"]))


class Records(unittest.TestCase):
    meta = {"run": "p1-warm-x", "command": "x", "unit": "u", "parallel": 1, "cache": "warm", "started": 10, "finished": 20}
    samples = [{"time": t, "load1": t, "memory_available_bytes": 100 - t, "disk_free_bytes": 5, "anon_bytes": {"u.service": t * 2}}
               for t in (5, 12, 18, 30)]

    def test_samples_during_the_run_are_added(self):
        raw = {"status": "failed", "notes": [], "failures": [{"test": "T", "message": "m"}]}
        row, failures = lib.make_record(self.meta, raw, 0, self.samples)
        self.assertEqual((row["load1_max"], row["memory_available_min_bytes"], row["anon_peak_bytes"]), (18, 82, 36))
        self.assertEqual((row["failed_tests"], failures[0]["message"]), (["T"], "m"))

    def test_a_run_without_a_result_or_with_a_bad_exit_is_an_error(self):
        self.assertEqual(lib.make_record(self.meta, None, 0, [])[0]["status"], "error")
        self.assertEqual(lib.make_record(self.meta, {"status": "passed", "notes": []}, 1, [])[0]["status"], "error")

    def test_summary_marks_what_did_not_pass(self):
        rows = [lib.make_record(self.meta, raw, 0, [])[0] for raw in (
            {"status": "failed", "failed_step": "s", "notes": [], "wall_s": 90, "failures": [{"test": "T"}]},)]
        text = lib.summary([*rows, {**rows[0], "command": "y", "status": "error", "wall_s": None, "failed_tests": []}], {"x": {"minutes": 3}})
        self.assertIn("1.5 F1", text)
        self.assertRegex(text, r"y +\? +ERR")


def row(command, parallel, minutes, cache="warm", started=0, **more):
    return {"command": command, "parallel": parallel, "cache": cache, "status": "passed", "wall_s": minutes * 60, "job_wall_s": minutes * 60,
            "started": started, "finished": started + minutes * 60, "failed_tests": [], "notes": [], **more}


class Analysis(unittest.TestCase):
    hosted = {"shard-a": {"minutes": 10}, "shard-b": {"minutes": 5}, "build": {"minutes": 1}}

    def best(self, rows):
        return analysis.highest_parallel(analysis.by_parallel(rows, "warm"), self.hosted)

    def test_highest_parallelism(self):
        rows = [row("shard-a", 1, 4), row("shard-b", 1, 2), row("shard-a", 4, 9), row("shard-b", 4, 4), row("build", 4, 3),
                row("shard-a", 6, 9), row("shard-b", 6, 5)]  # b is only as fast as hosted at 6
        self.assertEqual(self.best(rows), 4)
        self.assertEqual(self.best([*rows, row("shard-a", 8, 1), row("shard-b", 8, 1)]), 4)
        self.assertIsNone(self.best(rows[:1]))  # no time for b

    def test_a_crashed_run_has_no_usable_time(self):
        good = [row("shard-a", 1, 4), row("shard-b", 1, 2)]
        self.assertEqual(self.best([good[0], {**good[1], "status": "failed", "failed_tests": ["T"]}]), 1)
        self.assertIsNone(self.best([good[0], {**good[1], "status": "failed", "failed_tests": ["T"], "notes": ["crashed"]}]))
        self.assertIsNone(self.best([good[0], {**good[1], "status": "error"}]))

    def test_differing_tests(self):
        hosted = {"a": {"minutes": 1, "failed_tests": ["Known", "Gone"], "tests": {"passed": 2, "failed": 2, "skipped": 0}}}
        rows = [row("a", 1, 1, failed_tests=["Known"], status="failed", tests={"passed": 3, "failed": 1, "skipped": 0}),
                row("a", 4, 1, failed_tests=["Known", "Gone", "New"], status="failed", tests={"passed": 2, "failed": 2, "skipped": 0})]
        self.assertEqual([(test, where) for _, test, where in analysis.differing_tests(rows, hosted)][:2],
                         [("Gone [failed hosted, not here]", ["1 warm"]), ("New", ["4 warm"])])
        self.assertEqual(len(analysis.differing_tests(rows, hosted)), 3)  # and the counts of the first run

    def test_load_seen(self):
        rows = [row("a", 2, 10), row("b", 2, 5), row("c", 4, 10)]
        self.assertEqual(analysis.load_seen(rows[0], rows), 1.5)

    def test_report_covers_every_part(self):
        rows = [row("shard-a", 4, 5), row("shard-b", 4, 2)]
        text = analysis.report(rows, self.hosted, [(0, "shard-a", ""), (0, "other", "3")])
        self.assertIn("| shard-a | 10 | 5.0 (2.0x, load 1.4) |", text)
        self.assertIn("every shard is faster than hosted: **4**", text)
        self.assertIn("| 1 | 4 | 0.0 / 0.0 |", text)
        self.assertIn("| 2 | 12* |", text)


class Queue(unittest.TestCase):
    def test_a_queue_that_overflows(self):
        # Two slots, five jobs of 10 s at once: 0, 0, 10, 10, 20.
        self.assertEqual(analysis.simulate([(0, 10)] * 5, 2), ([0, 0, 10, 10, 20], 30))

    def test_a_queue_that_drains(self):
        # One slot: 0-10; the job of 4 waits 6 until 10-15; the job of 20 starts at once.
        self.assertEqual(analysis.simulate([(4, 5), (0, 10), (20, 1)], 1), ([0, 6, 0], 21))

    def test_enough_slots(self):
        self.assertEqual(analysis.simulate([(0, 10)] * 3, 3), ([0, 0, 0], 10))

    def test_duration_is_the_one_measured_under_at_least_that_load(self):
        measured = analysis.by_parallel([row("a", 4, 5), row("a", 8, 9)], "warm")
        self.assertEqual([analysis.job_seconds("a", "", measured, {}, s) for s in (4, 5, 8, 12)],
                         [(300, False), (540, False), (540, False), (540, True)])
        self.assertEqual(analysis.job_seconds("b", "2", measured, {}, 4), (120, False))
        with self.assertRaises(SystemExit):
            analysis.job_seconds("b", "", measured, {}, 4)

    def table(self, rows, arrivals):
        lines = analysis.queue_table(arrivals, analysis.by_parallel(rows, "warm"), analysis.without_time(rows, "warm"))
        return {tuple(line.strip("| ").split(" | ")[:2]): line for line in lines[2:]}

    def test_a_crash_under_load_is_not_replaced_by_a_time_under_less_load(self):
        rows = [row("a", 4, 5), row("a", 8, 1, status="error"), row("b", 4, 5), row("b", 8, 9)]
        table = self.table(rows, [(0, "a", "1"), (0, "b", "1")])
        self.assertIn("| 5 |", table["1", "4"])
        for slots in ("5", "8", "12"):
            self.assertIn("no result: no usable time under this load for a |", table["1", slots])
        # Without the job that crashed there is a result.
        self.assertIn("0.0 / 0.0", self.table(rows, [(0, "b", "")])["1", "8"])

    def test_a_command_that_only_crashed_does_not_get_its_hosted_time(self):
        table = self.table([row("a", 4, 1, status="error"), row("b", 4, 5)], [(0, "a", "1"), (0, "b", "1")])
        self.assertIn("no result", table["1", "4"])

    def test_a_crash_under_less_load_leaves_the_time_under_more(self):
        table = self.table([row("a", 4, 1, status="error"), row("a", 8, 9)], [(0, "a", "1")])
        self.assertIn("| 9 |", table["1", "4"])

    def test_the_mark_of_an_extrapolated_time_is_per_command(self):
        rows = [row("a", 4, 5), row("b", 4, 5), row("b", 8, 9)]
        self.assertIn(("1", "8*"), self.table(rows, [(0, "a", ""), (0, "b", "")]))
        self.assertIn(("1", "8"), self.table(rows, [(0, "b", "")]))

    def test_hour_and_percentile(self):
        # Work per hour: 10, 30, 20. Ordered 10, 20, 30: the median hour is hour 2, the 90th-percentile and busiest hour 1.
        jobs = [(0, 10), (3600, 15), (3700, 15), (7200, 20)]
        self.assertEqual([analysis.hour_at(jobs, share) for share in (0.5, 0.9, 1)], [2, 1, 1])
        self.assertEqual(analysis.percentile(range(1, 11), 0.9), 9)

    def test_arrival_times(self):
        self.assertEqual(analysis.seconds("1970-01-01T01:00:00Z"), 3600)
        self.assertEqual(analysis.seconds("12.5"), 12.5)


if __name__ == "__main__":
    unittest.main()
