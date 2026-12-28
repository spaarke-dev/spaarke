"""Controls for scripts/ci/runner-minutes.py (ci-self-hosting-r1 task 002, FR-01). No network: `gh` is faked.

Fixtures are job records as the Actions API returned them on 2026-12-23, trimmed to the fields the script reads.
Run: python -m unittest discover -s scripts/ci/tests -v
"""
import contextlib
import functools
import importlib.util
import io
import json
import subprocess
import unittest
from unittest import mock
from datetime import datetime, timedelta, timezone
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

SCRIPT = Path(__file__).resolve().parents[1] / "runner-minutes.py"
_spec = importlib.util.spec_from_file_location("runner_minutes", SCRIPT)
rm = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(rm)

RUN = {"id": 49734281305, "path": ".github/workflows/scoped-publish-lint.yml", "event": "pull_request",
       "conclusion": "success", "status": "completed", "created_at": "2026-12-16T06:22:00Z"}

RAN = json.loads("""
{"name": "scoped-publish-lint", "conclusion": "success", "created_at": "2026-12-16T14:40:00Z",
 "started_at": "2026-12-16T14:40:16Z", "completed_at": "2026-12-16T14:41:16Z", "labels": ["ubuntu-latest"],
 "runner_id": 1000237331, "runner_group_name": "GitHub Actions", "steps": []}
""")
SKIPPED = json.loads("""
{"name": "Tier 1 (Blocking)", "conclusion": "skipped", "created_at": "2026-12-23T18:54:29Z",
 "started_at": "2026-12-23T18:54:29Z", "completed_at": "2026-12-23T18:54:28Z", "labels": [],
 "runner_id": null, "runner_group_name": null, "steps": []}
""")
CANCELLED_WHILE_QUEUED = json.loads("""
{"name": "Start delay", "conclusion": "cancelled", "created_at": "2026-12-22T19:42:40Z",
 "started_at": "2026-12-22T19:42:40Z", "completed_at": "2026-12-22T19:42:50Z", "labels": ["ubuntu-latest"],
 "runner_id": 0, "runner_group_name": "", "steps": []}
""")


def job(name="j", minutes=1, **over):
    start = datetime(2026, 12, 20, 10, 0, tzinfo=timezone.utc)
    return dict(RAN, name=name, created_at=rm.stamp(start), started_at=rm.stamp(start),
                completed_at=rm.stamp(start + timedelta(minutes=minutes)), **over)


class FakeGh:
    """Answers the run listing (with its total_count and paging) and the jobs listing."""

    def __init__(self, runs=(), jobs=None, responses=None):
        self.runs, self.jobs, self.responses, self.paths = list(runs), jobs or {}, responses or {}, []

    def get(self, path):
        self.paths.append(path)
        if path in self.responses:
            return self.responses[path]
        url = urlsplit(path)
        query = {k: v[0] for k, v in parse_qs(url.query).items()}
        page, size = int(query["page"]), int(query["per_page"])
        if url.path.endswith("/jobs"):
            items, key = self.jobs.get(int(url.path.split("/")[-2]), []), "jobs"
        else:
            created, key = query["created"], "workflow_runs"
            if ".." in created:
                lo, hi = (rm.parse_time(x) for x in created.split(".."))
                items = [r for r in self.runs if lo <= rm.parse_time(r["created_at"]) <= hi]
            else:
                items = [r for r in self.runs if r["created_at"].startswith(created)]
        first = (page - 1) * size
        # like the API: nothing beyond the 1,000th result of one listing
        return {"total_count": len(items), key: items[:rm.RUN_LIST_CAP][first:first + size]}


def day_runs(count, day="2026-12-20"):
    start = datetime.fromisoformat(day).replace(tzinfo=timezone.utc)
    return [{"id": i + 1, "path": ".github/workflows/ci-router.yml", "event": "push", "status": "completed",
             "conclusion": "success", "created_at": rm.stamp(start + timedelta(seconds=i * 57))}
            for i in range(count)]


