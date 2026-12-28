"""Calibration and gate of the AI signal interpreter (spaarke-rules-engine-r1 task 509, U-11, NFR-08).

Reads the rows the runner writes (Program.cs) and decides which Action types may have a high threshold. The
threshold itself is fixed in advance at 0.999 (task 013), so nothing is fitted to the corpus. The result is never
"green": a type is yellow-eligible or red-only, and a person confirms every item either way.

  python -E -P tests/eval/docketing-interpreter/gate.py offline        run the offline eval, the ratchet and the threshold check
  python -E -P tests/eval/docketing-interpreter/gate.py report ROWS    print the gate for a rows file
  python -E -P tests/eval/docketing-interpreter/gate.py thresholds ROWS   write the thresholds file from a replayed live recording
  python -E -P tests/eval/docketing-interpreter/gate.py baseline ROWS  write the ratchet baseline of that backend

Prints ids, codes and counts only (ADR-015). Standard library only.
"""

from __future__ import annotations

import json
import pathlib
import re
import subprocess
import sys
from collections import Counter
from typing import Any, Dict, List, Tuple

HERE = pathlib.Path(__file__).resolve().parent
REPO = HERE.parents[2]
sys.path.insert(0, str(HERE.parent / "docketing-extraction"))
import scoring  # noqa: E402

HIGH = 0.999
TARGET_PRECISION = 0.99
MIN_POOLED = 299
MIN_PER_TYPE = 30
NONE = scoring.NONE_CODE
DATED_MODEL = re.compile(r"\S+-\d{4}-\d{2}-\d{2}")  # A name without a version stays the same when the version changes.
NOT_OFFERED = "NOT_OFFERED"  # Written by the runner for an answer with a code that was not among the candidates.
THRESHOLDS = REPO / "content" / "docketing" / "settings" / "interpreter-thresholds.json"
BASELINE = HERE / "baseline.json"

Row = Dict[str, Any]


def read_rows(path: pathlib.Path) -> Tuple[Dict[str, Any], List[Row]]:
    lines = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines() if line]
    rows = lines[1:]
    if len({r["id"] for r in rows}) != len(rows):
        raise SystemExit("an item is in the rows more than once")
    return lines[0]["meta"], rows


def chosen(row: Row) -> bool:
    return row["predicted"] not in (None, NONE)


def at_high(row: Row) -> bool:
    """Above the threshold on the score alone: an error counts even when another check would have made the item red."""
    return chosen(row) and row["score"] is not None and row["score"] >= HIGH


def measure(rows: List[Row]) -> Dict[str, Any]:
    """The ratchet's numbers. `usable` items are right and passed every check."""
    if any(r["band"] not in ("Yellow", "Red") for r in rows):
        raise SystemExit("a row has a band other than Yellow or Red")
    return {
        "items": len(rows),
        "right": sum(r["predicted"] == r["expected"] for r in rows),
        "usable": sum(r["band"] == "Yellow" and r["predicted"] == r["expected"] for r in rows),
        "wrongAtHigh": sum(at_high(r) and r["predicted"] != r["expected"] for r in rows),
        "withoutAnswer": sum(r["predicted"] is None for r in rows),
        "groups": {g: counts([r for r in rows if r["group"] == g]) for g in sorted({r["group"] for r in rows})},
    }


def counts(rows: List[Row]) -> Dict[str, int]:
    """One corpus code or kind of non-notice, so a fall in one is not hidden by a rise in another."""
    right = [r for r in rows if r["predicted"] == r["expected"]]
    return {"right": len(right), "rightAtHigh": sum(map(at_high, right)), "wrongAtHigh": sum(at_high(r) for r in rows) - sum(map(at_high, right))}


def answering_model(meta: Dict[str, Any]) -> Any:
    """The one model that gave every answer, as the service named it, or None: not recorded for every answer, more than one,
    a name without a version, or only the deployment's name, which stays the same when another model is put behind it."""
    names = meta.get("answeredBy") or []
    return names[0] if len(names) == 1 and DATED_MODEL.fullmatch(names[0]) and names[0] != meta["model"] else None


