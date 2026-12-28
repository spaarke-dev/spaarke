#!/usr/bin/env python3
"""Helper of benchmark.sh (ci-self-hosting-r1 task 032). Not for direct use.

  passes    which commands run in which pass, and the estimated duration
  plan      read the measured commands from the workflow files; fails when one cannot be found
  job       one run, as the slot user inside its own systemd unit: hook, checkout, workflow steps, hook. The result goes
            to standard output, everything the steps print to standard error
  sample    machine load, free memory and free disk every few seconds, until stopped
  record    add one run to results.jsonl and failed-tests.jsonl
  summary   the table

`plan` needs PyYAML (cloud-init depends on it, so every Azure Ubuntu VM has it); the rest is standard library.
"""
import argparse
import glob
import heapq
import json
import os
import re
import shutil
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
from pathlib import Path

REPOSITORY = "spaarke-dev/spaarke"
URL = f"https://github.com/{REPOSITORY}"
SETUP_MINUTES = 12  # one clone with full history and LFS files, and the cleanup at the end
RUN_MINUTES = 1  # per run, outside the measured steps: slot cleanup, hooks, checkout

# The measured jobs. Every `run` step of a job is named here, as measured or as left out, so that a renamed or added step
# stops the benchmark instead of dropping out of it. Left out: the retry of failed tests and the verdict on it (a failure
# is never retried into a pass here), and steps that only write a summary.
JOBS = [
    {"name": "build", "workflow": "ci-tier1-blocking.yml", "job": "compile",
     "steps": ["Restore (whole solution)", "Build (Debug, whole solution)"], "left_out": []},
    {"name": "shard-{shard}", "workflow": "ci-tier2-advisory.yml", "job": "full-unit-tests-shard", "matrix": "shard",
     "steps": ["Restore", "Build", "Run unit tests (pass 1)"],
     "left_out": ["Classify pass-1 failures (decide on retry)", "Retry pass-1 failures (pass 2)",
                  "Test verdict (fail blocks the Router; see `router-result` in ci-router.yml)"]},
    {"name": "arch-{shard}", "workflow": "ci-tier1-blocking.yml", "job": "arch-tests", "matrix": "shard",
     "steps": ["Restore ArchTests project", "Build ArchTests project (Debug)", "Run this part of the arch-test suite (blocking)"],
     "left_out": []},
    {"name": "bff-seam-tests", "workflow": "ci-tier1-blocking.yml", "job": "bff-seam-tests",
     "steps": ["Build the BFF test project (Debug)", "Run seam tests (pass 1)"],
     "left_out": ["Classify pass-1 failures (decide on retry)", "Retry pass-1 failures (pass 2)", "Seam verdict (blocking)"]},
    {"name": "office-{leg}", "workflow": "office-addins-tests.yml", "job": "server-tests", "matrix": "leg",
     "steps": ["Run office-scope server suites"], "left_out": []},
    {"name": "client-lint", "workflow": "client-lint.yml", "job": "client-lint",
     "steps": ["Install lint toolchain", "Install package deps (types)", "Lockfiles must be current",
               "Controls (must-fire / must-not-fire)", "Ratchet (fails on a new violation or an unpruned suppression)"],
     "left_out": ["Decide whether to lint", "Orphaned tests (test files no Jest/Vitest config selects)"]},
    {"name": "client-typecheck", "workflow": "ci-standalone-checks.yml", "job": "client-typecheck",
     "steps": ["Install LegalWorkspace deps", "LegalWorkspace — tsc ratchet", "Install SemanticSearch deps",
               "SemanticSearch — tsc --noEmit", "Install external-spa deps", "external-spa — tests tsc ratchet",
               "Install Spaarke.Auth deps", "Build Spaarke.Auth", "Install Spaarke.UI.Components deps",
               "Build Spaarke.UI.Components", "Install Spaarke.Communication.Components deps",
               "Build Spaarke.Communication.Components", "Install Spaarke.AI.Widgets deps",
               "Spaarke.AI.Widgets — tsc --noEmit"],
     "left_out": ["Report result"]},
]
# Actions a measured job may use. checkout and setup-node are imitated, setup-dotnet finds the installed SDK, and caches
# and uploads are what self-hosted runners skip or what happens after the measurement.
KNOWN_ACTIONS = {"actions/checkout", "actions/setup-dotnet", "actions/setup-node", "actions/cache",
                 "actions/upload-artifact", "dorny/paths-filter"}