class JobMinutesTests(unittest.TestCase):
    def minutes(self, *jobs):
        return sum(r["minutes"] for r in rm.run_records(RUN, list(jobs)))

    def test_skipped_job_adds_zero_minutes(self):
        # duration and runner present, so only the conclusion excludes it (own name: not merged with RAN as a re-run)
        self.assertEqual(self.minutes(RAN, SKIPPED, dict(RAN, name="other", conclusion="skipped")), 1.0)

    def test_job_without_completed_at_is_ignored_and_does_not_raise(self):
        running = dict(RAN, name="running", conclusion=None, completed_at=None)
        missing = {k: v for k, v in running.items() if k != "completed_at"}
        self.assertEqual([r["job"] for r in rm.run_records(RUN, [running, missing, RAN])], ["scoped-publish-lint"])

    def test_job_cancelled_before_it_got_a_runner_adds_zero_minutes(self):
        self.assertEqual(self.minutes(CANCELLED_WHILE_QUEUED), 0)

    def test_job_repeated_in_a_rerun_listing_is_counted_once_and_a_rerun_job_is_added(self):
        first_attempt = dict(RAN, conclusion="failure", started_at="2026-12-16T06:22:33Z",
                             completed_at="2026-12-16T06:23:09Z", runner_id=1000236923)
        carried_over = dict(first_attempt, run_attempt=2)
        self.assertAlmostEqual(self.minutes(first_attempt, carried_over, RAN), 0.6 + 1.0)


class RunnerClassTests(unittest.TestCase):
    def test_hosted_and_self_hosted_labels_are_told_apart(self):
        cases = {
            (("ubuntu-latest",), "GitHub Actions"): "hosted Linux",
            (("windows-latest",), "GitHub Actions"): "hosted Windows",
            (("spaarke-ci",), "Default"): "self-hosted Linux",
            (("spaarke-ci-light",), None): "self-hosted Linux",
            (("self-hosted", "Windows", "X64"), "Default"): "self-hosted Windows",
        }
        for (labels, group), expected in cases.items():
            with self.subTest(labels=labels):
                self.assertEqual(rm.runner_class({"labels": list(labels), "runner_group_name": group}), expected)


class SamplingAndListingTests(unittest.TestCase):
    SINCE, UNTIL = rm.parse_time("2026-12-20"), rm.parse_time("2026-12-20", end=True)

    def test_sampling_scales_totals_per_workflow_and_reads_a_rare_workflow_in_full(self):
        runs = day_runs(14)
        for run in runs[12:]:
            run["path"] = ".github/workflows/nightly-health.yml"
        jobs = {r["id"]: [job(minutes=100 if r in runs[12:] else 10)] for r in runs}
        report = rm.collect(FakeGh(runs, jobs), "o/r", self.SINCE, self.UNTIL, sample=3, workers=1)
        self.assertEqual((report["runs_listed"], report["runs_read"]), (14, 4 + 2))
        self.assertEqual(report["totals"], {"minutes": 120.0 + 200.0, "jobs": 14})
        router = next(x for x in report["by_workflow"] if x["workflow"] == "ci-router.yml")
        self.assertEqual((router["minutes"], router["avg"]), (120.0, 10.0))  # averages are not scaled

    def test_runs_are_listed_one_day_at_a_time(self):
        gh = FakeGh(day_runs(2, "2026-12-19") + day_runs(3))
        rm.list_runs(gh, "o/r", rm.parse_time("2026-12-19"), self.UNTIL)
        self.assertEqual([p.split("created=")[1].split("&")[0] for p in gh.paths], ["2026-12-19", "2026-12-20"])

    def test_day_over_1000_results_is_split_and_every_run_is_listed(self):
        gh = FakeGh(day_runs(1500))
        runs = rm.list_runs(gh, "o/r", self.SINCE, self.UNTIL)
        self.assertEqual(len(runs), 1500)
        self.assertTrue(any("created=2026-12-20T00:00:00Z..2026-12-20T11:59:59Z" in p for p in gh.paths))


class AggregateTests(unittest.TestCase):
    def test_hour_buckets_split_a_job_at_the_hour_and_queue_time_is_started_minus_created(self):
        crossing = dict(RAN, created_at="2026-12-16T14:49:00Z", started_at="2026-12-16T14:50:00Z",
                        completed_at="2026-12-16T15:20:00Z")
        report = rm.aggregate(rm.run_records(RUN, [crossing]), 1)
        self.assertEqual(report["by_hour"], {"2026-12-16T14": 10.0, "2026-12-16T15": 20.0})
        self.assertEqual(report["queue_seconds"]["median"], 60)


