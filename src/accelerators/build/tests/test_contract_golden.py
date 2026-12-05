"""Contract golden sets (practices/<type>/evals/golden-NN.yaml, D-A13 Phase 1 rows 23-24): each spec is
synthetic, pre-registers a result for every live topic of its catalogue, plays against an existing seed for one
of the catalogue's sides, and has markup the builder can place. The committed corpus is exactly what the builder
makes from the spec, the redline holds every change kind, and the clean copy holds none. Must-fire controls show
the spec checks catch a bad spec."""
import copy
import os
import re
import sys
import tempfile
import unittest
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
BUILD = os.path.dirname(HERE)
ROOT = os.path.dirname(BUILD)
sys.path[:0] = [BUILD]
import build_contract_corpus as bcc  # noqa: E402
import yaml  # noqa: E402

PRACTICES = os.path.join(ROOT, "practices")
CONTRACT_PRACTICES = ("msa", "services", "licence", "dpa")
NON_SECTION_CLAUSES = {"—", "preamble", "signatures"}


def catalogue(practice):
    with open(os.path.join(PRACTICES, practice, "topics.yaml"), encoding="utf-8") as f:
        return yaml.safe_load(f)


def specs():
    for practice in CONTRACT_PRACTICES:
        for path in bcc.golden_specs(practice):
            yield practice, path, bcc.load_spec(path)


def document_xml(path):
    with zipfile.ZipFile(path) as z:
        return z.read("word/document.xml").decode("utf-8")


class GoldenSpecTests(unittest.TestCase):
    def test_every_contract_practice_has_a_golden_set(self):
        for practice in CONTRACT_PRACTICES:
            with self.subTest(practice=practice):
                self.assertTrue(bcc.golden_specs(practice), f"no evals/golden-NN.yaml for {practice}")

    def test_specs_are_synthetic_and_play_against_a_seed(self):
        for practice, path, spec in specs():
            with self.subTest(spec=spec["id"]):
                self.assertTrue(spec["source"].startswith("Synthetic"), "source note must say the text is synthetic")
                self.assertIn(spec["side"], catalogue(practice)["party_sides"])
                seed = os.path.join(PRACTICES, practice, spec["playbook"])
                self.assertTrue(os.path.isfile(seed), f"playbook {spec['playbook']} not found")
                with open(seed, encoding="utf-8") as f:
                    header = f.read().split("\n\n", 1)[0]
                self.assertIsNotNone(re.search(rf"\|\s*Side:\s*{re.escape(spec['side'])}\s*(\||$)", header, re.M),
                                     f"{spec['playbook']} header does not say Side: {spec['side']}")

    def test_expected_covers_every_live_topic_once(self):
        for practice, path, spec in specs():
            with self.subTest(spec=spec["id"]):
                live = {t["id"] for t in catalogue(practice)["topics"]
                        if t.get("status") != "retired" and spec["side"] in (t.get("sides") or [spec["side"]])}
                got = [e["topic"] for e in spec["expected"]]
                self.assertEqual(len(got), len(set(got)), "a topic is listed twice")
                self.assertEqual(set(got), live)

    def test_expected_rows_are_well_formed(self):
        for practice, path, spec in specs():
            nums = {s["num"] for s in spec["sections"]}
            for e in spec["expected"]:
                with self.subTest(spec=spec["id"], topic=e["topic"]):
                    self.assertIn(e["status"], bcc.STATUSES)
                    self.assertIn(e["clause"], nums | NON_SECTION_CLAUSES)
                    self.assertIsInstance(e.get("escalate", False), bool)
                    if e["status"] == "missing":
                        self.assertEqual(e["clause"], "—", "a missing topic has no clause")
                        self.assertTrue(e["action"].startswith("edit:"))
                    if e["status"] in ("compliant", "fallback", "not-applicable"):
                        self.assertTrue(e["action"].startswith("none"), "no edit for an acceptable clause")
                        self.assertFalse(e.get("escalate", False))

    def test_markup_has_every_kind_and_a_standalone_comment(self):
        for practice, path, spec in specs():
            with self.subTest(spec=spec["id"]):
                self.assertEqual({c["kind"] for c in spec["markup"]["changes"]}, bcc.KINDS)
                self.assertTrue(spec["markup"]["comments"])
                for s in spec["sections"]:
                    bcc.section_events(spec, s["num"])  # every phrase found once, no overlaps


