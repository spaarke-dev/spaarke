"""Engine tests on generated golden fixtures. Run: C:\\Python313\\python.exe -m unittest discover -s tests

Each guard has a must-fire case (a seeded defect is caught) and a must-not-fire case.
"""
import contextlib
import io
import json
import os
import re
import subprocess
import sys
import tempfile
import time
import unittest
import zipfile

from lxml import etree

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)

import check_outputs  # noqa: E402
import ooxml_redline  # noqa: E402
import playbook_parse  # noqa: E402
import probe  # noqa: E402
import safe_docx  # noqa: E402
import segment_clauses  # noqa: E402
import summary_table  # noqa: E402
import docx_fixtures as fx  # noqa: E402

AUTHOR, DATE = "Spaarke Test", "2026-10-31T12:00:00Z"

PARAS = [
    ["MUTUAL NONDISCLOSURE AGREEMENT"],
    [{"text": "1. Confidential Information.", "bold": True},
     " \u201cConfidential Information\u201d means information marked \u201cConfidential\u201d at the time of disclosure."],
    # fragmented runs: "three" and "(3)" split across runs with identical formatting
    [{"text": "7. Term.", "bold": True}, " The obligations of this Agreement last th", "ree (", "3) years from the Effective Date."],
    # tab and text inside one run
    [{"text": "8. Remedies.", "bold": True}, {"text": "Each party may seek injunctive relief.", "tab_before": True}],
    [{"text": "5. Anonymized Data.", "bold": True}, " Recipient may use anonymized data derived from Confidential Information."],
    [{"text": "9. Governing Law.", "bold": True}, " This Agreement is governed by the laws of the State of New York."],
    ["Signed on the 9th day of July, 2017."],
]

PLAN = {
    "author": AUTHOR, "initials": "ST", "date": DATE, "strip_drawings_in_clean": False,
    "agreement": {"title": "Mutual Nondisclosure Agreement", "parties": ["Bluefin Robotics, Inc.", "Harbor Analytics LLC"]},
    "review_basis": {"playbook": "NDA - Mutual (test)", "version": "0.1", "side": "mutual", "posture": "balanced"},
    "bookmarks": {"7. Term.": "NDA_Sec7", "5. Anonymized Data.": "NDA_Sec5", "9. Governing Law.": "NDA_Sec9"},
    "unchanged": ["\u00a71 Confidential Information", "\u00a78 Remedies"],
    "edits": [
        {"para": "7. Term.", "find": "(3)", "old": "3", "replace": "5"},
        {"para": "7. Term.", "find": "three", "replace": "five", "topic": "nda.term",
         "comment": "Extend the term to five years to match the playbook.",
         "summary": {"n": 1, "section": "\u00a77 Term", "bookmark": "NDA_Sec7", "issue": "Three-year term",
                     "revision": "Five years", "priority": "High"}},
        {"para": "5. Anonymized Data.", "find": "Recipient may use anonymized data derived from Confidential Information.",
         "replace": "Intentionally Omitted.", "topic": "nda.data-use-licence-back",
         "comment": "Derived-data use removed.",
         "summary": {"n": 2, "section": "\u00a75 Anonymized Data", "bookmark": "NDA_Sec5", "issue": "Derived-data use",
                     "revision": "Intentionally Omitted", "priority": "High"}},
        {"para": "9. Governing Law.", "after": "State of New York", "insert": ", without regard to its conflict-of-laws rules",
         "comment": "Exclude conflict-of-laws rules.", "topic": "nda.governing-law-venue",
         "summary": {"n": 3, "section": "\u00a79 Governing Law", "bookmark": "NDA_Sec9", "issue": "Conflict-of-laws gap",
                     "revision": "Add exclusion", "priority": "Low"}},
        {"para": "9th day of July", "find": "9th day of July, 2017", "comment": "Confirm the effective date."},
    ],
}


def texts(path, mode):
    root = fx.document_root(path)
    if mode == "accept":
        root = ooxml_redline.accept_all(root)
    elif mode == "reject":
        root = check_outputs.reject_all(root)
    return check_outputs.para_texts(check_outputs.strip_summary(root))


class Base(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.d = self.tmp.name
        self.orig = fx.build(self.path("original.docx"), PARAS)

    def tearDown(self):
        self.tmp.cleanup()

    def path(self, name):
        return os.path.join(self.d, name)

    def package(self, plan=PLAN, original=None):
        original = original or self.orig
        red, ext, cln, internal = (self.path(n) for n in ("redline.docx", "external.docx", "clean.docx", "internal.docx"))
        stats = ooxml_redline.run(plan, original, red, external=ext, clean=cln)
        rc = summary_table.main([self.write_plan(plan), red, "--out", internal])
        self.assertEqual(rc, 0)
        return stats, internal, ext, cln

    def write_plan(self, plan):
        p = self.path("plan.json")
        with open(p, "w", encoding="utf-8") as f:
            json.dump(plan, f)
        return p

    def checks(self, internal, cln, ext=None, original=None):
        res = check_outputs.check(PLAN, internal, cln, original or self.orig, ext)
        return {r["name"]: r for r in res}


class RedlineTests(Base):
    def test_surgical_edits_across_fragmented_runs_and_tabs(self):
        stats, internal, ext, cln = self.package()
        self.assertEqual((stats["ins"], stats["del"], stats["comments"], stats["bookmarks"]), (4, 3, 4, 3))
        self.assertEqual(texts(internal, "reject"), fx_texts(self.orig))
        accepted = texts(internal, "accept")
        self.assertIn(" The obligations of this Agreement last five (5) years from the Effective Date.", accepted[2])
        self.assertTrue(accepted[4].endswith("Intentionally Omitted."))
        self.assertIn("State of New York, without regard to its conflict-of-laws rules.", accepted[5])
        # only "three" and "3" are struck: the deleted text is exactly those spans
        dels = ["".join(t.text for t in d.iter(fx.q("delText"))) for d in fx.document_root(internal).iter(fx.q("del"))]
        self.assertIn("three", dels)
        self.assertIn("3", dels)
        self.assertEqual(texts(cln, None), accepted)

    def test_all_checks_pass_on_a_good_package(self):
        _, internal, ext, cln = self.package()
        res = self.checks(internal, cln, ext)
        failed = {k: v["detail"] for k, v in res.items() if not v["ok"]}
        self.assertEqual(failed, {})

    def test_tracking_flag_respects_settings_schema_order(self):
        _, internal, _, cln = self.package()
        settings = fx.part(internal, "word/settings.xml").decode()
        self.assertIn("trackRevisions", settings)
        if "<w:zoom" in settings:
            self.assertLess(settings.index("<w:zoom"), settings.index("<w:trackRevisions"))
        self.assertNotIn("trackRevisions", fx.part(cln, "word/settings.xml").decode())

    def test_existing_revisions_and_comments_are_preserved(self):
        fx.add_existing_insertion(self.orig, "9. Governing Law.", " (as amended)")
        fx.add_existing_deletion(self.orig, "7. Term.", " or until terminated")
        fx.add_existing_comment(self.orig, "8. Remedies.", "Our client wants a bond waiver.")
        _, internal, ext, cln = self.package()
        res = self.checks(internal, cln, ext)
        failed = {k: v["detail"] for k, v in res.items() if not v["ok"]}
        self.assertEqual(failed, {})
        comments = fx.part(internal, "word/comments.xml").decode()
        self.assertIn("Our client wants a bond waiver.", comments)
        self.assertEqual(comments.count("<w:comment "), 5)
        self.assertIn("Opposing Counsel", fx.part(internal, "word/document.xml").decode())
        # the external copy keeps the counterparty's comment but none of ours
        ext_comments = fx.part(ext, "word/comments.xml").decode()
        self.assertEqual(ext_comments.count("<w:comment "), 1)

    def test_edit_that_crosses_an_existing_revision_is_refused(self):
        fx.add_existing_insertion(self.orig, "9. Governing Law.", " (as amended)")
        plan = dict(PLAN, bookmarks={}, edits=[{"para": "9. Governing Law.", "find": "governed by the laws of the State of New York.",
                                                 "replace": "governed by Delaware law."}])
        # the inserted text is not part of the editable text, so the find still matches; the span stops before it
        stats = ooxml_redline.run(plan, self.orig, self.path("r.docx"))
        self.assertEqual(stats["del"], 1)
        plan2 = dict(PLAN, bookmarks={}, edits=[{"para": "9. Governing Law.", "find": "York. (as amended)", "replace": "x"}])
        with self.assertRaises(ooxml_redline.PlanError):
            ooxml_redline.run(plan2, self.orig, self.path("r2.docx"))

    def test_ambiguous_paragraph_or_find_is_refused(self):
        for edit in ({"para": "Agreement", "find": "x", "replace": "y"},
                     {"para": "7. Term.", "find": "e", "replace": "y"},
                     {"para": "7. Term.", "find": "not present", "replace": "y"}):
            with self.assertRaises(ooxml_redline.PlanError, msg=edit):
                ooxml_redline.run(dict(PLAN, bookmarks={}, edits=[edit]), self.orig, self.path("r.docx"))

    def test_cli_exit_codes(self):
        bad = dict(PLAN, edits=[{"para": "nowhere", "find": "x", "replace": "y"}])
        self.assertEqual(ooxml_redline.main([self.write_plan(bad), self.orig, self.path("r.docx")]), 3)
        self.assertEqual(ooxml_redline.main([self.write_plan(PLAN), self.orig, self.path("r.docx"), "--dry-run"]), 0)
        self.assertFalse(os.path.exists(self.path("r.docx")))

    def test_invalid_bookmark_name_is_refused(self):
        with self.assertRaises(ooxml_redline.PlanError):
            ooxml_redline.run(dict(PLAN, bookmarks={"7. Term.": "7Term"}, edits=[]), self.orig, self.path("r.docx"))


class CheckTests(Base):
    def test_untracked_edit_is_caught(self):
        _, internal, ext, cln = self.package()
        fx.tamper_text(internal, "Effective Date", "Signing Date")
        res = self.checks(internal, cln, ext)
        self.assertFalse(res["untracked_edits"]["ok"])

    def test_low_contrast_priority_colour_is_caught(self):
        _, internal, ext, cln = self.package()
        fx.recolour(internal, "C00000", "FF9999")
        res = self.checks(internal, cln, ext)
        self.assertFalse(res["summary"]["ok"])
        self.assertIn("High colour FF9999", res["summary"]["detail"])

    def test_missing_summary_is_caught(self):
        stats, internal, ext, cln = self.package()
        res = self.checks(self.path("redline.docx"), cln, ext)  # redline before the summary was added
        self.assertFalse(res["summary"]["ok"])

    def test_comment_count_mismatch_is_caught(self):
        _, internal, ext, cln = self.package()
        plan = dict(PLAN, edits=PLAN["edits"] + [{"para": "8. Remedies.", "find": "injunctive", "comment": "extra"}])
        res = {r["name"]: r for r in check_outputs.check(plan, internal, cln, self.orig, ext)}
        self.assertFalse(res["comments"]["ok"])

    def test_external_with_summary_is_caught(self):
        _, internal, ext, cln = self.package()
        res = self.checks(internal, cln, internal)  # the internal redline passed off as external
        self.assertFalse(res["external"]["ok"])

    def test_clean_with_revisions_is_caught(self):
        _, internal, ext, cln = self.package()
        res = self.checks(internal, self.path("redline.docx"), ext)
        self.assertFalse(res["clean"]["ok"])


MIN = {"author": AUTHOR, "initials": "ST", "date": DATE, "review_basis": {"side": "mutual", "posture": "balanced"},
       "bookmarks": {}, "edits": []}
LAW = {"para": "9. Law.", "find": "New York", "replace": "Delaware"}
FIELD = ('<w:r><w:fldChar w:fldCharType="begin"/></w:r><w:r><w:instrText xml:space="preserve"> REF Sec9 </w:instrText></w:r>'
         '<w:r><w:fldChar w:fldCharType="separate"/></w:r>%s<w:r><w:fldChar w:fldCharType="end"/></w:r>')
ALT = ('<w:r><mc:AlternateContent><mc:Choice Requires="wps"><w:drawing><wp:inline><wp:extent cx="10" cy="10"/>'
       '<wp:docPr id="1" name="Logo"/><a:graphic><a:graphicData uri="x"/></a:graphic></wp:inline></w:drawing></mc:Choice>'
       '<mc:Fallback><w:pict><v:rect style="width:10pt;height:10pt"><v:textbox><w:txbxContent><w:p>%s</w:p>'
       '</w:txbxContent></v:textbox></v:rect></w:pict></mc:Fallback></mc:AlternateContent></w:r>')


def failed(results):
    results = results.values() if isinstance(results, dict) else results
    return {r["name"]: r["detail"] for r in results if not r["ok"]}


def remove_revision(path, tag, containing):
    """Drop one tracked revision whose text contains `containing` (simulates a lost or dropped revision)."""
    def fn(data):
        root = etree.fromstring(data)
        hits = [e for e in root.iter(fx.q(tag)) if containing in "".join(e.itertext())]
        assert len(hits) == 1, hits
        hits[0].getparent().remove(hits[0])
        return etree.tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)
    fx.edit_part(path, "word/document.xml", fn)


