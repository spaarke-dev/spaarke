"""Scoring for the docketing extraction probe (task 013, D-DK-17).

Pure functions, standard library only. Nothing here prints or logs document text
(ADR-015): callers get counts, ids and booleans back.

What is measured, per arm run:
  * field accuracy: a labelled fact counts as correct when the predicted value equals the
    label after normalisation by the fact's type (field-catalog.json factTypes);
  * span grounding: a returned value is grounded when its quote occurs verbatim in one part
    of the item (subject, body, an attachment or the document). This is the deterministic
    check of design 9.0a step 4: a fact without a verified quote is treated as missing, so
    "effective" accuracy counts a value only when it is correct AND grounded;
  * located: the grounded quote overlaps the labelled span (same part, overlapping offsets),
    which shows the quote points at the right place and not at an unrelated repeat;
  * classification (interpret mode): predicted Action type code against the label, NONE
    expected for negatives, plus a confidence threshold sweep for U-11;
  * cost per item and p50/p95 latency.
"""

from __future__ import annotations

import math
import re
from typing import Any, Dict, Iterable, List, Optional, Sequence, Tuple

NONE_CODE = "NONE"

# ---------------------------------------------------------------------------
# Item text access
# ---------------------------------------------------------------------------


def item_parts(item: Dict[str, Any]) -> List[Tuple[str, str]]:
    """Return the item's text parts as (part name, text) in span order."""
    parts: List[Tuple[str, str]] = []
    email = item.get("email")
    if email:
        parts.append(("email.subject", email["subject"]))
        parts.append(("email.body", email["body"]))
    for i, att in enumerate(item.get("attachments") or []):
        parts.append((f"attachment.{i}", att["text"]))
    doc = item.get("document")
    if doc:
        parts.append(("document", doc["text"]))
    return parts


def find_quote(parts: Sequence[Tuple[str, str]], quote: str) -> List[Tuple[str, int, int]]:
    """Every verbatim occurrence of quote, as (part, start, end). Empty quote finds nothing."""
    if not quote:
        return []
    hits: List[Tuple[str, int, int]] = []
    for name, text in parts:
        start = text.find(quote)
        while start != -1:
            hits.append((name, start, start + len(quote)))
            start = text.find(quote, start + 1)
    return hits


def overlaps(hits: Iterable[Tuple[str, int, int]], span: Optional[Dict[str, Any]]) -> bool:
    """True when any hit overlaps the labelled span in the same part."""
    if not span:
        return False
    for part, start, end in hits:
        if part == span["part"] and start < span["end"] and span["start"] < end:
            return True
    return False


# ---------------------------------------------------------------------------
# Normalisation by fact type
# ---------------------------------------------------------------------------

_DASHES = re.compile(r"\s*(?:-|–|—|\bto\b|\bthrough\b)\s*", re.IGNORECASE)


def _norm_claim(v: str) -> str:
    v = re.sub(r"(?i)\bclaims?\b", "", v).strip()
    v = _DASHES.sub("-", v)
    return re.sub(r"\s+", "", v)


def _norm_group(v: str) -> str:
    v = v.upper()
    v = re.sub(r"\b(GROUP|INVENTION|CLAIMS?)\b", "", v)
    v = v.replace("(", ":").replace(")", "")
    v = _DASHES.sub("-", v)
    v = re.sub(r"\s+", "", v)
    v = re.sub(r":+", ":", v)
    return v.strip(":")


def normalise_values(fact_type: str, values: Sequence[Any]) -> Any:
    """Normalise a fact's value(s) to a comparable form. Lists compare as sets."""
    vals = [str(v).strip() for v in values if str(v).strip() != ""]
    if fact_type in ("date", "duration", "code", "text"):
        return vals[0].upper() if len(vals) == 1 else (None if not vals else tuple(sorted(v.upper() for v in vals)))
    if fact_type == "integer":
        if len(vals) != 1:
            return None
        digits = re.sub(r"[^0-9]", "", vals[0])
        return int(digits) if digits else None
    if fact_type == "codeList":
        return frozenset(v.upper() for v in vals) or None
    if fact_type == "claimList":
        return frozenset(_norm_claim(v) for v in vals) or None
    if fact_type == "groupList":
        return frozenset(_norm_group(v) for v in vals) or None
    raise ValueError(f"unknown fact type {fact_type}")


def label_values(value: Any) -> List[Any]:
    return list(value) if isinstance(value, list) else [value]


def normalise_number(v: str) -> str:
    return re.sub(r"[^A-Za-z0-9]", "", v or "").upper()


# ---------------------------------------------------------------------------
# Per-item scoring
# ---------------------------------------------------------------------------


