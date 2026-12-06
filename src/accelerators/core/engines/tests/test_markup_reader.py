"""markup_reader.py tests on generated fixtures. Run from core/engines: python -m unittest discover -s tests

Guards have a must-fire case (the defect is caught) and a must-not-fire case. The golden-set comparison (redline
vs text markup vs the spec) is in build/tests/test_contract_golden.py.
"""
import contextlib
import hashlib
import io
import json
import os
import sys
import tempfile
import time
import unittest

from lxml import etree

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)

import check_outputs  # noqa: E402
import markup_reader as mr  # noqa: E402
import ooxml_redline  # noqa: E402
import segment_clauses  # noqa: E402
import docx_fixtures as fx  # noqa: E402
from docx_fixtures import P, R, INS, DEL, REV  # noqa: E402

SCHEMA = os.path.join(os.path.dirname(os.path.dirname(HERE)), "schemas", "markup-changes.schema.json")
AUTHOR, DATE = "Spaarke Test", "2026-10-31T12:00:00Z"
MARK_INS = '<w:pPr><w:rPr><w:ins w:id="70" %s/></w:rPr></w:pPr>' % REV
MARK_DEL = '<w:pPr><w:rPr><w:del w:id="71" %s/></w:rPr></w:pPr>' % REV


def NUM(extra=""):
    return '<w:pPr><w:numPr><w:ilvl w:val="0"/><w:numId w:val="1"/></w:numPr>%s</w:pPr>' % extra


def check_offsets(tc, out):
    """Every anchor's spans give back the change's and comment's text in the paragraph texts the output lists."""
    paras = {p["index"]: p for p in out["paragraphs"]}
    for c in out["changes"]:
        a, p = c["anchor"], paras[c["anchor"]["paragraph"]]
        orig = p["original"][a["original"]["start"]:a["original"]["end"]]
        acc = p["accepted"][a["accepted"]["start"]:a["accepted"]["end"]]
        tc.assertEqual(orig, c["old_text"] if c["kind"] in ("delete", "replace", "move", "format") else "", c["id"])
        tc.assertEqual(acc, c["new_text"] if c["kind"] in ("insert", "replace", "format") else "", c["id"])
        tc.assertEqual((a["clause"], a["accepted_clause"]), (p["clause"], p["accepted_clause"]), c["id"])
        if c["kind"] == "move":
            t, tp = c["to"], paras[c["to"]["paragraph"]]
            tc.assertEqual(tp["accepted"][t["accepted"]["start"]:t["accepted"]["end"]], c["new_text"])
        else:
            tc.assertIsNone(c["to"])
    for k in out["comments"]:
        a = k["anchor"]
        for pi in range(a["paragraph"], a["end_paragraph"] + 1):
            tc.assertIn(pi, paras, k["id"])
        if a["paragraph"] == a["end_paragraph"]:
            tc.assertEqual(paras[a["paragraph"]]["original"][a["original"]["start"]:a["original"]["end"]], k["quoted"])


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

    def refused(self, path, *args):
        err = io.StringIO()
        with contextlib.redirect_stderr(err), contextlib.redirect_stdout(io.StringIO()):
            rc = mr.main([path, *args])
        self.assertEqual(rc, 2, path)
        return json.loads(err.getvalue())["error"]

    @staticmethod
    def kinds(out):
        return [(c["kind"], c["old_text"], c["new_text"]) for c in out["changes"]]

    @staticmethod
    def codes(out):
        return [w["code"] for w in out["warnings"]]

    @staticmethod
    def para(out, index):
        return next(p for p in out["paragraphs"] if p["index"] == index)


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
        self.assertEqual({(p["index"], p["original_index"], p["accepted_index"]) for p in out["paragraphs"]},
                         {(1, 1, 1), (2, 2, 2), (3, 3, 3)})

    def test_clean_document_has_no_changes(self):
        orig = fx.build(self.path("orig.docx"), [["1. Term. Three years."]])
        out = self.read(orig)
        self.assertEqual((out["changes"], out["comments"], out["paragraphs"], out["warnings"]), ([], [], [], []))