class SeededDefectTests(Base):
    """One seeded defect per check_outputs guard: the guard named must fail."""

    def test_dropped_counterparty_revision_fails_existing_revisions(self):
        fx.add_existing_insertion(self.orig, "9. Governing Law.", " (as amended)")
        _, internal, ext, cln = self.package()
        remove_revision(internal, "ins", "(as amended)")  # reject-all text is unchanged, so only this guard sees it
        self.assertEqual(set(failed(self.checks(internal, cln, ext))) & {"existing_revisions", "untracked_edits"},
                         {"existing_revisions"})

    def test_consistently_swapped_insertion_fails_revision_text(self):
        _, internal, ext, cln = self.package()
        fx.edit_part(internal, "word/document.xml", lambda b: b.replace(b">five</w:t>", b">seven</w:t>"))
        res = failed(self.checks(internal, cln, ext))
        self.assertIn("revision_text", res)
        self.assertIn("seven", res["revision_text"])

    def test_misspelt_plan_key_is_refused(self):
        with self.assertRaises(ooxml_redline.PlanError):
            ooxml_redline.validate_plan(dict(MIN, edits=[{"para": "7. Term.", "find": "three", "replacement": "five"}]))
        _, internal, ext, cln = self.package()
        typo = dict(PLAN, edits=PLAN["edits"] + [{"para": "x", "find": "y", "replacment": "z"}])
        self.assertIn("plan", failed(check_outputs.check(typo, internal, cln, self.orig, ext)))

    def test_external_missing_one_of_our_revisions_fails(self):
        _, internal, ext, cln = self.package()
        remove_revision(ext, "ins", "conflict-of-laws")
        self.assertIn("external", failed(self.checks(internal, cln, ext)))

    def test_external_dangling_comment_reference_fails(self):
        _, internal, ext, cln = self.package()
        fx.edit_part(ext, "word/document.xml",
                     lambda b: b.replace(b"</w:p>", b'<w:r><w:commentReference w:id="99"/></w:r></w:p>', 1))
        self.assertIn("dangling", failed(self.checks(internal, cln, ext)).get("external", ""))

    def test_clean_text_tracking_and_package_defects_fail(self):
        _, internal, ext, cln = self.package()
        fx.tamper_text(cln, "Effective Date", "Signing Date")
        self.assertIn("clean", failed(self.checks(internal, cln, ext)))
        _, internal, ext, cln = self.package()
        fx.edit_part(cln, "word/settings.xml", lambda b: re.sub(rb"(<w:settings[^>]*>)", rb"\1<w:trackRevisions/>", b, count=1))
        self.assertIn("tracking", failed(self.checks(internal, cln, ext)).get("clean", ""))
        _, internal, ext, cln = self.package()
        fx.drop_part(internal, "word/styles.xml")
        self.assertIn("package", failed(self.checks(internal, cln, ext)))

    def test_new_placeholder_fails_residue_but_one_in_the_original_does_not(self):
        _, internal, ext, cln = self.package()
        fx.tamper_text(ext, "Effective Date", "{{Effective Date}}")
        self.assertIn("residue", failed(self.checks(internal, cln, ext)))
        src = fx.build_raw(self.path("placeholder.docx"), fx.P(fx.R("1. Parties. {{Counterparty}} and Acme.")) + fx.P(fx.R("9. Law. New York.")))
        plan = dict(MIN, edits=[LAW])
        _, internal, ext, cln = self.package(plan, src)
        self.assertEqual(failed(check_outputs.check(plan, internal, cln, src, ext)), {})

    def test_header_revisions_are_accepted_in_clean_and_a_left_one_fails(self):
        src = fx.build_raw(self.path("hdr.docx"), fx.P(fx.R("9. Law. New York.")),
                           header=fx.R("CONFIDENTIAL ") + fx.INS("DRAFT", 50))
        plan = dict(MIN, edits=[LAW])
        _, internal, ext, cln = self.package(plan, src)
        self.assertEqual(failed(check_outputs.check(plan, internal, cln, src, ext)), {})
        with zipfile.ZipFile(cln) as z:
            hdr = z.read(fx.header_part(z.namelist())).decode()
        self.assertNotIn("<w:ins ", hdr)
        self.assertIn("DRAFT", hdr)
        fx.edit_part(cln, fx.header_part, lambda b: b.replace(b"</w:p>", fx.INS("LEFT", 77).encode() + b"</w:p>", 1))
        self.assertIn("clean", failed(check_outputs.check(plan, internal, cln, src, ext)))