def _has_value(values: Any) -> bool:
    """A fact counts as returned only when at least one value is non-blank."""
    return bool(values) and any(str(v).strip() for v in values)


def _blank_output() -> Dict[str, Any]:
    return {
        "actionTypeCode": NONE_CODE,
        "confidence": 0.0,
        "baseDate": {"kind": NONE_CODE, "value": "", "quote": ""},
        "assetNumber": {"numberKind": NONE_CODE, "normalised": "", "quote": ""},
        "facts": [],
    }


def score_item(item: Dict[str, Any], output: Optional[Dict[str, Any]], catalog: Dict[str, Any]) -> Dict[str, Any]:
    """Score one model output against one corpus item. Returns booleans and ids only."""
    out = output if output is not None else _blank_output()
    parts = item_parts(item)
    label = item["label"]
    fact_types = {name: spec["type"] for name, spec in catalog["facts"].items()}
    pred_code = out.get("actionTypeCode") or NONE_CODE
    row: Dict[str, Any] = {
        "id": item["id"],
        "kind": label["kind"],
        "channel": item["channel"],
        "predictedType": pred_code,
        "confidence": out.get("confidence"),
        "fields": {},
        "returned": [],
        "spurious": [],
        "callFailed": output is None,
    }

    # Every returned value with a non-empty quote or value is checked for grounding.
    def ground(value_present: bool, quote: str, span: Optional[Dict[str, Any]], name: str) -> Dict[str, Any]:
        hits = find_quote(parts, quote)
        rec = {"name": name, "grounded": bool(hits), "located": overlaps(hits, span)}
        if value_present:
            row["returned"].append(rec)
        return rec

    if label["kind"] == "negative":
        row["expectedType"] = NONE_CODE
        row["typeCorrect"] = pred_code == NONE_CODE
        # Grounding still applies to anything the model returned for a negative.
        bd = out.get("baseDate") or {}
        if bd.get("value"):
            ground(True, bd.get("quote", ""), None, "baseDate")
        an = out.get("assetNumber") or {}
        if an.get("normalised"):
            got = normalise_number(an.get("normalised", ""))
            exp = label.get("assetMatch")
            rec = ground(True, an.get("quote", ""), exp["span"] if exp else None, "assetNumber")
            if exp:
                ok = got == exp["normalised"]
                row["fields"]["assetNumber"] = {"correct": ok, "grounded": rec["grounded"], "located": rec["located"], "present": True}
        for f in out.get("facts") or []:
            if _has_value(f.get("values")):
                ground(True, f.get("quote", ""), None, f.get("name", "?"))
                row["spurious"].append(f.get("name", "?"))
        return row

    row["expectedType"] = label["actionTypeCode"]
    row["recognition"] = label["recognition"]["expected"]
    row["typeCorrect"] = pred_code == label["actionTypeCode"]

    # Base date.
    bd = out.get("baseDate") or {}
    exp_bd = label["baseDate"]
    present = bool(bd.get("value"))
    rec = ground(present, bd.get("quote", ""), exp_bd["span"], "baseDate")
    row["fields"]["baseDate"] = {
        "correct": present and bd.get("value", "").strip() == exp_bd["value"],
        "kindCorrect": (bd.get("kind") or NONE_CODE) == exp_bd["kind"],
        "grounded": rec["grounded"] if present else False,
        "located": rec["located"] if present else False,
        "present": present,
    }

    # Asset number: the expected number or an alternate of the same right counts; a distractor is an error.
    an = out.get("assetNumber") or {}
    exp_an = label["assetMatch"]
    got = normalise_number(an.get("normalised", ""))
    present = bool(got)
    accepted = {exp_an["normalised"]} | {a["normalised"] for a in exp_an.get("alternates") or []}
    distractors = {d["normalised"] for d in exp_an.get("distractors") or []}
    rec = ground(present, an.get("quote", ""), exp_an["span"], "assetNumber")
    located = rec["located"] or any(overlaps(find_quote(parts, an.get("quote", "")), a["span"]) for a in exp_an.get("alternates") or [])
    row["fields"]["assetNumber"] = {
        "correct": present and got in accepted,
        "distractorPicked": present and got in distractors,
        "grounded": rec["grounded"] if present else False,
        "located": located if present else False,
        "present": present,
    }

    # Declared facts.
    predicted: Dict[str, Dict[str, Any]] = {}
    for f in out.get("facts") or []:
        name = f.get("name")
        if not name or not _has_value(f.get("values")):
            continue
        if name in predicted:
            # A second entry for the same fact is not scored; it is counted as an extra.
            ground(True, f.get("quote", ""), None, name)
            row["spurious"].append(name)
            continue
        predicted[name] = f
    labelled = {f["name"]: f for f in label["fields"]}
    for name, lf in labelled.items():
        ftype = fact_types[name]
        pf = predicted.get(name)
        present = pf is not None
        correct = False
        grounded = located = False
        if present:
            correct = normalise_values(ftype, pf["values"]) == normalise_values(ftype, label_values(lf["value"]))
            rec = ground(True, pf.get("quote", ""), lf["span"], name)
            grounded, located = rec["grounded"], rec["located"]
        row["fields"][name] = {"correct": correct, "grounded": grounded, "located": located, "present": present}
    for name, pf in predicted.items():
        if name not in labelled:
            ground(True, pf.get("quote", ""), None, name)
            row["spurious"].append(name)
    return row