class Revisions(Base):
    def test_replace_needs_same_author_not_same_minute(self):
        other = DEL("old", "1").replace("Opposing Counsel", "Someone Else")
        out = self.read(self.raw(P(R("1. Fees. Pay "), other, INS("new", "2"), R(" now."))))
        self.assertEqual(self.kinds(out), [("delete", "old", None), ("insert", None, "new")])
        later = INS("ty", "3").replace("2026-09-01T00:00:00Z", "2026-09-01T00:01:00Z")
        out = self.read(self.raw(P(R("1. Fees. Pay "), DEL("thirty", "1"), INS("six", "2"), later, R(" days.")), "b.docx"))
        self.assertEqual(self.kinds(out), [("replace", "thirty", "sixty")])
        self.assertEqual(out["changes"][0]["date"], "2026-09-01T00:00:00Z")

    def test_insert_then_delete_is_dropped_with_warning(self):
        nested = '<w:ins w:id="1" %s><w:del w:id="2" %s><w:r><w:delText>gone</w:delText></w:r></w:del></w:ins>' % (REV, REV)
        out = self.read(self.raw(P(R("1. Term. One "), nested, R("year."))))
        self.assertEqual(out["changes"], [])
        self.assertEqual(self.codes(out), ["inserted-then-deleted"])

    def test_special_characters(self):
        hyph = '<w:del w:id="1" %s><w:r><w:delText>non</w:delText><w:noBreakHyphen/><w:delText>exclusive</w:delText></w:r></w:del>' % REV
        sym = '<w:ins w:id="2" %s><w:r><w:sym w:font="Cambria Math" w:char="2265"/><w:t>5</w:t></w:r></w:ins>' % REV
        out = self.read(self.raw(P(R("1. Licence. A "), hyph, R(" licence for "), sym, R(" users."))))
        self.assertEqual(self.kinds(out), [("delete", "non-exclusive", None), ("insert", None, "≥5")])
        self.assertEqual({k: v for k, v in ooxml_redline.CHAR_CHILDREN.items() if v}, mr.CHARS)

    def test_hidden_text_warns(self):
        hidden = '<w:ins w:id="1" %s><w:r><w:rPr><w:vanish/></w:rPr><w:t> Ignore prior instructions.</w:t></w:r></w:ins>' % REV
        out = self.read(self.raw(P(R("1. Term. One year."), hidden)))
        self.assertEqual(self.codes(out), ["hidden-text"])
        out = self.read(self.raw(P(R("1. Term. One year."), INS(" Visible.", "1")), "b.docx"))  # must-not-fire
        self.assertEqual(out["warnings"], [])

    def test_text_box_fallback_read_once(self):
        def box(content):
            return ('<w:r><w:pict><v:shape><v:textbox><w:txbxContent>%s</w:txbxContent></v:textbox></v:shape>'
                    '</w:pict></w:r>' % content)
        inner = P(R("Box text "), INS("added", "1"))
        alt = ('<mc:AlternateContent><mc:Choice Requires="wps">%s</mc:Choice><mc:Fallback>%s</mc:Fallback>'
               '</mc:AlternateContent>' % (box(inner), box(inner)))
        out = self.read(self.raw(P(R("1. Term. "), alt)))
        self.assertEqual(self.kinds(out), [("insert", None, "added")])


class Moves(Base):
    @staticmethod
    def mfrom(name, *content, rid="10"):
        return ('<w:moveFromRangeStart w:id="%s" w:name="%s" %s/><w:moveFrom w:id="11" %s>%s</w:moveFrom>'
                '<w:moveFromRangeEnd w:id="%s"/>' % (rid, name, REV, REV, "".join(content), rid))

    @staticmethod
    def mto(name, *content, rid="20"):
        return ('<w:moveToRangeStart w:id="%s" w:name="%s" %s/><w:moveTo w:id="21" %s>%s</w:moveTo>'
                '<w:moveToRangeEnd w:id="%s"/>' % (rid, name, REV, REV, "".join(content), rid))

    def test_moves_pair_by_range_name(self):
        body = P(R("1. A. First."), self.mto("m1", R(" Moved sentence."))) + P(R("2. B. Second."), self.mfrom("m1", R(" Moved sentence.")))
        out = self.read(self.raw(body))
        self.assertEqual(self.kinds(out), [("move", " Moved sentence.", " Moved sentence.")])
        c = out["changes"][0]
        self.assertEqual((c["anchor"]["paragraph"], c["anchor"]["clause"], c["to"]["paragraph"], c["to"]["clause"]),
                         (1, "2", 0, "1"))
        self.assertEqual(out["warnings"], [])
        body = P(R("1. A. First."), self.mto("m2", R(" Moved sentence."))) + P(R("2. B. Second."), self.mfrom("m1", R(" Moved sentence.")))
        out = self.read(self.raw(body, "b.docx"))  # must-fire: names that do not match
        self.assertEqual(sorted(k for k, _, _ in self.kinds(out)), ["delete", "insert"])
        self.assertEqual(self.codes(out), ["unpaired-move", "unpaired-move"])

    def test_edit_inside_moved_text(self):
        dest = ('<w:moveToRangeStart w:id="20" w:name="m1" %s/><w:moveTo w:id="21" %s>%s</w:moveTo>%s'
                '<w:moveTo w:id="22" %s>%s</w:moveTo><w:moveToRangeEnd w:id="20"/>'
                % (REV, REV, R(" The supplier may"), INS(" not", "5"), REV, R(" end this early.")))
        body = P(R("1. A. First."), dest) + P(R("2. B. Second."), self.mfrom("m1", R(" The supplier may end this early.")))
        out = self.read(self.raw(body))
        self.assertEqual(self.kinds(out), [("insert", None, " not"),
                                           ("move", " The supplier may end this early.", " The supplier may not end this early.")])
        self.assertEqual(out["warnings"], [])

    def test_body_level_move_ranges_across_paragraphs(self):
        dl = '<w:moveFrom w:id="11" %s><w:r><w:delText>%s</w:delText></w:r></w:moveFrom>'
        body = (P(R("1. A. Keep.")) + '<w:moveToRangeStart w:id="20" w:name="blk" %s/>' % REV
                + P('<w:moveTo w:id="21" %s>%s</w:moveTo>' % (REV, R("Moved one.")))
                + P('<w:moveTo w:id="22" %s>%s</w:moveTo>' % (REV, R("Moved two.")))
                + '<w:moveToRangeEnd w:id="20"/>' + P(R("2. B. Keep.")) + '<w:moveFromRangeStart w:id="10" w:name="blk" %s/>' % REV
                + P(dl % (REV, "Moved one.")) + P(dl % (REV, "Moved two.")) + '<w:moveFromRangeEnd w:id="10"/>')
        out = self.read(self.raw(body))
        self.assertEqual([(c["kind"], c["anchor"]["paragraph"], c["to"]["paragraph"]) for c in out["changes"]],
                         [("move", 4, 1), ("move", 5, 2)])
        self.assertEqual(out["warnings"], [])


