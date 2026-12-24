#!/usr/bin/env python3
"""Decide what .github/workflows/mutation-nightly.yml mutates tonight, and what its results mean (#1821).

  plan     before the matrix: which changed allowlisted files run tonight (one job each), which part of
           each file, and which files wait for a later night. Writes plan.json.
  combine  after the matrix: reads plan.json and one result-<index>.json per finished job, and writes the alert
           status, the alert text and the state the next night starts from.

Carry-over. The state is a small JSON file, kept as the `mutation-state` artifact of the last run on the
same branch: the commit that run covered up to (`head`) and the files still owed (`pending`). A night takes
the files changed between that commit and now, plus the pending ones. So a night that never ran, was
cancelled, or lost its final job loses nothing: the next one starts from the older state. An artifact needs
no write permission and no extra branch, issue or service, and unlike a cache it is not evicted.

Cap. Stryker's `since` mode re-tests every mutant of a changed FILE, but its `mutate` option takes
character spans. A file is cut into chunks at the boundaries between its type members; only chunks holding a
changed line are mutated, and only as many per night as `--max-code-lines` allows (at least one). The
others stay pending. A chunk already tested is remembered by a hash of its text, so it is not repeated
unless it changes. After a night in which a file's job gave no result, its cap is halved (and halved again) and
its job gets twice the time, so a file that is slower than the cap assumes still gets through. Both, because one
member is never cut: run 51508916245 timed out on the 101-line static table of SecureChildLineage.cs, whose 217
mutants each run all 4,087 selected tests.

Survivors. A file with a surviving or uncovered mutant stays pending after all its parts are tested: the parts
holding them are mutated again each night, after the files with untested code, until a test kills them. Otherwise
the next quiet night would close the alert with the survivor still there.

Fail closed. A planned file without a result is a failure and stays pending. `ok` needs: every job
succeeded, nothing pending, and no surviving or uncovered mutant.

Controls: scripts/ci/tests/test_mutation_scope.py.
"""
import argparse
import hashlib
import json
import re
import subprocess
import sys
from pathlib import Path

BFF = "src/server/api/Sprk.Bff.Api/"
DATAVERSE = "src/server/shared/Spaarke.Dataverse/"
# The allowlist. Git pathspecs: `*` also crosses `/`.
ALLOWLIST = [
    BFF + "Api/Filters/*.cs",
    BFF + "Infrastructure/Errors/*.cs",
    BFF + "Infrastructure/Authentication/*.cs",
    BFF + "Services/Access/*.cs",
    DATAVERSE + "*AccessRights*.cs",
]
PROJECTS = [("bff", BFF, "Sprk.Bff.Api.csproj"), ("dataverse", DATAVERSE, "Spaarke.Dataverse.csproj")]
MAX_FINDINGS = 40
JOB_MINUTES = 100  # the time limit of a mutation job; twice that for a retry. See LIMITS in the workflow.
_HUNK = re.compile(r"^@@ -\S+ \+(\d+)(?:,(\d+))? @@", re.M)


def git(repo, *args, check=True):
    p = subprocess.run(["git", "-C", str(repo), *args], capture_output=True, text=True, encoding="utf8")
    if check and p.returncode != 0:
        raise SystemExit(f"::error::git {' '.join(args[:3])} failed: {p.stderr.strip()}")
    return p.stdout.strip() if p.returncode == 0 else None


def resolve(repo, ref):
    return None if ref.startswith("-") else git(repo, "rev-parse", "--verify", "--quiet", ref + "^{commit}", check=False)


def older(repo, a, b):
    """The commit whose window covers both (one of the two on a linear history, else their merge base)."""
    return a if a == b else (git(repo, "merge-base", a, b, check=False) or a)


# ---- chunks ------------------------------------------------------------------------------------------

def _is_code(line):
    s = line.strip()
    return bool(s) and not s.startswith(("//", "/*", "*", "{", "}"))


_MODIFIERS = r"(?:(?:public|private|protected|internal|sealed|static|abstract|partial|readonly|ref|file)\s+)*"
_TYPE = re.compile(r"^([ \t]*)" + _MODIFIERS + r"(?:class|interface|record|struct)\s")


