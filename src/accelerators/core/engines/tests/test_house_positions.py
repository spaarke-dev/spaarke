"""House positions from the attorney profile override the playbook (D7, 2026-12-04).

The defect this guards: setup asked for "positions you always hold", the profile had no section for them and no review
read them, so what the attorney said was silently ignored."""
import json
import os
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import playbook_parse  # noqa: E402

CATALOGUE = {"nda.term": {"mutual"}, "nda.residuals": {"mutual"}, "nda.governing-law-venue": {"mutual"}}

PLAYBOOK = """# Playbook: Acme NDA – Mutual v1.2
Version: 1.2 | Owner: T | Effective: 2026-11-01 | Side: mutual

## topic: nda.term
Preferred: Two years.
Fallback: One year.
Priority: High

## topic: nda.residuals
Preferred: No residuals clause.
Priority: High
"""

PROFILE = """# Legal profile

## Defaults for NDA reviews
Role: Mutual

## House positions
> Positions you always hold. They override the playbook on their topic, in every review.
> One per line: <topic id>: <your position> (topic ids are in the playbook, for example nda.residuals).
- nda.term: Never longer than 18 months.
nda.governing-law-venue: Florida law, Miami courts.
lh.scope: Always name the email archive.
nda.no-such-topic: Something.
Always ask for a mutual non-solicit.

## Delivery
Email after a review: Ask each time
"""


SCRIPT = os.path.join(os.path.dirname(HERE), "playbook_parse.py")


def run_main(*args):
    """The command line exactly as the skills run it."""
    p = subprocess.run([sys.executable, "-B", SCRIPT, *args], capture_output=True, text=True, encoding="utf-8")
    return p.returncode, p.stdout, p.stderr


class HousePositionsTests(unittest.TestCase):
    def parse(self, profile):
        return playbook_parse.house_positions(profile, CATALOGUE)

    def test_known_topic_lines_become_house_positions_in_profile_order(self):
        positions, _, _ = self.parse(PROFILE)
        self.assertEqual(positions, [{"topic": "nda.term", "position": "Never longer than 18 months."},
                                     {"topic": "nda.governing-law-venue", "position": "Florida law, Miami courts."}])

    def test_another_practices_line_is_skipped_not_reported(self):
        positions, unmapped, warnings = self.parse(PROFILE)
        self.assertNotIn("lh.scope", json.dumps([positions, unmapped, warnings]))

    def test_lines_with_no_or_an_unknown_topic_id_are_unmapped_never_dropped(self):
        _, unmapped, warnings = self.parse(PROFILE)
        self.assertEqual(unmapped, ["nda.no-such-topic: Something.", "Always ask for a mutual non-solicit."])
        self.assertEqual(warnings, ["house position topic nda.no-such-topic is not in the topics catalogue"])

    def test_the_sections_own_explanation_lines_are_not_positions(self):
        # must-not-fire: the template's two explanation lines stay out of every list
        positions, unmapped, _ = self.parse(PROFILE)
        self.assertFalse([u for u in unmapped if u.startswith(("Positions you always hold", "One per line"))])
        self.assertEqual(len(positions), 2)

    def test_none_and_setup_markers_mean_no_house_positions(self):
        for body in ("(none) [DEFAULT]", "(none)", "[PENDING]", ""):
            self.assertEqual(self.parse(f"## House positions\n{body}\n\n## Delivery\nx: y\n"), ([], [], []), body)

    def test_a_profile_without_the_section_has_none(self):
        self.assertEqual(self.parse("# Legal profile\n\n## Who\nName: A\n"), ([], [], []))

    def test_the_section_ends_at_the_next_heading(self):
        positions, unmapped, _ = self.parse("## House positions\nnda.term: 1 year.\n## Delivery\nnda.residuals: x\n")
        self.assertEqual([p["topic"] for p in positions], ["nda.term"])
        self.assertEqual(unmapped, [])

    def test_a_repeated_topic_keeps_the_later_line_and_warns(self):
        positions, _, warnings = self.parse("## House positions\nnda.term: 1 year.\nnda.term: 2 years.\n")
        self.assertEqual(positions, [{"topic": "nda.term", "position": "2 years."}])
        self.assertEqual(len(warnings), 1)


class ParseWithProfileTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.pb, self.prof, self.cat = (os.path.join(self.tmp.name, n) for n in ("pb.md", "profile.md", "topics.json"))
        for path, text in ((self.pb, PLAYBOOK), (self.prof, PROFILE)):
            with open(path, "w", encoding="utf-8") as f:
                f.write(text)
        with open(self.cat, "w", encoding="utf-8") as f:
            json.dump({"topics": [{"id": i, "sides": sorted(s)} for i, s in CATALOGUE.items()]}, f)

    def test_with_profile_the_matching_topic_carries_its_house_position_and_the_suffix_names_them(self):
        code, out, _ = run_main(self.pb, "--topics", self.cat, "--side", "mutual", "--profile", self.prof)
        self.assertEqual(code, 0)
        r = json.loads(out)
        by_id = {t["id"]: t for t in r["topics"]}
        self.assertEqual(by_id["nda.term"]["house_position"], "Never longer than 18 months.")
        self.assertNotIn("house_position", by_id["nda.residuals"])
        # a house position on a topic the playbook is silent on still counts (it applies over the baseline)
        self.assertIn("nda.governing-law-venue", r["silent_topics"])
        self.assertEqual(r["house_suffix"], " + 4 house positions (nda.term, nda.governing-law-venue)")
        self.assertEqual(r["standards_line"], "Acme NDA – Mutual v1.2 (customer playbook)")

    def test_without_profile_the_output_is_unchanged(self):
        # must-not-fire: no --profile, no house keys (old callers see the same JSON)
        code, out, _ = run_main(self.pb, "--topics", self.cat, "--side", "mutual")
        self.assertEqual(code, 0)
        r = json.loads(out)
        self.assertFalse({"house_positions", "unmapped_house_positions", "house_suffix"} & set(r))
        self.assertFalse(any("house_position" in t for t in r["topics"]))

    def test_a_profile_with_no_house_positions_gives_an_empty_suffix(self):
        with open(self.prof, "w", encoding="utf-8") as f:
            f.write("## House positions\n(none) [DEFAULT]\n")
        code, out, _ = run_main(self.pb, "--topics", self.cat, "--side", "mutual", "--profile", self.prof)
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["house_suffix"], "")

    def test_one_house_position_is_singular(self):
        with open(self.prof, "w", encoding="utf-8") as f:
            f.write("## House positions\nnda.term: 1 year.\n")
        _, out, _ = run_main(self.pb, "--topics", self.cat, "--side", "mutual", "--profile", self.prof)
        self.assertEqual(json.loads(out)["house_suffix"], " + 1 house position (nda.term)")

    def test_a_missing_profile_file_is_bad_input(self):
        code, _, err = run_main(self.pb, "--topics", self.cat, "--profile", os.path.join(self.tmp.name, "nope.md"))
        self.assertEqual(code, 2)
        self.assertIn("error", err)

    def test_a_bad_profile_never_fails_a_valid_playbook(self):
        with open(self.prof, "w", encoding="utf-8") as f:
            f.write("## House positions\n#### weird\nnot: a topic\n")
        code, out, _ = run_main(self.pb, "--topics", self.cat, "--side", "mutual", "--profile", self.prof)
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["house_positions"], [])


if __name__ == "__main__":
    unittest.main()