class StepTests(unittest.TestCase):
    def test_restore_build_and_test_steps_are_timed_and_upload_steps_are_not(self):
        def step(name, minutes, conclusion="success"):
            start = datetime(2026, 12, 20, 10, 0, tzinfo=timezone.utc)
            return {"name": name, "conclusion": conclusion, "started_at": rm.stamp(start),
                    "completed_at": rm.stamp(start + timedelta(minutes=minutes))}

        shard = job("Full Unit Tests (Debug) / rest", steps=[
            step("Cache NuGet", 9), step("Restore", 1), step("Build", 3), step("Run unit tests (pass 1)", 12),
            step("Classify pass-1 failures (decide on retry)", 9), step("Retry pass-1 failures (pass 2)", 2),
            step("Test verdict (fail blocks the Router)", 9), step("Upload test results", 9)])
        cancelled = dict(shard, conclusion="cancelled", runner_id=1, steps=[step("Run unit tests (pass 1)", 1)])
        kinds = rm.steps_report(rm.run_records(RUN, [shard, cancelled]))["jobs"][0]["kinds"]
        self.assertEqual({k: v["median"] for k, v in kinds.items()}, {"restore": 1.0, "build": 3.0, "test": 14.0})
        self.assertEqual(kinds["test"]["total_minutes"], 15.0)  # the cancelled job counts in totals, not in medians


class TreeReuseTests(unittest.TestCase):
    def test_tree_match_and_unmoved_master_are_counted_over_first_parent_merges(self):
        def commit(sha, tree, hour, *parents):
            return {"sha": sha, "commit": {"tree": {"sha": tree}, "committer": {"date": f"2026-12-20T{hour:02}:00:00Z"}},
                    "parents": [{"sha": p} for p in parents]}

        commits = [commit("m2", "t-m2", 9, "m1", "h2"), commit("h2", "t-h2", 8, "m1"),
                   commit("m1", "t-h1", 5, "m0", "h1"), commit("h1", "t-h1", 4, "m0"), commit("m0", "t0", 1)]
        runs = "repos/o/r/actions/workflows/ci-router.yml/runs?head_sha={}&event=pull_request&status=success&per_page=100"
        gh = FakeGh(responses={
            "repos/o/r/commits?sha=master&per_page=100&page=1": commits,
            # h2's run started before m1 reached master (05:00): master moved, and the trees differ
            runs.format("h2"): {"workflow_runs": [{"created_at": "2026-12-20T03:00:00Z"}]},
            runs.format("h1"): {"workflow_runs": [{"created_at": "2026-12-20T04:30:00Z"}]},
        })
        r = rm.tree_reuse(gh, "o/r", 2, workers=1)
        self.assertEqual((r["merges"], r["same_tree_as_head"], r["base_unmoved_since_run"], r["either_pct"]),
                         (2, 1, 1, 50.0))


class DiffShareTests(unittest.TestCase):
    def test_a_diff_is_dotnet_when_any_path_old_or_new_is_in_the_list(self):
        def kind(*names, **renamed):
            return rm.classify_diff([{"filename": n} for n in names]
                                    + [{"filename": new, "previous_filename": old} for new, old in renamed.items()])

        for path in ("src/server/api/X.cs", "tests/a.py", "src/x/Directory.Build.props", "global.json", "Spaarke.sln"):
            with self.subTest(path=path):
                self.assertEqual(kind("docs/a.md", path), "dotnet")
        self.assertEqual(kind(**{"docs/moved.cs": "src/server/moved.cs"}), "dotnet")
        self.assertEqual(kind("docs/a.md", "src/client/x.ts", "scripts/ci/x.py"), "other")

    def test_a_truncated_or_missing_file_list_is_unknown_not_other(self):
        self.assertEqual(rm.classify_diff([{"filename": "docs/a.md"}] * rm.COMPARE_FILE_CAP), "unknown")
        self.assertEqual(rm.classify_diff([]), "unknown")


def completed(returncode=0, stdout="", stderr=""):
    return subprocess.CompletedProcess(["gh"], returncode, stdout, stderr)


class GhFailureTests(unittest.TestCase):
    def test_without_gh_authentication_it_exits_non_zero_with_one_line(self):
        def no_auth(*_, **__):
            return completed(4, stderr="To get started with GitHub CLI, please run:  gh auth login\n"
                                       "Alternatively, populate the GH_TOKEN environment variable.\n")

        err = io.StringIO()
        with contextlib.redirect_stderr(err), contextlib.redirect_stdout(io.StringIO()):
            code = rm.main(["--since", "2026-12-20", "--until", "2026-12-20"], gh=rm.Gh(run=no_auth))
        self.assertNotEqual(code, 0)
        self.assertEqual(err.getvalue().strip().splitlines(),
                         ["runner-minutes: gh is not authenticated: run `gh auth login` or set GH_TOKEN"])

    def test_it_sleeps_until_the_reset_once_a_response_says_only_the_reserve_is_left(self):
        remaining, slept = [1505, 4999], []

        def run(cmd, **_):
            self.assertIn("--include", cmd)
            head = f"HTTP/2.0 200 OK\nX-Ratelimit-Limit: 5000\nX-Ratelimit-Remaining: {remaining.pop(0)}\n" \
                   "X-Ratelimit-Reset: 1100"
            return completed(stdout=head + '\n\n{"ok": 1}')

        gh = rm.Gh(reserve=1500, run=run, sleep=slept.append, clock=lambda: 1000)
        self.assertEqual(gh.get("repos/o/r"), {"ok": 1})
        self.assertEqual(slept, [])
        with contextlib.redirect_stderr(io.StringIO()):
            gh.get("repos/o/r")
        self.assertEqual(slept, [105])