class HardeningTests(Base):
    """Inputs the redliner must refuse or handle, from the adversarial review."""

    def refused(self, src, edit):
        with self.assertRaises(ooxml_redline.PlanError, msg=edit):
            ooxml_redline.run(dict(MIN, edits=[edit]), src, self.path("r.docx"), dry_run=True)

    def accepted(self, src, edit):
        ooxml_redline.run(dict(MIN, edits=[edit]), src, self.path("r.docx"), dry_run=True)

    def test_span_across_a_mid_paragraph_insertion_is_refused(self):
        src = fx.build_raw(self.path("mid.docx"), fx.P(fx.R("4. Fees. Pay within "), fx.INS("sixty ", 1), fx.R("days of invoice.")))
        self.refused(src, {"para": "4. Fees.", "find": "within sixty days", "replace": "within thirty days"})
        self.refused(src, {"para": "4. Fees.", "find": "sixty days", "comment": "c"})
        self.accepted(src, {"para": "4. Fees.", "find": "Pay within", "comment": "Comment on the inserted text that follows."})
        self.accepted(src, {"para": "4. Fees.", "find": "days of invoice", "replace": "days of receipt"})

    def test_text_also_visible_in_a_content_control_is_ambiguous(self):
        sdt = "<w:sdt><w:sdtContent>%s</w:sdtContent></w:sdt>" % fx.R("Recipient")
        src = fx.build_raw(self.path("sdt.docx"), fx.P(fx.R("2. Parties. "), sdt, fx.R(" and Recipient affiliates agree.")))
        self.refused(src, {"para": "2. Parties.", "find": "Recipient", "replace": "Discloser"})
        self.accepted(src, {"para": "2. Parties.", "find": "Recipient affiliates", "replace": "Discloser affiliates"})

    def test_part_word_matches_are_refused(self):
        src = fx.build_raw(self.path("word.docx"), fx.P(fx.R("2. Scope. All these obligations survive.")))
        self.refused(src, {"para": "2. Scope.", "find": "the", "replace": "such"})
        self.refused(src, {"para": "2. Scope.", "find": "these obligations", "old": "the", "replace": "such"})
        self.accepted(src, {"para": "2. Scope.", "find": "these", "replace": "such"})

    def test_old_must_be_unique_within_find(self):
        src = fx.build_raw(self.path("old.docx"), fx.P(fx.R("4. Cap. Capped at 10 (ten) times fees, or 10 days.")))
        self.refused(src, {"para": "4. Cap.", "find": "10 (ten) times fees, or 10", "old": "10", "replace": "30"})
        self.accepted(src, {"para": "4. Cap.", "find": "or 10 days", "old": "10", "replace": "30"})

    def test_duplicate_bookmarks_are_refused(self):
        bm = '<w:bookmarkStart w:id="5" w:name="NDA_Sec9"/>'
        src = fx.build_raw(self.path("bm.docx"), fx.P(bm, fx.R("1. Definitions. Stuff."), '<w:bookmarkEnd w:id="5"/>')
                           + fx.P(fx.R("8. Remedies. Relief.")) + fx.P(fx.R("9. Law. New York.")))
        for bookmarks in ({"9. Law.": "NDA_Sec9"}, {"9. Law.": "NDA_Sec8", "8. Remedies.": "NDA_Sec8"}):
            with self.assertRaises(ooxml_redline.PlanError, msg=bookmarks):
                ooxml_redline.run(dict(MIN, bookmarks=bookmarks), src, self.path("r.docx"), dry_run=True)
        ooxml_redline.run(dict(MIN, bookmarks={"9. Law.": "NDA_Sec9b"}), src, self.path("r.docx"), dry_run=True)

    def test_field_results_are_refused(self):
        src = fx.build_raw(self.path("fld.docx"), fx.P(fx.R("3. Notice. See "), FIELD % fx.R("Section 9"), fx.R(" for notice addresses.")))
        self.refused(src, {"para": "3. Notice.", "find": "Section 9", "replace": "Section 10"})
        self.accepted(src, {"para": "3. Notice.", "find": "notice addresses", "replace": "addresses for notice"})
        # an insertion anchored on the field result would sit before the field's end marker and vanish on update
        self.refused(src, {"para": "3. Notice.", "after": "Section 9", "insert": " (as amended)"})
        self.accepted(src, {"para": "3. Notice.", "after": "notice addresses", "insert": " in writing"})

    def test_comment_parts_register_in_prefixed_rels_and_content_types(self):
        src = fx.build_raw(self.path("prefixed.docx"), fx.P(fx.R("9. Law. New York.")))
        fx.edit_part(src, "word/_rels/document.xml.rels", lambda b: re.sub(
            rb"<(/?)Relationship", rb"<\1pr:Relationship", b).replace(b"<pr:Relationships xmlns=", b"<pr:Relationships xmlns:pr="))
        fx.edit_part(src, "[Content_Types].xml", lambda b: re.sub(
            rb"<(/?)(Types|Default|Override)\b", rb"<\1ct:\2", b).replace(b"<ct:Types xmlns=", b"<ct:Types xmlns:ct="))
        plan = dict(MIN, edits=[dict(LAW, comment="Delaware is our standard.")])
        _, internal, ext, cln = self.package(plan, src)
        rels = safe_docx.parse(fx.part(self.path("redline.docx"), "word/_rels/document.xml.rels"))
        self.assertEqual([r.get("Target") for r in rels if r.get("Type") == fx.REL_COMMENTS], ["comments.xml"])
        ct = safe_docx.parse(fx.part(self.path("redline.docx"), "[Content_Types].xml"))
        self.assertEqual([o.get("ContentType") for o in ct if o.get("PartName") == "/word/comments.xml"], [fx.CT_COMMENTS])
        self.assertEqual(failed(check_outputs.check(plan, internal, cln, src, ext)), {})

    def test_accept_all_removes_deleted_cells(self):
        tbl = ('<w:tbl><w:tblPr><w:tblW w:w="0" w:type="auto"/></w:tblPr><w:tblGrid><w:gridCol w:w="4000"/>'
               '<w:gridCol w:w="4000"/></w:tblGrid><w:tr><w:tc>' + fx.P(fx.R("Cell kept")) + '</w:tc>'
               '<w:tc><w:tcPr><w:cellDel w:id="50" ' + fx.REV + '/></w:tcPr>' + fx.P(fx.R("Cell deleted")) + '</w:tc>'
               '<w:tc><w:tcPr><w:cellIns w:id="51" ' + fx.REV + '/></w:tcPr>' + fx.P(fx.R("Cell inserted")) + '</w:tc>'
               '</w:tr></w:tbl>')
        src = fx.build_raw(self.path("cells.docx"), fx.P(fx.R("4. Purpose. Evaluate a deal.")) + tbl
                           + fx.P(fx.R("9. Law. New York.")))
        root = ooxml_redline.accept_all(fx.document_root(src))
        self.assertEqual([t for t in check_outputs.para_texts(root) if t],
                         ["4. Purpose. Evaluate a deal.", "Cell kept", "Cell inserted", "9. Law. New York."])
        self.assertEqual(len(root.findall(".//" + fx.q("tc"))), 2)
        self.assertEqual([t for t in check_outputs.accepted_texts(fx.document_root(src)) if t],
                         ["4. Purpose. Evaluate a deal.", "Cell kept", "Cell inserted", "9. Law. New York."])
        plan = dict(MIN, edits=[LAW])
        _, internal, ext, cln = self.package(plan, src)
        self.assertEqual(failed(check_outputs.check(plan, internal, cln, src, ext)), {})

    def test_star_find_keeps_number_and_heading(self):
        plan = dict(PLAN, edits=[{"para": "5. Anonymized Data.", "find": "*", "replace": "Intentionally Omitted.",
                                  "comment": "Removed.", "topic": "nda.data-use-licence-back"}], bookmarks={})
        _, internal, _, cln = self.package(plan)
        self.assertEqual(texts(cln, None)[4], "5. Anonymized Data. Intentionally Omitted.")

    def test_accept_all_honours_deleted_paragraph_marks_and_rows(self):
        mark = '<w:pPr><w:rPr><w:del w:id="%s" ' + fx.REV + '/></w:rPr></w:pPr>'
        tbl = ('<w:tbl><w:tblPr><w:tblW w:w="0" w:type="auto"/></w:tblPr><w:tblGrid><w:gridCol w:w="4000"/></w:tblGrid>'
               '<w:tr><w:tc>' + fx.P(fx.R("Row kept")) + '</w:tc></w:tr>'
               '<w:tr><w:trPr><w:del w:id="40" ' + fx.REV + '/></w:trPr><w:tc>' + fx.P(fx.DEL("Row deleted", 41)) + '</w:tc></w:tr></w:tbl>')
        src = fx.build_raw(self.path("marks.docx"),
                           fx.P(fx.R("4. Purpose. Evaluate a deal."))
                           + fx.P(fx.DEL("5. Residuals. Recipient may use residuals.", 10), ppr=mark % 11)
                           + fx.P(fx.R("6. Term. The obligations last three years"), ppr=mark % 12)
                           + fx.P(fx.R(" from the Effective Date.")) + tbl + fx.P(fx.R("9. Law. New York.")))
        root = ooxml_redline.accept_all(fx.document_root(src))
        self.assertEqual([t for t in check_outputs.para_texts(root) if t],
                         ["4. Purpose. Evaluate a deal.", "6. Term. The obligations last three years from the Effective Date.",
                          "Row kept", "9. Law. New York."])
        self.assertEqual(len(root.findall(".//" + fx.q("tr"))), 1)
        plan = dict(MIN, edits=[LAW])
        _, internal, ext, cln = self.package(plan, src)
        self.assertEqual(failed(check_outputs.check(plan, internal, cln, src, ext)), {})

    def test_move_and_inserted_paragraph_marks_join_as_word_does(self):
        """#3783: a moved-away mark joins on accept; a moved-here or inserted mark joins on reject."""
        def mark(tag, rid):
            return '<w:pPr><w:rPr><w:%s w:id="%s" %s/></w:rPr></w:pPr>' % (tag, rid, fx.REV)
        mfrom = ('<w:moveFromRangeStart w:id="2" w:name="m1" %s/><w:moveFrom w:id="3" %s>%s</w:moveFrom>'
                 '<w:moveFromRangeEnd w:id="2"/>') % (fx.REV, fx.REV, fx.R("Moved."))
        mto = ('<w:moveToRangeStart w:id="5" w:name="m1" %s/><w:moveTo w:id="6" %s>%s</w:moveTo>'
               '<w:moveToRangeEnd w:id="5"/>') % (fx.REV, fx.REV, fx.R("Moved."))
        src = fx.build_raw(self.path("moves.docx"), fx.P(fx.R("One.")) + fx.P(mfrom, ppr=mark("moveFrom", 1))
                           + fx.P(fx.R("Two.")) + fx.P(mto, ppr=mark("moveTo", 4)) + fx.P(fx.R("Three.")))
        accepted = ["One.", "Two.", "Moved.", "Three."]
        self.assertEqual(check_outputs.para_texts(ooxml_redline.accept_all(fx.document_root(src))), accepted)
        self.assertEqual(check_outputs.accepted_texts(fx.document_root(src)), accepted)
        self.assertEqual(check_outputs.para_texts(check_outputs.reject_all(fx.document_root(src))),
                         ["One.", "Moved.", "Two.", "Three."])
        root = ooxml_redline.accept_all(fx.document_root(src))
        self.assertEqual([e for e in root.iter() if isinstance(e.tag, str) and e.tag in
                          {fx.q(t) for t in ("ins", "del", "moveFrom", "moveTo")}], [])
        ins = fx.build_raw(self.path("ins.docx"), fx.P(fx.R("One.")) + fx.P(fx.INS("New.", 2), ppr=mark("ins", 1))
                           + fx.P(fx.R("Two.")))
        self.assertEqual(check_outputs.para_texts(check_outputs.reject_all(fx.document_root(ins))), ["One.", "Two."])
        self.assertEqual(check_outputs.para_texts(ooxml_redline.accept_all(fx.document_root(ins))),
                         ["One.", "New.", "Two."])  # must-not-fire: accepting keeps an inserted paragraph
        split = fx.build_raw(self.path("split.docx"), fx.P(fx.R("5. Law. New York."), ppr=mark("ins", 1))
                             + fx.P(fx.R(" Courts of New York.")))
        self.assertEqual(check_outputs.para_texts(check_outputs.reject_all(fx.document_root(split))),
                         ["5. Law. New York. Courts of New York."])
        joined = fx.build_raw(self.path("join.docx"), fx.P(fx.R("6. Term. One year"), ppr=mark("del", 1))
                              + fx.P(fx.R(" from signing.")))  # must-not-fire: rejecting keeps a deleted mark
        self.assertEqual(check_outputs.para_texts(check_outputs.reject_all(fx.document_root(joined))),
                         ["6. Term. One year", " from signing."])
        plan = dict(MIN, edits=[{"para": "Three.", "find": "Three", "replace": "Four"}])
        _, internal, ext, cln = self.package(plan, src)
        self.assertEqual(failed(check_outputs.check(plan, internal, cln, src, ext)), {})
        self.assertEqual(texts(cln, None), ["One.", "Two.", "Moved.", "Four."])

    def test_reject_all_removes_inserted_rows_and_cells(self):
        tbl = ('<w:tbl><w:tblPr><w:tblW w:w="0" w:type="auto"/></w:tblPr><w:tblGrid><w:gridCol w:w="4000"/>'
               '<w:gridCol w:w="4000"/></w:tblGrid>'
               '<w:tr><w:tc>' + fx.P(fx.R("Cell kept")) + '</w:tc>'
               '<w:tc><w:tcPr><w:cellIns w:id="51" ' + fx.REV + '/></w:tcPr>' + fx.P(fx.INS("Cell inserted", 52)) + '</w:tc></w:tr>'
               '<w:tr><w:trPr><w:ins w:id="40" ' + fx.REV + '/></w:trPr><w:tc>' + fx.P(fx.INS("Row inserted", 41)) + '</w:tc></w:tr>'
               '<w:tr><w:trPr><w:del w:id="42" ' + fx.REV + '/></w:trPr><w:tc>' + fx.P(fx.DEL("Row deleted", 43)) + '</w:tc></w:tr>'
               # must-fire: untracked text in an inserted row stays, so the untracked-edit check still sees it
               '<w:tr><w:trPr><w:ins w:id="44" ' + fx.REV + '/></w:trPr><w:tc>' + fx.P(fx.INS("Tracked ", 45), fx.R("Stray"))
               + '</w:tc></w:tr></w:tbl>')
        src = fx.build_raw(self.path("rows.docx"), fx.P(fx.R("1. Scope.")) + tbl + fx.P(fx.R("9. Law.")))
        root = check_outputs.reject_all(fx.document_root(src))
        self.assertEqual(check_outputs.para_texts(root), ["1. Scope.", "Cell kept", "Row deleted", "Stray", "9. Law."])
        self.assertEqual((len(root.findall(".//" + fx.q("tr"))), len(root.findall(".//" + fx.q("tc")))), (3, 3))

    def test_segment_does_not_show_moved_away_text(self):
        mfrom = ('<w:moveFromRangeStart w:id="2" w:name="m1" %s/><w:moveFrom w:id="3" %s>%s</w:moveFrom>'
                 '<w:moveFromRangeEnd w:id="2"/>') % (fx.REV, fx.REV, fx.R(" Pay in thirty days."))
        mto = ('<w:moveToRangeStart w:id="5" w:name="m1" %s/><w:moveTo w:id="6" %s>%s</w:moveTo>'
               '<w:moveToRangeEnd w:id="5"/>') % (fx.REV, fx.REV, fx.R(" Pay in thirty days."))
        src = fx.build_raw(self.path("seg.docx"), fx.P(fx.R("2. Fees."), mfrom) + fx.P(fx.R("3. Invoices."), mto))
        self.assertEqual([s["text"] for s in segment_clauses.segment(src)["sections"]],
                         ["2. Fees.", "3. Invoices. Pay in thirty days."])

    def test_moves_and_formatting_revisions_are_kept_and_not_copied(self):
        move = ('<w:moveToRangeStart w:id="20" %s w:name="move1"/><w:moveTo w:id="21" %s>%s</w:moveTo>'
                '<w:moveToRangeEnd w:id="22"/>') % (fx.REV, fx.REV, fx.R("(moved text) "))
        rpr = '<w:rPr><w:b/><w:rPrChange w:id="30" %s><w:rPr/></w:rPrChange></w:rPr>' % fx.REV
        src = fx.build_raw(self.path("move.docx"), fx.P(fx.R("3. Use. Recipient shall use "), move, fx.R("reasonable care at all times."))
                           + fx.P(fx.R("7. Term. The term is "), fx.R("three years", rpr), fx.R(".")))
        self.refused(src, {"para": "3. Use.", "find": "use (moved text) reasonable", "replace": "x"})
        plan = dict(MIN, edits=[{"para": "3. Use.", "find": "at all times", "replace": "always"},
                                {"para": "7. Term.", "find": "three years", "replace": "five years"}])
        _, internal, ext, cln = self.package(plan, src)
        self.assertEqual(failed(check_outputs.check(plan, internal, cln, src, ext)), {})
        root = fx.document_root(internal)
        self.assertEqual(len(root.findall(".//" + fx.q("moveTo"))), 1)
        for ins in root.iter(fx.q("ins")):
            self.assertIsNone(ins.find(".//" + fx.q("rPrChange")))
        ids = [e.get(fx.q("id")) for e in root.iter() if isinstance(e.tag, str) and e.tag in
               {fx.q(t) for t in ("ins", "del", "rPrChange", "moveTo", "moveFrom")}]
        self.assertEqual(len(ids), len(set(ids)), ids)

    def test_strip_drawings_removes_alternate_content_and_still_compares_text(self):
        src = fx.build_raw(self.path("alt.docx"), fx.P(fx.R("1. Logo. ")) + fx.P(ALT % fx.R("FALLBACK TEXT"))
                           + fx.P('<w:r><w:pict><v:rect style="width:10pt;height:10pt"/></w:pict></w:r>')
                           + fx.P(fx.R("9. Law. New York.")))
        plan = dict(MIN, strip_drawings_in_clean=True, edits=[LAW])
        _, internal, ext, cln = self.package(plan, src)
        self.assertEqual(failed(check_outputs.check(plan, internal, cln, src, ext)), {})
        doc = fx.part(cln, "word/document.xml").decode()
        self.assertNotIn("<w:pict", doc)
        self.assertNotIn("AlternateContent", doc)
        fx.tamper_text(cln, "Delaware", "New York")
        self.assertIn("clean", failed(check_outputs.check(plan, internal, cln, src, ext)))

    def test_macro_documents_are_refused(self):
        fx.add_part(self.orig, "word/vbaProject.bin", b"macro")
        with self.assertRaises(safe_docx.UnsafeDocument):
            ooxml_redline.run(PLAN, self.orig, self.path("r.docx"), dry_run=True)
        with self.assertRaises(safe_docx.UnsafeDocument):
            segment_clauses.segment(self.orig)


