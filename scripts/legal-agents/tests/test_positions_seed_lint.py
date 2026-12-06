"""Agent positions schema and seed lint (FR-08, FR-12).

Runs with either runner from the repo root:
  python -m unittest discover -s scripts/legal-agents/tests -v
  python -m pytest scripts/legal-agents/tests

What is guarded
  - the schema validates the accelerator's positions for nda, msa, services, licence and dpa (FR-08);
  - the schema's side list cannot drift from playbook_parse SIDES, the catalogues' party_sides or
    legal-playbook.schema.json (the same list in three places);
  - a joined position, an unknown topic id, a missing or wrong side, an unlocked-layer lock are each reported
    (must-fire controls), and a single obligation with alternatives is not (must-not-fire controls);
  - joined positions in the shipped seeds are a RATCHET: new ones fail, and fixed ones must leave joined-baseline.json
    (the content belongs to spaarke-legal-ai-accelerator-r1; this project only reads it)."""
import json
import os
import subprocess
import sys
import tempfile
import unittest

import jsonschema
import yaml

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import positions_seed_lint as lint  # noqa: E402

playbook_parse = lint.playbook_parse
SCRIPT = os.path.join(os.path.dirname(HERE), "positions_seed_lint.py")
BASELINE_PATH = os.path.join(HERE, "joined-baseline.json")


def rel(path):
    p = path.replace(os.sep, "/")
    return p[p.index("src/accelerators/"):]


def doc(*positions, layer="firm"):
    return {"layer": layer, "positions": list(positions)}


def pos(topic="msa.term-renewal", side="customer", text="Renewal only by written agreement.", source="firm", **extra):
    p = {"topicId": topic, "onBehalfOf": side, "text": text, "source": source}
    p.update(extra)
    return p


def codes(findings):
    return sorted(f["code"] for f in findings)


class SeedPositionsTests(unittest.TestCase):
    """FR-08: the schema validates the shipped positions of every Phase 1 contract type."""

    def test_every_practice_baseline_maps_and_validates(self):
        for practice in lint.DEFAULT_PRACTICES:
            files = lint.baseline_files(practice)
            self.assertTrue(files, practice)
            for path in files:
                document, findings = lint.lint_playbook(path, practice)
                blocking = [f for f in findings if f["code"] != "JOINED"]
                self.assertEqual(blocking, [], rel(path))
                with open(path, encoding="utf-8-sig") as f:
                    headings = sum(1 for line in f if playbook_parse.TOPIC_RE.match(line.rstrip()))
                self.assertGreater(headings, 0, rel(path))
                self.assertEqual(len(document["positions"]), headings, rel(path))

    def test_every_position_carries_the_playbook_side_and_the_firm_source(self):
        for practice in lint.DEFAULT_PRACTICES:
            catalogue = lint.load_catalogue(practice)
            allowed = playbook_parse.allowed_sides(catalogue)
            for path in lint.baseline_files(practice):
                document, _ = lint.lint_playbook(path, practice)
                self.assertEqual(document["layer"], "firm")
                for p in document["positions"]:
                    self.assertIn(p["onBehalfOf"], allowed, f"{rel(path)} {p['topicId']}")
                    self.assertEqual(p["source"], "firm")
                    self.assertNotIn("locked", p)  # a seed locks nothing

    def test_joined_positions_in_the_seeds_are_a_ratchet(self):
        with open(BASELINE_PATH, encoding="utf-8") as f:
            baseline = json.load(f)
        current = {}
        for practice in lint.DEFAULT_PRACTICES:
            for path in lint.baseline_files(practice):
                _, findings = lint.lint_playbook(path, practice)
                current[rel(path)] = sorted(x["topicId"] for x in findings if x["code"] == "JOINED")
        self.assertEqual(sorted(current), sorted(baseline), "a positions file was added or removed: update the baseline")
        for file, topics in current.items():
            new = sorted(set(topics) - set(baseline[file]))
            fixed = sorted(set(baseline[file]) - set(topics))
            self.assertEqual(new, [], f"{file}: new joined positions (state one thing each, FR-12)")
            self.assertEqual(fixed, [], f"{file}: fixed, remove them from tests/joined-baseline.json")


class SchemaTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.schema = lint.load_schema()
        jsonschema.Draft202012Validator.check_schema(cls.schema)
        cls.validator = jsonschema.Draft202012Validator(cls.schema)

    def valid(self, document):
        return not list(self.validator.iter_errors(document))

    def test_a_well_formed_document_is_valid(self):
        self.assertTrue(self.valid(doc(pos(), pos("msa.audit", "supplier", "One audit a year.", locked=False))))
        self.assertTrue(self.valid({**doc(pos(locked=True)), "profileVersion": 3}))
        self.assertTrue(self.valid(doc()))  # a layer with no overrides

    def test_the_five_agent_position_fields_are_exactly_these(self):
        props = self.schema["$defs"]["agentPosition"]["properties"]
        self.assertEqual(sorted(props), ["locked", "onBehalfOf", "source", "text", "topicId"])
        self.assertEqual(sorted(self.schema["$defs"]["agentPosition"]["required"]),
                         ["onBehalfOf", "source", "text", "topicId"])
        self.assertEqual(props["topicId"]["pattern"], "^[a-z]+\\.[a-z0-9-]+$")

    def test_a_missing_side_is_invalid(self):
        p = pos()
        del p["onBehalfOf"]
        self.assertFalse(self.valid(doc(p)))
        self.assertEqual(codes(lint.schema_findings(doc(p), self.schema)), ["MISSING_SIDE"])

    def test_every_required_field_is_required(self):
        for field in ("topicId", "text", "source"):
            p = pos()
            del p[field]
            self.assertFalse(self.valid(doc(p)), field)

    def test_a_side_outside_the_closed_set_is_invalid(self):
        self.assertFalse(self.valid(doc(pos(side="buyer"))))
        self.assertFalse(self.valid(doc(pos(side="Customer"))))

    def test_a_malformed_topic_id_is_invalid(self):
        for bad in ("term", "msa.Term", "msa.term_renewal", "msa.", ".term", "msa.term renewal", "m1.term"):
            self.assertFalse(self.valid(doc(pos(topic=bad))), bad)

    def test_text_must_be_one_plain_line(self):
        for bad in ("", " leading", "trailing ", "two\nlines", "tab\there", "x" * 1501):
            self.assertFalse(self.valid(doc(pos(text=bad))), repr(bad[:20]))
        self.assertTrue(self.valid(doc(pos(text="x" * 1500))))

    def test_extra_properties_are_refused(self):
        self.assertFalse(self.valid(doc(pos(severity="high"))))
        self.assertFalse(self.valid({**doc(pos()), "extra": 1}))

    def test_only_the_firm_layer_may_lock(self):
        self.assertTrue(self.valid(doc(pos(locked=True), layer="firm")))
        for layer in ("role", "person", "matter"):
            self.assertFalse(self.valid(doc(pos(source=layer, locked=True), layer=layer)), layer)
            self.assertTrue(self.valid(doc(pos(source=layer, locked=False), layer=layer)), layer)

    def test_a_locked_position_must_come_from_the_firm(self):
        self.assertFalse(self.valid(doc(pos(source="person", locked=True), layer="firm")))

    def test_a_layer_body_may_carry_its_authority_settings(self):
        # The same names and enum strings the BFF ProfileLayer serialises (AgentProfileCompilerTests pins the C# side).
        authority = {"gateFloor": "Tier2a", "allowedTools": ["review_nda", "review_contract"],
                     "allowedModelTiers": ["Fast", "Standard"], "defaultModelTier": "Standard"}
        self.assertTrue(self.valid({**doc(pos(locked=True)), **authority}))
        self.assertTrue(self.valid({**doc(pos(source="person"), layer="person"), "gateFloor": "Tier3"}))
        for bad in ({"gateFloor": "tier2a"}, {"gateFloor": 2}, {"allowedModelTiers": ["standard"]},
                    {"defaultModelTier": 100000001}, {"allowedTools": [""]}, {"allowedTools": ["  "]},
                    {"allowedTools": "review_nda"}):
            self.assertFalse(self.valid({**doc(), **bad}), bad)

    def test_text_edges_exclude_control_characters(self):
        for bad in ("\x01start", "end\x1f"):
            self.assertFalse(self.valid(doc(pos(text=bad))), repr(bad))

    def test_a_layer_and_a_profile_version_are_checked(self):
        self.assertFalse(self.valid({"positions": []}))
        self.assertFalse(self.valid({"layer": "team", "positions": []}))
        self.assertFalse(self.valid({**doc(), "profileVersion": 0}))
        self.assertFalse(self.valid({**doc(), "profileVersion": "2"}))


