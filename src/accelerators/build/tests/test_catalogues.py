"""Topic catalogues (practices/*/topics.yaml): every catalogue builds, uses one known id prefix, and keeps its
sides, priorities and CUAD labels within the allowed sets. Must-fire controls show each check catches a bad
catalogue."""
import os
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
BUILD = os.path.dirname(HERE)
ROOT = os.path.dirname(BUILD)
sys.path[:0] = [BUILD, os.path.join(ROOT, "core", "engines")]
import build_accelerator as ba  # noqa: E402
import gates  # noqa: E402
import playbook_parse  # noqa: E402
import yaml  # noqa: E402

PRACTICES = os.path.join(ROOT, "practices")
PRIORITIES = {"High", "Medium", "Low"}
# CUAD v1 clause categories (Hendrycks et al., 2021), as used in the cuad: eval-seed field.
CUAD = {
    "Document Name", "Parties", "Agreement Date", "Effective Date", "Expiration Date", "Renewal Term",
    "Notice Period To Terminate Renewal", "Governing Law", "Most Favored Nation", "Non-Compete", "Exclusivity",
    "No-Solicit Of Customers", "Competitive Restriction Exception", "No-Solicit Of Employees", "Non-Disparagement",
    "Termination For Convenience", "Rofr/Rofo/Rofn", "Change Of Control", "Anti-Assignment",
    "Revenue/Profit Sharing", "Price Restrictions", "Minimum Commitment", "Volume Restriction",
    "Ip Ownership Assignment", "Joint Ip Ownership", "License Grant", "Non-Transferable License",
    "Affiliate License-Licensor", "Affiliate License-Licensee", "Unlimited/All-You-Can-Eat-License",
    "Irrevocable Or Perpetual License", "Source Code Escrow", "Post-Termination Services", "Audit Rights",
    "Uncapped Liability", "Cap On Liability", "Liquidated Damages", "Warranty Duration", "Insurance",
    "Covenant Not To Sue", "Third Party Beneficiary",
}
# Contract catalogues added for Phase 1 row 23 (D-A13): two-party sides declared in party_sides.
CONTRACT_PRACTICES = {"msa": "msa", "services": "svc", "licence": "lic", "dpa": "dpa"}


def load(name):
    with open(os.path.join(PRACTICES, name, "topics.yaml"), encoding="utf-8") as f:
        return yaml.safe_load(f)


def problems(cat, prefix):
    """Every rule broken by one catalogue, as text (empty when clean)."""
    out = []
    party = set(cat.get("party_sides") or [])
    for t in cat["topics"]:
        tid = t.get("id", "?")
        if tid.split(".")[0] != prefix:
            out.append(f"{tid}: prefix is not {prefix}")
        if t.get("default_priority") not in PRIORITIES:
            out.append(f"{tid}: default_priority {t.get('default_priority')!r}")
        if party:
            if not t.get("sides") or not set(t["sides"]) <= party:
                out.append(f"{tid}: sides {t.get('sides')} not within party_sides {sorted(party)}")
            if not t.get("look_for"):
                out.append(f"{tid}: no look_for")
        bad = set(t.get("cuad") or []) - CUAD
        if bad:
            out.append(f"{tid}: unknown CUAD categories {sorted(bad)}")
    return out