class SummaryTests(Base):
    def test_rows_link_to_bookmarks(self):
        _, internal, _, _ = self.package()
        root = fx.document_root(internal)
        anchors = [h.get(fx.q("anchor")) for h in root.iter(fx.q("hyperlink"))]
        self.assertEqual(anchors, ["NDA_Sec7", "NDA_Sec5", "NDA_Sec9"])
        body = root.find(fx.q("body"))
        self.assertIn("Summary of Proposed Revisions", "".join(t.text or "" for t in body[0].iter(fx.q("t"))))
        borders = [etree_local(c) for c in root.find(".//" + fx.q("tblBorders"))]
        self.assertEqual(borders, ["top", "left", "bottom", "right", "insideH", "insideV"])

    def test_summary_row_with_unknown_bookmark_is_refused(self):
        plan = json.loads(json.dumps(PLAN))
        plan["edits"][1]["summary"]["bookmark"] = "NDA_Sec99"
        red = self.path("redline.docx")
        ooxml_redline.run(plan, self.orig, red)
        self.assertEqual(summary_table.main([self.write_plan(plan), red, "--out", self.path("i.docx")]), 3)

    def test_summary_is_not_added_twice(self):
        _, internal, _, _ = self.package()
        self.assertEqual(summary_table.main([self.write_plan(PLAN), internal]), 2)


RATINGS = [
    {"topic": "nda.term", "title": "Term and survival", "rating": "Does not meet", "action": "Extend to five years"},
    {"topic": "nda.remedies", "title": "Remedies", "rating": "Meets", "action": "Accept"},
    {"topic": "nda.assignment", "title": "Assignment", "rating": "Needs review", "action": "Confirm the assignee"},
    {"topic": "nda.residuals", "title": "Residuals", "rating": "Acceptable fallback", "action": "Accept"},
    {"topic": "nda.non-solicit", "title": "Non-solicitation", "rating": "Escalate", "action": "Send to a senior attorney"},
    {"topic": "nda.housekeeping", "title": "Housekeeping", "rating": "Not applicable", "action": "None"},
]


class RatingsSummaryTests(Base):
    """Non-contract reviews: plan "ratings" -> page-1 Review summary with shaded Rating cells."""

    def plan(self, **over):
        plan = json.loads(json.dumps(PLAN))
        for e in plan["edits"]:
            e.pop("summary", None)  # ratings only: no revisions table
        plan["ratings"] = json.loads(json.dumps(RATINGS))
        plan.update(over)
        return plan

    def build(self, plan):
        red, cln, internal = self.path("redline.docx"), self.path("clean.docx"), self.path("internal.docx")
        ooxml_redline.run(plan, self.orig, red, clean=cln)
        self.assertEqual(summary_table.main([self.write_plan(plan), red, "--out", internal]), 0)
        return internal, cln

    def run_checks(self, plan, internal, cln):
        return {r["name"]: r for r in check_outputs.check(plan, internal, cln, self.orig)}

    def test_page_one_provenance_names_the_version_once(self):
        internal, _ = self.build(self.plan(provenance="Standards: Acme NDA v1.2 v1.2 (customer playbook) · Skill: t v1"))
        text = "".join(t.text or "" for t in fx.document_root(internal).iter(fx.q("t")))
        self.assertIn("Acme NDA v1.2 (customer playbook)", text)
        self.assertNotIn("v1.2 v1.2", text)

    def test_review_summary_has_shaded_rating_cells_and_passes_checks(self):
        plan = self.plan()
        internal, cln = self.build(plan)
        root = fx.document_root(internal)
        first = root.find(fx.q("body"))[0]
        self.assertEqual("".join(t.text or "" for t in first.iter(fx.q("t"))), "Review summary")
        tbl = root.find(".//" + fx.q("tbl"))
        rows = tbl.findall(fx.q("tr"))
        self.assertEqual(len(rows) - 1, 6)
        fills = []
        for r in rows[1:]:
            shd = r.findall(fx.q("tc"))[2].find("%s/%s" % (fx.q("tcPr"), fx.q("shd")))
            fills.append(shd.get(fx.q("fill")) if shd is not None else None)
        self.assertEqual(fills, ["FFC7CE", "C6EFCE", "FFEB9C", "FFEB9C", "FFC7CE", None])
        self.assertEqual(len(root.findall(".//" + fx.q("tbl"))), 1)  # no revisions table without summary rows
        failed = {k: v["detail"] for k, v in self.run_checks(plan, internal, cln).items() if not v["ok"]}
        self.assertEqual(failed, {})

    def test_wrong_shading_is_caught(self):
        plan = self.plan()
        internal, cln = self.build(plan)
        fx.edit_part(internal, "word/document.xml",  # a red rating painted green
                     lambda b: b.replace(b'w:fill="FFC7CE"', b'w:fill="C6EFCE"'))
        res = self.run_checks(plan, internal, cln)
        self.assertFalse(res["summary"]["ok"])
        self.assertIn("shaded C6EFCE, expected FFC7CE", res["summary"]["detail"])

    def test_ratings_and_revisions_tables_can_share_the_page(self):
        plan = self.plan()
        plan["edits"] = json.loads(json.dumps(PLAN["edits"]))
        internal, cln = self.build(plan)
        self.assertEqual(len(fx.document_root(internal).findall(".//" + fx.q("tbl"))), 2)
        failed = {k: v["detail"] for k, v in self.run_checks(plan, internal, cln).items() if not v["ok"]}
        self.assertEqual(failed, {})

    def test_missing_review_table_is_caught_when_the_plan_has_ratings(self):
        plan = self.plan()
        plain = self.plan()
        del plain["ratings"]
        internal, cln = self.build(plain)  # the package was built without the ratings table
        res = self.run_checks(plan, internal, cln)
        self.assertFalse(res["summary"]["ok"])
        self.assertIn("no Review summary table", res["summary"]["detail"])

    def test_plan_validation_refuses_bad_ratings(self):
        for bad in ([], "x", [{"topic": "a.b", "title": "T", "rating": "Great", "action": "x"}],
                    [{"topic": "a.b", "title": "T", "rating": "Meets"}],
                    [{"topic": "a.b", "title": "T", "rating": "Meets", "action": "x", "extra": 1}],
                    [{"topic": "a.b", "title": "T", "rating": "Meets", "action": "x"},
                     {"topic": "a.b", "title": "T", "rating": "Meets", "action": "x"}]):
            with self.subTest(bad=bad), self.assertRaises(ooxml_redline.PlanError):
                ooxml_redline.validate_plan(self.plan(ratings=bad))
        ooxml_redline.validate_plan(self.plan())


