#!/usr/bin/env python3
"""Report GitHub Actions runner-minutes by workflow and job (ci-self-hosting-r1 task 002, spec FR-01).

Read-only: every request is a GET through `gh api` (needs the `gh` CLI, authenticated). Writes nothing to GitHub.
Used by .github/workflows/report-workflow-health.yml for the weekly "Runner minutes" section.

  --since / --until   UTC date (YYYY-MM-DD, --until includes that day) or time (2026-12-23T17:40:00Z).
                      Default: the 7 days up to now.
  --sample N          read the jobs of every Nth run of each workflow (by run id) and scale that workflow's totals;
                      a workflow with 10 or fewer runs is read in full. 1 = every run.
                      `auto`: after listing the runs, the smallest N (up to 20) whose job reads fit in the API calls
                      left above --reserve; the output states N and the estimated sampling error. None fits: exit 1.
  --steps             also report restore, build and test step time of the test jobs.
  --tree-reuse N      (mode) of the last N merge commits on master, how many have the tree a green PR run tested.
  --diff-share        (mode) share of PR CI runs in the window whose diff touches no .NET source, test or build file.
  --json [FILE]       JSON output (stdout when FILE is omitted).
  --markdown [FILE]   markdown output (stdout when FILE is omitted; the default when neither is given).
  --reserve N         keep this many API calls unused; sleep until the limit resets (--max-wait bounds the sleep).

A job's minutes are completed_at - started_at (wall clock, not rounded-up billed minutes). Skipped jobs, jobs that
never got a runner and jobs still running count nothing. Controls: scripts/ci/tests/test_runner_minutes.py.
"""
import argparse
import json
import math
import posixpath
import re
import subprocess
import sys
import threading
import time
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone

RUN_LIST_CAP = 1000  # a filtered run listing returns at most this many results
PAGE = 100
FULL_READ_RUNS = 10  # with --sample, a workflow with this many runs or fewer is read in full
MAX_AUTO_STRIDE = 20  # --sample auto fails rather than read fewer than 1 run in this many
AUTO_CALL_MARGIN = 1.05  # calls allowed per run read: a run with over 100 jobs needs a second page, and retries cost
COMPARE_FILE_CAP = 300  # the compare API lists at most this many changed files
DOTNET_PREFIXES = ("src/server/", "tests/")
DOTNET_FILES = ("Directory.Packages.props", "Directory.Build.props", "Spaarke.sln", "global.json")
SHARD_JOB_MARKER = "Full Unit Tests (Debug) / "


class GhError(Exception):
    """A failure to report in one line."""


class Gh:
    """`gh api` GET with retry, pacing on the rate-limit headers of its own responses.

    The headers are used, not `gh api rate_limit`: on 2026-12-23 that endpoint reported 49 calls used while the
    headers of real requests on the same token reported over 1,900.
    """

    IN_FLIGHT = 10  # calls kept above the reserve for requests other threads have already sent

    def __init__(self, reserve=1500, max_wait=3900, run=subprocess.run, sleep=time.sleep, clock=time.time):
        self.reserve, self.max_wait = reserve, max_wait
        self._run, self._sleep, self._clock = run, sleep, clock
        self._lock = threading.Lock()
        self._limit = self._remaining = self._reset = None
        self.calls = 0

    def _pace(self):
        with self._lock:
            if self._remaining is None:
                return  # nothing known yet, or the window has reset: the next response says
            if self.reserve + self.IN_FLIGHT >= self._limit:
                raise GhError(f"--reserve {self.reserve} is too high for this token's limit of {self._limit} an hour")
            if self._remaining > self.reserve + self.IN_FLIGHT:
                return
            wait = max(self._reset - self._clock(), 0) + 5
            if wait > self.max_wait:
                raise GhError(f"only {self._remaining} API calls left (reserve {self.reserve}); "
                              f"the limit resets in {int(wait)}s, more than --max-wait {self.max_wait}")
            print(f"rate limit: {self._remaining} left, sleeping {int(wait)}s", file=sys.stderr, flush=True)
            self._sleep(wait)
            self._remaining = None

    def spare(self):
        """Calls that can be made before one has to sleep; None when no response has carried the limit."""
        with self._lock:
            if self._remaining is None:
                return None
            return max(self._remaining - self.reserve - self.IN_FLIGHT, 0)

    def _send(self, path):
        """One request: (process, response body), with the rate-limit headers recorded."""
        try:
            p = self._run(["gh", "api", "--include", path], capture_output=True, text=True, encoding="utf8")
        except FileNotFoundError:
            raise GhError("the `gh` CLI is not on PATH") from None
        head, _, body = (p.stdout or "").partition("\n\n")
        headers = {k.strip().lower(): v.strip() for k, _, v in (line.partition(":") for line in head.splitlines())}
        with self._lock:
            self.calls += 1
            if "x-ratelimit-remaining" in headers:
                self._limit = int(headers["x-ratelimit-limit"])
                self._remaining = int(headers["x-ratelimit-remaining"])
                self._reset = int(headers["x-ratelimit-reset"])
        return p, body

    def get(self, path):
        for attempt in range(5):
            self._pace()
            p, body = self._send(path)
            if p.returncode == 0:
                try:
                    return json.loads(body)
                except ValueError:
                    raise GhError(f"GET {path.split('?')[0]} returned a body that is not JSON") from None
            err = p.stderr or ""
            check_auth(err)
            if re.search(r"rate limit", err, re.I):
                delay = 60
            elif re.search(r"HTTP 5\d\d|timeout|timed out|connection|EOF", err, re.I):
                delay = 2 ** (attempt + 1)
            else:
                break
            if attempt < 4:
                self._sleep(delay)
        raise GhError(f"GET {path.split('?')[0]} failed: {error_line(err)}")