class SchemaDriftTests(unittest.TestCase):
    """The side list lives in three places (this schema, legal-playbook.schema.json, the catalogues); keep them equal."""

    def test_sides_equal_playbook_parse_sides_plus_every_catalogue_party_side(self):
        schema = lint.load_schema()
        enum = set(schema["$defs"]["agentPosition"]["properties"]["onBehalfOf"]["enum"])
        expected = set(playbook_parse.SIDES)
        for practice in lint.DEFAULT_PRACTICES:
            with open(os.path.join(lint.PRACTICES_DIR, practice, "topics.yaml"), encoding="utf-8") as f:
                expected |= set(yaml.safe_load(f).get("party_sides", []))
        self.assertEqual(enum, expected)

    def test_sides_equal_the_renderer_schemas_side_list(self):
        with open(os.path.join(lint.ACCELERATORS, "core", "schemas", "legal-playbook.schema.json"), encoding="utf-8") as f:
            renderer = set(json.load(f)["properties"]["meta"]["properties"]["side"]["enum"])
        enum = set(lint.load_schema()["$defs"]["agentPosition"]["properties"]["onBehalfOf"]["enum"])
        self.assertEqual(enum, renderer)

    def test_every_live_catalogue_topic_id_matches_the_topic_id_pattern(self):
        import re
        pattern = re.compile(lint.load_schema()["$defs"]["agentPosition"]["properties"]["topicId"]["pattern"])
        for practice in lint.DEFAULT_PRACTICES:
            for tid in lint.load_catalogue(practice):
                self.assertRegex(tid, pattern)


class SemanticLintTests(unittest.TestCase):
    def setUp(self):
        self.catalogue = lint.load_catalogue("msa")

    def lint(self, *positions, layer="firm"):
        return lint.lint_document(doc(*positions, layer=layer), self.catalogue)

    def test_an_unknown_topic_id_is_reported(self):
        f = self.lint(pos(topic="msa.no-such-topic"))
        self.assertEqual(codes(f), ["UNKNOWN_TOPIC"])
        self.assertEqual(f[0]["topicId"], "msa.no-such-topic")

    def test_another_practices_topic_id_is_unknown_here(self):
        self.assertEqual(codes(self.lint(pos(topic="nda.term"))), ["UNKNOWN_TOPIC"])

    def test_a_side_the_topic_does_not_apply_to_is_reported(self):
        self.assertEqual(codes(self.lint(pos(side="mutual"))), ["SIDE_NOT_FOR_TOPIC"])

    def test_a_missing_side_is_reported_by_the_lint(self):
        p = pos()
        del p["onBehalfOf"]
        self.assertEqual(codes(self.lint(p)), ["MISSING_SIDE"])

    def test_a_clean_position_has_no_findings(self):
        # must-not-fire
        self.assertEqual(self.lint(pos()), [])

    def test_a_duplicate_topic_for_one_side_is_reported_but_two_sides_are_not(self):
        self.assertEqual(codes(self.lint(pos(), pos())), ["DUPLICATE"])
        self.assertEqual(self.lint(pos(side="customer"), pos(side="supplier")), [])

    def test_a_source_that_differs_from_the_layer_is_reported(self):
        self.assertEqual(codes(self.lint(pos(source="person"), layer="firm")), ["SOURCE_MISMATCH"])

    def test_joined_positions_are_flagged(self):
        joined = [
            # two periods in one text (the shipped nda.term shape)
            "Disclosures are protected for 3 years after disclosure; trade secrets are protected for as long as they remain trade secrets.",
            # two sentences
            "Payment is due in 45 days. Late interest may not exceed 1% a month.",
            # an enumerated list
            "(a) Customer may terminate for convenience on 30 days' notice (b) supplier may not terminate for convenience",
            # a second modal obligation after 'and'
            "Customer may terminate on 30 days' notice, and the supplier must refund prepaid fees.",
            # three things behind semicolons
            "Six months' transition help; data returned in a usable format; refund of prepaid unused fees.",
        ]
        for text in joined:
            self.assertEqual(codes(self.lint(pos(text=text))), ["JOINED"], text)

    def test_one_obligation_with_alternatives_is_not_joined(self):
        # must-not-fire
        single = [
            "Either party may terminate for material breach not cured within 30 days, or immediately on insolvency.",
            "Payment 45 days from a correct invoice.",
            "Customer may terminate the MSA or any order for convenience on 30 days' notice, paying only for services delivered to the termination date.",
            "Liability capped at the greater of 12 months' fees and USD 1,000,000.",
            "U.S. federal law governs.",
            "Delaware law and Delaware courts.",
        ]
        for text in single:
            self.assertEqual(lint.joined_reasons(text), [], text)

    def test_joined_reasons_name_the_reason(self):
        self.assertIn("2 sentences", lint.joined_reasons("Pay in 45 days. Interest is capped at 1%."))
        self.assertIn("2 clauses joined by semicolons", lint.joined_reasons("Pay in 45 days; interest is capped at 1%."))