class PlanError(Exception):
    """The workflow files are not what the benchmark expects."""


# ---- reading the workflow files ------------------------------------------------------------------------------------

def scalar(value):
    """A YAML value as GitHub puts it in an environment variable."""
    if isinstance(value, bool):
        return "true" if value else "false"
    return "" if value is None else str(value)


def expand(value, matrix, env, where):
    """Replaces ${{ matrix.x }} and ${{ env.X }}; any other expression is an error."""
    def replace(match):
        source, _, key = match[1].partition(".")
        values = {"matrix": matrix, "env": env}.get(source, {})
        if key not in values:
            raise PlanError(f"{where}: cannot evaluate {match[0]}")
        return scalar(values[key])

    return re.sub(r"\$\{\{\s*(.*?)\s*\}\}", replace, scalar(value))


def matrix_rows(job, key, where):
    """One dictionary per matrix leg. A leg named in the list without its own `include` entry is an error."""
    matrix = dict((job.get("strategy") or {}).get("matrix") or {})
    rows = [row for row in matrix.pop("include", []) if key in row]
    names = [row[key] for row in rows]
    listed = matrix.pop(key, names)
    if not rows or len(set(names)) != len(names) or set(names) != set(listed):
        raise PlanError(f"{where}: matrix `{key}` lists {listed}, its include entries are {names}")
    for other, values in matrix.items():
        if len(values) != 1:
            raise PlanError(f"{where}: matrix `{other}` has {len(values)} values; one is expected")
        rows = [{other: values[0], **row} for row in rows]
    for row in rows:
        if not row.get("filter"):
            raise PlanError(f"{where}: {key} {row[key]} has no filter")
    return rows


def read_job(spec, workflow, matrix):
    """What one run of a job does: {steps: [{name, run, shell, cwd, env}], lfs, fetch_depth, node, tests}."""
    where = f"{spec['workflow']} job {spec['job']}"
    job = workflow["jobs"][spec["job"]]
    env = {}
    for level in (workflow, job):
        for key, value in (level.get("env") or {}).items():
            env[key] = expand(value, matrix, env, where)

    result = {"workflow": spec["workflow"], "job": spec["job"], "steps": [], "lfs": False, "fetch_depth": 1, "node": None}
    found = []
    for step in job["steps"]:
        if "uses" in step:
            action, options = step["uses"].split("@")[0], step.get("with") or {}
            if action not in KNOWN_ACTIONS:
                raise PlanError(f"{where}: the benchmark does not know the action {action}")
            if action == "actions/checkout":
                result["lfs"] = scalar(options.get("lfs")) == "true"
                result["fetch_depth"] = int(options.get("fetch-depth", 1))
            elif action == "actions/setup-node":
                result["node"] = expand(options.get("node-version"), matrix, env, where)
            continue
        name = step.get("name")
        if name in spec["left_out"]:
            continue
        found.append(name)
        if name not in spec["steps"]:
            continue
        step_env = dict(env)
        for key, value in (step.get("env") or {}).items():
            step_env[key] = expand(value, matrix, env, f"{where}, step {name}")
        result["steps"].append({
            "name": name, "run": expand(step["run"], matrix, step_env, f"{where}, step {name}"),
            "shell": step.get("shell", ""), "cwd": step.get("working-directory", "."), "env": step_env})
    if found != spec["steps"]:
        missing = [name for name in spec["steps"] if name not in found]
        unknown = [name for name in found if name not in spec["steps"]]
        raise PlanError(f"{where}: steps missing: {missing}, not known to the benchmark: {unknown} "
                        "(or in another order); update JOBS in benchmark_lib.py")
    result["tests"] = any("dotnet test" in step["run"] for step in result["steps"])
    return result


def read_commands(folder):
    """{command name: job} for every measured command, from the workflow files in `folder`."""
    import yaml
    commands = {}
    for spec in JOBS:
        path = Path(folder) / spec["workflow"]
        if not path.is_file():
            raise PlanError(f"workflow file missing: {path}")
        workflow = yaml.safe_load(path.read_text(encoding="utf-8"))
        where = f"{spec['workflow']} job {spec['job']}"
        if spec["job"] not in workflow["jobs"]:
            raise PlanError(f"{where}: not found")
        rows = matrix_rows(workflow["jobs"][spec["job"]], spec["matrix"], where) if "matrix" in spec else [{}]
        for row in rows:
            commands[spec["name"].format(**row)] = read_job(spec, workflow, row)
    return commands


