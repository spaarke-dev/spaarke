"""House positions from the attorney profile override the playbook (D7, 2026-12-04).

The defect this guards: setup asked for "positions you always hold", the profile had no section for them and no review
read them, so what the attorney said was silently ignored."""
import json
import os
import re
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
        # must-not-fire: the template's two '> ' note lines stay out of every list
        positions, unmapped, warnings = self.parse(PROFILE)
        self.assertFalse([x for x in json.dumps([positions, unmapped, warnings]).split('"')
                          if "Positions you always hold" in x or "One per line" in x])
        self.assertEqual(len(positions), 2)

    def test_the_real_template_section_yields_nothing_until_filled(self):
        # must-not-fire on the shipped template itself, with the placeholder set to setup's Quick value
        path = os.path.join(HERE, "..", "..", "skills", "spaarke-accelerator-setup", "references", "profile-template.md")
        with open(path, encoding="utf-8") as f:
            template = f.read().replace("{{house_positions}}", "(none) [DEFAULT]")
        self.assertEqual(self.parse(template), ([], [], []))

    def test_markdown_dressing_around_the_id_is_accepted(self):
        for line in ("`nda.residuals`: never", "**nda.residuals**: never", "1. nda.residuals: never",
                     "2) nda.residuals: never", "NDA.Residuals: never", "* nda.residuals: never"):
            positions, unmapped, warnings = self.parse(f"## House positions\n{line}\n")
            self.assertEqual(positions, [{"topic": "nda.residuals", "position": "never"}], line)
            self.assertEqual((unmapped, warnings), ([], []), line)

    def test_a_mistyped_prefix_is_reported_not_skipped(self):
        positions, unmapped, warnings = self.parse("## House positions\nnad.residuals: never\ne.g: Florida law\n")
        self.assertEqual(positions, [])
        self.assertEqual(unmapped, ["nad.residuals: never", "e.g: Florida law"])
        self.assertEqual(len(warnings), 2)

    def test_a_sub_heading_inside_the_section_does_not_end_it(self):
        positions, _, _ = self.parse("## House positions\n### NDA\nnda.term: 1 year.\n### Other\nnda.residuals: no\n")
        self.assertEqual([p["topic"] for p in positions], ["nda.term", "nda.residuals"])

    def test_practice_prefixes_cover_every_shipped_practice(self):
        """PRACTICE_PREFIXES decides 'another practice' (skip) vs 'typo' (report); a new practice must be added."""
        practices = os.path.join(HERE, "..", "..", "..", "practices")
        found = set()
        for name in os.listdir(practices):
            path = os.path.join(practices, name, "topics.yaml")
            if os.path.isfile(path):
                with open(path, encoding="utf-8") as f:
                    found |= set(re.findall(r"(?m)^\s*-\s+id:\s+([a-z]+)\.", f.read()))
        self.assertEqual(found, playbook_parse.PRACTICE_PREFIXES)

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

    def test_a_missing_or_unreadable_profile_is_a_warning_not_a_failure(self):
        cp1252 = os.path.join(self.tmp.name, "cp1252.md")
        with open(cp1252, "wb") as f:
            f.write("## House positions\nnda.term: never – ever\n".encode("cp1252") + b"\x81\x8d")
        for prof in (os.path.join(self.tmp.name, "nope.md"), cp1252):
            code, out, _ = run_main(self.pb, "--topics", self.cat, "--side", "mutual", "--profile", prof)
            self.assertEqual(code, 0, prof)
            r = json.loads(out)
            self.assertEqual((r["house_positions"], r["house_suffix"]), ([], ""), prof)
            self.assertEqual(len(r["house_position_warnings"]), 1, prof)
            self.assertIn(os.path.basename(prof), r["house_position_warnings"][0])

    def test_a_bad_profile_never_fails_a_valid_playbook(self):
        with open(self.prof, "w", encoding="utf-8") as f:
            f.write("## House positions\nnot: a topic\n???\n#### weird\n")
        code, out, _ = run_main(self.pb, "--topics", self.cat, "--side", "mutual", "--profile", self.prof)
        self.assertEqual(code, 0)
        r = json.loads(out)
        self.assertEqual(r["house_positions"], [])
        self.assertEqual(r["unmapped_house_positions"], ["not: a topic", "???"])


class FallbackCrossCheckTests(unittest.TestCase):
    """review_visuals refuses a house-position topic rated 'fallback' (the playbook's fallback no longer passes)."""

    @staticmethod
    def problems(basis):
        import review_visuals
        review = {"topics": [{"topic": "nda.residuals", "status": "fallback", "action": "none", "basis": basis}]}
        return review_visuals.cross_check(review, {"edits": [], "review_basis": {"posture": "balanced"}})[0]

    def test_fires_on_a_house_position_topic_rated_fallback(self):
        probs = self.problems("House position: never accept residuals")
        self.assertEqual(len(probs), 1)
        self.assertIn("house position", probs[0])

    def test_quiet_on_an_ordinary_fallback_topic(self):
        self.assertEqual(self.problems("Playbook fallback: unaided memory only"), [])


if __name__ == "__main__":
    unittest.main()
