#!/usr/bin/env python3
"""Compare benchmark results with hosted runners and simulate the queue (ci-self-hosting-r1 task 032).

    python3 analyze_benchmark.py results.jsonl [--hosted hosted-medians.json] [--arrivals arrivals.csv] [--cache warm|cold]

results.jsonl   from benchmark.sh. Used per line: command, parallel, cache, status, wall_s (measured steps), job_wall_s
                (with checkout and hooks), started, finished, tests, failed_tests, notes.
--hosted        {"commands": {"<command>": {"minutes": 18.1}}}; minutes = median of the same steps on hosted runners.
                Optional per command: "approximate": true; and, from a hosted run OF THE BENCHMARKED COMMIT,
                "tests": {"passed": 1, "failed": 0, "skipped": 0} and "failed_tests": ["name"].
--arrivals      CSV with the header `arrived,command,minutes`: when a job was created (ISO time or seconds), which command
                it ran, and its hosted minutes. A command that was benchmarked uses the measured time; any other job
                needs `minutes`. For the wall time of one pull request, give the jobs of one pull request.

Queue model: one queue, first come first served; a job holds one heavy slot. With S slots on a VM every job takes the time
measured at the lowest benchmarked parallelism that is at least S. That is the time under full load, so a quiet hour is
estimated too slow. A job that was never tried at S or more takes the time of its highest parallelism, which is optimistic:
the line is marked `*`. A job that was tried above the last parallelism with a usable time, and gave none there, has no
time: the line says so and gives no queue time. Job dependencies are not modelled.
"""
import argparse
import csv
import heapq
import json
import math
import statistics
from datetime import datetime, timezone
from pathlib import Path

SHARD = "shard-"


def usable(row):
    """The time of a run counts when all its steps ran to the end; failed tests do not shorten it, a crash can."""
    return row["status"] == "passed" or (row["status"] == "failed" and bool(row["failed_tests"]) and not row["notes"])


def by_parallel(rows, cache):
    """{command: {parallel: row}} of the usable runs of one kind of pass."""
    result = {}
    for row in rows:
        if row["cache"] == cache and usable(row):
            result.setdefault(row["command"], {})[row["parallel"]] = row
    return result


def without_time(rows, cache):
    """{command: highest parallelism at which a run of this kind of pass gave no usable time}."""
    result = {}
    for row in rows:
        if row["cache"] == cache and not usable(row):
            result[row["command"]] = max(row["parallel"], result.get(row["command"], 0))
    return result


def load_seen(row, rows):
    """Average number of benchmark runs at work during this run, itself included. Low when it ran at the end of a pass."""
    total = sum(max(0, min(row["finished"], other["finished"]) - max(row["started"], other["started"]))
                for other in rows if (other["parallel"], other["cache"]) == (row["parallel"], row["cache"]))
    return total / (row["finished"] - row["started"])


def highest_parallel(measured, hosted):
    """Highest benchmarked parallelism up to which every shard is faster than hosted, or None. A shard without a usable
    time counts as slower, and so does everything above a parallelism that is not good enough."""
    shards = [name for name in hosted if name.startswith(SHARD)]
    best = None
    for parallel in sorted({p for runs in measured.values() for p in runs}):
        if not shards or not all(parallel in measured.get(name, {}) and
                   measured[name][parallel]["wall_s"] < hosted[name]["minutes"] * 60 for name in shards):
            break
        best = parallel
    return best


def differing_tests(rows, hosted):
    """[(command, test, [passes where it failed])] for tests that failed here and not hosted, plus count differences."""
    failed, lines = {}, []
    for row in rows:
        known = hosted.get(row["command"], {})
        where = f"{row['parallel']} {row['cache']}"
        for test in set(row["failed_tests"]) - set(known.get("failed_tests", [])):
            failed.setdefault((row["command"], test), []).append(where)
        for test in set(known.get("failed_tests", [])) - set(row["failed_tests"]) if usable(row) else ():
            failed.setdefault((row["command"], f"{test} [failed hosted, not here]"), []).append(where)
        if known.get("tests") and row.get("tests") and known["tests"] != row["tests"]:
            lines.append((row["command"], f"counts {row['tests']}, hosted {known['tests']}", [where]))
    return [(command, test, where) for (command, test), where in sorted(failed.items())] + lines


# ---- queue ---------------------------------------------------------------------------------------------------------

def percentile(values, share):
    """Nearest rank: the smallest value that at least this share of the values does not exceed."""
    ordered = sorted(values)
    return ordered[max(0, math.ceil(share * len(ordered)) - 1)]


def seconds(text):
    try:
        return float(text)
    except ValueError:
        time = datetime.fromisoformat(text.replace("Z", "+00:00"))
        return (time if time.tzinfo else time.replace(tzinfo=timezone.utc)).timestamp()


def job_seconds(command, minutes, measured, failed, slots):
    """(seconds a job holds its slot on a VM with this many slots, whether that time is from a lower load). The seconds are
    None when the benchmark tried the command under more load than its last usable time, and got no time there."""
    runs = measured.get(command, {})
    enough = [p for p in runs if p >= slots]
    if enough:
        return runs[min(enough)]["job_wall_s"], False
    if failed.get(command, 0) > max(runs, default=0):
        return None, False
    if runs:
        return runs[max(runs)]["job_wall_s"], True
    if minutes in (None, ""):
        raise SystemExit(f"{command} was not benchmarked and its arrival has no minutes")
    return float(minutes) * 60, False