def check_names(commands, hosted):
    """The hosted file doubles as the list of expected commands: a renamed shard is in one and not in the other."""
    if set(commands) != set(hosted):
        raise PlanError(f"only in the workflow files: {sorted(set(commands) - set(hosted))}; "
                        f"only in the hosted medians: {sorted(set(hosted) - set(commands))}")


# ---- passes and estimate -------------------------------------------------------------------------------------------

def is_client(name):
    return name.startswith("client-")


def make_passes(hosted, selected, parallels, one=None):
    """[{parallel, cache, commands}]. The two client commands come first, so that they get the same slots in the cold and
    the warm pass (the npm cache is per slot); then the longest first, so that short jobs fill the end of a pass.

    Alone, only the commands that fill the caches run cold: `build` for NuGet, and the client commands for npm.
    """
    unknown = [name for name in [*selected, *([one] if one else [])] if name not in hosted]
    if unknown:
        raise PlanError(f"unknown command(s) {unknown}; known: {sorted(hosted)}")
    if one:
        return [{"parallel": 1, "cache": "cold", "commands": [one]}]
    names = sorted(selected or hosted, key=lambda name: (not is_client(name), -hosted[name]["minutes"], name))
    passes = []
    for parallel in parallels:
        fillers = names
        if parallel == 1:
            fillers = [name for name in names if is_client(name)]
            if len(fillers) < len(names):
                fillers.append("build")
        passes.append({"parallel": parallel, "cache": "cold", "commands": fillers})
        passes.append({"parallel": parallel, "cache": "warm", "commands": names})
    return passes


def makespan(minutes, workers):
    free = [0.0] * workers
    for duration in minutes:
        heapq.heappush(free, heapq.heappop(free) + duration)
    return max(free)


def estimate(passes, hosted):
    """Minutes per pass, when every job takes as long as on a hosted runner."""
    return [makespan([hosted[name]["minutes"] + RUN_MINUTES for name in p["commands"]], p["parallel"]) for p in passes]


def describe(passes, hosted, commands=None):
    lines = []
    if commands:
        lines.append("Commands, as the workflow files have them:")
        for name, job in commands.items():
            lines.append(f"\n{name}  ({job['workflow']}, job {job['job']}; checkout depth {job['fetch_depth']}"
                         f"{', LFS' if job['lfs'] else ''}{', Node ' + job['node'] if job['node'] else ''})")
            for step in job["steps"]:
                first = [line for line in step["run"].splitlines() if line.strip() and not line.strip().startswith("#")]
                shown = first[0].strip() + (f"  [{len(first)} lines]" if len(first) > 1 else "")
                lines.append(f"  - {step['name']}: {shown}")
                lines += [f"      {key}={value}" for key, value in step["env"].items() if key.endswith("FILTER")]
                found = re.search(r'--filter "([^"$]+)"', step["run"])
                lines += [f"      filter {found[1]}"] if found else []
        lines.append("")
    minutes = estimate(passes, hosted)
    lines.append("Passes:")
    for p, m in zip(passes, minutes):
        lines.append(f"  {p['parallel']} in parallel, {p['cache']} caches, about {m:.0f} min: {' '.join(p['commands'])}")
    total = SETUP_MINUTES + sum(minutes)
    lines.append(f"Estimated duration: {total / 60:.1f} hours for {sum(len(p['commands']) for p in passes)} runs, if every job is as "
                 f"fast as on a hosted runner (about ${total / 60 * 0.91:.0f} for a D16ads_v6 at $0.91 an hour).")
    return "\n".join(lines)


# ---- one run -------------------------------------------------------------------------------------------------------

def read_text(path):
    try:
        return Path(path).read_text()
    except OSError:
        return ""


def stat_value(text, key):
    found = re.search(rf"^{key} (\d+)$", text, re.M)
    return int(found[1]) if found else None


class Meter:
    """The cgroup (v2) of this process, which systemd made for this run alone."""

    def __init__(self):
        found = re.search(r"^0::(.*)$", read_text("/proc/self/cgroup"), re.M)
        self.path = f"/sys/fs/cgroup{found[1]}" if found else "/nonexistent"

    def cpu(self):
        used = stat_value(read_text(f"{self.path}/cpu.stat"), "usage_usec")
        return None if used is None else used / 1e6

    def memory_peak(self):
        text = read_text(f"{self.path}/memory.peak").strip()
        return int(text) if text.isdigit() else None

    def oom_kills(self):
        return stat_value(read_text(f"{self.path}/memory.events"), "oom_kill")