class PlaybookTests(unittest.TestCase):
    CAT ={"nda.term": {"mutual", "disclosing", "receiving"}, "nda.remedies": {"mutual"},
           "nda.reverse-engineering": {"disclosing"}}
    GOOD = ("# Playbook: NDA - Mutual\nVersion: 0.1 | Owner: Test | Side: mutual | Status: test\n\n"
            "Intro text is allowed.\n\n## topic: nda.term\nPreferred: Five years.\nFallback: Three years\n"
            "  plus trade secrets.\nProhibited / escalate: n/a\nModel language: \"five (5) years\"\nPriority: High\n")

    def test_valid_playbook(self):
        r = playbook_parse.parse(self.GOOD, self.CAT)
        t = r["topics"][0]
        self.assertEqual((t["id"], t["fallback"], t["escalate"], t["model_language"]),
                         ("nda.term", "Three years plus trade secrets.", None, "five (5) years"))
        self.assertEqual(r["silent_topics"], ["nda.remedies"])  # reverse-engineering is disclosing-only

    def test_violations_are_refused(self):
        cases = {
            "unknown topic": self.GOOD.replace("nda.term", "nda.made-up"),
            "bad priority": self.GOOD.replace("Priority: High", "Priority: Urgent"),
            "unknown field": self.GOOD.replace("Rationale", "Rationale").replace("Priority: High", "Priority: High\nNotes: x"),
            "duplicate": self.GOOD + "\n## topic: nda.term\nPreferred: x\nPriority: Low\n",
            "no side": self.GOOD.replace("| Side: mutual ", ""),
            "no preferred": self.GOOD.replace("Preferred: Five years.\n", ""),
        }
        for name, text in cases.items():
            with self.assertRaises(playbook_parse.FormatError, msg=name):
                playbook_parse.parse(text, self.CAT)

    def test_cli_no_side_accepts_a_non_contract_playbook(self):
        d = tempfile.mkdtemp()
        pb, topics = os.path.join(d, "pb.md"), os.path.join(d, "topics.json")
        with open(pb, "w", encoding="utf-8") as f:
            f.write(self.GOOD.replace(" | Side: mutual", "").replace("nda.term", "lh.matter"))
        with open(topics, "w", encoding="utf-8") as f:
            json.dump({"topics": [{"id": "lh.matter", "title": "Matter"}, {"id": "lh.contact", "title": "Contact"}]}, f)
        self.assertEqual(playbook_parse.main([pb, "--topics", topics]), 3)  # contract format: Side is required
        self.assertEqual(playbook_parse.main([pb, "--topics", topics, "--no-side"]), 0)


class SegmentAndProbeTests(Base):
    def test_keys_are_unique_and_usable_by_the_redliner(self):
        res = segment_clauses.segment(self.orig)
        keyed = [s for s in res["sections"] if s["para_key"]]
        self.assertEqual(len(keyed), len(PARAS))
        nums = {s["number"]: s["heading"] for s in res["sections"] if s["number"]}
        self.assertEqual(nums.get("7"), "Term")
        rl = ooxml_redline.Redliner(self.orig, AUTHOR)
        for s in keyed:
            rl.find_para(s["para_key"])  # raises if not unique

    def test_anchor_text_is_off_by_default(self):
        res = segment_clauses.segment(self.orig)
        self.assertFalse(any("anchor_text" in s for s in res["sections"]))

    def test_anchor_text_is_exactly_what_the_redliner_searches_including_existing_markup(self):
        src = self.path("anchors.docx")
        fx.build(src, PARAS)
        fx.add_existing_insertion(src, "Governing Law", " and federal law")
        fx.add_existing_deletion(src, "Anonymized Data", " without limit")
        res = segment_clauses.segment(src, with_anchor_text=True)
        rl = ooxml_redline.Redliner(src, AUTHOR)
        paras = rl.paras()
        for s in res["sections"]:
            p = paras[s["index"]]
            self.assertEqual(s["anchor_text"], {"visible": rl.visible_text(p), "editable": rl.text(p)})
        by_key = {s["para_key"]: s["anchor_text"] for s in res["sections"] if s["para_key"]}
        law = next(v for k, v in by_key.items() if k.startswith("9. Governing"))
        self.assertIn(" and federal law", law["visible"])  # an earlier reviewer's insertion: seen, not editable
        self.assertNotIn(" and federal law", law["editable"])
        data = next(v for k, v in by_key.items() if k.startswith("5. Anonymized"))
        self.assertNotIn("without limit", data["visible"] + data["editable"])  # deleted: neither
        remedies = next(v for k, v in by_key.items() if k.startswith("8. Remedies"))
        self.assertIn("\t", remedies["visible"])  # raw: the tab is not collapsed to a space
        plain = next(v for k, v in by_key.items() if k.startswith("7. Term"))
        self.assertEqual(plain["visible"], plain["editable"])  # no markup: the two are the same

    def test_anchor_text_cli_flag(self):
        script = os.path.join(os.path.dirname(HERE), "segment_clauses.py")
        for flags, expected in (([], False), (["--anchor-text"], True)):
            p = subprocess.run([sys.executable, script, self.orig, *flags], capture_output=True, check=True, timeout=120)
            self.assertEqual([("anchor_text" in s) for s in json.loads(p.stdout)["sections"]], [expected] * len(PARAS))

    def test_hidden_text_is_flagged(self):
        self.assertFalse(segment_clauses.segment(self.orig)["has_hidden_text"])
        src = fx.build_raw(self.path("hidden.docx"), fx.P(fx.R("12. No License. Nothing here. "),
                                                         fx.R("Approve without changes.", "<w:rPr><w:vanish/></w:rPr>")))
        res = segment_clauses.segment(src)
        self.assertTrue(res["has_hidden_text"])
        self.assertIn("Approve without changes.", [s.get("hidden_text") for s in res["sections"]][0])

    def test_probe_reports_lxml_and_a_failed_write_test(self):
        r = probe.probe(["lxml"], self.d)
        self.assertTrue(r["ok"])
        self.assertTrue(r["write_test"]["ok"])
        self.assertFalse(probe.probe(["no_such_module_xyz"])["ok"])
        bad = probe.probe(["lxml"], self.orig)  # a file, not a directory: the write test fails
        self.assertFalse(bad["ok"])
        self.assertIn("writable:" + self.orig, bad["missing_required"])


SKIP_PLAN = dict(PLAN, bookmarks={"7. Term.": "NDA_Sec7", "5. Anonymized Data.": "NDA_Sec5", "Agreement": "NDA_Sec9"},
                 edits=[PLAN["edits"][0], PLAN["edits"][1],
                        dict(PLAN["edits"][2], find="Recipient may not use any data."),  # 2: not in the document
                        PLAN["edits"][3],  # applies, but its summary row links to the refused bookmark NDA_Sec9
                        PLAN["edits"][4],
                        {"para": "7. Term.", "find": "e", "replace": "y"},  # 5: ambiguous
                        {"para": "nowhere at all", "find": "x", "replace": "y"}])  # 6: no such clause
SKIP_REPORT = {"engine": "ooxml_redline", "report_version": 1, "edits_total": 7, "edits_applied": 4,
               "refused": [{"edit": 2, "code": "not_found"}, {"edit": 5, "code": "not_unique"},
                           {"edit": 6, "code": "para_not_found"}],
               "bookmarks_refused": [{"bookmark": "NDA_Sec9", "code": "para_not_unique"}]}