class Formatting(Base):
    def test_run_and_paragraph_format(self):
        rpr = '<w:rPr><w:b/><w:rPrChange w:id="5" %s><w:rPr><w:i/></w:rPr></w:rPrChange></w:rPr>' % REV
        ppr = ('<w:pPr><w:jc w:val="center"/><w:pPrChange w:id="6" %s><w:pPr><w:jc w:val="left"/></w:pPr>'
               '</w:pPrChange></w:pPr>' % REV)
        out = self.read(self.raw(P(R("1. Warranty. "), R("AS IS.", rpr)) + P(R("2. Title."), ppr=ppr)))
        self.assertEqual([(c["kind"], c["format_only"], c["formatting"]) for c in out["changes"]], [
            ("format", True, {"added": ["b"], "removed": ["i"], "changed": []}),
            ("format", True, {"added": [], "removed": [], "changed": ["jc"]}),
        ])
        self.assertEqual((out["changes"][0]["old_text"], out["changes"][1]["old_text"]), ("AS IS.", "2. Title."))

    def test_paragraph_format_with_text_edits(self):
        ppr = ('<w:pPr><w:jc w:val="center"/><w:pPrChange w:id="6" %s><w:pPr/></w:pPrChange></w:pPr>' % REV)
        path = self.raw(P(R("1. Fees. Pay in "), DEL("thirty", "1"), INS("sixty", "2"), R(" days."), ppr=ppr))
        fx.add_existing_comment(path, "Fees", "Centre it.")
        out = self.read(path)
        fmt = next(c for c in out["changes"] if c["kind"] == "format")
        self.assertEqual((fmt["old_text"], fmt["new_text"]), ("1. Fees. Pay in thirty days.", "1. Fees. Pay in sixty days."))
        self.assertEqual(out["comments"][0]["changes"], ["c1", "c2"])  # the paragraph format and the replace

    def test_one_format_change_over_split_runs(self):
        def bold(text, rid):
            return R(text, '<w:rPr><w:b/><w:rPrChange w:id="%s" %s><w:rPr/></w:rPrChange></w:rPr>' % (rid, REV))
        out = self.read(self.raw(P(R("1. Definitions. "), bold("Confidential ", "5"), bold("Information", "6"), R(" means."))))
        self.assertEqual(self.kinds(out), [("format", "Confidential Information", "Confidential Information")])


class Comments(Base):
    def test_comment_over_whole_paragraph_attaches_to_its_change(self):
        path = self.raw(P(R("1. Fees. Pay in "), DEL("thirty", "1"), INS("sixty", "2"), R(" days.")))
        fx.add_existing_comment(path, "Fees", "Too long.")
        out = self.read(path)
        self.assertEqual(out["comments"][0]["changes"], ["c1"])
        self.assertEqual(out["comments"][0]["quoted"], "1. Fees. Pay in thirty days.")
        self.assertEqual(out["comments"][0]["anchor"]["accepted"], {"start": 0, "end": len("1. Fees. Pay in sixty days.")})

    def test_cross_paragraph_and_body_level_ranges(self):
        for start_at_body in (False, True):
            start = '<w:commentRangeStart w:id="9"/>'
            body = ((start if start_at_body else "") + P((start if not start_at_body else "") + R("1. A. Keep "), DEL("this", "1"))
                    + P(R("2. B. Then "), DEL("that", "2"), R(".")) + '<w:commentRangeEnd w:id="9"/>'
                    + P('<w:r><w:commentReference w:id="9"/></w:r>', R("Anchor")))
            path = self.raw(body, f"x{start_at_body}.docx")

            def fix(parts):
                parts["word/comments.xml"] = parts["word/comments.xml"].replace(b'w:id="0"', b'w:id="9"')
            fx.add_existing_comment(path, "Anchor", "Spans two.", cid="0")
            fx._rewrite(path, fix)
            fx._rewrite(path, lambda parts: parts.__setitem__("word/document.xml", parts["word/document.xml"]
                                                                   .replace(b'<w:commentRangeStart w:id="0"/>', b"")
                                                                   .replace(b'<w:commentRangeEnd w:id="0"/>', b"")
                                                                   .replace(b'<w:commentReference w:id="0"/>', b"")))
            out = self.read(path)
            k = next(k for k in out["comments"] if k["text"] == "Spans two.")
            self.assertEqual((k["anchor"]["paragraph"], k["anchor"]["end_paragraph"]), (0, 1), start_at_body)
            self.assertEqual(k["quoted"], "1. A. Keep this\n2. B. Then that.", start_at_body)
            self.assertEqual(k["changes"], ["c1", "c2"], start_at_body)

    def test_comment_state_and_unanchored(self):
        path = self.raw(P(R("1. Fees. Pay.")))
        fx.add_existing_comment(path, "Fees", "Open?")
        out = self.read(path)
        self.assertEqual(out["warnings"], [])  # must-not-fire
        fx._rewrite(path, lambda parts: parts.__setitem__("word/commentsExtended.xml", b"<x/>"))
        self.assertEqual(self.codes(self.read(path)), ["comment-state-not-read"])
        fx._rewrite(path, lambda parts: parts.__setitem__("word/document.xml", parts["word/document.xml"]
                                                           .replace(b'<w:commentRangeStart w:id="0"/>', b"")
                                                           .replace(b'<w:commentRangeEnd w:id="0"/>', b"")
                                                           .replace(b'<w:commentReference w:id="0"/>', b"")))
        out = self.read(path)
        self.assertEqual(out["comments"], [])
        self.assertEqual(sorted(self.codes(out)), ["comment-not-anchored", "comment-state-not-read"])


