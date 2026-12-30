"""The provenance standards line names the playbook version once (D-2, 2026-12-02: "Mutual v1.2 v1.2")."""
import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import playbook_parse  # noqa: E402
import review_visuals  # noqa: E402

PLAYBOOK = """# Playbook: Acme NDA – Mutual v1.2
Version: 1.2 | Owner: T | Effective: 2026-11-01 | Side: mutual

## topic: nda.term
Preferred: Two years.
Priority: High
"""


class StandardsLineTests(unittest.TestCase):
    def test_title_that_ends_in_its_version_is_not_given_it_again(self):
        self.assertEqual(playbook_parse.standards_line("Spaarke NDA – Mutual v1.2", "1.2"),
                         "Spaarke NDA – Mutual v1.2 (customer playbook)")
        self.assertEqual(playbook_parse.standards_line("Acme NDA (version 2)", "2"), "Acme NDA (version 2) (customer playbook)")

    def test_title_without_its_version_gets_it(self):
        self.assertEqual(playbook_parse.standards_line("NDA - Mutual", "1.0"), "NDA - Mutual v1.0 (customer playbook)")
        # a different version at the end is not the same version
        self.assertEqual(playbook_parse.standards_line("Acme NDA v1.20", "1.2"), "Acme NDA v1.20 v1.2 (customer playbook)")

    def test_parse_output_carries_the_standards_line(self):
        out = playbook_parse.parse(PLAYBOOK, {"nda.term": {"mutual"}})
        self.assertEqual(out["standards_line"], "Acme NDA – Mutual v1.2 (customer playbook)")


class BaselineLineTests(unittest.TestCase):
    """A one-sided baseline names its side; the mutual one keeps the line it always had."""

    def test_mutual_and_unsided_baselines_keep_the_plain_line(self):
        for side in ("mutual", "Mutual", None, ""):
            self.assertEqual(playbook_parse.baseline_standards_line("1.3", side), "Spaarke baseline positions (not tailored) v1.3")
        self.assertEqual(playbook_parse.baseline_standards_line("1.3", "mutual", "receiving"),
                         "Spaarke baseline positions (not tailored) v1.3, applied to a receiving review")

    def test_one_sided_baselines_name_their_side(self):
        self.assertEqual(playbook_parse.baseline_standards_line("1.0", "receiving"),
                         "Spaarke baseline positions, receiving (not tailored) v1.0")
        self.assertEqual(playbook_parse.baseline_standards_line("1.0", "Disclosing", "disclosing"),
                         "Spaarke baseline positions, disclosing (not tailored) v1.0")
        self.assertEqual(playbook_parse.baseline_standards_line("1.0", "receiving", "mutual"),
                         "Spaarke baseline positions, receiving (not tailored) v1.0, applied to a mutual review")


class CollapseRepeatedVersionTests(unittest.TestCase):
    def test_must_fire(self):
        for text, want in [
            ("Spaarke NDA – Mutual v1.2 v1.2 (customer playbook)", "Spaarke NDA – Mutual v1.2 (customer playbook)"),
            ("Mutual v1.0 v1.0", "Mutual v1.0"),
            ("Mutual v1.2 V1.2 v1.2 · Skill: x", "Mutual v1.2 · Skill: x"),
        ]:
            self.assertEqual(playbook_parse.collapse_repeated_version(text), want)

    def test_must_not_fire(self):
        for text in ["Mutual v1.2 v1.20", "Mutual v1 v1.2", "Mutual v1.2 (customer playbook) · Skill: spaarke-nda-review v0.1.2-poc",
                     "Spaarke baseline positions (not tailored) v1.0", ""]:
            self.assertEqual(playbook_parse.collapse_repeated_version(text), text)
        self.assertIsNone(playbook_parse.collapse_repeated_version(None))

    def test_dashboard_and_workbook_text_use_it(self):
        self.assertEqual(review_visuals.standards_text({"standards": "X v2 v2 (customer playbook)"}, {}),
                         "X v2 (customer playbook)")
        self.assertEqual(review_visuals.standards_text({}, {"provenance": "Standards: Y v3 v3"}), "Standards: Y v3")
        self.assertEqual(review_visuals.standards_text({}, {}), "")


if __name__ == "__main__":
    unittest.main()