def _indent(line):
    line = line.expandtabs(4)
    return len(line) - len(line.lstrip())


def _member_starts(lines, first, last, member):
    """Line indexes in [first, last) where a type member (at most `member` deep) starts. A nested type is cut at its
    own members too: the file's largest one can hold most of its code (SecureChildReconciler.Pass: 860 code lines)."""
    starts, ended = [first], False
    for i in range(first, last):
        s = lines[i].strip()
        if not s:
            continue
        if i > first and ended and _indent(lines[i]) <= member and not s.startswith(("}", "{", ")", "=", ".", "#")):
            starts.append(i)
        ended = s.endswith((";", "}")) and not s.startswith("//")
    out = []
    for a, b in zip(starts, starts[1:] + [last]):
        nested = any(_indent(x) == member and _TYPE.match(x) for x in lines[a:b])
        out += _member_starts(lines, a, b, member + 4) if nested else [a]
    return out


def chunks(text):
    """Cut C# source between type members: [{start, end (lines, 1-based), a, b (UTF-16 offsets), weight, hash}].

    A chunk starts at a line indented no deeper than a member of its type, when the line before it
    ended a declaration (`;` or `}`). One method is never cut, so a method larger than the cap runs alone. It relies on the repository's formatting, not on a parser, so a mutant could
    in theory cross a boundary and match no span; the summariser counts those from the Stryker report and
    `combine` then has the file mutated whole.
    """
    lines = re.findall(r"[^\n]*\n|[^\n]+", text)  # not splitlines(): git and Stryker number lines by LF only
    top = min((_indent(x) for x in lines if _TYPE.match(x)), default=0)
    starts = _member_starts(lines, 0, len(lines), top + 4)
    out, seen, offset = [], {}, 0
    for a, b in zip(starts, starts[1:] + [len(lines)]):
        body = "".join(lines[a:b])
        size = len(body.encode("utf-16-le")) // 2
        digest = hashlib.sha1("\n".join(x.rstrip() for x in body.splitlines()).strip().encode("utf8")).hexdigest()[:16]
        seen[digest] = seen.get(digest, 0) + 1
        out.append({"start": a + 1, "end": b, "a": offset, "b": offset + size,
                    "weight": sum(map(_is_code, lines[a:b])),
                    "hash": digest if seen[digest] == 1 else f"{digest}-{seen[digest]}"})
        offset += size
    return out


def read_source(path):
    # Raw characters: Stryker's spans count a CRLF as two, and Roslyn drops the byte-order mark.
    return path.read_bytes().decode("utf-8-sig")


def changed_lines(repo, since, path):
    out = git(repo, "diff", "--no-color", "--no-ext-diff", "-U0", since, "HEAD", "--", path)
    lines = set()
    for m in _HUNK.finditer(out):
        start, count = int(m.group(1)), int(m.group(2) if m.group(2) is not None else 1)
        lines.update(range(start, start + count))
    return lines


# ---- plan --------------------------------------------------------------------------------------------

def load_state(path):
    if not path:
        return None
    state = json.loads(Path(path).read_text(encoding="utf8"))
    if state.get("version") != 1 or not isinstance(state.get("pending"), list) or not state.get("head"):
        raise SystemExit("::error::the mutation-state artifact is not readable; not guessing what it owed")
    return state