class MappingTests(unittest.TestCase):
    PLAYBOOK = """# Playbook: MSA - Customer (test)
Version: 0.1.0 | Owner: T | Effective: 2026-12-06 | Side: customer

## topic: msa.term-renewal
Preferred: Renewal only by written agreement.
Priority: Medium

## topic: msa.audit
Preferred: One audit a year on 30 days' notice.
Priority: Low
"""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.catalogue = lint.load_catalogue("msa")

    def write(self, name, text):
        path = os.path.join(self.tmp.name, name)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
        return path

    def test_a_playbook_maps_topic_side_and_preferred(self):
        document, findings = lint.positions_from_playbook(self.write("pb.md", self.PLAYBOOK), self.catalogue)
        self.assertEqual(findings, [])
        self.assertEqual(document, doc(
            pos("msa.term-renewal", "customer", "Renewal only by written agreement."),
            pos("msa.audit", "customer", "One audit a year on 30 days' notice.")))

    def test_an_unknown_topic_in_a_playbook_is_reported_by_the_lint_not_swallowed_by_the_parser(self):
        text = self.PLAYBOOK.replace("msa.audit", "msa.no-such-topic")
        path = self.write("pb.md", text)
        document, parse_findings = lint.positions_from_playbook(path, self.catalogue)
        self.assertEqual(parse_findings, [])
        self.assertEqual(codes(lint.lint_document(document, self.catalogue)), ["UNKNOWN_TOPIC"])

    def test_a_playbook_that_does_not_parse_is_a_parse_finding(self):
        _, findings = lint.positions_from_playbook(self.write("pb.md", self.PLAYBOOK.replace("Medium", "Urgent")),
                                                   self.catalogue)
        self.assertEqual(codes(findings), ["PARSE"])
        self.assertIn("priority", findings[0]["message"])

    def test_a_contract_playbook_without_a_side_is_a_parse_finding(self):
        # parse needs a Side for a contract playbook, so this is a PARSE finding, never a silent default
        _, findings = lint.positions_from_playbook(self.write("pb.md", self.PLAYBOOK.replace(" | Side: customer", "")),
                                                   self.catalogue)
        self.assertEqual(codes(findings), ["PARSE"])

    def test_profile_house_positions_map_to_the_given_side(self):
        profile = ("# Legal profile\n\n## House positions\n"
                   "- msa.term-renewal: No automatic renewal.\n"
                   "msa.audit: One audit a year.\n"
                   "nda.term: skipped, another practice.\n"
                   "msa.no-such-topic: unknown here.\n"
                   "Always ask for a mutual non-solicit.\n\n## Delivery\nx: y\n")
        document, findings = lint.positions_from_profile(self.write("profile.md", profile), self.catalogue, "customer")
        self.assertEqual(document["positions"], [pos("msa.term-renewal", "customer", "No automatic renewal."),
                                                 pos("msa.audit", "customer", "One audit a year.")])
        self.assertEqual(codes(findings), ["UNMAPPED", "UNMAPPED"])

    def test_profile_house_positions_without_a_side_are_a_missing_side(self):
        profile = "## House positions\nmsa.audit: One audit a year.\n"
        document, _ = lint.positions_from_profile(self.write("profile.md", profile), self.catalogue, None)
        self.assertEqual(codes(lint.lint_document(document, self.catalogue)), ["MISSING_SIDE"])


class CommandLineTests(unittest.TestCase):
    def run_cli(self, *args):
        p = subprocess.run([sys.executable, "-B", SCRIPT, *args], capture_output=True, text=True, encoding="utf-8")
        return p.returncode, p.stdout, p.stderr

    def test_the_default_run_reports_every_practice_and_exits_1_while_seeds_carry_joined_positions(self):
        code, out, _ = self.run_cli("--json")
        report = json.loads(out)
        self.assertEqual(code, 1)
        practices = {r["practice"] for r in report["files"]}
        self.assertEqual(practices, set(lint.DEFAULT_PRACTICES))
        self.assertEqual({f["code"] for r in report["files"] for f in r["findings"]}, {"JOINED"})

    def test_a_file_set_with_no_findings_exits_0(self):
        with tempfile.TemporaryDirectory() as tmp:
            profile = os.path.join(tmp, "profile.md")
            with open(profile, "w", encoding="utf-8") as f:
                f.write("## House positions\nmsa.audit: One audit a year.\n")
            code, out, _ = self.run_cli("--practice", "msa", "--profile", profile, "--side", "customer")
        self.assertEqual(code, 0, out)
        self.assertIn("total findings: 0", out)

    def test_an_unknown_practice_exits_2(self):
        code, _, err = self.run_cli("--practice", "no-such-practice")
        self.assertEqual(code, 2)
        self.assertIn("error", err)


if __name__ == "__main__":
    unittest.main()
