"""Offline tests of gate.py. Run: python -E -P tests/eval/docketing-interpreter/test_gate.py"""

import contextlib
import io
import json
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import gate  # noqa: E402

CODES = [f"T{i}" for i in range(10)]


def meta(backend="replay"):
    return {"backend": backend, "actionVersion": "v", "model": "m", "answeredBy": ["m-2025-04-14"], "answeredFor": ["v"], "lineEndings": ["linux"], "modelTier": "Fast", "candidates": CODES}


def row(expected, predicted=None, score=0.9995, band="Yellow", notice=True):
    return {"id": "x", "notice": notice, "group": expected, "expected": expected, "predicted": predicted or expected, "score": score, "band": band, "failedChecks": []}


def full():
    """300 right answers, 30 of each type: just enough."""
    return [row(c) for c in CODES for _ in range(30)]


def red(rows, backend="replay"):
    return {r["actionTypeCode"]: r["reasons"] for r in gate.thresholds(meta(backend), rows)["redOnly"]}


class GateTests(unittest.TestCase):
    def test_enough_right_answers_calibrate_every_type(self):
        result = gate.thresholds(meta(), full())
        self.assertEqual(result["status"], "provisional")
        self.assertEqual(result["highThresholds"], {c: 0.999 for c in CODES})
        self.assertGreaterEqual(gate.gate(meta(), full())["precisionLowerBound"], 0.99)

    def test_made_up_answers_never_calibrate(self):
        result = gate.thresholds(meta("oracle"), full())
        self.assertEqual((result["status"], result["highThresholds"]), ("notCalibrated", {}))

    def test_the_answering_model_is_in_the_thresholds(self):
        self.assertEqual(gate.thresholds(meta(), full())["answeringModel"], "m-2025-04-14")

    def test_answers_of_an_unknown_model_or_of_two_never_calibrate(self):
        for names in (None, [], [""], [" "], ["m"], ["gpt-4.1-mini"], ["", "m-2025-04-14"], ["m-2025-04-14", "m-2026-01-01"]):
            result = gate.thresholds({**meta(), "answeredBy": names}, full())
            self.assertEqual((result["status"], result["highThresholds"], result["answeringModel"]), ("notCalibrated", {}, None), names)
            self.assertTrue(all(r["reasons"] == ["modelNotKnown"] for r in result["redOnly"]), names)

    def test_answers_for_an_unknown_action_version_or_for_another_never_calibrate(self):
        for versions in (None, [], [""], ["w"], ["", "v"], ["v", "w"]):
            result = gate.thresholds({**meta(), "answeredFor": versions}, full())
            self.assertEqual((result["status"], result["highThresholds"]), ("notCalibrated", {}), versions)
            self.assertTrue(all(r["reasons"] == ["actionVersionNotKnown"] for r in result["redOnly"]), versions)

    def test_an_action_without_a_version_never_calibrates(self):
        for version in (None, ""):  # One with reference knowledge has none.
            result = gate.thresholds({**meta(), "actionVersion": version, "answeredFor": [version]}, full())
            self.assertEqual((result["status"], result["highThresholds"]), ("notCalibrated", {}), version)

    def test_answers_for_a_request_with_other_line_endings_never_calibrate(self):
        for endings in (None, [], [""], ["windows"], ["linux", "windows"]):
            result = gate.thresholds({**meta(), "lineEndings": endings}, full())
            self.assertEqual((result["status"], result["highThresholds"]), ("notCalibrated", {}), endings)
            self.assertTrue(all(r["reasons"] == ["otherLineEndings"] for r in result["redOnly"]), endings)

    def test_the_report_names_what_the_run_does_not_say(self):
        printed = io.StringIO()
        with contextlib.redirect_stdout(printed):
            gate.report({**meta(), "answeredBy": [""], "answeredFor": [""]}, full())
        lines = [line for line in printed.getvalue().splitlines() if "samples=" in line]
        self.assertEqual(len(lines), len(CODES))
        self.assertTrue(all("red-only" in line and line.endswith("modelNotKnown,actionVersionNotKnown") for line in lines), lines)

    def test_a_deployment_named_like_a_version_is_not_the_answering_model(self):
        named = {**meta(), "model": "m-2025-04-14"}
        self.assertIsNone(gate.answering_model(named))

    def test_a_type_below_its_minimum_is_red_only(self):
        rows = full()[1:] + [row("T1")]
        self.assertEqual(red(rows), {"T0": ["tooFewSamples"]})

    def test_a_type_whose_right_answers_score_below_high_is_red_only(self):
        rows = [row("T0", score=0.9989)] + full()[1:] + [row("T1")]
        self.assertEqual(red(rows), {"T0": ["tooFewAtHigh"]})

    def test_too_few_answers_in_all_leave_every_type_red_only(self):
        self.assertTrue(all("pooledGateNotMet" in r for r in red(full()[:298]).values()))

    def test_one_non_notice_above_high_closes_the_gate(self):
        for band in ("Yellow", "Red"):  # Even when another check stops the item.
            reasons = red(full() + [row("NONE", "T3", band=band, notice=False)])
            self.assertEqual(set(reasons), set(CODES))
            self.assertIn("errorAtHigh", reasons["T3"])

    def test_an_error_below_high_does_not_count(self):
        self.assertEqual(red(full() + [row("NONE", "T3", score=0.998)]), {})

    def test_an_answer_without_a_score_is_not_at_high(self):
        self.assertFalse(gate.at_high(row("T0", score=None)))

    def test_the_ratchet_reports_each_way_to_get_worse_and_nothing_else(self):
        base = {"items": 10, "right": 8, "usable": 7, "wrongAtHigh": 1, "withoutAnswer": 1, "groups": {}}
        self.assertEqual(gate.ratchet(base, base), [])
        self.assertEqual(gate.ratchet({**base, "right": 9, "wrongAtHigh": 0}, base), [])
        for change in ({"right": 7}, {"usable": 6}, {"wrongAtHigh": 2}, {"withoutAnswer": 2}, {"items": 11}):
            self.assertEqual(len(gate.ratchet({**base, **change}, base)), 1, change)

    def test_a_type_that_gets_worse_is_not_hidden_by_one_that_gets_better(self):
        before = gate.measure([row("T0"), row("T0"), row("T1", "NONE"), row("T1", "NONE")])
        after = gate.measure([row("T0", "NONE"), row("T0", "NONE"), row("T1"), row("T1")])
        self.assertEqual(gate.ratchet(after, before), ["T0 right fell from 2 to 0", "T0 rightAtHigh fell from 2 to 0"])

    def test_a_score_that_falls_below_high_is_worse(self):
        self.assertEqual(gate.ratchet(gate.measure([row("T0", score=0.9)]), gate.measure([row("T0")])), ["T0 rightAtHigh fell from 1 to 0"])

    def test_a_confident_code_that_was_not_offered_blocks_every_type(self):
        self.assertEqual(len(gate.thresholds(meta(), full())["highThresholds"]), len(CODES))
        self.assertEqual(gate.thresholds(meta(), full() + [row("NONE", gate.NOT_OFFERED)])["highThresholds"], {})

    def test_an_item_listed_twice_is_refused(self):
        with tempfile.TemporaryDirectory() as folder:
            path = pathlib.Path(folder) / "rows.jsonl"
            path.write_text("\n".join(json.dumps(line) for line in ({"meta": meta()}, row("T0"), row("T0"))), encoding="utf-8")
            with self.assertRaises(SystemExit):
                gate.read_rows(path)

    def test_a_green_band_is_refused(self):
        with self.assertRaises(SystemExit):
            gate.measure([row("T0", band="Green")])


if __name__ == "__main__":
    unittest.main()