def plan(args):
    repo = Path(args.repo_root)
    head = git(repo, "rev-parse", "HEAD")
    first = resolve(repo, args.initial_since)
    if not first:
        raise SystemExit(f"::error::--initial-since is not a commit in this checkout: {args.initial_since}")
    state = load_state(args.state)
    notes = []
    base = first
    if state:
        base = resolve(repo, state["head"])
        if not base:
            notes.append(f"The last covered commit `{state['head'][:10]}` is not in this checkout; starting from `{first[:10]}`.")
            base = first
    else:
        notes.append(f"No state from an earlier run on this branch; starting from `{first[:10]}`.")
    if args.since:
        asked = resolve(repo, args.since)
        if not asked:
            raise SystemExit(f"::error::'since' is not a commit reachable in this checkout: {args.since}")
        base = older(repo, asked, base)  # it can only widen the window: a manual run never drops owed work

    files = {}
    for p in (state or {}).get("pending", []):
        files[p["path"]] = dict(p, since=resolve(repo, p["since"]) or first)
    changed = git(repo, "-c", "core.quotePath=false", "diff", "--name-only", "--diff-filter=AMR", base, "HEAD", "--", *ALLOWLIST)
    for path in changed.splitlines():
        if path in files:
            since = older(repo, files[path]["since"], base)
            if since != files[path]["since"]:  # more lines of a tested part now count, so its result no longer holds
                files[path].update(since=since, done={})
        else:
            files[path] = {"path": path, "since": base, "queued": args.today, "failures": 0, "done": {}, "whole": False}

    ready = []
    for path, f in sorted(files.items()):
        if not (repo / path).is_file():
            notes.append(f"`{path}` no longer exists; dropped.")
            continue
        text = read_source(repo / path)
        window = changed_lines(repo, f["since"], path)
        touched = [c for c in chunks(text) if any(n in window for n in range(c["start"], c["end"] + 1))]
        if not touched:
            notes.append(f"`{path}` has no added or changed line left in its window; nothing to mutate.")
            continue
        # Forget results of a member that has changed since: it is mutated again.
        f["done"] = {h: v for h, v in f["done"].items() if h in {c["hash"] for c in touched}}
        todo = touched if f["whole"] else [c for c in touched if c["hash"] not in f["done"]]
        f["retest"] = not todo
        if not todo:  # everything is tested: again only the parts with survivors, the longest untested first
            order = list(f["done"])
            todo = sorted((c for c in touched if f["done"][c["hash"]]), key=lambda c: order.index(c["hash"]))
        if not todo:  # what was still owed has been edited away: re-run one tested chunk, which completes the file
            todo = touched[:1]
        f["touched"], f["todo"], f["weight"] = touched, todo, sum(c["weight"] for c in todo)
        ready.append(f)

    # Untested code before survivors that are only tested again. Within each, a file whose job keeps failing goes last,
    # so it cannot hold a slot others need; then oldest, then smallest.
    ready.sort(key=lambda f: (f["retest"], f["failures"], f["queued"], f["weight"], f["path"]))
    tonight, deferred = ready[: args.max_files], ready[args.max_files:]
    for i, f in enumerate(tonight):
        label, prefix, project = next(p for p in PROJECTS if f["path"].startswith(p[1]))
        cap = max(1, args.max_code_lines >> f["failures"])
        picked, used = [], 0
        for c in f["todo"]:
            if picked and not f["whole"] and used + c["weight"] > cap:
                break
            picked.append(c)
            used += c["weight"]
        f.update(index=i, label=label, prefix=prefix, project=project, selected=picked, selected_weight=used,
                 remaining=[c["hash"] for c in f["todo"][len(picked):]],
                 minutes=JOB_MINUTES * (2 if f["failures"] else 1),
                 spans="" if f["whole"] else "".join("{%d..%d}" % (c["a"], c["b"]) for c in sorted(picked, key=lambda c: c["a"])))
    result = {"version": 1, "head": head, "base": base, "today": args.today, "notes": notes,
              "run": tonight, "deferred": deferred}
    Path(args.out).write_text(json.dumps(result), encoding="utf8")

    matrix = [{k: f[k] for k in ("index", "path", "label", "project", "prefix", "since", "spans", "minutes")} | {"name": Path(f["path"]).name}
              for f in tonight]
    if args.github_output:
        with open(args.github_output, "a", encoding="utf8") as fh:
            fh.write(f"count={len(matrix)}\nmatrix={json.dumps({'include': matrix})}\n")

    md = ["# Nightly mutation testing: scope", "", f"Changed since `{base[:10]}`, plus files carried over from earlier nights.", ""]
    if not tonight:
        md += ["Nothing to mutate: no allowlisted security/contract file is new or owed."]
    else:
        md += ["| File | Waiting since | Tonight (code lines) | Left for later | Failed nights before |", "|---|---|---:|---:|---:|"]
        md += [f"| `{f['path']}` | {f['queued']} | {f['selected_weight']} | {f['weight'] - f['selected_weight']} | {f['failures']} |" for f in tonight]
    if deferred:
        md += ["", f"**Deferred to a later night** (more than {args.max_files} files):", ""]
        md += [f"- `{f['path']}` (waiting since {f['queued']})" for f in deferred]
    if notes:
        md += [""] + [f"- {n}" for n in notes]
    emit(args.summary, md)
    return 0


