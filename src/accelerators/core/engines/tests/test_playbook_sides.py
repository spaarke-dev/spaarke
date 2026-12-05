"""playbook_parse takes the allowed sides from the topic catalogue (D-A13 contract types), with the NDA sides as the
fallback. Must-fire: a side the catalogue does not have is refused, in the header and on --side. Must-not-fire:
NDA playbooks and catalogues behave as before."""
import json
import os
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
SCRIPT = os.path.join(os.path.dirname(HERE), "playbook_parse.py")
sys.path.insert(0, os.path.dirname(HERE))
import playbook_parse  # noqa: E402

MSA_CAT = {"msa.liability-cap": {"customer", "supplier"}, "msa.publicity": {"customer", "supplier"}}
NDA_CAT = {"nda.term": {"mutual", "disclosing", "receiving"}, "nda.remedies": {"mutual"}}


def playbook(side, topic="msa.liability-cap"):
    return (f"# Playbook: Test\nVersion: 0.1 | Side: {side}\n\n"
            f"## topic: {topic}\nPreferred: A cap of 12 months' fees.\nPriority: High\n")


def run_main(*args):
    """The command line exactly as the skills run it."""
    p = subprocess.run([sys.executable, "-B", SCRIPT, *args], capture_output=True, text=True, encoding="utf-8")
    return p.returncode, p.stdout, p.stderr


class TestAllowedSides(unittest.TestCase):
    def test_union_of_topic_sides(self):
        self.assertEqual(playbook_parse.allowed_sides(MSA_CAT), {"customer", "supplier"})

    def test_nda_sides_when_catalogue_has_none(self):
        self.assertEqual(playbook_parse.allowed_sides({"lh.matter": set()}), playbook_parse.SIDES)
        self.assertEqual(playbook_parse.allowed_sides({}), playbook_parse.SIDES)

    def test_contract_side_accepted(self):
        out = playbook_parse.parse(playbook("Customer"), MSA_CAT)
        self.assertEqual(out["meta"]["side"], "customer")
        self.assertEqual(out["silent_topics"], ["msa.publicity"])

    def test_nda_side_refused_for_contract_catalogue(self):
        with self.assertRaises(playbook_parse.FormatError) as cm:
            playbook_parse.parse(playbook("mutual"), MSA_CAT)
        self.assertIn("side 'mutual' is not one of ['customer', 'supplier']", "\n".join(cm.exception.args[0]))

    def test_contract_side_refused_for_nda_catalogue(self):
        with self.assertRaises(playbook_parse.FormatError):
            playbook_parse.parse(playbook("customer", "nda.term"), NDA_CAT)

    def test_nda_unchanged(self):
        out = playbook_parse.parse(playbook("mutual", "nda.term"), NDA_CAT)
        self.assertEqual(out["meta"]["side"], "mutual")


class TestSideFlag(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        d = self.tmp.name
        self.cat = os.path.join(d, "topics.json")
        with open(self.cat, "w", encoding="utf-8") as f:
            json.dump({"topics": [{"id": k, "sides": sorted(v)} for k, v in MSA_CAT.items()]}, f)
        self.pb = os.path.join(d, "pb.md")
        with open(self.pb, "w", encoding="utf-8") as f:
            f.write(playbook("customer"))

    def tearDown(self):
        self.tmp.cleanup()

    def test_catalogue_side_accepted(self):
        code, out, _ = run_main(self.pb, "--topics", self.cat, "--side", "Customer")
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["meta"]["side"], "customer")

    def test_one_sided_playbook_refused_for_the_other_side(self):
        """A customer playbook holds customer positions; a supplier review must not use them silently."""
        code, _, err = run_main(self.pb, "--topics", self.cat, "--side", "supplier")
        self.assertEqual(code, 3)
        self.assertIn("playbook is for side 'customer'; it cannot be used for side 'supplier'", err)

    def test_nda_mutual_playbook_still_serves_one_side(self):
        out = playbook_parse.parse(playbook("mutual", "nda.term"), NDA_CAT, "receiving")
        self.assertEqual(out["meta"]["side"], "mutual")
        self.assertEqual(out["silent_topics"], [])

    def test_unknown_side_is_bad_input(self):
        code, _, err = run_main(self.pb, "--topics", self.cat, "--side", "mutual")
        self.assertEqual(code, 2)
        self.assertIn("--side 'mutual' is not one of", err)


if __name__ == "__main__":
    unittest.main()
