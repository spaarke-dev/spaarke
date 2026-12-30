"""positions_seed_lint.py - validate agent positions and lint seed positions (FR-08, FR-12).

Python 3 standard library plus jsonschema and PyYAML (both already used by the accelerator build tests).

What it does
  1. Maps the accelerator's Markdown positions onto the AgentPosition shape:
       - a playbook baseline (practices/<type>/positions/baseline-*.md): each '## topic:' block becomes one position
         (topicId = the topic id, onBehalfOf = the playbook's Side, text = its Preferred line, source = 'firm');
       - a profile's '## House positions' section: each 'topic id: position' line becomes one position for the side
         given with --side.
     Parsing is playbook_parse.py's (read only; SIDES, allowed_sides, parse and house_positions are reused, not forked).
  2. Validates the result against core/schemas/agent-positions.schema.json.
  3. Reports what the schema cannot express:
       UNKNOWN_TOPIC   the topic id is not a live id of the practice's topics.yaml
       MISSING_SIDE    onBehalfOf is absent
       SIDE_NOT_FOR_TOPIC  the side is valid but the catalogue says the topic does not apply to it
       JOINED          the text states more than one thing (FR-12), see joined_reasons()
       DUPLICATE       the same topic and side appear twice
       SOURCE_MISMATCH a position's source differs from its layer body's layer
       UNMAPPED        a profile house line with no usable topic id
       PARSE           the playbook does not parse
       SCHEMA          any other schema violation

Usage (PowerShell):
  python scripts/legal-agents/positions_seed_lint.py                       # the five contract practices' baselines
  python scripts/legal-agents/positions_seed_lint.py --practice msa --practice dpa
  python scripts/legal-agents/positions_seed_lint.py --profile legal-profile.md --practice nda --side mutual
  python scripts/legal-agents/positions_seed_lint.py --json

Exit codes: 0 clean, 1 findings, 2 bad input (missing file, unreadable catalogue).
"""
import argparse
import json
import os
import re
import sys

import jsonschema
import yaml

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
ACCELERATORS = os.path.join(REPO, "src", "accelerators")
ENGINES = os.path.join(ACCELERATORS, "core", "engines")
PRACTICES_DIR = os.path.join(ACCELERATORS, "practices")
SCHEMA_PATH = os.path.join(ACCELERATORS, "core", "schemas", "agent-positions.schema.json")
SCHEMA_FALLBACK = os.path.join(HERE, "schemas", "agent-positions.schema.json")  # used only if acclerator-r1 declines the core file

sys.path.insert(0, ENGINES)
import playbook_parse  # noqa: E402  (read-only reuse: SIDES, allowed_sides, parse, house_positions)

DEFAULT_PRACTICES = ("nda", "msa", "services", "licence", "dpa")
LAYER_SOURCE = "firm"  # the accelerator baselines are the firm default (design: "the NDA standard as the firm default")


# --------------------------------------------------------------------------- schema and catalogue

def schema_path():
    return SCHEMA_PATH if os.path.isfile(SCHEMA_PATH) else SCHEMA_FALLBACK


def load_schema(path=None):
    with open(path or schema_path(), encoding="utf-8") as f:
        return json.load(f)


def load_catalogue(practice):
    """{topic id: set(sides)} of the practice's live topics (practices/<practice>/topics.yaml)."""
    path = os.path.join(PRACTICES_DIR, practice, "topics.yaml")
    with open(path, encoding="utf-8") as f:
        data = yaml.safe_load(f)
    return {t["id"]: set(t.get("sides", [])) for t in data["topics"] if t.get("status", "active") != "retired"}


def baseline_files(practice):
    folder = os.path.join(PRACTICES_DIR, practice, "positions")
    return sorted(os.path.join(folder, n) for n in os.listdir(folder) if n.lower().endswith(".md"))


# --------------------------------------------------------------------------- joined-position heuristic (FR-12)

_SENTENCE_RE = re.compile(r"(?<=[.!?])\s+(?=[A-Z(])")
_ENUM_RE = re.compile(r"(?:^|[\s(;,:])\(?(?:[a-z]|[ivx]{1,4}|\d)\)\s")
_MODAL_AFTER_AND_RE = re.compile(
    r"(?:[,;]|\band\b)\s*(?:and\s+)?(?:(?:the|a|an|any|each|either|neither)\s+)?[\w'/-]+(?:\s+[\w'/-]+){0,4}?\s+"
    r"(?:shall|must|may|will|can|cannot|should)\b", re.IGNORECASE)
_MIN_FRAGMENT_WORDS = 3


