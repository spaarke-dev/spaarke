"""Tests for build_firm_layer.py: the firm layer keeps every playbook's Fallback line, under the label the two prompts read.

Run: python -m unittest discover -s scripts/specialist-legal-agents/tests
"""
import json
import os
import sys
import unittest
from unittest import mock

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import build_firm_layer as firm  # noqa: E402

lint = firm.lint
ACTIONS = os.path.join(lint.REPO, "infra", "dataverse", "actions")


def build():
    return firm.build("Tier0", ["spaarke_review_agreement"], ["Standard", "Reasoning"], "Standard")


class FirmLayerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.layer, cls.per_type, cls.refusals = build()
        cls.text = {(p["topicId"], p["onBehalfOf"]): p["text"] for p in cls.layer["positions"]}

    def test_the_five_practices_build_a_layer_the_schema_accepts(self):
        self.assertEqual(self.refusals, [])
        self.assertEqual(lint.schema_findings(self.layer), [])

    def test_every_playbook_fallback_is_in_its_position_and_no_other_position_has_one(self):
        seen = with_fallback = 0
        for practice in lint.DEFAULT_PRACTICES:
            catalogue = lint.load_catalogue(practice)
            for path in lint.baseline_files(practice):
                document, _ = lint.lint_playbook(path, practice)
                fallbacks = lint.fallbacks_from_playbook(path, catalogue)
                for p in document["positions"]:
                    seen += 1
                    fallback = fallbacks.get(p["topicId"])
                    expected = f"{p['text']} Acceptable fallback: {fallback}" if fallback else p["text"]
                    self.assertEqual(self.text[(p["topicId"], p["onBehalfOf"])], expected)
                    with_fallback += bool(fallback)
        self.assertEqual(seen, len(self.layer["positions"]))
        self.assertGreater(with_fallback, 0)
        self.assertLess(with_fallback, seen, "some playbook topics have no fallback")

    def test_a_known_position_reads_as_the_playbook_does(self):
        self.assertEqual(
            self.text[("msa.price-changes", "customer")],
            "Prices fixed for the initial term; renewal increases capped at the lower of 3% or CPI, with 90 days' notice. "
            "Acceptable fallback: Increases capped at 5% a year with 60 days' notice.")
        self.assertNotIn("fallback", self.text[("msa.taxes", "customer")].lower())  # 'Fallback: n/a'

    def test_a_text_too_long_with_its_fallback_is_refused(self):
        with mock.patch.object(lint, "fallbacks_from_playbook", return_value={"msa.taxes": "x" * 1500}):
            _, _, refusals = build()
        self.assertEqual(len(refusals), 1, refusals)
        self.assertIn("SCHEMA", refusals[0])

    def test_no_playbook_line_uses_the_label_itself(self):
        for text in self.text.values():
            self.assertLessEqual(text.count(firm.FALLBACK_LABEL), 1, text)

    def test_both_prompts_read_the_label_the_builder_writes(self):
        for name in ("agreement-position-plan", "agreement-redline-summary"):
            with open(os.path.join(ACTIONS, f"{name}.action.json"), encoding="utf-8") as f:
                constraints = json.load(f)["instruction"]["constraints"]
            self.assertEqual(sum(f"'{firm.FALLBACK_LABEL}'" in c for c in constraints), 1, name)


if __name__ == "__main__":
    unittest.main()
