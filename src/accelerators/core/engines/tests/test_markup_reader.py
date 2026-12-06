"""markup_reader.py tests on generated fixtures. Run from core/engines: python -m unittest discover -s tests

Each guard has a must-fire case and a must-not-fire case. The golden-set comparison (redline vs text markup vs the
spec) is in build/tests/test_contract_golden.py.
"""
import contextlib
import hashlib
import io
import json
import os
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)

import markup_reader as mr  # noqa: E402
import ooxml_redline  # noqa: E402
import docx_fixtures as fx  # noqa: E402
from docx_fixtures import P, R, INS, DEL, REV  # noqa: E402

SCHEMA = os.path.join(os.path.dirname(os.path.dirname(HERE)), "schemas", "markup-changes.schema.json")
AUTHOR, DATE = "Spaarke Test", "2026-10-31T12:00:00Z"


def check_offsets(tc, out):
    """Every anchor's spans give back the change's text in the paragraph texts the output lists."""
    paras = {p["index"]: p for p in out["paragraphs"]}
    for c in out["changes"]:
        a, p = c["anchor"], paras[c["anchor"]["paragraph"]]
        orig = p["original"][a["original"]["start"]:a["original"]["end"]]
        acc = p["accepted"][a["accepted"]["start"]:a["accepted"]["end"]]
        if c["kind"] in ("delete", "replace", "move", "format"):
            tc.assertEqual(orig, c["old_text"], c["id"])
        else:
            tc.assertEqual(orig, "", c["id"])
        if c["kind"] in ("insert", "replace", "format"):
            tc.assertEqual(acc, c["new_text"], c["id"])
        else:
            tc.assertEqual(acc, "", c["id"])
        if c["kind"] == "move":
            t, tp = c["to"], paras[c["to"]["paragraph"]]
            tc.assertEqual(tp["accepted"][t["accepted"]["start"]:t["accepted"]["end"]], c["new_text"])
            tc.assertEqual(t["original"]["start"], t["original"]["end"])
        else:
            tc.assertIsNone(c["to"])