class FetchCompletenessTests(unittest.TestCase):
    def test_the_minutes_of_an_earlier_attempt_of_a_rerun_are_counted(self):
        class Attempts(FakeGh):
            def get(self, path):
                data = super().get(path)
                if "/jobs" in path and "filter=all" not in path:  # the API's default: the latest attempt only
                    data = {"total_count": 1, "jobs": data["jobs"][-1:]}
                return data

        attempts = [job(minutes=7, run_attempt=1), job(minutes=3, run_attempt=2)]
        attempts[1]["completed_at"], attempts[1]["started_at"] = "2026-12-20T11:03:00Z", "2026-12-20T11:00:00Z"
        report = rm.collect(Attempts(day_runs(1), {1: attempts}), "o/r", rm.parse_time("2026-12-20"),
                            rm.parse_time("2026-12-20", end=True), workers=1)
        self.assertEqual(report["totals"], {"minutes": 10.0, "jobs": 2})

    def test_every_page_of_a_runs_jobs_is_read(self):
        jobs = {1: [job(name=f"j{i}") for i in range(150)]}
        report = rm.collect(FakeGh(day_runs(1), jobs), "o/r", rm.parse_time("2026-12-20"),
                            rm.parse_time("2026-12-20", end=True), workers=1)
        self.assertEqual(report["totals"], {"minutes": 150.0, "jobs": 150})


def gh_process(fake, remaining=4999, limit=5000, failure=None, body=None):
    """A `subprocess.run` for rm.Gh over a FakeGh: rate headers count down from `remaining`, reset in 100s.

    `failure` = (path part, stderr) makes matching requests fail; `body` replaces the JSON of a successful one.
    """
    left = [remaining]

    def run(cmd, **_):
        path = cmd[-1]
        left[0] -= 1
        head = f"HTTP/2.0 200 OK\nX-Ratelimit-Limit: {limit}\nX-Ratelimit-Remaining: {left[0]}\n" \
               "X-Ratelimit-Reset: 1100"
        if failure and failure[0] in path:
            fake.paths.append(path)
            return completed(1, stderr=failure[1])
        return completed(stdout=head + "\n\n" + (body if body is not None else json.dumps(fake.get(path))))

    return run


def run_main(run, *args):
    """(exit code, stdout, stderr lines, sleeps) of the command line, its `gh` calls answered by `run`."""
    out, err, slept = io.StringIO(), io.StringIO(), []
    gh_class = functools.partial(rm.Gh, run=run, sleep=slept.append, clock=lambda: 1000)
    with mock.patch.object(rm, "Gh", gh_class), contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
        code = rm.main(["--repo", "o/r", "--since", "2026-12-20", "--until", "2026-12-20", "--workers", "1", *args])
    return code, out.getvalue(), err.getvalue().strip().splitlines(), slept


class CommandFailureTests(unittest.TestCase):
    def assert_one_line_failure(self, out, err, *parts):
        messages = [line for line in err if line.startswith("runner-minutes:")]
        self.assertEqual((out, len(messages), messages[-1:]), ("", 1, err[-1:]))
        for part in parts:
            self.assertIn(part, messages[0])

    def test_a_server_error_on_a_jobs_request_exits_non_zero_instead_of_reporting_zero_minutes(self):
        fake = FakeGh(day_runs(2))
        code, out, err, _ = run_main(gh_process(fake, failure=("/jobs", "gh: HTTP 502: Bad Gateway")))
        self.assertEqual(code, 1)
        self.assert_one_line_failure(out, err, "/jobs failed", "HTTP 502")

    def test_a_200_response_whose_body_is_not_json_exits_non_zero_with_one_line(self):
        code, out, err, _ = run_main(gh_process(FakeGh(), body="<html>Unicorn!</html>"))
        self.assertEqual((code, len(err)), (1, 1))
        self.assert_one_line_failure(out, err, "not JSON")

    def test_a_reset_further_away_than_max_wait_exits_non_zero_without_sleeping(self):
        run = gh_process(FakeGh(day_runs(2), {1: [job()], 2: [job()]}), remaining=1506)
        code, out, err, slept = run_main(run, "--max-wait", "60")
        self.assertEqual((code, slept), (1, []))
        self.assert_one_line_failure(out, err, "--max-wait 60")