# ---- combine -----------------------------------------------------------------------------------------

def keep(f, **changes):
    """The part of a planned file that the next night needs."""
    return {k: f[k] for k in ("path", "since", "queued", "failures", "done", "whole")} | changes


def combine(args):
    plan_path = Path(args.plan)
    if args.scope_result != "success" or not plan_path.is_file():
        write_outcome(args, "failing", [
            f"The scope step finished **{args.scope_result or 'unknown'}**, so nothing was mutated. No state was saved: "
            "the next run starts from the last good one, so no changed file is lost."], None)
        return 0
    p = json.loads(plan_path.read_text(encoding="utf8"))

    pending, rows, findings, details = [], [], [], []
    failed = partial = 0
    for f in p["run"]:
        r = None
        path = Path(args.results) / f"result-{f['index']}.json"
        if path.is_file():
            try:
                r = json.loads(path.read_text(encoding="utf8"))
            except ValueError:
                r = None
        # Since and spans too: after "re-run all jobs" a result of the earlier attempt can still be there, for other parts.
        if not r or any(r.get(k) != f[k] for k in ("path", "since", "spans")):
            failed += 1
            pending.append(keep(f, failures=f["failures"] + 1, whole=False))  # a whole file may simply be too large
            rows.append((f["path"], "❌ no result: the job failed, was cancelled or reached its time limit"))
            findings += [(f["path"], t) for v in f["done"].values() for t in v]
            continue
        done = dict(f["done"])
        for c in f["selected"]:
            done.pop(c["hash"], None)  # to the end: `plan` tests the longest untested survivors first
            done[c["hash"]] = [x["text"] for x in r["findings"] if c["start"] <= x["line"] <= c["end"]]
        # A finding outside every selected chunk (never expected) is kept with the last one, so it is not lost.
        done[f["selected"][-1]["hash"]] += [x["text"] for x in r["findings"]
                                            if not any(c["start"] <= x["line"] <= c["end"] for c in f["selected"])]
        findings += [(f["path"], t) for v in done.values() for t in v]
        details.append(r["table"])
        # Left out on purpose: chunks tested on an earlier night and chunks still owed. Anything else is a gap.
        known = (set(f["done"]) | set(f["remaining"])) - {c["hash"] for c in f["selected"]}
        ranges = [(c["start"], c["end"]) for c in f["touched"] if c["hash"] in known]
        crossing = [x for x in r["left_out"] if not any(a <= x[0] and x[1] <= b for a, b in ranges)]
        if crossing:
            partial += 1
            pending.append(keep(f, failures=0, done={}, whole=True))
            rows.append((f["path"], f"⚠️ partly tested: {len(crossing)} mutant(s) on changed lines were in no tested region; the whole file runs next"))
        elif f["remaining"] and not f["retest"]:
            partial += 1
            pending.append(keep(f, failures=0, done=done))
            rows.append((f["path"], f"⚠️ partly tested: {f['selected_weight']} of {f['weight']} code lines owed; the rest runs next"))
        elif any(done.values()):
            pending.append(keep(f, failures=0, done=done, whole=False))
            rows.append((f["path"], f"❌ {sum(map(len, done.values()))} mutant(s) not killed; those parts are tested again next night"))
        else:
            skipped = f"; {r['uncompiled']} mutant(s) Stryker could not compile were not tested" if r.get("uncompiled") else ""
            rows.append((f["path"], "✅ all changed members tested" + skipped))
    for f in p["deferred"]:
        pending.append(keep(f))
        rows.append((f["path"], f"⏳ deferred (waiting since {f['queued']})"))
        findings += [(f["path"], t) for v in f["done"].values() for t in v]

    expected = "success" if p["run"] else "skipped"
    status = "ok" if not pending and not findings and args.mutate_result == expected else "failing"

    md = []
    if status == "ok":
        md += ["Every changed security file was mutation-tested, nothing is waiting, and no mutant on a changed line survived."
               if p["run"] else "No changed security file is waiting for a mutation run."]
    else:
        why = []
        if findings:
            why.append(f"**{len(findings)} mutant(s)** on changed lines that no test kills")
        if failed:
            why.append(f"**{failed} file(s)** whose job gave no result (a run that did not complete is a failing check, not a pass)")
        if partial:
            why.append(f"**{partial} file(s)** only partly tested")
        if p["deferred"]:
            why.append(f"**{len(p['deferred'])} file(s)** deferred to a later night")
        if args.mutate_result != expected and not failed:
            why.append(f"the mutation jobs finished **{args.mutate_result or 'unknown'}**")
        md += ["Mutation testing of the changed security-critical files is not clean: " + "; ".join(why) + "."]
        if pending:
            md += ["", "Unfinished files are carried over and retried by the next run; the alert stays open until none is left."]
    if rows:
        md += ["", "| File | Result |", "|---|---|"] + [f"| `{a}` | {b} |" for a, b in rows]
    if findings:
        md += ["", "### Surviving and uncovered mutants", ""] + [f"- {t}" for _, t in findings[:MAX_FINDINGS]]
        if len(findings) > MAX_FINDINGS:
            md += [f"- …and {len(findings) - MAX_FINDINGS} more (see the `mutation-report-*` artifacts)"]
        md += ["", "A surviving mutant on a changed line means the tests would still pass if that line were broken."]
    if details:
        md += ["", "### Scores", ""] + [x for d in details for x in (d, "")]
    write_outcome(args, status, md, {"version": 1, "head": p["head"], "pending": pending})
    return 0