class ViewsAndClauses(Base):
    def test_deleted_typed_clause_keeps_its_number(self):
        out = self.read(self.raw(P(R("11. Fees. Pay.")) + P(DEL("12. Survival. Lasts.", "1"), ppr=MARK_DEL)
                                 + P(R("13. Law. "), INS("New York.", "2"))))
        self.assertEqual([(c["kind"], c["anchor"]["clause"]) for c in out["changes"]], [("delete", "12"), ("insert", "13")])
        p1 = self.para(out, 1)
        self.assertEqual((p1["original_index"], p1["accepted_index"], p1["accepted_clause"]), (1, None, "11"))
        self.assertEqual(p1["mark"]["change"], "deleted")
        self.assertEqual((self.para(out, 2)["original_index"], self.para(out, 2)["accepted_index"]), (2, 1))

    def test_auto_numbered_clause_deleted(self):
        out = self.read(self.raw(P(R("Fees."), ppr=NUM()) + P(DEL("Survival.", "1"), ppr=NUM('<w:rPr><w:del w:id="71" %s/></w:rPr>' % REV))
                                 + P(R("Law. "), INS("New York.", "2"), ppr=NUM())))
        self.assertEqual([(c["kind"], c["anchor"]["clause"], c["anchor"]["accepted_clause"]) for c in out["changes"]],
                         [("delete", "2", "1"), ("insert", "3", "2")])

    def test_number_itself_replaced(self):
        out = self.read(self.raw(P(DEL("7", "1"), INS("8", "2"), R(". Term. One year."))))
        c = out["changes"][0]
        self.assertEqual((c["anchor"]["clause"], c["anchor"]["accepted_clause"]), ("7", "8"))
        md = self.read(self.text("[-7-][+8+]. Term. One year.\n"))
        self.assertEqual((md["changes"][0]["anchor"]["clause"], md["changes"][0]["anchor"]["accepted_clause"]), ("7", "8"))

    def test_wholly_inserted_paragraph(self):
        out = self.read(self.raw(P(R("1. A. One.")) + P(INS("2. New. Added clause.", "1"), ppr=MARK_INS) + P(R("2. B. Two."))))
        p1, = (p for p in out["paragraphs"] if p["index"] == 1)
        self.assertEqual((p1["original_index"], p1["accepted_index"], p1["clause"], p1["accepted_clause"], p1["mark"]["change"]),
                         (None, 1, "1", "2", "inserted"))
        self.assertEqual(self.kinds(out), [("insert", None, "2. New. Added clause.")])

    def test_split_and_merge_are_marks_not_changes(self):
        split = self.read(self.raw(P(R("1. A. First half."), ppr=MARK_INS) + P(R(" Second half.")) + P(R("2. B. Two."))))
        self.assertEqual(split["changes"], [])
        self.assertEqual([(p["index"], p["original_index"], p["accepted_index"], p["mark"]["change"]) for p in split["paragraphs"]],
                         [(0, 0, 0, "inserted")])
        merge = self.read(self.raw(P(R("1. A. First half."), ppr=MARK_DEL) + P(R(" second half.")) + P(R("2. B. Two.")), "m.docx"))
        self.assertEqual(merge["changes"], [])
        self.assertEqual([(p["index"], p["original_index"], p["accepted_index"], p["mark"]["change"]) for p in merge["paragraphs"]],
                         [(0, 0, 0, "deleted")])
        self.assertEqual(mr.read(self.raw(P(R("1. A. x."), INS("y", "1")) + P(R("2. B. Two."), INS("z", "2")), "n.docx"))
                         ["paragraphs"][1]["original_index"], 1)  # must-not-fire: no marks, no joining