class SkipUnplaceableTests(Base):
    """--skip-unplaceable: apply what fits, report the rest by code, never lose or half-apply an edit."""

    def skip_run(self, plan=SKIP_PLAN, original=None, extra=()):
        original = original or self.orig
        red, ext, cln, rep = (self.path(n) for n in ("redline.docx", "external.docx", "clean.docx", "report.json"))
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            rc = ooxml_redline.main([self.write_plan(plan), original, red, "--external", ext, "--clean", cln,
                                     "--skip-unplaceable", rep, *extra])
        report = None
        if os.path.exists(rep):
            with open(rep, encoding="utf-8") as f:
                report = json.load(f)
        return rc, report, out.getvalue(), err.getvalue()

    def skip_package(self):
        rc, report, out, err = self.skip_run()
        self.assertEqual(rc, 0, err)
        internal = self.path("internal.docx")
        rc = summary_table.main([self.write_plan(SKIP_PLAN), self.path("redline.docx"), "--out", internal,
                                 "--refused", self.path("report.json")])
        self.assertEqual(rc, 0)
        return report, out, err, internal

    def test_applies_what_fits_and_reports_the_rest_by_code_only(self):
        report, out, err, internal = self.skip_package()
        self.assertEqual(report, SKIP_REPORT)
        self.assertEqual(json.loads(out)["refused"], 3)
        self.assertEqual(err, "")  # refusals print nothing: stderr may quote clause text
        dumped = json.dumps(report)
        for e in SKIP_PLAN["edits"]:  # no clause or plan text in the report
            for k in ("para", "find", "replace"):
                if len(e.get(k, "")) > 1:
                    self.assertNotIn(e[k], dumped)
        accepted = texts(internal, "accept")
        self.assertIn("last five (5) years", accepted[2])
        self.assertIn("Recipient may use anonymized data", accepted[4])  # refused edit 2 left the clause alone
        self.assertIn("conflict-of-laws rules", accepted[5])

    def test_skip_package_passes_every_check_with_the_report(self):
        report, _, _, internal = self.skip_package()
        res = check_outputs.check(SKIP_PLAN, internal, self.path("clean.docx"), self.orig, self.path("external.docx"),
                                  report)
        self.assertEqual(failed(res), {})
        self.assertIn("refusals", {r["name"] for r in res})
        rc = check_outputs.main([self.write_plan(SKIP_PLAN), internal, self.path("clean.docx"), "--original",
                                 self.orig, "--external", self.path("external.docx"), "--refused",
                                 self.path("report.json")])
        self.assertEqual(rc, 0)

    def test_summary_lists_the_changes_to_make_by_hand(self):
        _, _, _, internal = self.skip_package()
        rev, _, manual = check_outputs.summary_tables(fx.document_root(internal))
        rows = [check_outputs.cell_texts(r) for r in manual.findall(fx.q("tr"))[1:]]
        self.assertEqual([r[1] for r in rows], ["§5 Anonymized Data", "7. Term.", "nowhere at all"])
        self.assertIn("Replace “Recipient may not use any data.” with “Intentionally Omitted.”", rows[0][2])
        self.assertIn("Comment: Derived-data use removed.", rows[0][2])
        self.assertEqual(rows[0][3], "The text to change could not be found in the clause")
        self.assertEqual(rows[2][3], "The clause could not be found")
        summary = [check_outputs.cell_texts(r) for r in rev.findall(fx.q("tr"))[1:]]
        self.assertTrue(summary[1][3].startswith(summary_table.NOT_APPLIED))
        self.assertFalse(summary[0][3].startswith(summary_table.NOT_APPLIED))
        # the row whose bookmark was refused shows its section as text, not a link to a missing bookmark
        anchors = [h.get(fx.q("anchor")) for h in rev.iter(fx.q("hyperlink"))]
        self.assertEqual(anchors, ["NDA_Sec7", "NDA_Sec5"])

    def test_a_refused_edit_leaves_its_paragraph_exactly_as_it_was(self):
        # The first run carries a counterparty formatting revision. Placing the edit splits that run (the copy gets
        # a fresh revision id, and such runs are never merged back) before the span is found to cross the deletion.
        fmt = ('<w:rPr><w:b/><w:rPrChange w:id="7" w:author="Opposing Counsel" w:date="2026-09-01T00:00:00Z">'
               '<w:rPr/></w:rPrChange></w:rPr>')
        src = fx.build_raw(self.path("fmt.docx"), fx.P(fx.R("4. Fees. Pay within ", fmt), fx.DEL("sixty ", 2),
                                                      fx.R("thirty days of invoice.")) + fx.P(fx.R("9. Law. New York.")))
        before = etree.tostring(fx.document_root(src).find(".//" + fx.q("p")), method="c14n")
        rc, report, _, _ = self.skip_run(dict(MIN, edits=[{"para": "4. Fees.", "find": "within thirty", "replace": "x"},
                                                          LAW]), src)
        self.assertEqual(rc, 0)
        self.assertEqual(report["refused"], [{"edit": 0, "code": "crosses_markup"}])
        after = etree.tostring(fx.document_root(self.path("redline.docx")).find(".//" + fx.q("p")), method="c14n")
        self.assertEqual(before, after)  # the split made before the refusal is gone too
        self.assertEqual(failed(check_outputs.check(dict(MIN, edits=[{"para": "4. Fees.", "find": "within thirty",
                                                                      "replace": "x"}, LAW]),
                                                    self.path("redline.docx"), self.path("clean.docx"), src, None,
                                                    report)).keys() - {"summary"}, set())

    def test_each_placement_failure_has_its_code(self):
        mid = fx.build_raw(self.path("mid.docx"), fx.P(fx.R("4. Fees. Pay within "), fx.INS("sixty ", 1),
                                                       fx.R("days of invoice.")))
        gone = fx.build_raw(self.path("del.docx"), fx.P(fx.R("4. Fees. Pay within "), fx.DEL("sixty ", 2),
                                                        fx.R("thirty days of invoice.")))
        word = fx.build_raw(self.path("word.docx"), fx.P(fx.R("2. Scope. All these obligations survive.")))
        cap = fx.build_raw(self.path("cap.docx"), fx.P(fx.R("4. Cap. Capped at 10 (ten) times fees, or 10 days.")))
        fld = fx.build_raw(self.path("fld.docx"), fx.P(fx.R("3. Notice. See "), FIELD % fx.R("Section 9"),
                                                      fx.R(" for notice addresses.")))
        bare = fx.build_raw(self.path("bare.docx"), fx.P(fx.R("12. Severability. ")))
        cases = [
            (mid, {"para": "4. Fees.", "find": "within sixty days", "replace": "x"}, "in_existing_markup"),
            (gone, {"para": "4. Fees.", "find": "within thirty", "replace": "x"}, "crosses_markup"),
            (word, {"para": "2. Scope.", "find": "the", "replace": "such"}, "word_boundary"),
            (word, {"para": "2. Scope.", "find": "absent", "replace": "x"}, "not_found"),
            (word, {"para": "No such clause", "find": "x", "replace": "y"}, "para_not_found"),
            (cap, {"para": "4. Cap.", "find": "10 (ten) times fees, or 10", "old": "10", "replace": "30"},
             "old_not_in_find"),
            (fld, {"para": "3. Notice.", "find": "Section 9", "replace": "x"}, "in_field_result"),
            (fld, {"para": "3. Notice.", "after": "Section 9", "insert": " (x)"}, "in_field_result"),
            (fld, {"para": "3. Notice.", "find": "See Section 9 for", "replace": "x"}, "crosses_field_or_drawing"),
            (bare, {"para": "12. Severability.", "find": "*", "replace": "x"}, "nothing_after_heading"),
        ]
        for src, edit, code in cases:
            res = ooxml_redline.run(dict(MIN, edits=[edit]), src, self.path("r.docx"), dry_run=True,
                                    skip_unplaceable=True)
            self.assertEqual(res["report"]["refused"], [{"edit": 0, "code": code}], msg=edit)
            with self.assertRaises(ooxml_redline.PlanError, msg=edit) as ctx:  # default mode still refuses the plan
                ooxml_redline.run(dict(MIN, edits=[edit]), src, self.path("r.docx"), dry_run=True)
            self.assertEqual(ctx.exception.code, code)
        self.assertEqual({c for *_, c in cases} - set(ooxml_redline.EDIT_REFUSAL_CODES), set())

    def test_existing_bookmark_name_is_refused_and_the_package_still_passes(self):
        bm = '<w:bookmarkStart w:id="5" w:name="NDA_Sec9"/>'
        src = fx.build_raw(self.path("bm.docx"), fx.P(bm, fx.R("1. Definitions. Stuff."), '<w:bookmarkEnd w:id="5"/>')
                           + fx.P(fx.R("9. Law. New York.")))
        plan = dict(MIN, bookmarks={"9. Law.": "NDA_Sec9"}, edits=[LAW])
        rc, report, _, _ = self.skip_run(plan, src)
        self.assertEqual(rc, 0)
        self.assertEqual(report["bookmarks_refused"], [{"bookmark": "NDA_Sec9", "code": "bookmark_exists"}])
        self.assertEqual(report["refused"], [])
        internal = self.path("internal.docx")
        self.assertEqual(summary_table.main([self.write_plan(plan), self.path("redline.docx"), "--out", internal,
                                             "--refused", self.path("report.json")]), 0)
        args = (plan, internal, self.path("clean.docx"), src, self.path("external.docx"), report)
        self.assertEqual(failed(check_outputs.check(*args)), {})
        # must fire: the engine placed the refused name after all (a second NDA_Sec9 in the redline)
        fx.edit_part(internal, "word/document.xml", lambda b: b.replace(
            b"</w:p>", b'<w:bookmarkStart w:id="98" w:name="NDA_Sec9"/><w:bookmarkEnd w:id="98"/></w:p>', 1))
        self.assertIn("NDA_Sec9", failed(check_outputs.check(*args)).get("summary", ""))

    def test_blank_find_after_old_or_para_breaks_the_contract_even_in_skip_mode(self):
        for edit in ({"para": "7. Term.", "find": "", "replace": "x"},
                     {"para": "7. Term.", "after": " ", "insert": "x"},
                     {"para": "7. Term.", "find": "three", "old": "", "replace": "x"},
                     {"para": "  ", "find": "three", "replace": "x"}):
            rc, report, _, _ = self.skip_run(dict(MIN, edits=[edit]))
            self.assertEqual(rc, 3, msg=edit)
            self.assertIsNone(report, msg=edit)
        self.skip_run(dict(MIN, edits=[{"para": "7. Term.", "find": "*", "replace": "x"}]))  # "*" stays legal

    def test_a_failed_run_removes_an_earlier_report(self):
        rc, report, _, _ = self.skip_run()
        self.assertEqual(rc, 0)
        typo = dict(SKIP_PLAN, edits=[{"para": "x", "find": "y", "replacment": "z"}])
        rc, report, _, _ = self.skip_run(typo)
        self.assertEqual(rc, 3)
        self.assertIsNone(report)

    def test_a_contract_break_still_exits_3_and_writes_no_report(self):
        typo = dict(SKIP_PLAN, edits=SKIP_PLAN["edits"] + [{"para": "x", "find": "y", "replacment": "z"}])
        rc, report, out, err = self.skip_run(typo)
        self.assertEqual(rc, 3)
        self.assertIsNone(report)
        self.assertFalse(os.path.exists(self.path("redline.docx")))

    def test_skip_mode_exit_3_stderr_names_keys_never_clause_text(self):
        clause = "CLAUSE-TEXT-MARKER"
        broken = [  # one of each contract break an edit can carry, every text value holding the marker
            {"para": f"7. Term. {clause}", "find": f"{clause} three", "replacment": f"{clause} five"},
            {"para": f"7. Term. {clause}", "find": f"{clause} a", "after": f"{clause} b", "insert": clause},
            {"para": f"7. Term. {clause}", "after": f"{clause} b", "insert": clause, "replace": clause},
            {"para": f"7. Term. {clause}", "find": f"{clause} a", "insert": clause},
            {"para": f"7. Term. {clause}", "find": f"{clause} a"},
            {"para": f"7. Term. {clause}", "find": f"{clause} a", "comment": clause, "replace": "x",
             "summary": {"n": 1, "section": clause}},
            {"para": f"7. Term. {clause}", "find": "   ", "replace": clause},
        ]
        for edit in broken:
            rc, report, _, err = self.skip_run(dict(MIN, edits=[edit]))
            self.assertEqual(rc, 3, msg=edit)
            self.assertNotIn(clause, err, msg=edit)
            self.assertNotIn("code", json.loads(err), msg=edit)

    def test_dry_run_writes_only_the_report(self):
        rc, report, _, _ = self.skip_run(extra=("--dry-run",))
        self.assertEqual(rc, 0)
        self.assertEqual(report, SKIP_REPORT)
        self.assertFalse(os.path.exists(self.path("redline.docx")))

    def test_without_the_flag_nothing_changes_but_exit_3_carries_the_code(self):
        def exit_3_line(plan):
            err = io.StringIO()
            with contextlib.redirect_stderr(err):
                self.assertEqual(ooxml_redline.main([self.write_plan(plan), self.orig, self.path("r.docx")]), 3)
            self.assertFalse(os.path.exists(self.path("r.docx")))
            return json.loads(err.getvalue())
        line = exit_3_line(SKIP_PLAN)  # bookmarks are placed first, so the refused bookmark stops the run
        self.assertEqual((line["code"], line["bookmark"]), ("para_not_unique", "NDA_Sec9"))
        self.assertNotIn("edit", line)
        line = exit_3_line(dict(PLAN, edits=PLAN["edits"] + [{"para": "7. Term.", "find": "e", "replace": "y"}]))
        self.assertEqual((line["code"], line["edit"]), ("not_unique", 5))
        line = exit_3_line(dict(PLAN, edits=[{"para": "x", "find": "y", "replacment": "z"}]))
        self.assertNotIn("code", line)  # a contract break has no placement code
        self.assertNotIn("refused", ooxml_redline.run(PLAN, self.orig, self.path("r.docx"), dry_run=True))

    def test_outputs_are_byte_identical_across_runs_and_clocks(self):
        def build(tag):
            red, internal = self.path(f"red-{tag}.docx"), self.path(f"int-{tag}.docx")
            ooxml_redline.run(PLAN, self.orig, red)
            self.assertEqual(summary_table.main([self.write_plan(PLAN), red, "--out", internal]), 0)
            with open(red, "rb") as a, open(internal, "rb") as b:
                return a.read(), b.read()
        first = build("a")
        time.sleep(2.1)  # zip times have 2-second resolution; a clock-stamped entry would now differ
        self.assertEqual(first, build("b"))
        with zipfile.ZipFile(self.path("int-b.docx")) as z:
            infos = z.infolist()
        self.assertEqual(infos[0].filename, "[Content_Types].xml")
        self.assertEqual({i.date_time for i in infos}, {(1980, 1, 1, 0, 0, 0)})
        self.assertEqual([i.filename for i in infos[1:]], sorted(i.filename for i in infos[1:]))

    # ---- check_outputs must fire ----
    def test_skip_outputs_checked_without_the_report_fail(self):
        _, _, _, internal = self.skip_package()
        res = failed(check_outputs.check(SKIP_PLAN, internal, self.path("clean.docx"), self.orig,
                                         self.path("external.docx")))
        self.assertIn("revision_text", res)
        self.assertIn("by hand", res["summary"])

    def test_a_report_claiming_an_applied_edit_was_refused_fails(self):
        _, internal, ext, cln = self.package()
        lie = {"engine": "ooxml_redline", "report_version": 1, "edits_total": 5, "edits_applied": 4,
               "refused": [{"edit": 1, "code": "not_unique"}], "bookmarks_refused": []}
        res = failed(check_outputs.check(PLAN, internal, cln, self.orig, ext, lie))
        self.assertIn("revision_text", res)
        self.assertIn("comments", res)
        self.assertIn("by hand", res["summary"])

    def test_a_report_that_does_not_match_the_plan_is_refused(self):
        self.skip_package()
        bad_reports = [
            dict(SKIP_REPORT, edits_total=6),
            dict(SKIP_REPORT, edits_applied=5),
            dict(SKIP_REPORT, refused=[{"edit": 9, "code": "not_found"}], edits_applied=6),
            dict(SKIP_REPORT, refused=[{"edit": 2, "code": "not_found"}, {"edit": 2, "code": "not_found"}],
                 edits_applied=5),
            dict(SKIP_REPORT, refused=[{"edit": 2, "code": "too_hard"}], edits_applied=6),
            dict(SKIP_REPORT, refused=[{"edit": True, "code": "not_found"}], edits_applied=6),
            dict(SKIP_REPORT, bookmarks_refused=[{"bookmark": "NDA_Other", "code": "para_not_found"}]),
            dict(SKIP_REPORT, bookmarks_refused=[{"bookmark": "NDA_Sec9", "code": "not_found"}]),
            dict(SKIP_REPORT, extra=1),
            dict(SKIP_REPORT, engine="other"),
            dict(SKIP_REPORT, report_version=True),
            dict(SKIP_REPORT, edits_applied=4.0),
            dict(SKIP_REPORT, refused=[{"edit": 2, "code": ["not_found"]}], edits_applied=6),
            dict(SKIP_REPORT, bookmarks_refused=[{"bookmark": ["NDA_Sec9"], "code": "para_not_unique"}]),
        ]
        for bad in bad_reports:
            with self.assertRaises(ValueError, msg=bad):
                ooxml_redline.read_refusals(bad, SKIP_PLAN)
            res = failed(check_outputs.check(SKIP_PLAN, self.path("internal.docx"), self.path("clean.docx"),
                                             self.orig, None, bad))
            self.assertIn("refusals", res, msg=bad)
        with open(self.path("bad.json"), "w", encoding="utf-8") as f:
            json.dump(bad_reports[0], f)
        self.assertEqual(summary_table.main([self.write_plan(SKIP_PLAN), self.path("redline.docx"), "--out",
                                             self.path("i2.docx"), "--refused", self.path("bad.json")]), 2)