def shell_command(shell, script, folder, number):
    """Writes a step's script the way the runner does and returns the command that runs it."""
    pwsh = shell == "pwsh"
    if shell not in ("", "bash", "pwsh"):
        raise PlanError(f"unknown shell {shell}")
    path = Path(folder) / f"step-{number}.{'ps1' if pwsh else 'sh'}"
    if pwsh:
        script = ("$ErrorActionPreference = 'stop'\n" + script +
                  "\nif ((Test-Path -LiteralPath variable:\\LASTEXITCODE)) { exit $LASTEXITCODE }\n")
    path.write_bytes(script.encode())
    if pwsh:
        return ["pwsh", "-command", f". '{path}'"]
    return ["bash", *(["--noprofile", "--norc", "-e", "-o", "pipefail"] if shell else ["-e"]), str(path)]


def checkout_commands(job, mirror, sha, workspace):
    """The git commands of actions/checkout for a push to master, with the local clone in place of GitHub."""
    git = ["git", "-C", str(workspace)]
    commands = [["git", "init", "-q", str(workspace)], [*git, "remote", "add", "origin", URL],
                [*git, "config", "--local", "gc.auto", "0"]]
    if job["lfs"]:
        commands.append([*git, "lfs", "install", "--local"])
    source = Path(mirror).as_uri()
    if job["fetch_depth"]:
        commands.append([*git, "fetch", "-q", "--no-tags", "--prune", f"--depth={job['fetch_depth']}",
                         source, f"+{sha}:refs/remotes/origin/master"])
    else:
        commands.append([*git, "fetch", "-q", "--prune", source,
                         "+refs/heads/*:refs/remotes/origin/*", "+refs/tags/*:refs/tags/*"])
    commands.append([*git, "checkout", "-q", "--force", "-B", "master", "refs/remotes/origin/master"])
    return commands


def read_trx(path):
    """{passed, failed, skipped, failures: [{test, method, message, stack}], errors: [text]} of one TRX file."""
    result = {"passed": 0, "failed": 0, "skipped": 0, "failures": [], "errors": []}
    methods = {}
    try:
        for _, element in ET.iterparse(path):
            tag = element.tag.rpartition("}")[2]
            if tag == "UnitTestResult":
                outcome = element.get("outcome")
                if outcome == "Passed":
                    result["passed"] += 1
                elif outcome == "NotExecuted":
                    result["skipped"] += 1
                else:
                    result["failed"] += 1
                    text = {e.tag.rpartition("}")[2]: e.text or "" for e in element.iter()}
                    result["failures"].append({
                        "test": element.get("testName"), "id": element.get("testId"),
                        "message": text.get("Message", f"outcome {outcome}")[:2000], "stack": text.get("StackTrace", "")[:3000]})
                element.clear()
            elif tag == "UnitTest":
                method = next((e for e in element.iter() if e.tag.endswith("}TestMethod") or e.tag == "TestMethod"), None)
                if method is not None:
                    methods[element.get("id")] = f"{method.get('className')}.{method.get('name')}"
                element.clear()
            elif tag == "RunInfo" and element.get("outcome") == "Error":
                result["errors"].append("".join(element.itertext()).strip()[:2000])
    except ET.ParseError as error:
        result["errors"].append(f"{Path(path).name} is not complete: {error}")
    for failure in result["failures"]:
        failure["method"] = methods.get(failure.pop("id"), "")
    return result