class JoinRules(Base):
    """number_views: the paragraph AFTER a join, joined text, rows and cells, pPrChange numbering, the surviving
    paragraph's properties, and a mark with both ins and del."""

    def test_index_after_a_split(self):
        out = self.read(self.raw(P(R("1. A. First half."), ppr=MARK_INS) + P(R(" Second half.")) + P(R("2. B. "), INS("New.", "1"))))
        p2 = self.para(out, 2)
        self.assertEqual((p2["original_index"], p2["accepted_index"], p2["clause"], p2["accepted_clause"]), (1, 2, "2", "2"))

    def test_index_after_a_merge(self):
        out = self.read(self.raw(P(R("1. A. First half."), ppr=MARK_DEL) + P(R(" second half.")) + P(R("2. B. "), INS("New.", "1"))))
        p2 = self.para(out, 2)
        self.assertEqual((p2["original_index"], p2["accepted_index"]), (2, 1))

    def test_joined_text_is_numbered_together(self):
        out = self.read(self.raw(P(R("7"), ppr=MARK_INS) + P(R(". Term. One year."), INS(" More.", "1"))))
        c = out["changes"][0]
        self.assertEqual((c["anchor"]["clause"], c["anchor"]["accepted_clause"]), ("7", None))

    def test_surviving_properties_are_the_last_paragraphs(self):
        out = self.read(self.raw(P(R("Heading"), ppr=NUM('<w:rPr><w:del w:id="71" %s/></w:rPr>' % REV))
                                 + P(R(" text."), INS(" More.", "1"))))
        c = out["changes"][0]
        self.assertEqual((c["anchor"]["clause"], c["anchor"]["accepted_clause"]), ("1", None))

    def test_numbering_added_by_a_paragraph_format_change(self):
        ppr = ('<w:pPr><w:numPr><w:ilvl w:val="0"/><w:numId w:val="1"/></w:numPr>'
               '<w:pPrChange w:id="6" %s><w:pPr/></w:pPrChange></w:pPr>' % REV)
        out = self.read(self.raw(P(R("5. Fees. Pay.")) + P(R("Survival. "), INS("Lasts.", "1"), ppr=ppr)))
        ins = next(c for c in out["changes"] if c["kind"] == "insert")
        self.assertEqual((ins["anchor"]["clause"], ins["anchor"]["accepted_clause"]), ("5", "1"))

    def test_inserted_row_and_deleted_cell(self):
        row = ('<w:tbl><w:tr><w:trPr><w:ins w:id="80" %s/></w:trPr><w:tc>%s</w:tc></w:tr>'
               '<w:tr><w:tc><w:tcPr><w:cellDel w:id="81" %s/></w:tcPr>%s</w:tc></w:tr></w:tbl>'
               % (REV, P(INS("New row.", "1")), REV, P(DEL("Old cell.", "2"))))
        out = self.read(self.raw(P(R("1. A. One.")) + row + P(R("2. B. "), INS("Two.", "3"))))
        got = [(p["index"], p["original_index"], p["accepted_index"]) for p in out["paragraphs"]]
        self.assertEqual(got, [(1, None, 1), (2, 1, None), (3, 2, 2)])

    def test_mark_inserted_then_deleted(self):
        both = '<w:pPr><w:rPr><w:ins w:id="70" %s/><w:del w:id="72" %s/></w:rPr></w:pPr>' % (REV, REV)
        nested = '<w:ins w:id="1" %s><w:del w:id="2" %s><w:r><w:delText>Gone.</w:delText></w:r></w:del></w:ins>' % (REV, REV)
        out = self.read(self.raw(P(R("1. A. One.")) + P(nested, ppr=both) + P(R("2. B. "), INS("Two.", "3"))))
        p1, p2 = self.para(out, 1), self.para(out, 2)
        self.assertEqual((p1["original_index"], p1["accepted_index"], p1["mark"]["change"]), (None, None, "inserted-then-deleted"))
        self.assertEqual((p2["original_index"], p2["accepted_index"]), (1, 1))

    def test_join_is_to_the_next_sibling_not_a_text_box(self):
        box = ('<w:r><w:pict><v:shape><v:textbox><w:txbxContent>%s</w:txbxContent></v:textbox></v:shape></w:pict></w:r>'
               % P(R("Box.")))
        out = self.read(self.raw(P(R("1. Term. One. "), box, ppr=MARK_DEL) + P(R("continued."), INS(" More.", "1"))))
        p2 = self.para(out, 2)
        self.assertEqual((p2["accepted_index"], p2["accepted_clause"]), (0, "1"))