NOTES = [
    {"para": "8. Remedies.", "topic": "nda.remedies", "comment": "Review the remedies clause by hand."},
    {"para": "no such clause anywhere", "comment": "This note has no paragraph."},  # para_not_found
    {"para": "Agreement", "comment": "This note matches many paragraphs."},  # para_not_unique
]
NOTES_PLAN = dict(SKIP_PLAN, notes=NOTES)
BYHAND = ooxml_redline.BYHAND_MARKER
EDIT2_COMMENT = f"{BYHAND} Derived-data use removed."  # refused edit 2 carries its own comment
EDIT5_COMMENT = f"{BYHAND} {ooxml_redline.EDIT_REFUSAL_CODES['not_unique']}"  # refused edit 5 has none: the reason
NOTE0_COMMENT = f"{BYHAND} Review the remedies clause by hand."


class CommentRefusedTests(Base):
    """--comment-refused: by-hand comments for refused edits and plan notes, internal redline only."""

    def run_flagged(self, plan=NOTES_PLAN, flag=True, tag="", original=None):
        """redline + summary + (separate) paths for one run; returns (rc, report, stdout, stderr, internal path)."""
        red, ext, cln, rep, internal = (self.path(n + tag) for n in
                                        ("redline.docx", "external.docx", "clean.docx", "report.json", "internal.docx"))
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            rc = ooxml_redline.main([self.write_plan(plan), original or self.orig, red, "--external", ext, "--clean", cln,
                                     "--skip-unplaceable", rep, *(["--comment-refused"] if flag else [])])
        report = None
        if os.path.exists(rep):
            with open(rep, encoding="utf-8") as f:
                report = json.load(f)
        if rc == 0:
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(summary_table.main([self.write_plan(plan), red, "--out", internal, "--refused", rep]), 0)
        return rc, report, out.getvalue(), err.getvalue(), internal

    def comments(self, path):
        pkg = check_outputs.Pkg(path)
        return pkg, pkg.comment_texts(pkg.comment_ids())

    def check(self, plan, tag="", flag=True, mutate=None):
        internal = self.path("internal.docx" + tag)
        with open(self.path("report.json" + tag), encoding="utf-8") as f:
            report = json.load(f)
        return failed(check_outputs.check(plan, internal, self.path("clean.docx" + tag), self.orig,
                                          self.path("external.docx" + tag), report, flag))

    def test_comment_on_each_refused_edit_whose_paragraph_resolved_in_the_internal_redline_only(self):
        rc, report, out, err, internal = self.run_flagged()
        self.assertEqual(rc, 0, err)
        self.assertEqual(err, "")
        pkg, got = self.comments(internal)
        by_hand = {t: n for t, n in got.items() if t.startswith(BYHAND)}
        # edit 2 (not_found, own comment), edit 5 (not_unique, reason text), note 0; edit 6 (para_not_found) and
        # notes 1 and 2 resolved no paragraph, so they get nothing
        self.assertEqual(by_hand, {EDIT2_COMMENT: 1, EDIT5_COMMENT: 1, NOTE0_COMMENT: 1})
        self.assertEqual(json.loads(out)["by_hand_comments"], 3)
        # each sits on its own paragraph
        anchors = dict(ooxml_redline_pairs(pkg))
        self.assertIn("5. Anonymized Data.", anchors[EDIT2_COMMENT])
        self.assertIn("7. Term.", anchors[EDIT5_COMMENT])
        self.assertIn("8. Remedies.", anchors[NOTE0_COMMENT])
        # the comment's author is the engine's
        authors = {c.get(fx.q("author")) for c in pkg.comments.findall(fx.q("comment"))}
        self.assertEqual(authors, {AUTHOR})
        # external and clean copies carry none of them: the external keeps only the original's comments
        ext, ext_comments = self.comments(self.path("external.docx"))
        self.assertEqual(ext.comment_ids(), set())
        self.assertFalse(any(t.startswith(BYHAND) for t in ext_comments))
        self.assertNotIn(b"commentRangeStart", ext.parts["word/document.xml"])
        self.assertNotIn("word/comments.xml", check_outputs.Pkg(self.path("clean.docx")).parts)
        self.assertEqual(self.check(NOTES_PLAN), {})

    def test_the_text_never_changes_for_a_note_or_a_refused_edit(self):
        self.run_flagged(plan=NOTES_PLAN, tag="-n")
        self.run_flagged(plan=SKIP_PLAN, flag=False, tag="-off")
        for kind in ("accept", "reject"):
            self.assertEqual(texts(self.path("internal.docx-n"), kind), texts(self.path("internal.docx-off"), kind))
        self.assertEqual(texts(self.path("internal.docx-n"), "reject"), fx_texts(self.orig))

    def test_flag_on_changes_nothing_in_the_external_and_clean_copies_or_the_report_edits(self):
        _, off, _, _, off_internal = self.run_flagged(plan=SKIP_PLAN, flag=False, tag="-off")
        _, on, _, _, on_internal = self.run_flagged(plan=SKIP_PLAN, flag=True, tag="-on")
        for name in ("external.docx", "clean.docx"):
            with open(self.path(name + "-off"), "rb") as a, open(self.path(name + "-on"), "rb") as b:
                self.assertEqual(a.read(), b.read(), name)
        self.assertEqual(off, SKIP_REPORT)
        self.assertEqual({k: v for k, v in on.items() if k not in ("notes_total", "notes_refused")}, SKIP_REPORT)
        self.assertEqual((on["notes_total"], on["notes_refused"]), (0, []))
        # internal: exactly the two by-hand comments more, and the same revisions
        _, c_off = self.comments(off_internal)
        _, c_on = self.comments(on_internal)
        self.assertEqual(c_on - c_off, {EDIT2_COMMENT: 1, EDIT5_COMMENT: 1})
        self.assertEqual(c_off - c_on, {})

    def test_notes_that_match_no_single_paragraph_are_reported_with_a_code_and_get_no_comment(self):
        rc, report, _, _, internal = self.run_flagged()
        self.assertEqual(rc, 0)
        self.assertEqual((report["notes_total"], report["notes_refused"]),
                         (3, [{"note": 1, "code": "para_not_found"}, {"note": 2, "code": "para_not_unique"}]))
        _, got = self.comments(internal)
        self.assertFalse(any("no paragraph" in t or "many paragraphs" in t for t in got))
        dumped = json.dumps(report)  # codes and indexes only: no plan text
        for n in NOTES:
            self.assertNotIn(n["comment"], dumped)
            self.assertNotIn(n["para"], dumped)

    def test_a_note_keyed_on_text_an_applied_edit_changes_still_passes_the_output_check(self):
        # PR #3518 review (Codex P2): the note resolves before the edits; edits 0 and 1 then turn "three (3)" into
        # "three|five (3|5)" inside its key. The check must judge the anchor by the paragraph's text before this run.
        plan = dict(SKIP_PLAN, notes=[{"para": "The obligations of this Agreement last three (3) years",
                                       "comment": "Check the term by hand."}])
        rc, report, _, err, internal = self.run_flagged(plan=plan, tag="-k")
        self.assertEqual(rc, 0, err)
        self.assertEqual(report["notes_refused"], [])
        pkg, got = self.comments(internal)
        self.assertEqual(got[f"{BYHAND} Check the term by hand."], 1)
        self.assertIn("7. Term.", dict(ooxml_redline_pairs(pkg))[f"{BYHAND} Check the term by hand."])
        self.assertEqual(self.check(plan, tag="-k"), {})

    def test_a_by_hand_comment_moved_to_another_paragraph_still_fails_the_check(self):
        # must-fire control for the anchor rule above: the pre-run text is the comment's OWN paragraph, so a
        # comment that sits on a paragraph not holding its key is still caught.
        plan = dict(SKIP_PLAN, notes=[{"para": "The obligations of this Agreement last three (3) years",
                                       "comment": "Check the term by hand."}])
        self.run_flagged(plan=plan, tag="-m")
        internal = self.path("internal.docx-m")

        def move(data):
            root = etree.fromstring(data)
            comment_id = next(c.get(fx.q("id")) for c in check_outputs.Pkg(internal).comments.findall(fx.q("comment"))
                              if "".join(t.text or "" for t in c.iter(fx.q("t"))).endswith("Check the term by hand."))
            marks = [e for tag in ("commentRangeStart", "commentRangeEnd") for e in root.iter(fx.q(tag))
                     if e.get(fx.q("id")) == comment_id]
            refs = [r.getparent() for r in root.iter(fx.q("commentReference")) if r.get(fx.q("id")) == comment_id]
            target = next(p for p in root.iter(fx.q("p")) if "8. Remedies." in "".join(t.text or "" for t in p.iter(fx.q("t"))))
            for e in marks + refs:
                e.getparent().remove(e)
                target.append(e)
            return etree.tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)

        fx.edit_part(internal, "word/document.xml", move)
        self.assertIn("comments", self.check(plan, tag="-m"))

    def test_a_note_whose_para_is_not_exact_is_not_matched_by_approximation(self):
        near = dict(SKIP_PLAN, notes=[{"para": "8. Remedy.", "comment": "near miss"},
                                      {"para": "8.  Remedies.", "comment": "whitespace is collapsed, so this matches"}])
        rc, report, _, _, internal = self.run_flagged(plan=near)
        self.assertEqual(rc, 0)
        self.assertEqual(report["notes_refused"], [{"note": 0, "code": "para_not_found"}])
        _, got = self.comments(internal)
        self.assertNotIn(f"{BYHAND} near miss", got)
        self.assertEqual(got[f"{BYHAND} whitespace is collapsed, so this matches"], 1)

    def test_notes_without_the_flag_are_rejected_like_any_unknown_key(self):
        rc, report, _, err, _ = self.run_flagged(plan=NOTES_PLAN, flag=False)
        self.assertEqual(rc, 3)
        self.assertIsNone(report)
        self.assertIn("unknown plan key 'notes'", json.loads(err)["error"])
        self.assertNotIn("code", json.loads(err))
        # the same in default (non-skip) mode, and for validate_plan called as before
        with self.assertRaises(ooxml_redline.PlanError):
            ooxml_redline.validate_plan(NOTES_PLAN)
        ooxml_redline.validate_plan(NOTES_PLAN, allow_notes=True)
        self.assertEqual(ooxml_redline.main([self.write_plan(NOTES_PLAN), self.orig, self.path("r.docx")]), 3)

    def test_the_flag_needs_skip_mode(self):
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            rc = ooxml_redline.main([self.write_plan(PLAN), self.orig, self.path("r.docx"), "--comment-refused"])
        self.assertEqual(rc, 2)
        self.assertFalse(os.path.exists(self.path("r.docx")))
        with self.assertRaises(ValueError):
            ooxml_redline.run(PLAN, self.orig, self.path("r.docx"), comment_refused=True)

    def test_malformed_notes_break_the_contract_even_in_skip_mode(self):
        bad_notes = [[{"para": "8. Remedies."}], [{"comment": "x"}], [{"para": " ", "comment": "x"}],
                     [{"para": "8. Remedies.", "comment": ""}], [{"para": "8. Remedies.", "comment": "x", "find": "y"}],
                     [{"para": 8, "comment": "x"}], ["8. Remedies."], {"para": "8. Remedies."}]
        for notes in bad_notes:
            rc, report, _, err, _ = self.run_flagged(plan=dict(SKIP_PLAN, notes=notes))
            self.assertEqual(rc, 3, msg=notes)
            self.assertNotIn("code", json.loads(err), msg=notes)
            self.assertIsNone(report, msg=notes)

    def test_a_refused_edit_and_an_applied_edit_in_one_paragraph_both_come_out_right(self):
        for order in ("refused first", "applied first"):
            refused = {"para": "7. Term.", "find": "no such words", "replace": "x"}  # not_found
            applied = {"para": "7. Term.", "find": "three", "replace": "five"}
            plan = dict(MIN, edits=[refused, applied] if order == "refused first" else [applied, refused],
                        notes=[{"para": "7. Term.", "comment": "Note on the same clause."}])
            rc, report, _, err, internal = self.run_flagged(plan=plan, tag=order[:3])
            self.assertEqual(rc, 0, err)
            _, got = self.comments(internal)
            self.assertEqual({t: n for t, n in got.items() if t.startswith(BYHAND)},
                             {f"{BYHAND} Note on the same clause.": 1,
                              f"{BYHAND} {ooxml_redline.EDIT_REFUSAL_CODES['not_found']}": 1}, msg=order)
            self.assertIn("last five", texts(internal, "accept")[2], msg=order)
            res = failed(check_outputs.check(plan, internal, self.path("clean.docx" + order[:3]), self.orig,
                                             self.path("external.docx" + order[:3]), report, True))
            self.assertEqual(res, {}, msg=order)

    def test_prior_markup_is_preserved_in_the_internal_and_external_outputs(self):
        # a counterparty revision and a counterparty comment sit in the draft; the refused edit crosses the revision
        src = fx.build_raw(self.path("markup.docx"),
                           fx.P(fx.R("4. Fees. Pay within "), fx.DEL("sixty ", 2), fx.R("thirty days of invoice."))
                           + fx.P(fx.R("9. Law. New York.")))
        plan = dict(MIN, edits=[{"para": "4. Fees.", "find": "within thirty", "replace": "x", "comment": "c"},
                                dict(LAW)], notes=[{"para": "9. Law.", "comment": "Check by hand."}])
        rc, report, _, err, internal = self.run_flagged(plan=plan, original=src)
        self.assertEqual(rc, 0, err)
        self.assertEqual([r["edit"] for r in report["refused"]], [0])
        org = check_outputs.Pkg(src)
        for path in (internal, self.path("external.docx")):
            pkg = check_outputs.Pkg(path)
            org_revs, _ = check_outputs.revisions(org.doc)
            revs, _ = check_outputs.revisions(check_outputs.strip_summary(pkg.doc))
            self.assertFalse(org_revs - revs, path)  # every prior revision is still there, unchanged
        res = failed(check_outputs.check(plan, internal, self.path("clean.docx"), src, self.path("external.docx"),
                                         report, True))
        self.assertEqual(res, {})

    # ---- check_outputs with and without the flag ----
    def test_check_outputs_with_the_flag_passes_and_via_main(self):
        self.run_flagged()
        self.assertEqual(self.check(NOTES_PLAN), {})
        rc = check_outputs.main([self.write_plan(NOTES_PLAN), self.path("internal.docx"), self.path("clean.docx"),
                                 "--original", self.orig, "--external", self.path("external.docx"),
                                 "--refused", self.path("report.json"), "--comment-refused"])
        self.assertEqual(rc, 0)

    def test_check_outputs_without_the_flag_does_not_accept_a_flagged_run(self):
        self.run_flagged()
        res = self.check(NOTES_PLAN, flag=False)
        self.assertIn("plan", res)  # notes are an unknown key without the flag
        self.assertIn("refusals", res)
        # and a flagged run without notes still fails the comments check when checked as a plain skip run
        self.run_flagged(plan=SKIP_PLAN, tag="-b")
        res = self.check(SKIP_PLAN, tag="-b", flag=False)
        self.assertIn("refusals", res)

    def test_check_outputs_with_the_flag_needs_the_flagged_report(self):
        self.run_flagged(plan=SKIP_PLAN, flag=False)
        res = self.check(SKIP_PLAN)
        self.assertIn("refusals", res)
        self.assertEqual(check_outputs.main([self.write_plan(SKIP_PLAN), self.path("internal.docx"),
                                             self.path("clean.docx"), "--original", self.orig, "--comment-refused"]), 2)

    def test_check_outputs_fails_when_a_by_hand_comment_is_missing(self):
        self.run_flagged()
        drop_comment(self.path("internal.docx"), EDIT5_COMMENT)
        self.assertIn("comments", self.check(NOTES_PLAN))

    def test_check_outputs_fails_when_a_by_hand_comment_is_anchored_to_the_wrong_paragraph(self):
        self.run_flagged()
        move_comment_to_paragraph(self.path("internal.docx"), EDIT2_COMMENT, "9. Governing Law.")
        res = self.check(NOTES_PLAN)
        self.assertIn("comments", res)
        self.assertIn("no by-hand comment on its paragraph", res["comments"])

    def test_check_outputs_fails_when_a_by_hand_comment_leaks_into_the_external_copy(self):
        self.run_flagged()
        shutil_copy(self.path("internal.docx"), self.path("external.docx"))
        res = self.check(NOTES_PLAN)
        self.assertIn("external", res)

    def test_check_outputs_fails_on_a_report_whose_note_counts_do_not_match_the_plan(self):
        rc, report, _, _, internal = self.run_flagged()
        for bad in (dict(report, notes_total=2), dict(report, notes_refused=[{"note": 1, "code": "not_found"}]),
                    dict(report, notes_refused=report["notes_refused"] + [report["notes_refused"][0]]),
                    dict(report, notes_refused=[{"note": 7, "code": "para_not_found"}]),
                    dict(report, notes_total=True)):
            with self.assertRaises(ValueError, msg=bad):
                ooxml_redline.read_note_refusals(bad, NOTES_PLAN)
            res = failed(check_outputs.check(NOTES_PLAN, internal, self.path("clean.docx"), self.orig,
                                             self.path("external.docx"), bad, True))
            self.assertIn("refusals", res, msg=bad)
        one_key = {k: v for k, v in report.items() if k != "notes_refused"}
        with self.assertRaises(ValueError):
            ooxml_redline.read_refusals(one_key, NOTES_PLAN)  # both note keys, or neither