class Base(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.d = self.tmp.name

    def tearDown(self):
        self.tmp.cleanup()

    def path(self, name):
        return os.path.join(self.d, name)

    def raw(self, body, name="in.docx"):
        return fx.build_raw(self.path(name), body)

    def text(self, content, name="in.md"):
        p = self.path(name)
        with open(p, "w", encoding="utf-8", newline="\n") as f:
            f.write(content)
        return p

    def read(self, path, topics=None):
        out = mr.read(path, topics)
        check_offsets(self, out)
        return out

    def kinds(self, out):
        return [(c["kind"], c["old_text"], c["new_text"]) for c in out["changes"]]


class RedlinerRoundTrip(Base):
    """The reader recovers the changes and comments ooxml_redline.py writes."""

    def test_redliner_output(self):
        orig = fx.build(self.path("orig.docx"), [
            ["Heading"],
            [{"text": "7. Term.", "bold": True}, " The obligations last three years from the Effective Date."],
            [{"text": "9. Governing Law.", "bold": True}, " This Agreement is governed by the laws of New York."],
            ["Signed on the 9th day of July, 2017."],
        ])
        plan = {"author": AUTHOR, "initials": "ST", "date": DATE, "strip_drawings_in_clean": False, "edits": [
            {"para": "7. Term.", "find": "three", "replace": "five", "comment": "Five years."},
            {"para": "9. Governing Law.", "after": "laws of New York", "insert": ", without regard to conflicts"},
            {"para": "9th day of July", "find": "9th day of July, 2017", "comment": "Confirm the date."},
        ]}
        red = self.path("red.docx")
        ooxml_redline.run(plan, orig, red)
        out = self.read(red)
        self.assertEqual(out["source"]["format"], "docx")
        self.assertEqual(self.kinds(out), [("replace", "three", "five"),
                                           ("insert", None, ", without regard to conflicts")])
        self.assertEqual([c["anchor"]["clause"] for c in out["changes"]], ["7", "9"])
        self.assertEqual({(c["author"], c["date"]) for c in out["changes"]}, {(AUTHOR, DATE)})
        texts = {k["text"]: k for k in out["comments"]}
        self.assertEqual(texts["Five years."]["changes"], ["c1"])
        self.assertEqual(out["changes"][0]["comments"], [texts["Five years."]["id"]])
        self.assertEqual(texts["Confirm the date."]["changes"], [])  # must-not-fire: a comment on unchanged text
        self.assertEqual(texts["Confirm the date."]["quoted"], "9th day of July, 2017")
        self.assertEqual(texts["Confirm the date."]["anchor"]["clause"], "9")  # inherited from section 9
        self.assertEqual(out["warnings"], [])

    def test_clean_document_has_no_changes(self):
        orig = fx.build(self.path("orig.docx"), [["1. Term. Three years."]])
        out = self.read(orig)
        self.assertEqual((out["changes"], out["comments"], out["paragraphs"]), ([], [], []))


class DocxEdgeCases(Base):
    def test_replace_needs_same_author(self):
        other = DEL("old", "1").replace("Opposing Counsel", "Someone Else")
        out = self.read(self.raw(P(R("1. Fees. Pay "), other, INS("new", "2"), R(" now."))))
        self.assertEqual(self.kinds(out), [("delete", "old", None), ("insert", None, "new")])
        out = self.read(self.raw(P(R("1. Fees. Pay "), DEL("old", "1"), INS("new", "2"), R(" now.")), "b.docx"))
        self.assertEqual(self.kinds(out), [("replace", "old", "new")])

    def test_insert_then_delete_is_dropped_with_warning(self):
        nested = '<w:ins w:id="1" %s><w:del w:id="2" %s><w:r><w:delText>gone</w:delText></w:r></w:del></w:ins>' % (REV, REV)
        out = self.read(self.raw(P(R("1. Term. One "), nested, R("year."))))
        self.assertEqual(out["changes"], [])
        self.assertEqual([w["code"] for w in out["warnings"]], ["inserted-then-deleted"])
        self.assertEqual(out["warnings"][0]["paragraph"], 0)

    def test_moves_pair_by_range_name(self):
        def mfrom(name, text):
            return ('<w:moveFromRangeStart w:id="10" w:name="%s" %s/><w:moveFrom w:id="11" %s>%s</w:moveFrom>'
                    '<w:moveFromRangeEnd w:id="10"/>' % (name, REV, REV, R(text)))

        def mto(name, text):
            return ('<w:moveToRangeStart w:id="20" w:name="%s" %s/><w:moveTo w:id="21" %s>%s</w:moveTo>'
                    '<w:moveToRangeEnd w:id="20"/>' % (name, REV, REV, R(text)))
        body = P(R("1. A. First."), mto("m1", " Moved sentence.")) + P(R("2. B. Second."), mfrom("m1", " Moved sentence."))
        out = self.read(self.raw(body))
        self.assertEqual(self.kinds(out), [("move", " Moved sentence.", " Moved sentence.")])
        c = out["changes"][0]
        self.assertEqual((c["anchor"]["paragraph"], c["anchor"]["clause"], c["to"]["paragraph"], c["to"]["clause"]),
                         (1, "2", 0, "1"))
        self.assertEqual(out["warnings"], [])
        # must-fire: names that do not match leave a delete and an insert, each with a warning
        body = P(R("1. A. First."), mto("m2", " Moved sentence.")) + P(R("2. B. Second."), mfrom("m1", " Moved sentence."))
        out = self.read(self.raw(body, "b.docx"))
        self.assertEqual(sorted(k for k, _, _ in self.kinds(out)), ["delete", "insert"])
        self.assertEqual([w["code"] for w in out["warnings"]], ["unpaired-move", "unpaired-move"])

    def test_format_changes(self):
        rpr = ('<w:rPr><w:b/><w:rPrChange w:id="5" %s><w:rPr><w:i/></w:rPr></w:rPrChange></w:rPr>' % REV)
        ppr = ('<w:pPr><w:jc w:val="center"/><w:pPrChange w:id="6" %s><w:pPr><w:jc w:val="left"/></w:pPr>'
               '</w:pPrChange></w:pPr>' % REV)
        out = self.read(self.raw(P(R("1. Warranty. "), R("AS IS.", rpr)) + P(R("2. Title."), ppr=ppr)))
        self.assertEqual([(c["kind"], c["format_only"], c["formatting"]) for c in out["changes"]], [
            ("format", True, {"added": ["b"], "removed": ["i"], "changed": []}),
            ("format", True, {"added": [], "removed": [], "changed": ["jc"]}),
        ])
        self.assertEqual(out["changes"][0]["old_text"], "AS IS.")
        self.assertEqual(out["changes"][1]["old_text"], "2. Title.")

    def test_comment_over_whole_paragraph_attaches_to_its_change(self):
        path = self.raw(P(R("1. Fees. Pay in "), DEL("thirty", "1"), INS("sixty", "2"), R(" days.")))
        fx.add_existing_comment(path, "Fees", "Too long.")
        out = self.read(path)
        self.assertEqual(out["comments"][0]["changes"], ["c1"])
        self.assertEqual(out["comments"][0]["quoted"], "1. Fees. Pay in thirty days.")
        self.assertEqual(out["comments"][0]["anchor"]["accepted"], {"start": 0, "end": len("1. Fees. Pay in sixty days.")})

    def test_revisions_outside_body_warn(self):
        path = fx.build_raw(self.path("h.docx"), P(R("1. Term.")),
                            header='<w:ins w:id="9" %s><w:r><w:t>Draft</w:t></w:r></w:ins>' % REV)
        out = self.read(path)
        self.assertEqual([w["code"] for w in out["warnings"]], ["revisions-outside-body"])
        out = self.read(self.raw(P(R("1. Term.")), "b.docx"))  # must-not-fire
        self.assertEqual(out["warnings"], [])

    def test_macro_document_refused(self):
        path = self.raw(P(R("1. Term.")))
        fx._rewrite(path, lambda parts: parts.__setitem__("word/vbaProject.bin", b"x"))
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            self.assertEqual(mr.main([path]), 2)
        self.assertIn("macro", err.getvalue())


class TextMarkup(Base):
    def test_kinds_and_clauses(self):
        out = self.read(self.text(
            "<!-- source note -->\n\n# TITLE\n\n**1. Fees.** Pay in [-thirty-][+sixty+] days[+ after acceptance+].\n\n"
            "Continued text[- of section 1-].\n\n**2. Term.** One year.[+ The supplier may end this agreement early.+]\n\n"
            "**3. End.** Notice.[- The supplier may end this agreement early.-]\n"))
        self.assertEqual(out["source"]["format"], "text-markup")
        self.assertEqual(self.kinds(out), [
            ("replace", "thirty", "sixty"), ("insert", None, " after acceptance"), ("delete", " of section 1", None),
            ("move", " The supplier may end this agreement early.", " The supplier may end this agreement early."),
        ])
        self.assertEqual([c["anchor"]["paragraph"] for c in out["changes"]], [1, 1, 2, 4])
        self.assertEqual([c["anchor"]["clause"] for c in out["changes"]], ["1", "1", "1", "3"])
        self.assertEqual(out["changes"][3]["to"]["clause"], "2")
        self.assertEqual({(c["author"], c["date"]) for c in out["changes"]}, {(None, None)})
        self.assertEqual(out["paragraphs"][0]["original"], "1. Fees. Pay in thirty days.")

    def test_short_or_same_paragraph_text_is_not_a_move(self):
        out = self.read(self.text("1. A. x[-short text-]\n\n2. B. y[+short text+]\n"))
        self.assertEqual([k for k, _, _ in self.kinds(out)], ["delete", "insert"])
        same = " This sentence is long enough to move."
        out = self.read(self.text("1. A.[-%s-] middle[+%s+]\n" % (same, same), "b.md"))
        self.assertEqual([k for k, _, _ in self.kinds(out)], ["delete", "insert"])

    def test_unbalanced_markup_refused(self):
        for bad in ("1. A. [-open only\n", "1. A. close only-]\n", "1. A. [-a [+b+]-]\n"):
            err = io.StringIO()
            with contextlib.redirect_stderr(err):
                self.assertEqual(mr.main([self.text(bad, "bad.md")]), 2, bad)
            self.assertIn("markup", err.getvalue())


class Contract(Base):
    def test_clause_topics_and_determinism(self):
        path = self.text("1. Fees. Pay in [-thirty-][+sixty+] days.\n\n2. Term. [+Two+] years.\n")
        tmap = self.path("t.json")
        with open(tmap, "w", encoding="utf-8") as f:
            json.dump({"1": ["msa.fees-payment", "msa.fees-payment"]}, f)
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf):
            self.assertEqual(mr.main([path, "--clause-topics", tmap]), 0)
        first = buf.getvalue()
        buf2 = io.StringIO()
        with contextlib.redirect_stdout(buf2):
            mr.main([path, "--clause-topics", tmap])
        self.assertEqual(first, buf2.getvalue())
        out = json.loads(first)
        self.assertEqual([c["topics"] for c in out["changes"]], [["msa.fees-payment"], []])
        with open(path, "rb") as f:
            self.assertEqual(out["source"]["sha256"], hashlib.sha256(f.read()).hexdigest())
        self.assertEqual((out["schema_version"], out["reader_version"]), (mr.SCHEMA_VERSION, mr.READER_VERSION))
        with open(tmap, "w", encoding="utf-8") as f:
            json.dump({"1": "msa.fees-payment"}, f)  # must-fire: not a list
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(mr.main([path, "--clause-topics", tmap]), 2)

    def test_output_matches_schema(self):
        try:
            import jsonschema
        except ImportError:
            self.skipTest("jsonschema not installed")
        with open(SCHEMA, encoding="utf-8") as f:
            schema = json.load(f)
        path = self.raw(P(R("1. Fees. Pay in "), DEL("thirty", "1"), INS("sixty", "2"), R(" days.")))
        fx.add_existing_comment(path, "Fees", "Too long.")
        outs = [mr.read(path), mr.read(self.text("1. A. [-x-][+y+]\n"))]
        for out in outs:
            jsonschema.validate(out, schema)
        bad = json.loads(json.dumps(outs[0]))
        bad["changes"][0]["kind"] = "rewrite"  # must-fire
        with self.assertRaises(jsonschema.ValidationError):
            jsonschema.validate(bad, schema)


if __name__ == "__main__":
    unittest.main()