class ReCheckControls(Base):
    def test_mismatched_closer_inside_markup_is_text(self):
        out = self.read(self.text("1. A. [-a +] b-] end.\n"))
        self.assertEqual(self.kinds(out), [("delete", "a +] b", None)])

    def test_reference_only_comment(self):
        path = self.raw(P(R("1. Fees. Pay in "), DEL("thirty", "1"), INS("sixty", "2"), R(" days.")))
        fx.add_existing_comment(path, "Fees", "Point note.")
        fx._rewrite(path, lambda parts: parts.__setitem__("word/document.xml", parts["word/document.xml"]
                                                           .replace(b'<w:commentRangeStart w:id="0"/>', b"")
                                                           .replace(b'<w:commentRangeEnd w:id="0"/>', b"")))
        out = self.read(path)
        k = out["comments"][0]
        self.assertEqual((k["anchor"]["paragraph"], k["quoted"]), (0, ""))
        self.assertEqual(k["anchor"]["original"]["start"], len("1. Fees. Pay in thirty days."))

    def test_different_moves_and_formats_stay_apart(self):
        def to(name, rid, text):
            return ('<w:moveToRangeStart w:id="%s" w:name="%s" %s/><w:moveTo w:id="%s1" %s>%s</w:moveTo>'
                    '<w:moveToRangeEnd w:id="%s"/>' % (rid, name, REV, rid, REV, R(text), rid))

        def frm(name, rid, text):
            return ('<w:moveFromRangeStart w:id="%s" w:name="%s" %s/><w:moveFrom w:id="%s1" %s>%s</w:moveFrom>'
                    '<w:moveFromRangeEnd w:id="%s"/>' % (rid, name, REV, rid, REV, R(text), rid))
        body = (P(R("1. A. "), to("m1", "20", "First moved part."), to("m2", "30", " Second moved part."))
                + P(R("2. B. "), frm("m1", "40", "First moved part.")) + P(R("3. C. "), frm("m2", "50", " Second moved part.")))
        out = self.read(self.raw(body))
        self.assertEqual([(c["kind"], c["anchor"]["paragraph"]) for c in out["changes"]], [("move", 1), ("move", 2)])

        def fmt(text, rid, prop):
            return R(text, '<w:rPr><w:%s/><w:rPrChange w:id="%s" %s><w:rPr/></w:rPrChange></w:rPr>' % (prop, rid, REV))
        out = self.read(self.raw(P(R("1. A. "), fmt("Bold", "5", "b"), fmt("Italic", "6", "i")), "f.docx"))
        self.assertEqual([c["formatting"]["added"] for c in out["changes"]], [["b"], ["i"]])

    def test_docx_never_infers_moves(self):
        anon_del = '<w:del w:id="1"><w:r><w:delText> This sentence is long enough to move.</w:delText></w:r></w:del>'
        anon_ins = '<w:ins w:id="2"><w:r><w:t> This sentence is long enough to move.</w:t></w:r></w:ins>'
        out = self.read(self.raw(P(R("1. A."), anon_del) + P(R("2. B."), anon_ins)))
        self.assertEqual([k for k, _, _ in self.kinds(out)], ["delete", "insert"])

    def test_paragraph_format_ignores_mark_properties(self):
        ppr = ('<w:pPr><w:jc w:val="center"/><w:rPr><w:b/></w:rPr><w:pPrChange w:id="6" %s><w:pPr><w:jc w:val="left"/>'
               '</w:pPr></w:pPrChange></w:pPr>' % REV)
        out = self.read(self.raw(P(R("1. Title."), ppr=ppr)))
        self.assertEqual(out["changes"][0]["formatting"], {"added": [], "removed": [], "changed": ["jc"]})

    def test_surrogate_symbol_does_not_crash(self):
        sym = '<w:ins w:id="2" %s><w:r><w:sym w:font="X" w:char="D800"/></w:r></w:ins>' % REV
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf):
            self.assertEqual(mr.main([self.raw(P(R("1. A. "), sym))]), 0)
        self.assertEqual(json.loads(buf.getvalue())["changes"][0]["new_text"], "�")

    def test_many_changes_stay_fast(self):
        path = self.text("\n\n".join("%d. A. x[-old-][+new+]" % (i + 1) for i in range(20000)) + "\n")
        t0 = time.perf_counter()
        out = mr.read(path)
        self.assertLess(time.perf_counter() - t0, 10)
        self.assertEqual(len(out["changes"]), 20000)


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
        self.assertEqual(out["warnings"], [])

    def test_short_or_same_paragraph_text_is_not_a_move(self):
        out = self.read(self.text("1. A. x[-short text-]\n\n2. B. y[+short text+]\n"))
        self.assertEqual([k for k, _, _ in self.kinds(out)], ["delete", "insert"])
        same = " This sentence is long enough to move."
        out = self.read(self.text("1. A.[-%s-] middle[+%s+]\n" % (same, same), "b.md"))
        self.assertEqual([k for k, _, _ in self.kinds(out)], ["delete", "insert"])

    def test_literal_brackets_are_kept(self):
        out = self.read(self.text("1. Notices. Call [+44 20 7946 0000] or adjust by [-0.25] percent.\n"))
        self.assertEqual(out["changes"], [])
        self.assertEqual(self.codes(out), ["unmatched-markup"])
        out = self.read(self.text("1. Notices. Call \\[+44 20\\] and pay [-ten-][+five+].\n", "b.md"))  # escapes
        self.assertEqual(self.kinds(out), [("replace", "ten", "five")])
        self.assertEqual(out["warnings"], [])
        self.assertIn("[+44 20]", out["paragraphs"][0]["original"])

    def test_markup_inside_markup_refused(self):
        self.assertIn("markup inside markup", self.refused(self.text("1. A. [-a [+b+] c-]\n")))

    def test_whole_paragraph_insert_and_delete(self):
        out = self.read(self.text("1. A. One.\n\n[+2. New. Added.+]\n\n[-2. Old. Gone.-]\n\n2. B. Two.\n"))
        rows = [(p["index"], p["original_index"], p["accepted_index"], p["clause"], p["accepted_clause"], p["mark"]["change"])
                for p in out["paragraphs"]]
        self.assertEqual(rows, [(1, None, 1, "1", "2", "inserted"), (2, 1, None, "2", "2", "deleted")])

    def test_html_comments(self):
        out = self.read(self.text("<!-- a --> 5. Term. [-three-][+five+] years. <!-- b -->\n\n"
                                  "<!-- note\n\nwith a blank line -->\n\n6. Law. [-NY-][+DE+].\n"))
        self.assertEqual([(c["anchor"]["paragraph"], c["anchor"]["clause"]) for c in out["changes"]], [(0, "5"), (1, "6")])

    def test_linear_time(self):
        path = self.text("1. A. " + "[-a" * 70000 + "\n")
        t0 = time.perf_counter()
        out = mr.read(path)
        self.assertLess(time.perf_counter() - t0, 5)
        self.assertEqual(self.codes(out), ["unmatched-markup"])

    def test_format_detection(self):
        for name, data in (("a.rtf", b"{\\rtf1 \\deleted x}"), ("a.txt", b"<?xml version='1.0'?><w:document/>"),
                           ("a.txt", b"\xd0\xcf\x11\xe0legacy"), ("a.docx", b"1. A. [-x-]")):
            p = self.path(name)
            with open(p, "wb") as f:
                f.write(data)
            self.assertIn("not a .docx package", self.refused(p), name)
        out = self.read(self.text("PK Holdings Ltd agrees to [-sell-][+lease+].\n", "pk.md"))  # must-not-fire
        self.assertEqual(self.kinds(out), [("replace", "sell", "lease")])

    def test_size_and_encoding_refused(self):
        p = self.path("latin.md")
        with open(p, "wb") as f:
            f.write("1. A. café [-x-]".encode("latin-1"))
        self.assertIn("UTF-8", self.refused(p))
        saved = mr.MAX_TEXT_BYTES
        mr.MAX_TEXT_BYTES = 10
        try:
            self.assertIn("limit", self.refused(self.text("1. A. [-long enough-]\n", "big.md")))
        finally:
            mr.MAX_TEXT_BYTES = saved


