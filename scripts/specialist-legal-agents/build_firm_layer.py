"""build_firm_layer.py - the firm layer body for the one active Firm-layer sprk_agentprofile row (specialist-legal-agents-contracts-r2 task 042).

Reuses scripts/legal-agents/positions_seed_lint.py (task 001): every baseline playbook of the five contract practices
(nda: Mutual, Disclosing, Receiving; msa; services; licence; dpa) is mapped onto AgentPosition (one position per '## topic:' block,
its Preferred line, source 'firm') and linted. A block that has a Fallback line keeps it: the position's text is then
"<Preferred> Acceptable fallback: <Fallback>" (owner decision 2026-12-30; the text stays plain, spec Q7). The words "Acceptable fallback:"
are read by the agreement-position-plan and agreement-redline-summary prompts; tests/test_build_firm_layer.py holds the three together.
It also adds the four authority members the firm layer must state (FR-03, task 003:
a firm layer missing any of them is refused) and refuses on any finding other than the JOINED advisory (task 001 keeps a JOINED
baseline; the compiler does not refuse joined text).

Usage: py -3 scripts/specialist-legal-agents/build_firm_layer.py --gate-floor Tier0 --tool spaarke_review_agreement ...
       --model-tier Fast --model-tier Standard --model-tier Reasoning --default-model-tier Standard --out <file>
Exit codes: 0 written, 1 refused (a finding other than JOINED, a layer the schema refuses, a repeated topic and side, or too many positions for one type).
"""
import argparse
import collections
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(HERE), "legal-agents"))
import positions_seed_lint as lint  # noqa: E402  (read-only reuse)

GATE_TIERS = ("Tier0", "Tier1", "Tier2a", "Tier2b", "Tier2c", "Tier3", "Tier4")  # GateRiskTier member names
MODEL_TIERS = ("Fast", "Standard", "Reasoning")  # AiModelTier member names
FALLBACK_LABEL = "Acceptable fallback:"  # the prompts name it; change all three together
MAX_POSITIONS_PER_TYPE = 200  # AgentProfileCompiler.MaxPositionsPerType


def position_text(preferred, fallback):
    """The text the reviewer model and the attorney read: the Preferred line, and the Fallback line when the playbook has one."""
    return f"{preferred} {FALLBACK_LABEL} {fallback}" if fallback else preferred


def build(gate_floor, tools, model_tiers, default_tier):
    positions, refusals, seen = [], [], set()
    for practice in lint.DEFAULT_PRACTICES:
        for path in lint.baseline_files(practice):
            document, findings = lint.lint_playbook(path, practice)
            rel = os.path.relpath(path, lint.REPO).replace("\\", "/")
            refusals += [f"{rel}: {f['code']} {f.get('topicId', '')}" for f in findings if f["code"] != "JOINED"]
            positions_here = (document or {}).get("positions", [])
            fallbacks = lint.fallbacks_from_playbook(path, lint.load_catalogue(practice)) if positions_here else {}
            for p in positions_here:
                key = (p["topicId"], p["onBehalfOf"])
                if key in seen:
                    refusals.append(f"{rel}: DUPLICATE {p['topicId']} / {p['onBehalfOf']}")
                    continue
                seen.add(key)
                positions.append({"topicId": p["topicId"], "onBehalfOf": p["onBehalfOf"],
                                  "text": position_text(p["text"], fallbacks.get(p["topicId"])), "source": "firm"})
    per_type = collections.Counter(p["topicId"].split(".")[0] for p in positions)
    refusals += [f"{t}: {n} positions, over {MAX_POSITIONS_PER_TYPE}" for t, n in per_type.items() if n > MAX_POSITIONS_PER_TYPE]
    layer = {
        "layer": "firm",
        "gateFloor": gate_floor,
        "allowedTools": sorted(set(tools)),
        "allowedModelTiers": [t for t in MODEL_TIERS if t in model_tiers],
        "defaultModelTier": default_tier,
        "positions": positions,
    }
    refusals += [f"{f['code']} {f['message']}" for f in lint.schema_findings(layer)]  # the text with its fallback, not only the Preferred line
    return layer, per_type, refusals


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--gate-floor", required=True, choices=GATE_TIERS)
    ap.add_argument("--tool", action="append", required=True)
    ap.add_argument("--model-tier", action="append", required=True, choices=MODEL_TIERS)
    ap.add_argument("--default-model-tier", required=True, choices=MODEL_TIERS)
    ap.add_argument("--out", required=True)
    args = ap.parse_args(argv)
    if args.default_model_tier not in args.model_tier:
        print("refused: the default model tier must be one of the allowed tiers", file=sys.stderr)
        return 1
    layer, per_type, refusals = build(args.gate_floor, args.tool, args.model_tier, args.default_model_tier)
    if refusals:
        print("refused:\n  " + "\n  ".join(refusals), file=sys.stderr)
        return 1
    with open(args.out, "w", encoding="utf-8", newline="\n") as f:
        json.dump(layer, f, ensure_ascii=False, separators=(",", ":"))
    print(json.dumps({"positions": len(layer["positions"]), "perType": dict(sorted(per_type.items()))}))
    return 0


if __name__ == "__main__":
    sys.exit(main())