def joined_reasons(text):
    """Why this text states more than one thing, as a list of short reasons (empty when it states one).

    Deterministic and deliberately simple (a heuristic, not a parser):
      - more than one sentence;
      - a semicolon separating two fragments of three or more words each;
      - two or more enumeration markers '(a) ... (b) ...';
      - a conjunction or comma that starts a second modal clause ('..., and the supplier must ...').
    Alternatives inside one obligation ('either party may terminate on notice or on insolvency') are not flagged."""
    reasons = []
    t = " ".join(text.split())
    sentences = [s for s in _SENTENCE_RE.split(t) if len(s.split()) >= _MIN_FRAGMENT_WORDS]
    if len(sentences) > 1:
        reasons.append(f"{len(sentences)} sentences")
    for s in sentences or [t]:
        frags = [f for f in re.split(r";\s*", s) if len(f.split()) >= _MIN_FRAGMENT_WORDS]
        if len(frags) > 1:
            reasons.append(f"{len(frags)} clauses joined by semicolons")
            break
    if len(_ENUM_RE.findall(t)) >= 2:
        reasons.append("an enumerated list")
    # A second modal clause: the first modal verb is the main obligation, any later 'X must/may/shall' after
    # a comma, semicolon or 'and' starts another one.
    modals = list(re.finditer(r"\b(shall|must|may|will|can|cannot|should)\b", t, re.IGNORECASE))
    if len(modals) >= 2 and _MODAL_AFTER_AND_RE.search(t[modals[0].end():]):
        reasons.append("a second obligation after 'and' or a comma")
    return reasons


# --------------------------------------------------------------------------- mapping Markdown -> AgentPosition

def _catalogue_for_parse(playbook_text, catalogue):
    """playbook_parse.parse rejects unknown topic ids outright; add them so structure errors still surface and the
    unknown ids are reported by this lint as UNKNOWN_TOPIC instead."""
    cat = dict(catalogue)
    side = set(playbook_parse.allowed_sides(catalogue))
    for line in playbook_text.splitlines():
        m = playbook_parse.TOPIC_RE.match(line.rstrip())
        if m and m.group("id") not in cat:
            cat[m.group("id")] = side
    return cat


def positions_from_playbook(path, catalogue):
    """(document, findings) for a playbook baseline. One position per '## topic:' block (its Preferred line)."""
    with open(path, encoding="utf-8-sig") as f:
        text = f.read()
    try:
        parsed = playbook_parse.parse(text, _catalogue_for_parse(text, catalogue))
    except playbook_parse.FormatError as ex:
        return {"layer": LAYER_SOURCE, "positions": []}, [
            {"code": "PARSE", "topicId": None, "message": f"{os.path.basename(path)}: {d}"} for d in ex.args[0]]
    side = parsed["meta"].get("side")
    positions = []
    for t in parsed["topics"]:
        pos = {"topicId": t["id"], "text": t["preferred"], "source": LAYER_SOURCE}
        if side:
            pos["onBehalfOf"] = side
        positions.append(pos)
    return {"layer": LAYER_SOURCE, "positions": positions}, []


def fallbacks_from_playbook(path, catalogue):
    """{topic id: its Fallback line} of a playbook baseline, for the topics that have one ('n/a' is none). A position is still its
    Preferred line alone here, so the JOINED check keeps judging one thing; build_firm_layer.py adds the fallback to the text."""
    with open(path, encoding="utf-8-sig") as f:
        text = f.read()
    parsed = playbook_parse.parse(text, _catalogue_for_parse(text, catalogue))
    return {t["id"]: t["fallback"] for t in parsed["topics"] if t["fallback"]}


def positions_from_profile(path, catalogue, side):
    """(document, findings) for a profile's '## House positions' section, all held for `side`."""
    with open(path, encoding="utf-8-sig") as f:
        text = f.read()
    house, unmapped, warnings = playbook_parse.house_positions(text, catalogue)
    positions = []
    for h in house:
        pos = {"topicId": h["topic"], "text": h["position"], "source": LAYER_SOURCE}
        if side:
            pos["onBehalfOf"] = side
        positions.append(pos)
    findings = [{"code": "UNMAPPED", "topicId": None, "message": f"house line has no usable topic id: {u}"}
                for u in unmapped]
    return {"layer": LAYER_SOURCE, "positions": positions}, findings


# --------------------------------------------------------------------------- checks

