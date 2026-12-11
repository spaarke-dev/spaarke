"""Offline self-test for the docketing extraction probe (task 013). No network, no model.

Proves the scorer measures what the note claims:
  1. the oracle (answers built from the labels) scores 1.0 on every metric over the whole corpus;
  2. each planted defect is caught by the metric meant to catch it (wrong value, fabricated
     quote, a quote from the wrong place, a distractor number, a negative given a type, a
     missing fact, a spurious fact);
  3. the normalisers accept equivalent spellings and reject different values;
  4. the sample-size maths matches known values (rule of three: 299 items for 99%).

Run from the repository root:  python -E -P tests/eval/docketing-extraction/test_harness_offline.py
Exit 0 = all checks pass. Prints check names and counts only (ADR-015).
"""

from __future__ import annotations

import copy
import json
import pathlib
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import harness  # noqa: E402
import scoring  # noqa: E402

FAILURES = []


def check(name: str, cond: bool) -> None:
    print(("PASS " if cond else "FAIL ") + name)
    if not cond:
        FAILURES.append(name)


def first(items, pred):
    return next(i for i in items if pred(i))


def main() -> int:
    cfg = harness.load_config()
    catalog = harness.load_json(harness.REPO / cfg["catalog"])
    items, _ = harness.load_corpus(cfg)
    positives = [i for i in items if i["label"]["kind"] == "positive"]
    negatives = [i for i in items if i["label"]["kind"] == "negative"]

    # Every labelled fact name is declared in the catalog, and the catalog's per-type facts cover the labels.
    declared = {t["code"]: set(t["facts"]) for t in catalog["actionTypes"]}
    missing = sorted({(i["label"]["actionTypeCode"], f["name"]) for i in positives for f in i["label"]["fields"]
                      if f["name"] not in declared.get(i["label"]["actionTypeCode"], set())})
    check("catalog declares every labelled fact for its Action type", not missing)
    voc_miss = sorted({(f["name"], str(v)) for i in positives for f in i["label"]["fields"]
                       if "vocabulary" in catalog["facts"][f["name"]]
                       for v in scoring.label_values(f["value"]) if str(v) not in catalog["facts"][f["name"]]["vocabulary"]})
    check("every labelled code value is in its fact vocabulary", not voc_miss)

    # 1. Oracle scores 1.0 everywhere.
    rows = [scoring.score_item(i, harness.oracle_answer(i), catalog) for i in items]
    fields = scoring.aggregate_fields(rows)
    check("oracle: every field accuracy is 1.0", all(f["accuracy"] == 1.0 for f in fields.values()))
    check("oracle: every effective accuracy is 1.0", all(f["effectiveAccuracy"] == 1.0 for f in fields.values()))
    check("oracle: every returned value is grounded", scoring.grounding(rows)["groundingRate"] == 1.0)
    check("oracle: every returned value is located at its labelled span",
          all(x["located"] for r in rows for x in r["returned"] if x["name"] in ("baseDate", "assetNumber") or r["kind"] == "positive"))
    cls = scoring.classification(rows)
    check("oracle: classification 1.0 and every negative abstained", cls["positiveAccuracy"] == 1.0 and cls["negativeAbstentionRate"] == 1.0)
    check("oracle: no spurious facts", not any(r["spurious"] for r in rows))
    check("oracle: covers all 184 items", len(rows) == 184 and len(positives) == 144 and len(negatives) == 40)

    # 2. Planted defects.
    item = first(positives, lambda i: i["id"] == "NTC-PAT-CTNF-002")
    good = harness.oracle_answer(item)

    bad = copy.deepcopy(good)
    bad["facts"][0]["values"] = ["P2M"]  # responsePeriod wrong
    r = scoring.score_item(item, bad, catalog)
    check("wrong value is incorrect but still grounded", not r["fields"]["responsePeriod"]["correct"] and r["fields"]["responsePeriod"]["grounded"])

    bad = copy.deepcopy(good)
    bad["facts"][0]["quote"] = "three months"  # paraphrased case: not verbatim
    r = scoring.score_item(item, bad, catalog)
    f = r["fields"]["responsePeriod"]
    check("non-verbatim quote is ungrounded and not effective", f["correct"] and not f["grounded"])
    one = scoring.aggregate_fields([r])["responsePeriod"]
    check("effective accuracy drops for an ungrounded value", one["accuracy"] == 1.0 and one["effectiveAccuracy"] == 0.0)

    bad = copy.deepcopy(good)
    bad["baseDate"]["quote"] = "Commissioner for Patents"  # exists, wrong place
    r = scoring.score_item(item, bad, catalog)
    check("quote from the wrong place is grounded but not located", r["fields"]["baseDate"]["grounded"] and not r["fields"]["baseDate"]["located"])

    multi = first(positives, lambda i: "distractors" in i["label"]["assetMatch"])
    d = multi["label"]["assetMatch"]["distractors"][0]
    bad = harness.oracle_answer(multi)
    bad["assetNumber"] = {"numberKind": d["numberKind"], "normalised": d["normalised"], "quote": d["span"]["text"]}
    r = scoring.score_item(multi, bad, catalog)
    check("distractor number is wrong and flagged", not r["fields"]["assetNumber"]["correct"] and r["fields"]["assetNumber"]["distractorPicked"])

    alt_item = first(positives, lambda i: "alternates" in i["label"]["assetMatch"])
    alt = alt_item["label"]["assetMatch"]["alternates"][0]
    ans = harness.oracle_answer(alt_item)
    ans["assetNumber"] = {"numberKind": alt["numberKind"], "normalised": alt["normalised"], "quote": alt["span"]["text"]}
    r = scoring.score_item(alt_item, ans, catalog)
    check("alternate number of the same right is accepted and located", r["fields"]["assetNumber"]["correct"] and r["fields"]["assetNumber"]["located"])

    neg = negatives[0]
    bad = harness.oracle_answer(neg)
    bad["actionTypeCode"] = "US.PAT.OA.NONFINAL.MAILED"
    r = scoring.score_item(neg, bad, catalog)
    check("negative given a type is a classification error", not r["typeCorrect"])
    c = scoring.classification([r])
    check("negative given a type is counted", c["negativeAbstentionRate"] == 0.0 and len(c["negativesGivenAType"]) == 1)

    bad = copy.deepcopy(good)
    bad["facts"] = [x for x in bad["facts"] if x["name"] != "claimsRejected"]
    bad["facts"].append({"name": "issueFeePeriod", "values": ["P3M"], "quote": "THREE MONTHS"})
    r = scoring.score_item(item, bad, catalog)
    check("missing fact is not present and not correct", not r["fields"]["claimsRejected"]["present"] and not r["fields"]["claimsRejected"]["correct"])
    check("undeclared fact is counted as spurious", r["spurious"] == ["issueFeePeriod"])

    bad = copy.deepcopy(good)
    bad["facts"][0]["values"] = [""]
    bad["facts"][0]["quote"] = ""
    r = scoring.score_item(item, bad, catalog)
    check("a fact with only blank values is not returned", not r["fields"]["responsePeriod"]["present"]
          and all(x["name"] != "responsePeriod" for x in r["returned"]))

    bad = copy.deepcopy(good)
    bad["facts"].append({"name": "responsePeriod", "values": ["P6M"], "quote": "six (6) months"})
    r = scoring.score_item(item, bad, catalog)
    check("a second entry for the same fact is an extra, first entry scored", r["spurious"] == ["responsePeriod"]
          and r["fields"]["responsePeriod"]["correct"])

    r = scoring.score_item(item, None, catalog)
    check("failed call scores as all missing", r["callFailed"] and not any(x["correct"] for x in r["fields"].values()))

    # Threshold sweep finds the lowest zero-error threshold.
    rows2 = [scoring.score_item(i, harness.oracle_answer(i), catalog) for i in positives[:4]]
    for k, row in enumerate(rows2):
        row["confidence"] = [0.9, 0.8, 0.7, 0.6][k]
    rows2[3]["typeCorrect"] = False
    sw = scoring.threshold_sweep(rows2, "confidence")
    check("threshold sweep: lowest zero-error threshold is 0.7", sw["lowestZeroErrorThreshold"]["threshold"] == 0.7)

    # 3. Normalisers.
    check("claim ranges: '1 - 10', 'claims 22' == '1-10', '22'",
          scoring.normalise_values("claimList", ["1 - 10", "claims 22"]) == scoring.normalise_values("claimList", ["1-10", "22"]))
    check("claim ranges: '1-10' != '1-12'", scoring.normalise_values("claimList", ["1-10"]) != scoring.normalise_values("claimList", ["1-12"]))
    check("groups: 'Group I (claims 1-12)' == 'I:1-12'",
          scoring.normalise_values("groupList", ["Group I (claims 1-12)"]) == scoring.normalise_values("groupList", ["I:1-12"]))
    check("groups: 'I:1-12' != 'II:1-12'", scoring.normalise_values("groupList", ["I:1-12"]) != scoring.normalise_values("groupList", ["II:1-12"]))
    check("integer: '28 claims' == 28", scoring.normalise_values("integer", ["28 claims"]) == 28)
    check("code list is order-insensitive", scoring.normalise_values("codeList", ["B", "A"]) == scoring.normalise_values("codeList", ["A", "B"]))
    check("number normalisation strips separators", scoring.normalise_number("18 / 412,345") == "18412345")

    # 4. Sample size and percentiles.
    check("min sample 99% at 0 errors is 299", scoring.min_sample(0.99, 0) == 299)
    check("min sample 99.5% at 0 errors is 598", scoring.min_sample(0.995, 0) == 598)
    lb = scoring.precision_lower_bound(scoring.min_sample(0.99, 1), 1)
    check("min sample 99% at 1 error reaches the bound", lb >= 0.99 and scoring.precision_lower_bound(scoring.min_sample(0.99, 1) - 1, 1) < 0.99)
    check("8 items at 0 errors bound is about 0.688", abs(scoring.precision_lower_bound(8, 0) - 0.6877) < 0.001)
    check("p50/p95 nearest rank", scoring.percentile(list(range(1, 101)), 50) == 50 and scoring.percentile(list(range(1, 101)), 95) == 95)

    # Logprob confidence reads only the actionTypeCode value tokens.
    content = '{"actionTypeCode":"US.TM.NOA.ISSUED","confidence":0.9}'
    toks = ['{"', 'action', 'Type', 'Code', '":"', 'US', '.TM', '.NOA', '.ISSUED', '","', 'confidence', '":', '0', '.9', '}']
    lp = {"content": [{"token": t, "logprob": (-0.1 if t in ("US", ".TM", ".NOA", ".ISSUED", '","') else -5.0)} for t in toks]}
    got = harness.logprob_confidence(content, lp)
    check("logprob confidence multiplies only the code tokens", got is not None and abs(got - 0.606531) < 1e-5)
    lp_pos = {"content": [{"token": t, "logprob": (0.00009 if t == "US" else 0.0)} for t in toks]}
    check("logprob confidence is capped at 1.0", harness.logprob_confidence(content, lp_pos) == 1.0)

    # Synthetic guard: load_corpus refuses an item that is not marked synthetic.
    with tempfile.TemporaryDirectory() as tmp:
        bad_item = copy.deepcopy(item)
        bad_item["synthetic"] = False
        (pathlib.Path(tmp) / "NTC-PAT-CTNF-002.json").write_text(json.dumps(bad_item), encoding="utf-8")
        try:
            harness.load_corpus(cfg, pathlib.Path(tmp))
            refused = False
        except SystemExit:
            refused = True
        (pathlib.Path(tmp) / "NTC-PAT-CTNF-002.json").write_text(json.dumps(item), encoding="utf-8")
        accepted = len(harness.load_corpus(cfg, pathlib.Path(tmp))[0]) == 1
    check("load_corpus refuses synthetic:false and accepts synthetic:true", refused and accepted)

    print(f"{len(FAILURES)} failed")
    return 1 if FAILURES else 0


if __name__ == "__main__":
    sys.exit(main())