# ---------------------------------------------------------------------------
# Aggregation
# ---------------------------------------------------------------------------


def percentile(values: Sequence[float], p: float) -> Optional[float]:
    """Nearest-rank percentile (p in 0..100). None for an empty list."""
    if not values:
        return None
    ordered = sorted(values)
    rank = max(1, math.ceil(p / 100.0 * len(ordered)))
    return ordered[rank - 1]


def _rate(n: int, d: int) -> Optional[float]:
    return round(n / d, 4) if d else None


def aggregate_fields(rows: Sequence[Dict[str, Any]]) -> Dict[str, Dict[str, Any]]:
    stats: Dict[str, Dict[str, int]] = {}
    for r in rows:
        if r["kind"] != "positive":
            continue
        for name, fr in r["fields"].items():
            s = stats.setdefault(name, {"labelled": 0, "present": 0, "correct": 0, "grounded": 0, "correctAndGrounded": 0, "located": 0, "distractorPicked": 0})
            s["labelled"] += 1
            s["present"] += int(fr["present"])
            s["correct"] += int(fr["correct"])
            s["grounded"] += int(fr["grounded"])
            s["correctAndGrounded"] += int(fr["correct"] and fr["grounded"])
            s["located"] += int(fr["located"])
            s["distractorPicked"] += int(fr.get("distractorPicked", False))
    out: Dict[str, Dict[str, Any]] = {}
    for name, s in sorted(stats.items()):
        out[name] = dict(s)
        out[name]["accuracy"] = _rate(s["correct"], s["labelled"])
        out[name]["effectiveAccuracy"] = _rate(s["correctAndGrounded"], s["labelled"])
        out[name]["groundingRate"] = _rate(s["grounded"], s["present"])
    return out


def micro(fields: Dict[str, Dict[str, Any]], names: Optional[Iterable[str]] = None) -> Dict[str, Any]:
    keys = list(names) if names is not None else list(fields)
    lab = sum(fields[k]["labelled"] for k in keys if k in fields)
    cor = sum(fields[k]["correct"] for k in keys if k in fields)
    cag = sum(fields[k]["correctAndGrounded"] for k in keys if k in fields)
    return {"labelled": lab, "correct": cor, "accuracy": _rate(cor, lab), "effectiveAccuracy": _rate(cag, lab)}


def grounding(rows: Sequence[Dict[str, Any]]) -> Dict[str, Any]:
    returned = [rec for r in rows for rec in r["returned"]]
    g = sum(1 for rec in returned if rec["grounded"])
    return {"returnedValues": len(returned), "grounded": g, "groundingRate": _rate(g, len(returned)),
            "ungroundedByName": count_by(rec["name"] for rec in returned if not rec["grounded"])}


def count_by(it: Iterable[str]) -> Dict[str, int]:
    d: Dict[str, int] = {}
    for k in it:
        d[k] = d.get(k, 0) + 1
    return dict(sorted(d.items()))