class AutoSampleTests(unittest.TestCase):
    """--sample auto, limit 1,000 and --reserve 200: after the one listing call, spare = remaining - 210."""

    def auto(self, spare, *args):
        # 100 runs of one workflow; the runs that a stride of 4 takes alternate between 10 and 20 minutes
        fake = FakeGh(day_runs(100), {i: [job(minutes=20 if (i - 1) // 4 % 2 else 10)] for i in range(1, 101)})
        run = gh_process(fake, remaining=spare + 211, limit=1000)
        return fake, run_main(run, "--sample", "auto", "--reserve", "200", *args)

    def test_it_takes_the_smallest_stride_that_fits_and_states_it_with_the_sampling_error(self):
        fake, (code, out, _, slept) = self.auto(30, "--json")  # stride 3 needs 36 calls, stride 4 needs 27
        report = json.loads(out)
        self.assertEqual((code, slept, report["sample"], report["runs_read"]), (0, [], 4, 25))
        self.assertEqual(sum("/jobs" in p for p in fake.paths), 25)
        self.assertEqual(report["totals"]["minutes"], 1480.0)
        # 25 of 100 runs read, 13 of 10 min and 12 of 20: 1.96 * sqrt(100^2 * 0.75 * 26 / 25)
        self.assertEqual((report["error_95_minutes"], report["error_95_pct"]), (173.1, 11.7))
        markdown = self.auto(30)[1][1]
        self.assertIn("Stride 4 was chosen automatically", markdown)
        self.assertIn("±173 minutes (11.7%)", markdown)

    def test_every_run_is_read_when_the_calls_left_allow_it(self):
        _, (code, out, _, _) = self.auto(700, "--json")
        report = json.loads(out)
        self.assertEqual((code, report["sample"], report["runs_read"], report["error_95_minutes"]), (0, 1, 100, 0.0))

    def test_it_exits_non_zero_with_one_line_when_no_stride_fits(self):
        fake, (code, out, err, _) = self.auto(5)  # the largest stride, 20, still needs 6 calls
        self.assertEqual((code, out), (1, ""))
        self.assertEqual(len(err), 1)
        self.assertIn("--sample auto", err[0])
        self.assertFalse(any("/jobs" in p for p in fake.paths))

    def test_a_workflow_with_one_run_read_is_given_an_error_as_large_as_that_run(self):
        # 1 of 11 runs, 2 minutes: 1.96 * sqrt(11^2 * (10 / 11) * 2^2)
        self.assertAlmostEqual(rm.sampling_error([("a.yml", 11.0, 2.0)]), 41.11, places=2)

    def test_auto_is_refused_for_the_diff_share_mode_and_other_words_are_refused(self):
        for args in (["--sample", "auto", "--diff-share"], ["--sample", "most"], ["--sample", "0"]):
            with self.subTest(args=args), contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                rm.parse_args(args)


class WeightAndPercentileTests(unittest.TestCase):
    def test_a_weight_is_the_workflows_runs_over_the_runs_taken_in_totals_and_hours(self):
        # 14 runs, every 4th: 4 are taken, so each counts 3.5 times, not 4
        runs = day_runs(14)
        report = rm.collect(FakeGh(runs, {r["id"]: [job(minutes=10)] for r in runs}), "o/r",
                            rm.parse_time("2026-12-20"), rm.parse_time("2026-12-20", end=True), sample=4, workers=1)
        self.assertEqual((report["runs_read"], report["totals"]), (4, {"minutes": 140.0, "jobs": 14}))
        self.assertEqual(report["by_hour"], {"2026-12-20T10": 140.0})
        self.assertNotIn("sample_mode", report)

    def test_percentiles_are_nearest_rank_over_the_sorted_values(self):
        values = [70, 10, 100, 40, 20, 90, 30, 60, 50, 80]
        self.assertEqual([rm.percentile(values, p) for p in (50, 75, 90, 99, 100)], [50, 80, 90, 100, 100])
        self.assertIsNone(rm.percentile([], 50))


if __name__ == "__main__":
    unittest.main()