class TestCatalogues(unittest.TestCase):
    def test_every_catalogue_builds(self):
        for name in sorted(os.listdir(PRACTICES)):
            if not os.path.isfile(os.path.join(PRACTICES, name, "topics.yaml")):
                continue
            with self.subTest(practice=name), tempfile.TemporaryDirectory() as tmp:
                cat = ba.generate_topic_files(os.path.join(PRACTICES, name), tmp)
                self.assertTrue(os.path.isfile(os.path.join(tmp, "review-checklist.md")))
                self.assertGreater(len(cat["topics"]), 0)

    def test_contract_catalogues_are_clean(self):
        for name, prefix in CONTRACT_PRACTICES.items():
            with self.subTest(practice=name):
                cat = load(name)
                self.assertEqual(cat.get("status"), "mvp-test", "new catalogues stay marked test, not approved")
                self.assertEqual(len(cat["party_sides"]), 2)
                self.assertEqual(problems(cat, prefix), [])

    def test_prefixes_are_known_to_parser_and_gates(self):
        for prefix in CONTRACT_PRACTICES.values():
            self.assertIn(prefix, playbook_parse.PRACTICE_PREFIXES)
            self.assertIn(prefix, gates.PRACTICE_PREFIXES)

    def test_checks_fire_on_a_bad_catalogue(self):
        cat = load("msa")
        bad = dict(cat, topics=[dict(cat["topics"][0]) for _ in range(4)])
        bad["topics"][0]["id"] = "svc.wrong-prefix"
        bad["topics"][1]["sides"] = ["mutual"]
        bad["topics"][2]["default_priority"] = "Urgent"
        bad["topics"][3]["cuad"] = ["Cap on liability"]  # wrong case: not a CUAD label
        found = "\n".join(problems(bad, "msa"))
        for needle in ("prefix is not msa", "not within party_sides", "default_priority 'Urgent'", "unknown CUAD"):
            self.assertIn(needle, found)

    def test_playbook_schema_lists_every_catalogue_side(self):
        """legal-playbook.schema.json types the side by hand; a new practice's party_sides must be added there too."""
        import json
        with open(os.path.join(ROOT, "core", "schemas", "legal-playbook.schema.json"), encoding="utf-8") as f:
            schema = json.load(f)
        enum = set(schema["properties"]["meta"]["properties"]["side"]["enum"])
        needed = set(playbook_parse.SIDES)
        for name in os.listdir(PRACTICES):
            if os.path.isfile(os.path.join(PRACTICES, name, "topics.yaml")):
                needed |= set(load(name).get("party_sides") or [])
        self.assertEqual(needed - enum, set(), "add these sides to legal-playbook.schema.json")

    @staticmethod
    def side_enum_gap(playbook_schema, plan_schema):
        """Sides one schema allows and the other does not, as text (empty when the two lists match)."""
        a = set(playbook_schema["properties"]["meta"]["properties"]["side"]["enum"])
        b = set(plan_schema["properties"]["review_basis"]["properties"]["side"]["enum"])
        out = []
        if a - b:
            out.append(f"edit-plan.schema.json review_basis.side lacks {sorted(a - b)}")
        if b - a:
            out.append(f"legal-playbook.schema.json meta.side lacks {sorted(b - a)}")
        return out

    def test_edit_plan_side_matches_the_playbook_side(self):
        """A review's side is a playbook's side: edit-plan.schema.json review_basis.side and legal-playbook.schema.json
        meta.side list the same values (contracts-r2 task 010, 2026-12-08: the plan schema had only the NDA three)."""
        import copy
        import json
        schemas = {}
        for name in ("legal-playbook", "edit-plan"):
            with open(os.path.join(ROOT, "core", "schemas", f"{name}.schema.json"), encoding="utf-8") as f:
                schemas[name] = json.load(f)
        self.assertEqual(self.side_enum_gap(schemas["legal-playbook"], schemas["edit-plan"]), [])
        # Must fire: a side missing from either list is reported.
        narrow = copy.deepcopy(schemas["edit-plan"])
        narrow["properties"]["review_basis"]["properties"]["side"]["enum"] = ["mutual", "disclosing", "receiving"]
        self.assertIn("review_basis.side lacks", "\n".join(self.side_enum_gap(schemas["legal-playbook"], narrow)))
        extra = copy.deepcopy(schemas["edit-plan"])
        extra["properties"]["review_basis"]["properties"]["side"]["enum"].append("lessor")
        self.assertIn("meta.side lacks ['lessor']", "\n".join(self.side_enum_gap(schemas["legal-playbook"], extra)))

    def test_position_seeds_parse_and_cover_their_side(self):
        """Each contract type ships one test seed (positions/baseline-<side>.md) that parses against its catalogue,
        covers every topic for its side, and says it is not attorney-approved."""
        seeds = {"msa": "customer", "services": "customer", "licence": "licensee", "dpa": "controller"}
        for name, side in seeds.items():
            with self.subTest(practice=name), tempfile.TemporaryDirectory() as tmp:
                ba.generate_topic_files(os.path.join(PRACTICES, name), tmp)
                cat = playbook_parse.load_catalogue(os.path.join(tmp, "topics.json"))
                path = os.path.join(PRACTICES, name, "positions", f"baseline-{side}.md")
                with open(path, encoding="utf-8") as f:
                    out = playbook_parse.parse(f.read(), cat)
                self.assertEqual(out["meta"]["side"], side)
                self.assertIn(side, load(name)["party_sides"])
                self.assertEqual(out["silent_topics"], [])
                self.assertIn("not attorney-approved", out["meta"]["status"])

    def test_checks_pass_nda_without_party_sides(self):
        """The NDA catalogue predates party_sides; the sides rule only applies where they are declared."""
        self.assertEqual(problems(load("nda"), "nda"), [])


if __name__ == "__main__":
    unittest.main()