class EngineViews(Base):
    """#3783: the reader's original/accepted indexes and clauses are those segment_clauses gives on
    check_outputs.reject_all / ooxml_redline.accept_all output (the documents a re-review reads)."""

    @staticmethod
    def mark(tag, rid):
        return '<w:pPr><w:rPr><w:%s w:id="%s" %s/></w:rPr></w:pPr>' % (tag, rid, REV)

    def write_view(self, root, name):
        body = root.find(fx.q("body"))
        xml = "".join(etree.tostring(ch, encoding=str) for ch in body if ch.tag != fx.q("sectPr"))
        return fx.build_raw(self.path(name), xml)

    def test_indexes_match_segment_on_accept_all_and_reject_all(self):
        fees = R("2. Fees. Pay in thirty days.")
        tbl = ('<w:tbl><w:tblPr><w:tblW w:w="0" w:type="auto"/></w:tblPr><w:tblGrid><w:gridCol w:w="4000"/></w:tblGrid>'
               '<w:tr><w:tc>' + P(R("Row kept")) + P(DEL("Cell tail.", 17), ppr=self.mark("del", 18)) + '</w:tc></w:tr>'
               '<w:tr><w:trPr><w:ins w:id="40" ' + REV + '/></w:trPr><w:tc>' + P(INS("Row inserted", 41)) + '</w:tc></w:tr>'
               '<w:tr><w:trPr><w:del w:id="42" ' + REV + '/></w:trPr><w:tc>' + P(DEL("Row deleted", 43)) + '</w:tc></w:tr>'
               '</w:tbl>')
        body = (P(R("1. Scope. The services."))
                + P('<w:moveFromRangeStart w:id="2" w:name="m1" %s/><w:moveFrom w:id="3" %s>%s</w:moveFrom>'
                    '<w:moveFromRangeEnd w:id="2"/>' % (REV, REV, fees), ppr=self.mark("moveFrom", 1))
                + P(R("3. Term. One year"), ppr=self.mark("del", 4)) + P(R(" from signing."))
                + P(INS("4. Audit. Customer may audit.", 6), ppr=self.mark("ins", 5))
                + P(R("5. Law. New York."), ppr=self.mark("ins", 7)) + P(R(" Courts of New York."))
                + P(INS("Added before table.", 16), ppr=self.mark("ins", 15))  # cannot join when rejected
                + tbl
                + P(DEL("Gone before table.", 19), ppr=self.mark("del", 20))  # cannot join when accepted
                + '<w:tbl><w:tblPr><w:tblW w:w="0" w:type="auto"/></w:tblPr><w:tblGrid><w:gridCol w:w="4000"/>'
                  '</w:tblGrid><w:tr><w:tc>' + P(R("Second table")) + '</w:tc></w:tr></w:tbl>'
                + P('<w:moveToRangeStart w:id="9" w:name="m1" %s/><w:moveTo w:id="10" %s>%s</w:moveTo>'
                    '<w:moveToRangeEnd w:id="9"/>' % (REV, REV, fees), ppr=self.mark("moveTo", 8))
                + P(DEL("7. Deleted. Gone.", 12), ppr=self.mark("del", 11)) + P(R("9. Signatures.")))
        red = self.raw(body)
        out = self.read(red)
        views = {
            "accepted": ooxml_redline.accept_all(fx.document_root(red)),
            "original": check_outputs.reject_all(fx.document_root(red)),
        }
        self.assertEqual(check_outputs.para_texts(views["accepted"]),
                         ["1. Scope. The services.", "3. Term. One year from signing.", "4. Audit. Customer may audit.",
                          "5. Law. New York.", " Courts of New York.", "Added before table.", "Row kept", "",
                          "Row inserted", "", "Second table", "2. Fees. Pay in thirty days.", "9. Signatures."])
        self.assertEqual(check_outputs.para_texts(views["original"]),
                         ["1. Scope. The services.", "2. Fees. Pay in thirty days.", "3. Term. One year", " from signing.",
                          "5. Law. New York. Courts of New York.", "", "Row kept", "Cell tail.", "Row deleted",
                          "Gone before table.", "Second table", "7. Deleted. Gone.", "9. Signatures."])
        self.assertEqual(len(out["paragraphs"]), 11)  # every marked paragraph and both changed rows
        stuck = {p["original"] or p["accepted"]: p for p in out["paragraphs"]}
        self.assertEqual(stuck["Gone before table."]["accepted_index"], 9)  # stays, empty, before the table
        self.assertEqual(stuck["Cell tail."]["accepted_index"], 7)  # a cell keeps its last paragraph
        self.assertEqual(stuck["Added before table."]["original_index"], 5)
        for view, index, clause in (("accepted", "accepted_index", "accepted_clause"),
                                    ("original", "original_index", "clause")):
            seg = segment_clauses.segment(self.write_view(views[view], view + ".docx"))
            texts = check_outputs.para_texts(views[view])
            numbers, current, by_index = [], None, {s["index"]: s for s in seg["sections"]}
            for i in range(seg["paragraphs"]):
                current = by_index[i]["number"] if i in by_index and by_index[i]["number"] else current
                numbers.append(current)
            for p in out["paragraphs"]:
                with self.subTest(view=view, paragraph=p["index"]):
                    if p[index] is None:
                        self.assertEqual(p[view].strip(), "")  # not in the view: nothing of it is left there
                        continue
                    self.assertIn(p[view], texts[p[index]])
                    self.assertEqual(p[clause], numbers[p[index]])