def not_measured(meta: Dict[str, Any]) -> List[str]:
    """What keeps a whole run from calibrating anything, however good its answers are."""
    return (
        ([] if meta["backend"] == "replay" else ["notMeasured"])  # Made-up answers.
        + ([] if answering_model(meta) else ["modelNotKnown"])
        + ([] if meta["actionVersion"] and meta.get("answeredFor") == [meta["actionVersion"]] else ["actionVersionNotKnown"])  # None, not recorded, or another.
        + ([] if meta.get("lineEndings") == ["linux"] else ["otherLineEndings"])  # Not said, or not the request a server sends.
    )


def gate(meta: Dict[str, Any], rows: List[Row]) -> Dict[str, Any]:
    """U-11: pooled 299 right at or above HIGH with no error, 30 of the type, and nothing wrong above HIGH."""
    right = Counter(r["predicted"] for r in rows if at_high(r) and r["predicted"] == r["expected"])
    labelled = Counter(r["expected"] for r in rows if r["expected"] != NONE)
    errors = [r for r in rows if at_high(r) and r["predicted"] != r["expected"]]
    pooled = sum(right.values())
    pooled_ok = pooled >= MIN_POOLED and not errors
    types = {}
    run_reasons = not_measured(meta)
    for code in meta["candidates"]:
        reasons = []
        if labelled[code] < MIN_PER_TYPE:
            reasons.append("tooFewSamples")
        elif right[code] < MIN_PER_TYPE:
            reasons.append("tooFewAtHigh")
        if any(code in (r["predicted"], r["expected"]) for r in errors):
            reasons.append("errorAtHigh")
        if not pooled_ok:
            reasons.append("pooledGateNotMet")
        types[code] = {"samples": labelled[code], "rightAtHigh": right[code], "reasons": reasons + run_reasons}
    return {
        "pooledRightAtHigh": pooled,
        "errorsAtHigh": len(errors),
        "precisionLowerBound": round(scoring.precision_lower_bound(pooled + len(errors), len(errors)), 4),
        "types": types,
    }


def thresholds(meta: Dict[str, Any], rows: List[Row]) -> Dict[str, Any]:
    """The content file. Only answers of the real model, by its name and for this Action, can calibrate: any other run gives every type red-only."""
    result = gate(meta, rows)
    red_only, high = [], {}
    for code, t in result["types"].items():
        if t["reasons"]:
            red_only.append({"actionTypeCode": code, "samples": t["samples"], "reasons": t["reasons"]})
        else:
            high[code] = HIGH
    return {
        "schemaVersion": "1.0",
        "status": "provisional" if high else "notCalibrated",  # The corpus is synthetic only (task 012).
        "actionCode": "docket-interpret",
        "actionVersion": meta["actionVersion"],
        "model": meta["model"],
        "answeringModel": answering_model(meta),
        "modelTier": meta["modelTier"],
        "gate": {"high": HIGH, "targetPrecision": TARGET_PRECISION, "minPooled": MIN_POOLED, "minPerType": MIN_PER_TYPE},
        "highThresholds": high,
        "redOnly": red_only,
    }


def ratchet(measured: Dict[str, Any], baseline: Dict[str, Any]) -> List[str]:
    """What got worse. A changed corpus needs a new baseline, so it is reported rather than compared."""
    if measured["items"] != baseline["items"] or measured["groups"].keys() != baseline["groups"].keys():
        return ["the corpus is not the one of the baseline: record a new baseline"]
    pairs = [("", measured, baseline)] + [(f"{g} ", measured["groups"][g], baseline["groups"][g]) for g in baseline["groups"]]
    worse = []
    for name, now, before in pairs:
        worse += [f"{name}{k} fell from {before[k]} to {now[k]}" for k in ("right", "usable", "rightAtHigh") if k in before and now[k] < before[k]]
        worse += [f"{name}{k} rose from {before[k]} to {now[k]}" for k in ("wrongAtHigh", "withoutAnswer") if k in before and now[k] > before[k]]
    return worse