def write_outcome(args, status, md, state):
    Path(args.out_status).write_text(status, encoding="utf8")
    Path(args.out_alert).write_text("\n".join(md) + "\n", encoding="utf8")
    if state is not None:
        Path(args.out_state).write_text(json.dumps(state, indent=1), encoding="utf8")
    emit(args.summary, ["# Nightly mutation testing: result", "", f"**Status: {status}.**", ""] + md)


def emit(summary, md):
    text = "\n".join(md) + "\n"
    print(text)
    if summary:
        with open(summary, "a", encoding="utf8") as fh:
            fh.write(text)


def main():
    if hasattr(sys.stdout, "reconfigure"):  # a Windows console codepage cannot encode the table's symbols
        sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd", required=True)
    a = sub.add_parser("plan")
    a.add_argument("--repo-root", default=".")
    a.add_argument("--state", default="", help="state.json of the last run on this branch; empty when there is none")
    a.add_argument("--initial-since", required=True, help="where the window starts when there is no state")
    a.add_argument("--since", default="", help="widen the window back to this ref")
    a.add_argument("--max-files", type=int, required=True)
    a.add_argument("--max-code-lines", type=int, required=True, help="most code lines mutated per file and night")
    a.add_argument("--today", required=True, help="YYYY-MM-DD, the date a new file is queued under")
    a.add_argument("--out", required=True)
    a.add_argument("--github-output", default="")
    a.add_argument("--summary", default="")
    b = sub.add_parser("combine")
    b.add_argument("--plan", required=True)
    b.add_argument("--results", required=True, help="directory holding mutation-result-<index>/result.json")
    b.add_argument("--scope-result", required=True)
    b.add_argument("--mutate-result", required=True)
    b.add_argument("--out-status", required=True)
    b.add_argument("--out-alert", required=True)
    b.add_argument("--out-state", required=True)
    b.add_argument("--summary", default="")
    args = ap.parse_args()
    if args.cmd == "plan" and (args.max_files < 1 or args.max_code_lines < 1):
        raise SystemExit("::error::max_files and max_code_lines must be positive")
    return plan(args) if args.cmd == "plan" else combine(args)


if __name__ == "__main__":
    sys.exit(main())