def runner_environment(job, sha, slot, workspace, temp):
    """The variables the runner application adds to those of its service."""
    env = dict(os.environ)
    env.update({
        "CI": "true", "GITHUB_ACTIONS": "true", "GITHUB_REPOSITORY": REPOSITORY, "GITHUB_SERVER_URL": "https://github.com",
        "GITHUB_API_URL": "https://api.github.com", "GITHUB_SHA": sha, "GITHUB_REF": "refs/heads/master",
        "GITHUB_REF_NAME": "master", "GITHUB_EVENT_NAME": "push", "GITHUB_RUN_ID": "1", "GITHUB_RUN_ATTEMPT": "1",
        "GITHUB_JOB": job["job"], "GITHUB_WORKSPACE": str(workspace), "RUNNER_NAME": slot, "RUNNER_OS": "Linux",
        "RUNNER_ARCH": "X64", "RUNNER_ENVIRONMENT": "self-hosted", "RUNNER_TEMP": str(temp),
        "RUNNER_WORKSPACE": str(workspace.parent)})
    for name in ("GITHUB_ENV", "GITHUB_PATH", "GITHUB_OUTPUT", "GITHUB_STEP_SUMMARY"):
        env[name] = str(temp / name.lower())
        Path(env[name]).touch()
    if job["node"]:
        spec = job["node"].removesuffix(".x")
        folders = [f for f in glob.glob(f"{env.get('RUNNER_TOOL_CACHE')}/node/*/x64/bin")
                   if (Path(f).parents[1].name + ".").startswith(spec + ".")]
        if not folders:
            raise PlanError(f"Node {spec} is not in the tool cache")
        newest = max(folders, key=lambda f: [int(part) for part in Path(f).parents[1].name.split(".")])
        env["PATH"] = newest + os.pathsep + env["PATH"]
    return env


def run_job(job, sha, slot, work, mirror, hooks, meter):
    """Runs one job in the slot's work directory and returns its result."""
    work = Path(work)
    workspace, temp = work / "spaarke" / "spaarke", work / "_temp"
    for folder in (workspace, temp):
        folder.mkdir(parents=True, exist_ok=True)
    result = {"status": "error", "exit_code": None, "failed_step": None, "notes": [], "steps": []}

    def step(name, argv, env, cwd="/"):
        print(f"\n##[step] {name}", file=sys.stderr, flush=True)
        cpu, start = meter.cpu(), time.monotonic()
        code = subprocess.run(argv, cwd=cwd, env=env, stdin=subprocess.DEVNULL, stdout=sys.stderr.fileno()).returncode
        after = meter.cpu()
        result["steps"].append({"name": name, "exit_code": code, "wall_s": round(time.monotonic() - start, 2),
                                "cpu_s": None if after is None or cpu is None else round(after - cpu, 2)})
        if code and result["failed_step"] is None:
            result.update(failed_step=name, exit_code=code)
        return code == 0

    def body():
        env = runner_environment(job, sha, slot, workspace, temp)
        git_env = {**env, "GIT_TERMINAL_PROMPT": "0"}
        if not job["lfs"]:
            git_env["GIT_LFS_SKIP_SMUDGE"] = "1"
        # The clone belongs to root, and git serves another user's repository only when told so.
        trust = temp / "gitconfig-fetch"
        trust.write_text(f'[safe]\n\tdirectory = {Path(mirror).as_posix()}\n')
        for number, argv in enumerate(checkout_commands(job, mirror, sha, workspace)):
            fetch = "fetch" in argv
            if not step(f"checkout {number + 1}", argv, {**git_env, **({"GIT_CONFIG_GLOBAL": str(trust)} if fetch else {})}):
                return
            if fetch and job["lfs"]:
                shutil.copytree(Path(mirror) / "lfs" / "objects", workspace / ".git" / "lfs" / "objects", dirs_exist_ok=True)
        cpu, start, passed = meter.cpu(), time.monotonic(), True
        for number, one in enumerate(job["steps"]):
            argv = shell_command(one["shell"], one["run"], temp, number)
            passed = step(one["name"], argv, {**env, **one["env"]}, workspace / one["cwd"])
            if not passed:
                break
            if Path(env["GITHUB_ENV"]).stat().st_size or Path(env["GITHUB_PATH"]).stat().st_size:
                raise PlanError(f"step {one['name']} sets GITHUB_ENV or GITHUB_PATH, which the benchmark does not pass on")
        after = meter.cpu()
        result["wall_s"] = round(time.monotonic() - start, 2)
        result["cpu_s"] = None if after is None or cpu is None else round(after - cpu, 2)
        result["memory_peak_bytes"], result["oom_kills"] = meter.memory_peak(), meter.oom_kills()
        if passed:
            result["exit_code"] = 0
        result["status"] = "passed" if passed else "failed"
        if not job["tests"]:
            return
        files = sorted(glob.glob(f"{workspace}/TestResults/**/*.trx", recursive=True) + glob.glob(f"{temp}/**/*.trx", recursive=True))
        result["tests"] = {"passed": 0, "failed": 0, "skipped": 0}
        result["failures"] = []
        for file in files:
            trx = read_trx(file)
            for key in result["tests"]:
                result["tests"][key] += trx[key]
            result["failures"] += trx["failures"]
            result["notes"] += trx["errors"]
        if not sum(result["tests"].values()):
            result["status"] = "failed"
            result["notes"].append("no test result was found")
        elif result["tests"]["failed"] or result["notes"]:
            result["status"] = "failed"

    start = time.monotonic()
    started = step("job-started hook", ["bash", f"{hooks}/job-started.sh"], dict(os.environ))
    if started:
        try:
            body()
        except (PlanError, OSError) as error:
            result["status"] = "error"
            result["notes"].append(str(error))
    # As on a runner, this hook also runs after a failure.
    if not step("job-completed hook", ["bash", f"{hooks}/job-completed.sh"], dict(os.environ)):
        result["status"] = "error"
        result["notes"].append("the job-completed hook failed")
    result["job_wall_s"] = round(time.monotonic() - start, 2)
    return result