def check_auth(stderr):
    if re.search(r"gh auth login|HTTP 401|Bad credentials", stderr or ""):
        raise GhError("gh is not authenticated: run `gh auth login` or set GH_TOKEN")


def error_line(stderr):
    lines = (stderr or "").strip().splitlines()
    return lines[0][:200] if lines else "no error text"


# ---- time ----------------------------------------------------------------------------------------------------------

def parse_time(text, end=False):
    """'2026-12-23' (end=True: the end of that day) or an ISO time; naive values are UTC."""
    if re.fullmatch(r"\d{4}-\d{2}-\d{2}", text):
        t = datetime.fromisoformat(text).replace(tzinfo=timezone.utc)
        return t + timedelta(days=1) if end else t
    t = datetime.fromisoformat(text.replace("Z", "+00:00"))
    return t if t.tzinfo else t.replace(tzinfo=timezone.utc)


def stamp(t):
    return t.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


# ---- listing -------------------------------------------------------------------------------------------------------

def paged(gh, path, key):
    """All items of a `{total_count, <key>: []}` listing."""
    items, page, sep = [], 1, "&" if "?" in path else "?"
    while True:
        data = gh.get(f"{path}{sep}per_page={PAGE}&page={page}")
        items += data[key]
        if not data[key] or len(items) >= data["total_count"]:
            return items
        page += 1