def write(path: pathlib.Path, value: Any) -> None:
    path.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"wrote {path.relative_to(REPO).as_posix()}")


def run(backend: str, *extra: str) -> pathlib.Path:
    out = HERE / "out" / f"{backend}.jsonl"
    command = ["dotnet", "run", "--no-build", "--project", str(HERE), "--", "--backend", backend, "--out", str(out), *extra]
    if subprocess.run(command, cwd=REPO, timeout=600).returncode != 0:
        raise SystemExit(f"the {backend} run failed")
    return out


def report(meta: Dict[str, Any], rows: List[Row]) -> None:
    result = gate(meta, rows)
    print(f"{meta['backend']}: { {k: v for k, v in measure(rows).items() if k != 'groups'} }")
    print(f"at or above {HIGH}: {result['pooledRightAtHigh']} right of {MIN_POOLED} needed, {result['errorsAtHigh']} wrong; "
          f"precision at least {result['precisionLowerBound']} (95%)")
    for code, t in result["types"].items():
        print(f"  {'red-only' if t['reasons'] else 'yellow-eligible'}  {code}  samples={t['samples']} rightAtHigh={t['rightAtHigh']} {','.join(t['reasons'])}")
    checks = Counter(c for r in rows for c in r["failedChecks"])
    for name, count in sorted(checks.items()):
        print(f"  failed check {name}: {count}")


def offline() -> int:
    subprocess.run(["dotnet", "build", str(HERE), "-nologo", "-v", "q"], cwd=REPO, check=True, timeout=1200)
    baseline = json.loads(BASELINE.read_text(encoding="utf-8"))
    problems: List[str] = []

    # Right answers must still come through the prompt, the parser and the checks; made-up wrong ones must fail the ratchet.
    meta, rows = read_rows(run("oracle"))
    report(meta, rows)
    problems += [f"oracle: {w}" for w in ratchet(measure(rows), baseline["oracle"])]
    if json.loads(THRESHOLDS.read_text(encoding="utf-8")).get("actionVersion") != meta["actionVersion"]:
        problems.append("the Action or its schema changed: the thresholds no longer apply, calibrate again")
    degraded = read_rows(run("degraded"))[1]
    if not any(at_high(r) and r["predicted"] == NOT_OFFERED for r in degraded):
        problems.append("a confident answer that the interpreter refused was not counted as an error")
    if not ratchet(measure(degraded), baseline["oracle"]):
        problems.append("the ratchet did not fail on degraded answers")

    # The recorded answers of the real model, once a live run exists.
    recording = HERE / "recording.jsonl"
    if recording.exists():
        meta, rows = read_rows(run("replay", "--recording", str(recording)))
        report(meta, rows)
        problems += [f"replay: {w}" for w in ratchet(measure(rows), baseline["replay"])]
    else:
        print("no recording of the real model yet: precision is not measured and nothing is calibrated")
    if thresholds(meta, rows) != json.loads(THRESHOLDS.read_text(encoding="utf-8")):
        problems.append("interpreter-thresholds.json is not what the eval gives: run gate.py thresholds")

    for problem in problems:
        print(f"FAIL {problem}")
    return 1 if problems else 0


def main(argv: List[str]) -> int:
    if argv == ["offline"]:
        return offline()
    if len(argv) != 2 or argv[0] not in ("report", "thresholds", "baseline"):
        print(__doc__)
        return 2
    meta, rows = read_rows(pathlib.Path(argv[1]))
    if argv[0] == "report":
        report(meta, rows)
    elif argv[0] == "thresholds":
        write(THRESHOLDS, thresholds(meta, rows))
    else:
        current = json.loads(BASELINE.read_text(encoding="utf-8")) if BASELINE.exists() else {}
        write(BASELINE, {**current, meta["backend"]: measure(rows)})
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