def classification(rows: Sequence[Dict[str, Any]]) -> Dict[str, Any]:
    pos = [r for r in rows if r["kind"] == "positive"]
    neg = [r for r in rows if r["kind"] == "negative"]
    per_type: Dict[str, Dict[str, int]] = {}
    for r in pos:
        s = per_type.setdefault(r["expectedType"], {"items": 0, "correct": 0, "abstained": 0})
        s["items"] += 1
        s["correct"] += int(r["typeCorrect"])
        s["abstained"] += int(r["predictedType"] == NONE_CODE)
    confusions = count_by(f"{r['expectedType']} -> {r['predictedType']}" for r in pos if not r["typeCorrect"])
    neg_wrong = count_by(f"{r['id']} -> {r['predictedType']}" for r in neg if not r["typeCorrect"])
    by_rec: Dict[str, Dict[str, int]] = {}
    for r in pos:
        s = by_rec.setdefault(r["recognition"], {"items": 0, "correct": 0})
        s["items"] += 1
        s["correct"] += int(r["typeCorrect"])
    return {
        "positives": len(pos),
        "positiveAccuracy": _rate(sum(r["typeCorrect"] for r in pos), len(pos)),
        "positiveAbstained": sum(1 for r in pos if r["predictedType"] == NONE_CODE),
        "negatives": len(neg),
        "negativesAbstainedCorrectly": sum(1 for r in neg if r["typeCorrect"]),
        "negativeAbstentionRate": _rate(sum(r["typeCorrect"] for r in neg), len(neg)),
        "byRecognition": {k: dict(v, accuracy=_rate(v["correct"], v["items"])) for k, v in sorted(by_rec.items())},
        "byActionType": {k: dict(v, accuracy=_rate(v["correct"], v["items"])) for k, v in sorted(per_type.items())},
        "confusions": confusions,
        "negativesGivenAType": neg_wrong,
    }


def threshold_sweep(rows: Sequence[Dict[str, Any]], key: str) -> Dict[str, Any]:
    """Precision and coverage when only predictions with score >= t are pre-selected.

    A prediction is any non-NONE code. It is correct when it equals the label (a negative
    has no correct code). Coverage is pre-selected correct positives over all positives.
    Returns the sweep and the lowest threshold with zero errors at or above it.
    """
    scored = [(r.get(key), r) for r in rows if r["predictedType"] != NONE_CODE and r.get(key) is not None]
    positives = sum(1 for r in rows if r["kind"] == "positive")
    thresholds = sorted({round(s, 6) for s, _ in scored})
    sweep = []
    zero_error_threshold = None
    for t in thresholds:
        sel = [r for s, r in scored if s >= t]
        correct = sum(1 for r in sel if r["kind"] == "positive" and r["typeCorrect"])
        errors = len(sel) - correct
        sweep.append({"threshold": t, "selected": len(sel), "correct": correct, "errors": errors,
                      "precision": _rate(correct, len(sel)), "coverage": _rate(correct, positives)})
        if errors == 0 and zero_error_threshold is None:
            zero_error_threshold = {"threshold": t, "selected": len(sel), "coverage": _rate(correct, positives)}
    # Keep the report short: the 12 lowest-threshold points where errors change, plus the zero-error point.
    compact = []
    last_errors = None
    for p in sweep:
        if p["errors"] != last_errors:
            compact.append(p)
            last_errors = p["errors"]
    return {"score": key, "predictions": len(scored), "points": compact, "lowestZeroErrorThreshold": zero_error_threshold}


# ---------------------------------------------------------------------------
# Sample size for a precision claim (U-11)
# ---------------------------------------------------------------------------


def _binom_cdf(k: int, n: int, p: float) -> float:
    """P(X <= k) for X ~ Binomial(n, p), computed in log space."""
    if p <= 0.0:
        return 1.0
    if p >= 1.0:
        return 1.0 if k >= n else 0.0
    total = 0.0
    lp, lq = math.log(p), math.log1p(-p)
    for i in range(0, k + 1):
        total += math.exp(math.lgamma(n + 1) - math.lgamma(i + 1) - math.lgamma(n - i + 1) + i * lp + (n - i) * lq)
    return min(1.0, total)


def precision_lower_bound(n: int, errors: int, confidence: float = 0.95) -> float:
    """One-sided exact (Clopper-Pearson) lower bound on precision after n items with `errors` wrong."""
    if n <= 0:
        return 0.0
    if errors <= 0:
        return (1.0 - confidence) ** (1.0 / n)
    # Error-rate upper bound u solves P(X <= errors | n, u) = 1 - confidence; bisection.
    lo, hi = 0.0, 1.0
    for _ in range(80):
        mid = (lo + hi) / 2.0
        if _binom_cdf(errors, n, mid) > 1.0 - confidence:
            lo = mid
        else:
            hi = mid
    return 1.0 - hi


def min_sample(target_precision: float, errors: int = 0, confidence: float = 0.95, limit: int = 100000) -> Optional[int]:
    """Smallest n whose lower bound with `errors` wrong reaches target_precision."""
    if errors == 0:
        return math.ceil(math.log(1.0 - confidence) / math.log(target_precision))
    n = errors + 1
    step = 64
    while n <= limit and precision_lower_bound(n, errors, confidence) < target_precision:
        n += step
    if n > limit:
        return None
    n = max(errors + 1, n - step)
    while precision_lower_bound(n, errors, confidence) < target_precision:
        n += 1
    return n