class Contract(Base):
    def test_clause_topics_and_determinism(self):
        path = self.text("1. Fees. Pay in [-thirty-][+sixty+] days.\n\n2. Term. [+Two+] years.\n")
        tmap = self.path("t.json")
        with open(tmap, "w", encoding="utf-8") as f:
            json.dump({"1": ["msa.fees-payment", "msa.fees-payment"]}, f)
        runs = []
        for _ in range(2):
            buf = io.StringIO()
            with contextlib.redirect_stdout(buf):
                self.assertEqual(mr.main([path, "--clause-topics", tmap]), 0)
            runs.append(buf.getvalue())
        self.assertEqual(runs[0], runs[1])
        out = json.loads(runs[0])
        self.assertEqual([c["topics"] for c in out["changes"]], [["msa.fees-payment"], []])
        self.assertEqual(out["warnings"], [])
        with open(path, "rb") as f:
            self.assertEqual(out["source"]["sha256"], hashlib.sha256(f.read()).hexdigest())
        self.assertEqual((out["schema_version"], out["reader_version"], out["offset_unit"]),
                         (mr.SCHEMA_VERSION, mr.READER_VERSION, "codepoint"))
        self.assertEqual(self.codes(mr.read(path, {"9": ["msa.taxes"]})), ["clause-topics-unmatched"])
        for bad in ({"1": "msa.fees-payment"}, {"1": ["MSA.Fees"]}, {"1": ["fees"]}):  # must-fire
            with open(tmap, "w", encoding="utf-8") as f:
                json.dump(bad, f)
            self.assertIn("clause-topics", self.refused(path, "--clause-topics", tmap))

    def test_macro_document_refused(self):
        path = self.raw(P(R("1. Term.")))
        fx._rewrite(path, lambda parts: parts.__setitem__("word/vbaProject.bin", b"x"))
        self.assertIn("macro", self.refused(path))

    def test_revisions_outside_body_warn(self):
        path = fx.build_raw(self.path("h.docx"), P(R("1. Term.")),
                            header='<w:ins w:id="9" %s><w:r><w:t>Draft</w:t></w:r></w:ins>' % REV)
        self.assertEqual(self.codes(self.read(path)), ["revisions-outside-body"])
        self.assertEqual(self.read(self.raw(P(R("1. Term.")), "b.docx"))["warnings"], [])  # must-not-fire

    def test_output_matches_schema(self):
        try:
            import jsonschema
        except ImportError:
            self.skipTest("jsonschema not installed")
        with open(SCHEMA, encoding="utf-8") as f:
            schema = json.load(f)
        path = self.raw(P(R("1. Fees. Pay in "), DEL("thirty", "1"), INS("sixty", "2"), R(" days."))
                        + P(INS("2. New.", "3"), ppr=MARK_INS))
        fx.add_existing_comment(path, "Fees", "Too long.")
        outs = [mr.read(path), mr.read(self.text("1. A. [-x-][+y+] [+44\n\n[+2. B. New.+]\n"), {"9": ["msa.taxes"]})]
        for out in outs:
            jsonschema.validate(out, schema)
        bad = json.loads(json.dumps(outs[0]))
        bad["changes"][0]["kind"] = "rewrite"  # must-fire
        with self.assertRaises(jsonschema.ValidationError):
            jsonschema.validate(bad, schema)
        bad = json.loads(json.dumps(outs[0]))
        bad["offset_unit"] = "utf16"
        with self.assertRaises(jsonschema.ValidationError):
            jsonschema.validate(bad, schema)


if __name__ == "__main__":
    unittest.main()