# ---- machine samples and records -----------------------------------------------------------------------------------

def read_sample(units, disk):
    memory = read_text("/proc/meminfo")
    free = re.search(r"^MemAvailable:\s+(\d+) kB", memory, re.M)
    usage = os.statvfs(disk)
    anon = {}
    for folder in glob.glob(units):
        value = stat_value(read_text(f"{folder}/memory.stat"), "anon")
        if value is not None:
            anon[Path(folder).name] = value
    return {"time": round(time.time(), 1), "load1": float(read_text("/proc/loadavg").split()[0]),
            "memory_available_bytes": int(free[1]) * 1024 if free else None,
            "disk_free_bytes": usage.f_bavail * usage.f_frsize, "anon_bytes": anon}


def read_jsonl(path):
    rows = []
    for line in read_text(path).splitlines():
        try:
            rows.append(json.loads(line))
        except ValueError:
            pass  # the line the sampler is writing now
    return rows


def make_record(meta, raw, unit_exit, samples):
    """(row for results.jsonl, rows for failed-tests.jsonl). A run without a result is an error, never a pass."""
    reported = raw is not None
    row = {**meta, **(raw or {"status": "error", "exit_code": unit_exit, "failed_step": None, "steps": [],
                              "notes": [f"the run ended without a result (unit exit {unit_exit}: stopped, killed or timed out)"]})}
    if reported and unit_exit != 0:
        row["status"] = "error"
        row["notes"] = [*row["notes"], f"the unit exited with {unit_exit}"]
    failures = row.pop("failures", [])
    row["failed_tests"] = sorted(failure["test"] for failure in failures)
    during = [s for s in samples if meta["started"] <= s["time"] <= meta["finished"]]
    unit = f"{meta['unit']}.service"
    for name, key, choose in (("load1_max", "load1", max), ("memory_available_min_bytes", "memory_available_bytes", min),
                              ("disk_free_min_bytes", "disk_free_bytes", min)):
        row[name] = choose((s[key] for s in during if s[key] is not None), default=None)
    row["anon_peak_bytes"] = max((s["anon_bytes"][unit] for s in during if unit in s["anon_bytes"]), default=None)
    return row, [{"run": meta["run"], "command": meta["command"], **failure} for failure in failures]


def summary(rows, hosted):
    """Minutes of the measured steps. F3: 3 failed tests; FAIL: a failed step without one; ERR: no usable result."""
    columns = list(dict.fromkeys((row["parallel"], row["cache"]) for row in rows))
    cells = {(row["command"], row["parallel"], row["cache"]): row for row in rows}

    def cell(row):
        if row is None:
            return "-"
        text = f"{row['wall_s'] / 60:.1f}" if row.get("wall_s") is not None else ""
        if row["status"] == "error":
            return f"{text} ERR".strip()
        if row["status"] == "failed":
            return f"{text} {'F' + str(len(row['failed_tests'])) if row['failed_tests'] else 'FAIL'}"
        return text

    table = [["minutes", "hosted", *(f"{parallel} {cache}" for parallel, cache in columns)]]
    for name in dict.fromkeys(row["command"] for row in rows):
        known = hosted.get(name, {})
        table.append([name, f"{'~' if known.get('approximate') else ''}{known.get('minutes', '?')}",
                      *(cell(cells.get((name, *column))) for column in columns)])
    widths = [max(len(row[i]) for row in table) for i in range(len(table[0]))]
    lines = ["  ".join(text.ljust(width) if i == 0 else text.rjust(width) for i, (text, width) in enumerate(zip(row, widths)))
             for row in table]
    for row in rows:
        if row["status"] != "passed":
            detail = "; ".join(note.splitlines()[0] for note in row["notes"] if note)[:200]
            lines.append(f"{row['run']}: {row['status']}, step {row['failed_step']}, {len(row['failed_tests'])} failed test(s) {detail}".rstrip())
    return "\n".join(lines)