def simulate(jobs, slots):
    """jobs: [(arrival, duration)] in seconds. Returns ([queue time per job, in order of arrival], time of the last finish)."""
    free, waits, last = [-math.inf] * slots, [], -math.inf
    for arrival, duration in sorted(jobs, key=lambda job: job[0]):
        start = max(arrival, heapq.heappop(free))
        heapq.heappush(free, start + duration)
        waits.append(start - arrival)
        last = max(last, start + duration)
    return waits, last


def hour_at(jobs, share):
    """The clock hour at this rank when the hours with arrivals are ordered by the work (job-seconds) that arrives."""
    work = {}
    for arrival, duration in jobs:
        hour = int(arrival // 3600)
        work[hour] = work.get(hour, 0) + duration
    return percentile([(amount, hour) for hour, amount in work.items()], share)[1]


def queue_table(arrivals, measured, failed):
    """One line per number of slots and VMs: queue time in the 90th-percentile hour, the busiest hour and overall."""
    lines = ["| VMs | Slots each | p90 hour, median / p90 | busiest hour, median / p90 | all, median / p90 | first arrival to last finish |",
             "|---|---|---|---|---|---|"]
    for machines in (1, 2):
        for slots in range(4, 13):
            times = [(arrived, command, *job_seconds(command, minutes, measured, failed, slots)) for arrived, command, minutes in arrivals]
            missing = sorted({command for _, command, duration, _ in times if duration is None})
            if missing:
                lines.append(f"| {machines} | {slots} | no result: no usable time under this load for {', '.join(missing)} | - | - | - |")
                continue
            jobs = sorted((arrived, duration) for arrived, _, duration, _ in times)
            waits, last = simulate(jobs, slots * machines)
            cells = []
            for share in (0.9, 1, None):
                hour = None if share is None else hour_at(jobs, share)
                chosen = [w for (arrived, _), w in zip(jobs, waits) if hour is None or int(arrived // 3600) == hour]
                cells.append(f"{statistics.median(chosen) / 60:.1f} / {percentile(chosen, 0.9) / 60:.1f}")
            lines.append(f"| {machines} | {slots}{'*' if any(lower for *_, lower in times) else ''} | {' | '.join(cells)} | {(last - jobs[0][0]) / 60:.0f} |")
    return lines


# ---- report --------------------------------------------------------------------------------------------------------

def report(rows, hosted, arrivals=None, cache="warm"):
    measured = by_parallel(rows, cache)
    parallels = sorted({p for runs in measured.values() for p in runs})
    lines = [f"## Minutes, {cache} caches", "", "In brackets: speed-up over hosted, and the average number of runs at work when it is "
             "under 3/4 of the column's (the time is then too good). `~`: approximate hosted value.", "",
             "| Command | Hosted | " + " | ".join(str(p) for p in parallels) + " |", "|---" * (len(parallels) + 2) + "|"]
    for name in dict.fromkeys([*hosted, *(row["command"] for row in rows)]):
        known = hosted.get(name, {})
        cells = []
        for parallel in parallels:
            row = measured.get(name, {}).get(parallel)
            if row is None:
                cells.append("no usable time" if any((r["command"], r["parallel"], r["cache"]) == (name, parallel, cache) for r in rows) else "-")
                continue
            notes = [f"{known['minutes'] * 60 / row['wall_s']:.1f}x"] if known else []
            load = load_seen(row, rows)
            if load < parallel * 0.75:
                notes.append(f"load {load:.1f}")
            cells.append(f"{row['wall_s'] / 60:.1f}" + (f" ({', '.join(notes)})" if notes else ""))
        lines.append(f"| {name} | {'~' if known.get('approximate') else ''}{known.get('minutes', '?')} | " + " | ".join(cells) + " |")
    lines += ["", f"Highest parallelism at which every shard is faster than hosted: "
                  f"**{highest_parallel(measured, hosted) or 'none of those measured'}**", "", "## Tests that differ from hosted", ""]
    lines += [f"- {command}: {test} ({', '.join(where)})" for command, test, where in differing_tests(rows, hosted)] or ["None."]
    if not any("tests" in known for known in hosted.values()):
        lines.append("\nTest counts were not compared: the hosted file has none.")
    if arrivals:
        lines += ["", f"## Queue time in minutes, {len(arrivals)} jobs", "", *queue_table(arrivals, measured, without_time(rows, cache))]
    return "\n".join(lines)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("results")
    parser.add_argument("--hosted", default=str(Path(__file__).with_name("hosted-medians.json")))
    parser.add_argument("--arrivals")
    parser.add_argument("--cache", choices=("warm", "cold"), default="warm")
    args = parser.parse_args(argv)
    rows = [json.loads(line) for line in Path(args.results).read_text(encoding="utf-8").splitlines() if line.strip()]
    hosted = json.loads(Path(args.hosted).read_text(encoding="utf-8"))["commands"]
    arrivals = None
    if args.arrivals:
        with open(args.arrivals, newline="", encoding="utf-8-sig") as file:
            arrivals = [(seconds(r["arrived"]), r["command"], r.get("minutes")) for r in csv.DictReader(file)]
    print(report(rows, hosted, arrivals, args.cache))


if __name__ == "__main__":
    main()