class GoldenCorpusTests(unittest.TestCase):
    def test_committed_corpus_is_what_the_builder_makes(self):
        """Rebuild into a temp folder: the bytes must match the committed files (edit the YAML, never the corpus)."""
        for practice, path, spec in specs():
            committed = os.path.join(os.path.dirname(path), "corpus")
            with self.subTest(spec=spec["id"]), tempfile.TemporaryDirectory() as tmp:
                for built in bcc.build(path, tmp):
                    name = os.path.basename(built)
                    mine = os.path.join(committed, name)
                    self.assertTrue(os.path.isfile(mine), f"{name} not committed; run build_contract_corpus.py")
                    with open(built, "rb") as a, open(mine, "rb") as b:
                        want, have = a.read(), b.read()
                    if have.startswith(b"version https://git-lfs"):
                        self.skipTest(f"{name} is a Git LFS pointer in this checkout (*.docx filter=lfs); run git lfs pull")
                    self.assertEqual(want, have, f"{name} differs; run build_contract_corpus.py")

    def test_redline_has_each_kind_and_clean_has_none(self):
        tags = {"ins": 2, "del": 2, "moveFrom": 1, "moveTo": 1, "rPrChange": 1, "commentRangeStart": 1}
        for practice, path, spec in specs():
            corpus = os.path.join(os.path.dirname(path), "corpus")
            red = document_xml(os.path.join(corpus, f"{spec['id']}-redline.docx"))
            clean = document_xml(os.path.join(corpus, f"{spec['id']}-clean.docx"))
            n_comments = len(spec["markup"]["comments"]) + sum(1 for c in spec["markup"]["changes"] if c.get("comment"))
            for tag, minimum in tags.items():
                with self.subTest(spec=spec["id"], tag=tag):
                    count = len(re.findall(rf"<w:{tag}[ >]", red))
                    self.assertGreaterEqual(count, minimum)
                    if tag == "commentRangeStart":
                        self.assertEqual(count, n_comments)
                    self.assertEqual(len(re.findall(rf"<w:{tag}[ >]", clean)), 0)
            with self.subTest(spec=spec["id"], check="author"):
                self.assertIn(f'w:author="{spec["markup"]["author"]}"', red)
                self.assertNotIn("<w:delText", clean)

    def test_text_markup_shows_text_changes_only(self):
        for practice, path, spec in specs():
            md = os.path.join(os.path.dirname(path), "corpus", f"{spec['id']}-text-markup.md")
            with open(md, encoding="utf-8") as f:
                text = f.read()
            with self.subTest(spec=spec["id"]):
                self.assertTrue(text.startswith(f"<!-- {spec['source']} -->"))
                for c in spec["markup"]["changes"]:
                    if c["kind"] in ("delete", "replace", "move"):
                        self.assertIn(f"[-{c['text']}-]", text, c["id"])
                    if c["kind"] in ("insert", "replace"):
                        self.assertIn(f"[+{c['new']}+]", text, c["id"])
                    if c["kind"] == "move":
                        self.assertIn(f"[+{c['text']}+]", text, c["id"])
                    if c["kind"] == "format":
                        self.assertNotIn(f"[-{c['text']}", text, "format changes have no text-markup form")


class SpecCheckControls(unittest.TestCase):
    """Must-fire controls for check_spec and section_events."""

    def base(self):
        return copy.deepcopy(next(specs())[2])

    def assertRefused(self, spec, needle):
        with self.assertRaises(ValueError) as cm:
            bcc.check_spec(spec)
            for s in spec["sections"]:
                bcc.section_events(spec, s["num"])
        self.assertIn(needle, str(cm.exception))

    def test_unquoted_comma_split_is_refused(self):
        """YAML reads {text: a, b} as text 'a' plus a stray key 'b': the stray key must fail the spec."""
        bad = yaml.safe_load("{id: c9, kind: delete, section: '1', text: first part, second part}")
        spec = self.base()
        spec["markup"]["changes"].append(bad)
        self.assertRefused(spec, "keys")

    def test_unknown_status_kind_and_section_are_refused(self):
        spec = self.base()
        spec["expected"][0]["status"] = "acceptable"
        self.assertRefused(spec, "unknown status")
        spec = self.base()
        spec["markup"]["changes"][0]["kind"] = "rewrite"
        self.assertRefused(spec, "unknown kind")
        spec = self.base()
        spec["markup"]["comments"][0]["section"] = "99"
        self.assertRefused(spec, "unknown section")

    def test_duplicate_id_is_refused(self):
        spec = self.base()
        spec["markup"]["comments"][0]["id"] = spec["markup"]["changes"][0]["id"]
        self.assertRefused(spec, "duplicate id")

    def test_phrase_not_found_once_is_refused(self):
        spec = self.base()
        c = next(c for c in spec["markup"]["changes"] if c["kind"] == "delete")
        c["text"] = "this phrase is not in the contract"
        self.assertRefused(spec, "exactly once")

    def test_overlapping_changes_are_refused(self):
        spec = self.base()
        c = next(c for c in spec["markup"]["changes"] if c["kind"] == "delete")
        body = next(s["body"] for s in spec["sections"] if s["num"] == c["section"])
        start = body.find(c["text"])
        spec["markup"]["comments"].append(
            {"id": "k9", "section": c["section"], "at": body[start:start + len(c["text"]) + 3], "text": "x"})
        self.assertRefused(spec, "overlap")

    def test_the_clean_base_spec_passes(self):
        spec = self.base()
        bcc.check_spec(spec)
        for s in spec["sections"]:
            bcc.section_events(spec, s["num"])


if __name__ == "__main__":
    unittest.main()