def schema_findings(document, schema=None):
    """Schema violations, mapped to finding codes (a required onBehalfOf missing is MISSING_SIDE)."""
    schema = schema or load_schema()
    out = []
    validator = jsonschema.Draft202012Validator(schema)
    for err in sorted(validator.iter_errors(document), key=lambda e: list(e.absolute_path)):
        path = list(err.absolute_path)
        topic = None
        if len(path) >= 2 and path[0] == "positions" and isinstance(path[1], int):
            try:
                topic = document["positions"][path[1]].get("topicId")
            except (KeyError, IndexError, AttributeError):
                topic = None
        code = "SCHEMA"
        if err.validator == "required" and "onBehalfOf" in str(err.message):
            code = "MISSING_SIDE"
        where = "/".join(str(p) for p in path) or "(document)"
        out.append({"code": code, "topicId": topic, "message": f"{where}: {err.message}"})
    return out


def semantic_findings(document, catalogue):
    """Checks the schema cannot express: catalogue membership, side fit, joined text, duplicates, source."""
    out = []
    seen = set()
    layer = document.get("layer")
    for pos in document.get("positions", []):
        if not isinstance(pos, dict):
            continue
        tid, side, text = pos.get("topicId"), pos.get("onBehalfOf"), pos.get("text")
        if tid is not None and tid not in catalogue:
            out.append({"code": "UNKNOWN_TOPIC", "topicId": tid,
                        "message": f"{tid} is not a live topic id in the catalogue"})
        elif tid is not None and side and side not in catalogue[tid]:
            out.append({"code": "SIDE_NOT_FOR_TOPIC", "topicId": tid,
                        "message": f"{tid} does not apply to side {side!r} (catalogue sides: {sorted(catalogue[tid])})"})
        if isinstance(text, str):
            reasons = joined_reasons(text)
            if reasons:
                out.append({"code": "JOINED", "topicId": tid,
                            "message": f"{tid} states more than one thing: {'; '.join(reasons)}"})
        key = (tid, side)
        if tid is not None and key in seen:
            out.append({"code": "DUPLICATE", "topicId": tid, "message": f"{tid} for {side!r} appears twice"})
        seen.add(key)
        if layer and pos.get("source") and pos["source"] != layer:
            out.append({"code": "SOURCE_MISMATCH", "topicId": tid,
                        "message": f"{tid} has source {pos['source']!r} in a {layer!r} layer body"})
    return out


def lint_document(document, catalogue, schema=None):
    """All findings for one AgentPosition document."""
    return schema_findings(document, schema) + semantic_findings(document, catalogue)


def lint_playbook(path, practice, schema=None):
    """(document, findings) for one practice baseline file."""
    catalogue = load_catalogue(practice)
    document, findings = positions_from_playbook(path, catalogue)
    if not findings:  # a playbook that does not parse has no positions to check further
        findings = lint_document(document, catalogue, schema)
    return document, findings


# --------------------------------------------------------------------------- command line

def main(argv=None):
    ap = argparse.ArgumentParser(description="Validate and lint agent positions (FR-08, FR-12).")
    ap.add_argument("--practice", action="append", help="practice id (repeatable); default: nda msa services licence dpa")
    ap.add_argument("--profile", help="lint a profile's '## House positions' instead of the practice baselines")
    ap.add_argument("--side", help="onBehalfOf for --profile lines (the profile's role)")
    ap.add_argument("--json", action="store_true", help="print the report as JSON")
    a = ap.parse_args(argv)
    practices = a.practice or list(DEFAULT_PRACTICES)
    try:
        schema = load_schema()
        report = []
        for practice in practices:
            if a.profile:
                catalogue = load_catalogue(practice)
                document, findings = positions_from_profile(a.profile, catalogue, a.side)
                findings += lint_document(document, catalogue, schema)
                report.append({"practice": practice, "file": a.profile, "positions": len(document["positions"]),
                               "findings": findings})
            else:
                for path in baseline_files(practice):
                    document, findings = lint_playbook(path, practice, schema)
                    report.append({"practice": practice, "file": os.path.relpath(path, REPO).replace(os.sep, "/"),
                                   "positions": len(document["positions"]), "findings": findings})
    except (OSError, ValueError, KeyError, yaml.YAMLError) as ex:
        print(json.dumps({"error": f"{type(ex).__name__}: {ex}"}), file=sys.stderr)
        return 2
    total = sum(len(r["findings"]) for r in report)
    sys.stdout.reconfigure(encoding="utf-8")
    if a.json:
        print(json.dumps({"findings": total, "files": report}, ensure_ascii=False, indent=1))
    else:
        for r in report:
            print(f"{r['file']}: {r['positions']} positions, {len(r['findings'])} findings")
            for f in r["findings"]:
                print(f"  [{f['code']}] {f['message']}")
        print(f"total findings: {total}")
    return 1 if total else 0


if __name__ == "__main__":
    sys.exit(main())
