"""The quote check has two implementations: library_grid.norm + check_quote here, and the BFF's C# AgreementQuoteCheck.
Both read the shared cases in tests/fixtures/check-quote-parity/cases.json (repo root), so a change to either rule
that the other does not make fails a test. Each case gives raw text: norm(text) first, then check_quote."""
import json
import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
ENGINES = os.path.dirname(HERE)
REPO = os.path.abspath(os.path.join(ENGINES, "..", "..", "..", ".."))
sys.path.insert(0, ENGINES)
import library_grid  # noqa: E402

FIXTURE = os.path.join(REPO, "tests", "fixtures", "check-quote-parity", "cases.json")
RESULTS = {"verified", "NOT FOUND", "unchecked"}


def run(case):
    text = case["text"]
    return library_grid.check_quote(case["quote"], None if text is None else library_grid.norm(text))


def mismatches(cases):
    return [(c["id"], c["expected"], run(c)) for c in cases if run(c) != c["expected"]]


class CheckQuoteParityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # a missing fixture fails: a parity guard that skips proves nothing
        with open(FIXTURE, encoding="utf-8") as f:
            cls.cases = json.load(f)["cases"]

    def test_the_fixture_is_well_formed(self):
        self.assertGreater(len(self.cases), 0)
        self.assertEqual(len({c["id"] for c in self.cases}), len(self.cases), "case ids must be unique")
        for c in self.cases:
            self.assertEqual(set(c), {"id", "quote", "text", "expected"}, c.get("id"))
            self.assertIn(c["expected"], RESULTS, c["id"])

    def test_every_shared_case_gives_its_expected_result(self):
        self.assertEqual(mismatches(self.cases), [])

    def test_a_wrong_expectation_is_caught(self):
        """Must-fire: each case with its expected value changed is reported."""
        for c in self.cases:
            wrong = "NOT FOUND" if c["expected"] != "NOT FOUND" else "verified"
            self.assertEqual(len(mismatches([{**c, "expected": wrong}])), 1, c["id"])


class AcuteAccentTests(unittest.TestCase):
    """NFKC turns U+00B4 into a space and a combining accent, so it is folded to an apostrophe first."""

    def test_acute_accent_is_an_apostrophe(self):
        self.assertEqual(library_grid.norm("Supplier´s"), "supplier's")
        self.assertEqual(library_grid.check_quote("the Supplier's data", library_grid.norm("the Supplier´s data")),
                         "verified")
        self.assertEqual(library_grid.check_quote("the Supplier´s data", library_grid.norm("the Supplier's data")),
                         "verified")

    def test_a_combining_accent_on_a_letter_is_not_folded(self):
        """Must-not-fire: only the spacing acute is an apostrophe; e with a combining accent stays as it is."""
        self.assertEqual(library_grid.norm("Résumé"), "résumé")


if __name__ == "__main__":
    unittest.main()