# ---- command line --------------------------------------------------------------------------------------------------

def main(argv=None):
    parser = argparse.ArgumentParser(description="Helper of benchmark.sh")
    sub = parser.add_subparsers(dest="mode", required=True)
    for mode in ("passes", "plan"):
        p = sub.add_parser(mode)
        p.add_argument("--hosted", required=True)
        p.add_argument("--parallel", required=True, help="for example '1 4 6 8'")
        p.add_argument("--commands", default="", help="for example 'shard-rest build'")
        p.add_argument("--one", default="")
    sub.choices["passes"].add_argument("--lines", action="store_true", help="one line per pass, for benchmark.sh")
    sub.choices["plan"].add_argument("--workflows", required=True)
    sub.choices["plan"].add_argument("--out")
    p = sub.add_parser("job")
    for name in ("--plan", "--command", "--sha", "--slot", "--mirror", "--hooks"):
        p.add_argument(name, required=True)
    p = sub.add_parser("sample")
    for name in ("--out", "--units", "--disk"):
        p.add_argument(name, required=True)
    p = sub.add_parser("record")
    for name in ("--out", "--run", "--sha", "--command", "--cache", "--slot", "--unit"):
        p.add_argument(name, required=True)
    for name in ("--parallel", "--exit"):
        p.add_argument(name, required=True, type=int)
    for name in ("--started", "--finished"):
        p.add_argument(name, required=True, type=float)
    p = sub.add_parser("summary")
    p.add_argument("--out", required=True)
    p.add_argument("--hosted", required=True)
    args = parser.parse_args(argv)

    if hasattr(args, "hosted"):
        hosted = json.loads(Path(args.hosted).read_text(encoding="utf-8"))["commands"]
    if args.mode in ("passes", "plan"):
        try:
            passes = make_passes(hosted, args.commands.split(), [int(n) for n in args.parallel.split()], args.one)
            if args.mode == "passes" and args.lines:
                for p in passes:
                    print(p["parallel"], p["cache"], *p["commands"])
                return 0
            commands = None
            if args.mode == "plan":
                commands = read_commands(args.workflows)
                check_names(commands, hosted)
                used = {name for p in passes for name in p["commands"]}
                commands = {name: job for name, job in commands.items() if name in used}
                if args.out:
                    Path(args.out).write_text(json.dumps(commands, indent=1), encoding="utf-8")
                    return 0
            print(describe(passes, hosted, commands))
        except PlanError as error:
            print(f"benchmark: {error}", file=sys.stderr)
            return 1
    elif args.mode == "job":
        job = json.loads(Path(args.plan).read_text(encoding="utf-8"))[args.command]
        result = run_job(job, args.sha, args.slot, f"/mnt/ci/{args.slot}/work", args.mirror, args.hooks, Meter())
        print(json.dumps(result))
    elif args.mode == "sample":
        with open(args.out, "a", encoding="utf-8") as out:
            while True:
                out.write(json.dumps(read_sample(args.units, args.disk)) + "\n")
                out.flush()
                time.sleep(5)
    elif args.mode == "record":
        out = Path(args.out)
        meta = {"run": args.run, "commit": args.sha, "command": args.command, "parallel": args.parallel, "cache": args.cache,
                "slot": args.slot, "unit": args.unit, "started": args.started, "finished": args.finished}
        reported = read_jsonl(out / "raw" / f"{args.run}.json")
        row, failures = make_record(meta, reported[-1] if reported else None, args.exit, read_jsonl(out / "machine.jsonl"))
        for name, rows in (("results.jsonl", [row]), ("failed-tests.jsonl", failures)):
            with open(out / name, "a", encoding="utf-8") as target:
                target.writelines(json.dumps(r) + "\n" for r in rows)
        print(f"{row['status']}, {(row.get('wall_s') or 0) / 60:.1f} min, {len(row['failed_tests'])} failed test(s)")
    elif args.mode == "summary":
        print(summary(read_jsonl(Path(args.out) / "results.jsonl"), hosted))
    return 0


if __name__ == "__main__":
    sys.exit(main())