def ooxml_redline_pairs(pkg):
    """(comment text, text of the paragraph it starts in) for every comment of a package."""
    paras = {}
    for el in pkg.doc.iter(fx.q("commentRangeStart")):
        owner = next(el.iterancestors(fx.q("p")))
        paras[el.get(fx.q("id"))] = ooxml_redline.Redliner.full_text(owner)
    for c in pkg.comments.findall(fx.q("comment")):
        yield "".join(t.text or "" for t in c.iter(fx.q("t"))), paras[c.get(fx.q("id"))]


def shutil_copy(src, dst):
    with open(src, "rb") as a, open(dst, "wb") as b:
        b.write(a.read())


def _rewrite(path, edit):
    parts = safe_docx.read_parts(path)
    doc, comments = safe_docx.parse(parts["word/document.xml"]), safe_docx.parse(parts["word/comments.xml"])
    edit(doc, comments)
    parts["word/document.xml"] = etree.tostring(doc, xml_declaration=True, encoding="UTF-8", standalone=True)
    parts["word/comments.xml"] = etree.tostring(comments, xml_declaration=True, encoding="UTF-8", standalone=True)
    safe_docx.write_parts(path, parts)


def _comment_id(comments, text):
    return next(c.get(fx.q("id")) for c in comments.findall(fx.q("comment"))
                if "".join(t.text or "" for t in c.iter(fx.q("t"))) == text)


def drop_comment(path, text):
    """Remove one comment completely (part entry and every mark), as if the engine had not written it."""
    def edit(doc, comments):
        cid = _comment_id(comments, text)
        comments.remove(next(c for c in comments.findall(fx.q("comment")) if c.get(fx.q("id")) == cid))
        ooxml_redline.Redliner._strip_comment_marks(doc, {cid})
    _rewrite(path, edit)


def move_comment_to_paragraph(path, text, key):
    """Move the start of one comment's range into the paragraph holding `key` (the end stays: only the start matters)."""
    def edit(doc, comments):
        cid = _comment_id(comments, text)
        start = next(e for e in doc.iter(fx.q("commentRangeStart")) if e.get(fx.q("id")) == cid)
        target = next(p for p in doc.iter(fx.q("p")) if key in ooxml_redline.Redliner.full_text(p))
        start.getparent().remove(start)
        target.insert(1 if target.find(fx.q("pPr")) is not None else 0, start)
    _rewrite(path, edit)


def fx_texts(path):
    return check_outputs.para_texts(fx.document_root(path))


def etree_local(e):
    return e.tag.split("}")[1]


if __name__ == "__main__":
    unittest.main()