def _list_window(gh, base, lo, hi):
    """Runs created in [lo, hi), where lo..hi lies within one day. Splits a window that exceeds the listing cap."""
    whole_day = hi - lo == timedelta(days=1)
    created = lo.strftime("%Y-%m-%d") if whole_day else f"{stamp(lo)}..{stamp(hi - timedelta(seconds=1))}"
    path = f"{base}created={created}&per_page={PAGE}&page="
    first = gh.get(path + "1")
    total = first["total_count"]
    if total >= RUN_LIST_CAP:
        half = timedelta(seconds=int((hi - lo).total_seconds()) // 2)
        if half >= timedelta(seconds=1):
            return _list_window(gh, base, lo, lo + half) + _list_window(gh, base, lo + half, hi)
        print(f"warning: {total} runs in one second ({created}); some are not listed", file=sys.stderr)
    runs, page = list(first["workflow_runs"]), 1
    while len(runs) < min(total, RUN_LIST_CAP):
        page += 1
        batch = gh.get(path + str(page))["workflow_runs"]
        if not batch:
            break
        runs += batch
    return runs


def list_runs(gh, repo, since, until, workflow=None, event=None):
    """Runs created in [since, until), one day at a time (a listing stops at 1,000 results)."""
    base = f"repos/{repo}/actions/" + (f"workflows/{workflow}/runs?" if workflow else "runs?")
    if event:
        base += f"event={event}&"
    found = {}
    day = since.replace(hour=0, minute=0, second=0, microsecond=0)
    while day < until:
        for run in _list_window(gh, base, day, day + timedelta(days=1)):
            if since <= parse_time(run["created_at"]) < until:
                found[run["id"]] = run
        day += timedelta(days=1)
    return [found[i] for i in sorted(found)]


def run_jobs(gh, repo, run_id):
    """Every attempt's jobs of one run."""
    return paged(gh, f"repos/{repo}/actions/runs/{run_id}/jobs?filter=all", "jobs")


# ---- one job -------------------------------------------------------------------------------------------------------

def runner_class(job):
    """'hosted Linux', 'hosted Windows', 'self-hosted Linux', ... from the job's labels and runner group."""
    labels = [label.lower() for label in job.get("labels") or []]
    group = job.get("runner_group_name") or ""
    hosted_label = any(label.startswith(("ubuntu-", "windows-", "macos-")) for label in labels)
    self_hosted = "self-hosted" in labels or group not in ("", "GitHub Actions") or not hosted_label
    if any(label.startswith("windows") for label in labels):
        system = "Windows"
    elif any(label.startswith("macos") for label in labels):
        system = "macOS"
    else:
        system = "Linux"
    return f"{'self-hosted' if self_hosted else 'hosted'} {system}"


def job_record(run, job):
    """The measured facts of one executed job, or None when it used no runner time (or has not finished)."""
    if job.get("conclusion") == "skipped":
        return None
    if not job.get("started_at") or not job.get("completed_at"):
        return None
    if not job.get("runner_id") and not job.get("steps"):
        return None  # cancelled while queued: GitHub still gives it a duration
    started, completed = parse_time(job["started_at"]), parse_time(job["completed_at"])
    queued = None
    if job.get("created_at"):
        queued = max((started - parse_time(job["created_at"])).total_seconds(), 0)
    return {
        "run_id": run["id"],
        "workflow": posixpath.basename((run.get("path") or "unknown").split("@")[0]),
        "job": job["name"],
        "trigger": run.get("event") or "unknown",
        "run_conclusion": run.get("conclusion") or "not finished",
        "conclusion": job.get("conclusion"),
        "runner": runner_class(job),
        "day": parse_time(run["created_at"]).strftime("%Y-%m-%d"),
        "started": started,
        "completed": completed,
        "minutes": max((completed - started).total_seconds(), 0) / 60,
        "queue_seconds": queued,
        "steps": job.get("steps") or [],
    }


def run_records(run, jobs):
    """Records of one run. A re-run lists the jobs it did not repeat again with the same times: counted once."""
    seen, out = set(), []
    for job in jobs:
        key = (job["name"], job.get("started_at"), job.get("completed_at"), job.get("runner_id"))
        record = job_record(run, job)
        if record and key not in seen:
            seen.add(key)
            out.append(record)
    return out


# ---- aggregation ---------------------------------------------------------------------------------------------------

def percentile(values, p):
    """Nearest-rank percentile; None for no values."""
    if not values:
        return None
    ordered = sorted(values)
    return ordered[max(math.ceil(p / 100 * len(ordered)) - 1, 0)]


def grouped(records, keys):
    """Rows of scaled minutes and job counts per distinct value of `keys`, largest first."""
    acc = defaultdict(lambda: [0.0, 0])
    for r in records:
        entry = acc[tuple(r[k] for k in keys)]
        weight = r.get("weight", 1)
        entry[0] += r["minutes"] * weight
        entry[1] += weight
    rows = []
    for key, (minutes, jobs) in acc.items():
        row = dict(zip(keys, key))
        row.update(minutes=round(minutes, 1), jobs=round(jobs), avg=round(minutes / jobs, 2))
        rows.append(row)
    return sorted(rows, key=lambda x: (-x["minutes"], [str(x[k]) for k in keys]))


def hour_minutes(records):
    """Minutes actually run in each clock hour (UTC): a job is split at the hour boundaries it crosses."""
    acc = defaultdict(float)
    for r in records:
        at = r["started"]
        while at < r["completed"]:
            edge = min(at.replace(minute=0, second=0, microsecond=0) + timedelta(hours=1), r["completed"])
            acc[at.strftime("%Y-%m-%dT%H")] += (edge - at).total_seconds() / 60 * r.get("weight", 1)
            at = edge
    return {hour: round(acc[hour], 1) for hour in sorted(acc)}


def aggregate(records, window_days):
    """Sums count each record `weight` times (sampling); queue percentiles are over the jobs read."""
    hours = hour_minutes(records)
    active = list(hours.values())
    of_day = defaultdict(float)
    for hour, minutes in hours.items():
        of_day[hour[-2:]] += minutes
    queue = [r["queue_seconds"] for r in records if r["queue_seconds"] is not None]
    return {
        "totals": {"minutes": round(sum(r["minutes"] * r.get("weight", 1) for r in records), 1),
                   "jobs": round(sum(r.get("weight", 1) for r in records))},
        "by_workflow": grouped(records, ["workflow"]),
        "by_job": grouped(records, ["workflow", "job"]),
        "by_trigger": grouped(records, ["trigger"]),
        "by_workflow_trigger": grouped(records, ["workflow", "trigger"]),
        "by_runner": grouped(records, ["runner"]),
        "by_run_conclusion": grouped(records, ["run_conclusion"]),
        "by_day": {row["day"]: row["minutes"]
                   for row in sorted(grouped(records, ["day"]), key=lambda x: x["day"])},
        "by_hour": hours,
        "hour_percentiles": {name: percentile(active, p)
                             for name, p in (("median", 50), ("p75", 75), ("p90", 90), ("p95", 95), ("max", 100))},
        "active_hours": len(active),
        "avg_concurrent_by_hour_of_day": {h: round(of_day[h] / 60 / max(window_days, 1), 1) for h in sorted(of_day)},
        "queue_seconds": {"jobs_sampled": len(queue), "median": percentile(queue, 50),
                          "p90": percentile(queue, 90), "p99": percentile(queue, 99)},
    }


# ---- steps ---------------------------------------------------------------------------------------------------------

def step_kind(name):
    """'restore', 'build', 'restore+build', 'test' or None, from a step's name."""
    n = name.lower()
    if re.match(r"(setup|set up|cache|upload|download|post|report|classify|install|checkout|assert|git|resolve|derive|raise)\b", n):
        return None
    if "verdict" in n:
        return None
    if re.match(r"restore (\+|and) build\b", n):
        return "restore+build"
    if n.startswith("restore"):
        return "restore"
    if n.startswith("build"):
        return "build"
    if re.match(r"retry .*failures", n) or re.search(r"\b(tests?|suites?|smoke|jest|invariants|(eval|fidelity) gate)\b", n):
        return "test"
    return None


def timed_steps(record):
    """[(step name, kind, minutes)] for the restore, build and test steps that ran."""
    out = []
    for s in record["steps"]:
        kind = step_kind(s["name"])
        if not kind or s.get("conclusion") == "skipped" or not s.get("started_at") or not s.get("completed_at"):
            continue
        seconds = (parse_time(s["completed_at"]) - parse_time(s["started_at"])).total_seconds()
        out.append((s["name"], kind, max(seconds, 0) / 60))
    return out


def steps_report(records):
    """Restore, build and test time of the jobs that have a test step.

    Totals cover every executed job; the per-execution median and average cover successful jobs only, because a
    cancelled or failed job stops part way through a step.
    """
    per_job = defaultdict(lambda: {"runs": 0, "total": defaultdict(float), "ok": defaultdict(list)})
    by_name = defaultdict(lambda: [0.0, 0])
    for r in records:
        steps = timed_steps(r)
        if not any(kind == "test" for _, kind, _ in steps):
            continue
        entry = per_job[(r["workflow"], r["job"])]
        sums, weight = defaultdict(float), r.get("weight", 1)
        for name, kind, minutes in steps:
            sums[kind] += minutes
            by_name[(name, kind)][0] += minutes * weight
            by_name[(name, kind)][1] += weight
        for kind, minutes in sums.items():
            entry["total"][kind] += minutes * weight
        if r["conclusion"] == "success":
            entry["runs"] += 1
            for kind, minutes in sums.items():
                entry["ok"][kind].append(minutes)
    jobs = []
    for (workflow, job), entry in per_job.items():
        kinds = {}
        for kind, total in entry["total"].items():
            ok = entry["ok"].get(kind, [])
            kinds[kind] = {"total_minutes": round(total, 1),
                           "avg": round(sum(ok) / len(ok), 2) if ok else None,
                           "median": round(percentile(ok, 50), 2) if ok else None,
                           "p90": round(percentile(ok, 90), 2) if ok else None}
        jobs.append({"workflow": workflow, "job": job, "successful_runs_read": entry["runs"], "kinds": kinds})
    jobs.sort(key=lambda j: -sum(k["total_minutes"] for k in j["kinds"].values()))
    names = [{"step": name, "kind": kind, "executions": round(count),
              "total_minutes": round(total, 1), "avg": round(total / count, 2)}
             for (name, kind), (total, count) in by_name.items()]
    names.sort(key=lambda x: (-x["total_minutes"], x["step"]))
    return {"jobs": jobs, "by_step_name": names}


# ---- the minutes report --------------------------------------------------------------------------------------------

def sample_runs(runs, sample):
    """[(run, weight)]: every Nth run of each workflow by id, weighted by that workflow's runs / runs taken.

    Per workflow, because one push starts several workflows in a fixed order: a stride over all runs can lock on to
    that order and miss a whole workflow.
    """
    by_workflow = defaultdict(list)
    for run in runs:
        by_workflow[(run.get("path") or "").split("@")[0]].append(run)
    out = []
    for group in by_workflow.values():
        taken = group if len(group) <= FULL_READ_RUNS else group[::sample]
        out += [(run, len(group) / len(taken)) for run in taken]
    return sorted(out, key=lambda x: x[0]["id"])


def auto_stride(gh, runs):
    """The smallest stride whose job reads fit in the calls left above the reserve (1 when there is no limit)."""
    spare = gh.spare()
    if spare is None:
        return 1
    for stride in range(1, MAX_AUTO_STRIDE + 1):
        needed = math.ceil(len(sample_runs(runs, stride)) * AUTO_CALL_MARGIN)
        if needed <= spare:
            return stride
    raise GhError(f"--sample auto: reading 1 run in {MAX_AUTO_STRIDE} still needs about {needed} API calls and only "
                  f"{spare} are left above --reserve {gh.reserve}; nothing was computed")


def sampling_error(reads):
    """95% sampling error of the scaled total, in minutes, from [(workflow, weight, minutes of one run read)].

    Stratified by workflow, each stratum treated as a simple random sample. A stratum with one run read has no spread
    to measure: its standard deviation is taken to be that run's minutes.
    """
    strata = defaultdict(list)
    for workflow, weight, minutes in reads:
        strata[(workflow, weight)].append(minutes)
    variance = 0.0
    for (_, weight), values in strata.items():
        n, mean = len(values), sum(values) / len(values)
        spread = sum((v - mean) ** 2 for v in values) / (n - 1) if n > 1 else mean ** 2
        variance += (weight * n) ** 2 * (1 - 1 / weight) * spread / n
    return 1.96 * math.sqrt(variance)


def collect(gh, repo, since, until, sample=1, with_steps=False, workers=4):
    runs = list_runs(gh, repo, since, until)
    auto = sample == "auto"
    if auto:
        sample = auto_stride(gh, runs)
        print(f"--sample auto: stride {sample}", file=sys.stderr, flush=True)
    sampled = sample_runs(runs, sample)
    print(f"{len(runs)} runs listed, reading the jobs of {len(sampled)}", file=sys.stderr, flush=True)
    records, reads = [], []
    with ThreadPoolExecutor(max_workers=workers) as pool:
        for (run, weight), jobs in zip(sampled, pool.map(lambda x: run_jobs(gh, repo, x[0]["id"]), sampled)):
            found = run_records(run, jobs)
            records += [dict(record, weight=weight) for record in found]
            reads.append(((run.get("path") or "").split("@")[0], weight, sum(r["minutes"] for r in found)))
    report = {"since": stamp(since), "until": stamp(until), "sample": sample,
              "runs_listed": len(runs), "runs_read": len(sampled),
              "runs_not_finished": sum(1 for r in runs if r.get("status") != "completed")}
    report.update(aggregate(records, (until - since).total_seconds() / 86400))
    if auto:
        error, total = sampling_error(reads), report["totals"]["minutes"]
        report.update(sample_mode="auto", error_95_minutes=round(error, 1),
                      error_95_pct=round(error / total * 100, 1) if total else None)
    if with_steps:
        report["steps"] = steps_report(records)
    return report


def table(header, rows):
    out = ["| " + " | ".join(header) + " |", "|" + "|".join("---" for _ in header) + "|"]
    out += ["| " + " | ".join(str(c).replace("|", "\\|") for c in row) + " |" for row in rows]
    return out + [""]


def num(value, digits=0):
    return "-" if value is None else f"{value:,.{digits}f}"


def minutes_markdown(r, top=15):
    total = r["totals"]["minutes"]

    def share(minutes):
        return f"{minutes / total * 100:.1f}%" if total else "-"

    sampled = ("every run read" if r["sample"] == 1
               else f"**sampled**: jobs of {r['runs_read']} of {r['runs_listed']} runs read (every {r['sample']}th run of "
                    f"each workflow) and scaled per workflow, so figures are estimates")
    if r.get("sample_mode") == "auto":
        pct = "" if r["error_95_pct"] is None else f" ({r['error_95_pct']}%)"
        sampled += (f". Stride {r['sample']} was chosen automatically to fit the API rate limit; estimated sampling "
                    f"error of the total (95% confidence): ±{num(r['error_95_minutes'])} minutes{pct}"
                    + ("" if r["sample"] == 1 else ", and more for single workflows and jobs"))
    q = r["queue_seconds"]
    md = ["## Runner minutes", "",
          f"{r['since']} to {r['until']}, by run creation time; {r['runs_listed']} runs, {sampled}"
          f" ({r['runs_not_finished']} not finished at read time).", "",
          f"**Total: {num(total)} minutes, {num(r['totals']['jobs'])} jobs.** Queue time median {num(q['median'])}s, "
          f"p90 {num(q['p90'])}s, p99 {num(q['p99'])}s.", "",
          "### By runner", ""]
    md += table(["Runner", "Minutes", "Share", "Jobs"],
                [[x["runner"], num(x["minutes"]), share(x["minutes"]), num(x["jobs"])] for x in r["by_runner"]])
    md += ["### By trigger", ""]
    md += table(["Trigger", "Minutes", "Share"],
                [[x["trigger"], num(x["minutes"]), share(x["minutes"])] for x in r["by_trigger"]])
    md += ["### By run conclusion", ""]
    md += table(["Run conclusion", "Minutes", "Share"],
                [[x["run_conclusion"], num(x["minutes"]), share(x["minutes"])] for x in r["by_run_conclusion"]])
    md += ["### By workflow", ""]
    md += table(["Workflow", "Minutes", "Share", "Jobs", "Avg min"],
                [[x["workflow"], num(x["minutes"]), share(x["minutes"]), num(x["jobs"]), num(x["avg"], 1)]
                 for x in r["by_workflow"]])
    md += [f"### Largest {top} jobs", ""]
    md += table(["Workflow", "Job", "Minutes", "Jobs", "Avg min"],
                [[x["workflow"], x["job"], num(x["minutes"]), num(x["jobs"]), num(x["avg"], 1)]
                 for x in r["by_job"][:top]])
    md += ["### By day (run creation date, UTC)", ""]
    md += table(["Day", "Minutes"], [[day, num(m)] for day, m in r["by_day"].items()])
    md += ["### By hour (minutes actually run in the clock hour, UTC)", ""]
    p = r["hour_percentiles"]
    md += [f"{r['active_hours']} hours had jobs. Average concurrent jobs (minutes / 60): "
           + ", ".join(f"{k} {num(v / 60, 1)}" for k, v in p.items() if v is not None) + ".", ""]
    busiest = sorted(r["by_hour"].items(), key=lambda x: -x[1])[:5]
    md += table(["Busiest hours", "Minutes", "Avg concurrent"], [[h, num(m), num(m / 60, 1)] for h, m in busiest])
    if "steps" in r:
        md += steps_markdown(r["steps"])
    return "\n".join(md)


def steps_markdown(steps):
    def cell(job, kind):
        k = job["kinds"].get(kind)
        return "-" if not k else f"{num(k['median'], 1)} / {num(k['avg'], 1)}"

    md = ["### Step time in test jobs (minutes per successful job: median / average)", ""]
    md += table(["Workflow", "Job", "Runs read", "Restore", "Build", "Restore + build", "Test"],
                [[j["workflow"], j["job"], j["successful_runs_read"], cell(j, "restore"), cell(j, "build"),
                  cell(j, "restore+build"), cell(j, "test")] for j in steps["jobs"]])
    md += ["### Step time by step name (all executed test jobs)", ""]
    md += table(["Step", "Kind", "Executions", "Minutes", "Avg min"],
                [[s["step"], s["kind"], num(s["executions"]), num(s["total_minutes"]), num(s["avg"], 1)]
                 for s in steps["by_step_name"]])
    return md


# ---- tree reuse (cut C6) -------------------------------------------------------------------------------------------

def commit_facts(c):
    """From a `commits` list entry."""
    return {"tree": c["commit"]["tree"]["sha"], "date": parse_time(c["commit"]["committer"]["date"]),
            "parents": [p["sha"] for p in c["parents"]]}


def first_parent_merges(gh, repo, count, branch):
    """(merge shas newest first, commit facts by sha, single-parent commits passed) walking first parents."""
    known, pages = {}, [0]

    def load_page():
        pages[0] += 1
        batch = gh.get(f"repos/{repo}/commits?sha={branch}&per_page={PAGE}&page={pages[0]}")
        for c in batch:
            known[c["sha"]] = commit_facts(c)
        return batch

    def facts(sha):
        if sha not in known:
            known[sha] = commit_facts(gh.get(f"repos/{repo}/commits/{sha}"))
        return known[sha]

    batch = load_page()
    sha = batch[0]["sha"] if batch else None
    merges, singles = [], 0
    while sha and len(merges) < count:
        while sha not in known and batch:
            batch = load_page()
        commit = facts(sha)
        if len(commit["parents"]) >= 2:
            merges.append(sha)
            for parent in commit["parents"][:2]:
                while parent not in known and batch:
                    batch = load_page()
                facts(parent)
        else:
            singles += 1
        sha = commit["parents"][0] if commit["parents"] else None
    return merges, known, singles


def tree_reuse(gh, repo, count, branch="master", workflow="ci-router.yml", workers=4):
    """How often the merge commit's tree was already tested by the merged head's last successful PR run.

    same_tree      the merge commit's tree equals that head's tree (the branch contained master).
    base_unmoved   that run was created after the previous master commit, so it tested head merged into the same
                   master the merge used, i.e. the same tree (design cut C6's condition).
    """
    merges, known, singles = first_parent_merges(gh, repo, count, branch)

    def judge(sha):
        base, head = known[sha]["parents"][:2]
        data = gh.get(f"repos/{repo}/actions/workflows/{workflow}/runs"
                      f"?head_sha={head}&event=pull_request&status=success&per_page={PAGE}")
        created = [parse_time(r["created_at"]) for r in data["workflow_runs"]]
        if not created:
            return {"green_run": False, "same_tree": False, "base_unmoved": False}
        return {"green_run": True, "same_tree": known[sha]["tree"] == known[head]["tree"],
                "base_unmoved": max(created) > known[base]["date"]}

    with ThreadPoolExecutor(max_workers=workers) as pool:
        results = list(pool.map(judge, merges))

    def pct(n):
        return round(n / len(results) * 100, 1) if results else None

    same = sum(r["same_tree"] for r in results)
    unmoved = sum(r["base_unmoved"] for r in results)
    either = sum(r["same_tree"] or r["base_unmoved"] for r in results)
    return {"branch": branch, "merges": len(results),
            "newest": stamp(known[merges[0]]["date"]) if merges else None,
            "oldest": stamp(known[merges[-1]]["date"]) if merges else None,
            "single_parent_commits_in_span": singles,
            "no_successful_run_on_merged_head": sum(not r["green_run"] for r in results),
            "same_tree_as_head": same, "same_tree_as_head_pct": pct(same),
            "base_unmoved_since_run": unmoved, "base_unmoved_since_run_pct": pct(unmoved),
            "either": either, "either_pct": pct(either)}


def tree_reuse_markdown(r):
    md = ["## Tree reuse", "",
          f"Last {r['merges']} merge commits on {r['branch']} ({r['oldest']} to {r['newest']}; "
          f"{r['single_parent_commits_in_span']} other first-parent commits in that span).", ""]
    md += table(["Measure", "Merges", "Share"], [
        ["Same tree as the head of the last successful PR run", r["same_tree_as_head"],
         f"{r['same_tree_as_head_pct']}%"],
        ["Master unmoved since that run was created", r["base_unmoved_since_run"],
         f"{r['base_unmoved_since_run_pct']}%"],
        ["Either", r["either"], f"{r['either_pct']}%"],
        ["No successful PR run on the merged head", r["no_successful_run_on_merged_head"], "-"],
    ])
    return "\n".join(md)


# ---- diff share (cut C7) -------------------------------------------------------------------------------------------

def touches_dotnet(paths):
    return any(p.startswith(DOTNET_PREFIXES) or posixpath.basename(p) in DOTNET_FILES for p in paths)


def classify_diff(files):
    """'dotnet', 'other', or 'unknown' from the compare API's file list (None: no list)."""
    if not files:
        return "unknown"
    paths = [p for f in files for p in (f["filename"], f.get("previous_filename")) if p]
    if touches_dotnet(paths):
        return "dotnet"
    return "unknown" if len(files) >= COMPARE_FILE_CAP else "other"


def head_diff(gh, repo, head):
    """Classification of the PR diff at `head`: the PR's base commit ... head."""
    try:
        pulls = gh.get(f"repos/{repo}/commits/{head}/pulls?per_page=10")
        if not pulls:
            return "unknown"
        base = pulls[0]["base"]["sha"]
        return classify_diff(gh.get(f"repos/{repo}/compare/{base}...{head}?per_page=1").get("files"))
    except GhError as e:
        if "HTTP 404" not in str(e) and "HTTP 422" not in str(e):
            raise
        return "unknown"  # the commit is gone (force-push, deleted branch)


def diff_share(gh, repo, since, until, sample=1, workflow="ci-router.yml", workers=4):
    runs = list_runs(gh, repo, since, until, workflow=workflow, event="pull_request")[::sample]
    heads = sorted({r["head_sha"] for r in runs})
    print(f"{len(runs)} PR runs on {len(heads)} head commits", file=sys.stderr, flush=True)

    def ran_shards(run):
        return any(SHARD_JOB_MARKER in j["name"] and j.get("conclusion") != "skipped"
                   for j in run_jobs(gh, repo, run["id"]))

    with ThreadPoolExecutor(max_workers=workers) as pool:
        kinds = dict(zip(heads, pool.map(lambda h: head_diff(gh, repo, h), heads)))
        shards = list(pool.map(ran_shards, runs))

    def summary(selected):
        counts = {k: sum(1 for r in selected if kinds[r["head_sha"]] == k) for k in ("other", "dotnet", "unknown")}
        counts["runs"] = len(selected)
        counts["other_pct"] = round(counts["other"] / len(selected) * 100, 1) if selected else None
        return counts

    return {"since": stamp(since), "until": stamp(until), "sample": sample,
            "all_pr_runs": summary(runs),
            "runs_that_ran_unit_shards": summary([r for r, ran in zip(runs, shards) if ran])}


def diff_share_markdown(r):
    md = ["## Diff share", "",
          f"PR CI runs {r['since']} to {r['until']}" + (f", every {r['sample']}th run" if r["sample"] > 1 else "")
          + ". \"No .NET file\": nothing under " + ", ".join(f"`{p}`" for p in DOTNET_PREFIXES)
          + " and none of " + ", ".join(f"`{p}`" for p in DOTNET_FILES) + ".", ""]
    md += table(["Runs", "Count", "No .NET file", "Share", ".NET file", "Unknown"],
                [[name, r[key]["runs"], r[key]["other"], f"{r[key]['other_pct']}%", r[key]["dotnet"],
                  r[key]["unknown"]]
                 for name, key in (("All PR CI runs", "all_pr_runs"),
                                   ("Runs that ran the unit-test shards", "runs_that_ran_unit_shards"))])
    return "\n".join(md)


# ---- command line --------------------------------------------------------------------------------------------------

def stride_arg(text):
    if text == "auto":
        return text
    if not text.isdigit() or int(text) < 1:
        raise argparse.ArgumentTypeError("--sample must be 'auto' or a whole number, 1 or more")
    return int(text)


def parse_args(argv):
    ap = argparse.ArgumentParser(description="GitHub Actions runner-minutes by workflow and job (read-only).")
    ap.add_argument("--since")
    ap.add_argument("--until")
    ap.add_argument("--sample", type=stride_arg, default=1, metavar="N|auto")
    ap.add_argument("--steps", action="store_true")
    mode = ap.add_mutually_exclusive_group()
    mode.add_argument("--tree-reuse", type=int, metavar="N")
    mode.add_argument("--diff-share", action="store_true")
    ap.add_argument("--json", nargs="?", const="-", metavar="FILE")
    ap.add_argument("--markdown", nargs="?", const="-", metavar="FILE")
    ap.add_argument("--repo", default="{owner}/{repo}", help="default: the repository gh resolves here")
    ap.add_argument("--reserve", type=int, default=1500)
    ap.add_argument("--max-wait", type=int, default=3900, help="longest sleep for the rate limit, seconds")
    ap.add_argument("--workers", type=int, default=4)
    args = ap.parse_args(argv)
    if args.workers < 1:
        ap.error("--workers must be 1 or more")
    if args.sample == "auto" and (args.diff_share or args.tree_reuse is not None):
        ap.error("--sample auto applies to the minutes report only")
    return args


def emit(target, text):
    if target == "-":
        print(text)
    else:
        with open(target, "w", encoding="utf8", newline="\n") as f:
            f.write(text + "\n")


def main(argv=None, gh=None):
    args = parse_args(argv)
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8")
    try:
        until = parse_time(args.until, end=True) if args.until else datetime.now(timezone.utc)
        since = parse_time(args.since) if args.since else until - timedelta(days=7)
    except ValueError as e:
        print(f"runner-minutes: bad --since/--until: {e}", file=sys.stderr)
        return 2
    gh = gh or Gh(reserve=args.reserve, max_wait=args.max_wait)
    try:
        if args.tree_reuse:
            report, render = tree_reuse(gh, args.repo, args.tree_reuse, workers=args.workers), tree_reuse_markdown
        elif args.diff_share:
            report = diff_share(gh, args.repo, since, until, sample=args.sample, workers=args.workers)
            render = diff_share_markdown
        else:
            report = collect(gh, args.repo, since, until, sample=args.sample, with_steps=args.steps,
                             workers=args.workers)
            render = minutes_markdown
    except GhError as e:
        print(f"runner-minutes: {e}", file=sys.stderr)
        return 1
    if args.json:
        emit(args.json, json.dumps(report, indent=1))
    if args.markdown or not args.json:
        emit(args.markdown or "-", render(report))
    print(f"{getattr(gh, 'calls', 0)} API calls", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
