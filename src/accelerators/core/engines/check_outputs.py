"""check_outputs.py - blocking checks on a redline package before it is delivered.

Python 3 standard library + lxml only. Imports ooxml_redline.py and safe_docx.py from the same folder.

Usage:
  python check_outputs.py PLAN.json INTERNAL.docx CLEAN.docx --original ORIGINAL.docx
         [--external EXTERNAL.docx] [--refused REPORT.json [--comment-refused]]

Checks (each reported as {"name", "ok", "detail"}):
  plan               the plan passes the closed-set contract (no unknown or misspelt keys)
  package            every output opens; relationship targets exist; comments part registered
  untracked_edits    original text == redline with every revision rejected (summary ignored)
  existing_revisions every revision (insert, delete, move, formatting) already in the original
                     is still present, unchanged
  revision_text      our insertions and deletions carry exactly the text the plan asks for
  comments           our comments == the plan's comments (count and text); every reference resolves
  summary            summary present; rows == plan rows; bookmark names unique; every internal link
                     resolves; priority colours >= 4.5:1; a plan with "ratings" has a Review summary
                     table with those rows in order and the Rating cells shaded as defined
  clean              no revisions or comments in any story (body, headers, footers, notes); text ==
                     an independent "accept all" of the redline (with the same drawing strip);
                     tracking off; no summary
  external           (if given) no summary; none of our comments; comments intact; same revisions
  residue            no {{placeholders}} beyond those already in the original
  refusals           (with --refused, the report from ooxml_redline.py --skip-unplaceable) the report matches
                     the plan; revision_text and comments then expect the applied edits only; summary expects
                     one "Changes to make by hand" row per refused edit, "Not applied" on each refused edit's
                     summary row, and no refused bookmark in the document. Without --refused, a by-hand table
                     fails the summary check.
  --comment-refused  (needs --refused; the report must have been written by ooxml_redline.py --comment-refused)
                     the comments check also expects exactly one by-hand comment (BYHAND_MARKER, then the edit's
                     comment or the refusal reason, or the note's comment) in the internal redline for each refused
                     edit whose paragraph resolved (code other than para_not_found / para_not_unique) and for each
                     plan note that resolved one, each anchored to a paragraph holding its edit's or note's "para";
                     the external and clean copies carry none (the external and clean checks already fail on any
                     new comment). Without the flag a by-hand comment is an unexpected comment and fails.
Exit codes: 0 all checks pass, 1 a check failed, 2 bad input.
"""
import argparse
import copy
import json
import os
import posixpath
import re
import sys
import zipfile
from collections import Counter

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
try:
    from lxml import etree
    import safe_docx
    from ooxml_redline import (BYHAND_MARKER, NO_PARAGRAPH_CODES, PlanError, RATING_FILLS, Redliner,
                               STORY_PART, byhand_text, edit_byhand_text, join_paragraph_marks, norm, q,
                               read_note_refusals, read_refusals,
                               strip_drawings, validate_plan, W)
    from summary_table import MANUAL_HEADERS, NOT_APPLIED
except ImportError as ex:
    print(json.dumps({"error": f"cannot import dependencies: {ex}"}), file=sys.stderr)
    sys.exit(2)

SUMMARY_BOOKMARK = "Sprk_Summary"
BACKGROUNDS = {"white": "FFFFFF", "alternate row": "F2F2F2"}
REVISION_TAGS = ("ins", "del", "moveFrom", "moveTo")
PROPERTY_REVISIONS = ("rPrChange", "pPrChange", "sectPrChange", "tblPrChange", "trPrChange", "tcPrChange")


class Pkg:
    def __init__(self, path):
        self.path = path
        self.parts = safe_docx.read_parts(path)
        self.doc = safe_docx.parse(self.parts["word/document.xml"])
        self.comments = safe_docx.parse(self.parts["word/comments.xml"]) if "word/comments.xml" in self.parts else None

    def comment_ids(self):
        return set() if self.comments is None else {c.get(q("id")) for c in self.comments.findall(q("comment"))}

    def comment_texts(self, ids):
        out = Counter()
        if self.comments is None:
            return out
        for c in self.comments.findall(q("comment")):
            if c.get(q("id")) in ids:
                out["".join(t.text or "" for t in c.iter(q("t")))] += 1
        return out

    def stories(self):
        return {n: safe_docx.parse(d) for n, d in self.parts.items() if STORY_PART.match(n)}


def strip_summary(root):
    root = copy.deepcopy(root)
    body = root.find(q("body"))
    start = [b for b in root.iter(q("bookmarkStart")) if b.get(q("name")) == SUMMARY_BOOKMARK]
    if not start:
        return root
    bid = start[0].get(q("id"))
    end = [b for b in root.iter(q("bookmarkEnd")) if b.get(q("id")) == bid]

    def top(e):
        while e.getparent() is not body:
            e = e.getparent()
        return e
    first, last = top(start[0]), top(end[0]) if end else top(start[0])
    kids = list(body)
    for e in kids[kids.index(first):kids.index(last) + 1]:
        body.remove(e)
    return root


def _untracked_text(el):
    """True when el holds text (w:t) outside any w:ins or w:moveTo."""
    return any(not any(a.tag in (q("ins"), q("moveTo")) for a in t.iterancestors()) and (t.text or "")
               for t in el.iter(q("t")))


def reject_all(root):
    """A copy of the tree with every tracked change rejected, as Word does it: inserted rows and cells go
    (unless they hold untracked text, kept so the untracked-edit check sees it), inserted and moved-here text
    goes, a paragraph whose mark was inserted or moved here joins the next one."""
    root = copy.deepcopy(root)
    # an inserted row or cell goes only when all its text is tracked: untracked text inside one (an edit
    # nobody can see in Word's markup) stays, so the untracked-edit check still compares it
    for tr in list(root.iter(q("tr"))):
        if tr.getparent() is not None and tr.find("%s/%s" % (q("trPr"), q("ins"))) is not None \
                and not _untracked_text(tr):
            tr.getparent().remove(tr)
    for tc in list(root.iter(q("tc"))):
        if tc.getparent() is not None and tc.find("%s/%s" % (q("tcPr"), q("cellIns"))) is not None \
                and not _untracked_text(tc):
            tc.getparent().remove(tc)
    for tag in ("ins", "moveTo"):
        for e in list(root.iter(q(tag))):
            if e.getparent() is not None and e.getparent().tag not in (q("rPr"), q("trPr")):
                e.getparent().remove(e)
    join_paragraph_marks(root, ("ins", "moveTo"), ("del", "moveFrom"))
    for tag in ("del", "moveFrom"):
        for e in list(root.iter(q(tag))):
            parent = e.getparent()
            if parent is None or parent.tag in (q("rPr"), q("trPr")):
                continue
            idx = parent.index(e)
            for ch in list(e):
                parent.insert(idx, ch)
                idx += 1
            parent.remove(e)
    for e in root.iter(q("delText")):
        e.tag = q("t")
    return root


def _text(el, include_deleted=False):
    s = []
    tags = (q("t"), q("tab"), q("br")) + ((q("delText"),) if include_deleted else ())
    for e in el.iter(*tags):
        if e.tag in (q("t"), q("delText")):
            s.append(e.text or "")
        else:
            s.append("\t" if e.tag == q("tab") else "\n")
    return "".join(s)


def para_texts(root):
    return [_text(p, include_deleted=True) for p in root.find(q("body")).iter(q("p"))]


def accepted_texts(root):
    """Independent oracle for "accept all": works on text, never on the tree surgery the engine uses."""
    out, carry = [], None
    for p in root.find(q("body")).iter(q("p")):
        if any((a.tag == q("tr") and a.find("%s/%s" % (q("trPr"), q("del"))) is not None)
               or (a.tag == q("tc") and a.find("%s/%s" % (q("tcPr"), q("cellDel"))) is not None)
               for a in p.iterancestors()):
            continue  # deleted rows and deleted cells disappear on accept
        parts = []
        for e in p.iter(q("t"), q("tab"), q("br")):
            if any(a.tag in (q("del"), q("moveFrom")) for a in e.iterancestors()):
                continue
            parts.append((e.text or "") if e.tag == q("t") else ("\t" if e.tag == q("tab") else "\n"))
        text = (carry or "") + "".join(parts)
        carry = None
        nxt = p.getnext()
        gone = any(p.find("%s/%s/%s" % (q("pPr"), q("rPr"), q(t))) is not None
                   for t in ("del", "moveFrom"))  # a deleted or moved-away paragraph mark
        if gone and nxt is not None and nxt.tag == q("p"):
            carry = text
            continue
        out.append(text)
    if carry is not None:
        out.append(carry)
    return out


def first_diff(a, b):
    for i, (x, y) in enumerate(zip(a, b)):
        if x != y:
            return f"paragraph {i}: expected {x[:80]!r}, found {y[:80]!r}"
    if len(a) != len(b):
        return f"paragraph count {len(a)} vs {len(b)}"
    return None


def revisions(root):
    """Multiset of content revisions (tag, author, date, text) and set of property revisions."""
    sig = Counter()
    for tag in REVISION_TAGS:
        for e in root.iter(q(tag)):
            if e.getparent() is not None and e.getparent().tag in (q("rPr"), q("trPr")):
                sig[(tag + "-mark", e.get(q("author")), e.get(q("date")), "")] += 1
                continue
            sig[(tag, e.get(q("author")), e.get(q("date")), _text(e, include_deleted=True))] += 1
    props = {(tag, e.get(q("author")), e.get(q("date"))) for tag in PROPERTY_REVISIONS for e in root.iter(q(tag))}
    return sig, props


def luminance(hex6):
    def ch(v):
        v = v / 255
        return v / 12.92 if v <= 0.03928 else ((v + 0.055) / 1.055) ** 2.4
    r, g, b = (int(hex6[i:i + 2], 16) for i in (0, 2, 4))
    return 0.2126 * ch(r) + 0.7152 * ch(g) + 0.0722 * ch(b)


def contrast(fg, bg):
    hi, lo = sorted((luminance(fg), luminance(bg)), reverse=True)
    return (hi + 0.05) / (lo + 0.05)


def expected_text(plan):
    """What our revisions must contain: inserted texts, deleted texts, and the number of '*' deletions."""
    ins, dels, wild = Counter(), Counter(), 0
    for e in plan.get("edits", []):
        if "after" in e:
            ins[e["insert"]] += 1
        elif "replace" in e:
            if e["find"] == "*":
                wild += 1
            else:
                dels[re.sub(r"[\t\n]", "", e.get("old", e["find"]))] += 1
            if e["replace"]:
                ins[e["replace"]] += 1
    return ins, dels, wild


def comment_integrity(pkg):
    refs = {e.get(q("id")) for e in pkg.doc.iter(q("commentReference"))}
    for root in pkg.stories().values():
        refs |= {e.get(q("id")) for e in root.iter(q("commentReference"))}
    ids = pkg.comment_ids()
    return refs - ids, ids - refs


def expected_by_hand(plan, refused_edits, refused_notes):
    """(comment text, paragraph key) of each by-hand comment the internal redline must carry."""
    want = [(edit_byhand_text(plan["edits"][i], code), plan["edits"][i]["para"])
            for i, code in sorted(refused_edits.items()) if code not in NO_PARAGRAPH_CODES]
    want += [(byhand_text(n["comment"]), n["para"])
             for i, n in enumerate(plan.get("notes") or []) if i not in refused_notes]
    return want


def text_before_run(p, author, date):
    """The paragraph's text as the engine saw it when it resolved paragraph keys, before this run's edits: like
    Redliner.full_text, but without the text this run inserted (an ins with the plan's author and date). Deleted text
    stays, as in full_text, so an original span an edit replaced still reads in order."""
    def ours(el):
        return any(a.tag == q("ins") and a.get(q("author")) == author and a.get(q("date")) == date
                   for a in el.iterancestors())
    return norm("".join((t.text or "") if t.tag in (q("t"), q("delText")) else " "
                        for t in p.iter(q("t"), q("delText"), q("tab"), q("br")) if not (t.tag == q("t") and ours(t))))


def by_hand_comments(pkg, ids, author=None, date=None):
    """(text, texts of the paragraph the comment starts in) for each new comment that begins with BYHAND_MARKER.
    The texts are the paragraph's full text now and, when the plan's author is given, its text before this run: notes
    and refused edits resolve their key before later edits change the paragraph (PR #3518 review), so an applied
    edit inside a key's span must not unanchor a correctly placed comment. Both texts are the comment's OWN paragraph."""
    paras = {}
    for el in pkg.doc.iter(q("commentRangeStart")):
        owner = next(el.iterancestors(q("p")), None)
        if owner is not None:
            texts = [Redliner.full_text(owner)]
            if author is not None:
                texts.append(text_before_run(owner, author, date))
            paras[el.get(q("id"))] = texts
    out = []
    if pkg.comments is not None:
        for c in pkg.comments.findall(q("comment")):
            cid = c.get(q("id"))
            text = "".join(t.text or "" for t in c.iter(q("t")))
            if cid in ids and text.startswith(BYHAND_MARKER):
                out.append((text, paras.get(cid)))
    return out


def by_hand_problems(want, got):
    """Match each expected by-hand comment to one actual comment with the same text on a paragraph holding its key."""
    got, problems = list(got), []
    for text, key in want:
        hit = next((g for g in got if g[0] == text and g[1] is not None and any(norm(key) in t for t in g[1])), None)
        if hit is None:
            problems.append("a refused edit or note has no by-hand comment on its paragraph")
        else:
            got.remove(hit)
    if got:
        problems.append(f"{len(got)} by-hand comment(s) match no refused edit or note")
    return problems


def summary_tables(doc):
    """(revisions table, ratings table, by-hand table) of the summary page; None where absent. A ratings table's
    third header cell reads "Rating"; the by-hand table's headers are MANUAL_HEADERS; the revisions table is the
    other one (header "Section")."""
    body = doc.find(q("body"))
    start = next(b for b in doc.iter(q("bookmarkStart")) if b.get(q("name")) == SUMMARY_BOOKMARK)
    end_id = start.get(q("id"))
    while start.getparent() is not body:
        start = start.getparent()
    revisions_tbl = ratings_tbl = manual_tbl = None
    for e in start.itersiblings():
        if e.tag == q("tbl"):
            head = ["".join(t.text or "" for t in c.iter(q("t"))) for c in e.find(q("tr")).findall(q("tc"))]
            if len(head) > 2 and head[2] == "Rating":
                ratings_tbl = e
            elif head == MANUAL_HEADERS:
                manual_tbl = e
            elif revisions_tbl is None:
                revisions_tbl = e
        if any(b.get(q("id")) == end_id for b in e.iter(q("bookmarkEnd"))):
            break
    return revisions_tbl, ratings_tbl, manual_tbl


def cell_texts(row):
    return ["".join(t.text or "" for t in c.iter(q("t"))) for c in row.findall(q("tc"))]


def ratings_problems(want, tbl):
    """The Review summary table must hold the plan's ratings, in order, with the Rating cell shaded as defined."""
    if not want:
        return ["summary has a Review summary table the plan does not ask for"] if tbl is not None else []
    if tbl is None:
        return ["the plan has ratings but the summary page has no Review summary table"]
    rows = tbl.findall(q("tr"))[1:]
    if len(rows) != len(want):
        return [f"review summary rows {len(rows)}/{len(want)}"]
    problems = []
    for i, (r, w) in enumerate(zip(rows, want), 1):
        cells = r.findall(q("tc"))
        texts = ["".join(t.text or "" for t in c.iter(q("t"))) for c in cells]
        fill = cells[2].find("%s/%s" % (q("tcPr"), q("shd")))
        got = fill.get(q("fill")) if fill is not None else None
        if texts[2] != w["rating"] or w["topic"] not in texts[1]:
            problems.append(f"review summary row {i}: {texts[1]!r}/{texts[2]!r} is not {w['topic']}/{w['rating']}")
        elif got != RATING_FILLS[w["rating"]]:
            problems.append(f"review summary row {i} ({w['topic']}): {w['rating']} cell is shaded {got}, "
                            f"expected {RATING_FILLS[w['rating']]}")
    return problems


def check(plan, internal, clean, original, external=None, refused=None, comment_refused=False):
    """refused: the parsed REPORT.json of a skip-mode run, or None for a normal run.
    comment_refused: the run was ooxml_redline --skip-unplaceable --comment-refused (needs refused)."""
    results = []

    def add(name, ok, detail=""):
        results.append({"name": name, "ok": bool(ok), "detail": detail})

    try:
        validate_plan(plan, allow_notes=comment_refused)
        add("plan", True, "plan matches the contract")
    except PlanError as ex:
        add("plan", False, str(ex))

    refused_edits, refused_marks, refused_notes = {}, {}, {}
    if comment_refused and refused is None:
        add("refusals", False, "--comment-refused needs the refusal report (--refused)")
        return results
    if refused is not None:
        try:
            refused_edits, refused_marks = read_refusals(refused, plan)
            noted = read_note_refusals(refused, plan)
            if comment_refused and noted is None:
                raise ValueError("the report was not written with --comment-refused (no note counts)")
            if noted is not None and not comment_refused:
                raise ValueError("the report was written with --comment-refused; check with --comment-refused")
            if noted is not None:
                refused_notes = noted[1]
            add("refusals", True, f"{len(refused_edits)} edit(s) and {len(refused_marks)} bookmark(s) refused; "
                                  "the edits are listed for the attorney"
                                  + (f"; {len(refused_notes)} note(s) refused" if comment_refused else ""))
        except ValueError as ex:
            add("refusals", False, str(ex))
            return results
    # what the redline must carry: the applied edits only
    applied = dict(plan, edits=[e for i, e in enumerate(plan.get("edits", [])) if i not in refused_edits])

    pk = {"internal": internal, "clean": clean, "original": original}
    if external:
        pk["external"] = external
    pkgs, problems = {}, []
    for label, path in pk.items():
        try:
            p = Pkg(path)
        except (OSError, KeyError, ValueError, zipfile.BadZipFile, etree.XMLSyntaxError) as ex:
            problems.append(f"{label}: {ex}")
            continue
        pkgs[label] = p
        rels = p.parts.get("word/_rels/document.xml.rels")
        if rels is not None:
            for r in safe_docx.parse(rels):
                if r.get("TargetMode") == "External":
                    continue
                t = r.get("Target")
                target = t.lstrip("/") if t.startswith("/") else posixpath.normpath(posixpath.join("word", t))
                if target not in p.parts:
                    problems.append(f"{label}: relationship target {t} missing")
        if p.comments is not None and b"/word/comments.xml" not in p.parts.get("[Content_Types].xml", b""):
            problems.append(f"{label}: comments.xml not registered in [Content_Types].xml")
    add("package", not problems, "; ".join(problems) or "all outputs open and are consistent")
    if any(k not in pkgs for k in ("internal", "clean", "original")):
        return results
    red, cln, org = pkgs["internal"], pkgs["clean"], pkgs["original"]
    red_body = strip_summary(red.doc)

    diff = first_diff(para_texts(reject_all(org.doc)), para_texts(reject_all(red_body)))
    add("untracked_edits", diff is None, diff or "every change in the redline is a tracked change")

    (org_revs, org_props), (red_revs, red_props) = revisions(org.doc), revisions(red_body)
    missing = org_revs - red_revs
    lost_props = org_props - red_props
    add("existing_revisions", not missing and not lost_props,
        f"{sum(missing.values())} original revision(s) altered or lost; property revisions lost: {sorted(lost_props)}"
        if missing or lost_props else f"{sum(org_revs.values())} original revision(s) untouched")

    ours = red_revs - org_revs
    got_ins = Counter({k[3]: v for k, v in ours.items() if k[0] == "ins"})
    got_del = Counter()
    for k, v in ours.items():
        if k[0] == "del":
            got_del[re.sub(r"[\t\n]", "", k[3])] += v
    want_ins, want_del, wild = expected_text(applied)
    other = [k for k in ours if k[0] not in ("ins", "del")]
    extra_del = got_del - want_del
    rt_ok = got_ins == want_ins and not (want_del - got_del) and sum(extra_del.values()) == wild and not other
    add("revision_text", rt_ok,
        f"insertions {sum(got_ins.values())}/{sum(want_ins.values())}, deletions {sum(got_del.values())}/"
        f"{sum(want_del.values()) + wild}; unexpected insertions {sorted((got_ins - want_ins).elements())[:3]}; "
        f"missing deletions {sorted((want_del - got_del).elements())[:3]}; other new revisions {other[:3]}")

    new_ids = red.comment_ids() - org.comment_ids()
    want_c = Counter(e["comment"] for e in applied["edits"] if e.get("comment"))
    by_hand_want = expected_by_hand(plan, refused_edits, refused_notes) if comment_refused else []
    want_c.update(t for t, _ in by_hand_want)
    got_c = red.comment_texts(new_ids)
    dangling, unanchored = comment_integrity(red)
    anchor_problems = (by_hand_problems(by_hand_want, by_hand_comments(
        red, new_ids, plan.get("author", "Reviewer"), plan.get("date", "2026-01-01T00:00:00Z")))
        if comment_refused else [])
    add("comments", got_c == want_c and not dangling and not unanchored and not anchor_problems,
        f"new comments {sum(got_c.values())}/{sum(want_c.values())}, text match {got_c == want_c}; "
        f"dangling references {sorted(dangling)}; unanchored comments {sorted(unanchored)}"
        + (f"; by-hand comments {len(by_hand_want)} expected: {sorted(set(anchor_problems)) or 'all anchored'}"
           if comment_refused else ""))

    s_problems = []
    names = [b.get(q("name")) for b in red.doc.iter(q("bookmarkStart"))]
    dup = [n for n, c in Counter(names).items() if c > 1]
    if dup:
        s_problems.append(f"duplicate bookmark names {dup}")
    if SUMMARY_BOOKMARK not in names:
        s_problems.append("internal redline has no summary page")
    else:
        summary_tbl, ratings_tbl, manual_tbl = summary_tables(red.doc)
        body_rows = summary_tbl.findall(q("tr"))[1:] if summary_tbl is not None else []
        summarised = [i for i, e in enumerate(plan.get("edits", [])) if e.get("summary")]
        if len(body_rows) != len(summarised):
            s_problems.append(f"summary rows {len(body_rows)}/{len(summarised)}")
        else:
            for row, i in zip(body_rows, summarised):
                marked = cell_texts(row)[3].startswith(NOT_APPLIED)
                if marked != (i in refused_edits):
                    s_problems.append(f"summary row for edit {i}: " + ("says not applied, but the edit was applied"
                                                                       if marked else "refused edit is not marked "
                                                                       "'Not applied'"))
        manual_rows = len(manual_tbl.findall(q("tr"))) - 1 if manual_tbl is not None else 0
        if manual_rows != len(refused_edits):
            s_problems.append(f"'Changes to make by hand' rows {manual_rows}/{len(refused_edits)}")
        s_problems += ratings_problems(plan.get("ratings"), ratings_tbl)
        if summary_tbl is not None:
            for r in summary_tbl.iter(q("r")):
                c = r.find("%s/%s" % (q("rPr"), q("color")))
                t = "".join(x.text or "" for x in r.iter(q("t")))
                if c is not None and t in ("High", "Medium", "Low"):
                    for bg_name, bg in BACKGROUNDS.items():
                        ratio = contrast(c.get(q("val")), bg)
                        if ratio < 4.5:
                            s_problems.append(f"{t} colour {c.get(q('val'))} is {ratio:.2f}:1 on {bg_name}")
    for h in red.doc.iter(q("hyperlink")):
        a = h.get(q("anchor"))
        if a and a not in names:
            s_problems.append(f"link to missing bookmark {a}")
    # a refused bookmark must not have been added: absent, or (bookmark_exists) only the original's own copies
    org_names = [b.get(q("name")) for b in org.doc.iter(q("bookmarkStart"))]
    placed = sorted(n for n, code in refused_marks.items()
                    if names.count(n) != (org_names.count(n) if code == "bookmark_exists" else 0))
    if placed:
        s_problems.append(f"bookmarks reported as refused are in the document: {placed}")
    add("summary", not s_problems, "; ".join(sorted(set(s_problems))) or "summary present, linked and legible")

    c_problems = []
    strip = bool(plan.get("strip_drawings_in_clean"))
    stories = {"word/document.xml": cln.doc, **cln.stories()}
    for name, root in stories.items():
        for tag in REVISION_TAGS + PROPERTY_REVISIONS + ("commentRangeStart", "commentReference"):
            if root.find(".//" + q(tag)) is not None:
                c_problems.append(f"clean copy {name} contains w:{tag}")
        if strip and any(root.find(".//" + t) is not None for t in
                         (q("drawing"), q("pict"), "{http://schemas.openxmlformats.org/markup-compatibility/2006}AlternateContent")):
            c_problems.append(f"clean copy {name} still has drawings")
    if cln.comments is not None:
        c_problems.append("clean copy has a comments part")
    if SUMMARY_BOOKMARK in {b.get(q("name")) for b in cln.doc.iter(q("bookmarkStart"))}:
        c_problems.append("clean copy contains the summary page")
    if b"trackRevisions" in cln.parts.get("word/settings.xml", b""):
        c_problems.append("clean copy has tracking switched on")
    oracle_root = strip_drawings(copy.deepcopy(red_body)) if strip else red_body
    diff = first_diff(accepted_texts(oracle_root), para_texts(cln.doc))
    if diff:
        c_problems.append("clean text differs from the redline with all changes accepted: " + diff)
    add("clean", not c_problems, "; ".join(c_problems) or "clean copy is the redline with every change accepted")

    if "external" in pkgs:
        ext = pkgs["external"]
        e_problems = []
        if SUMMARY_BOOKMARK in {b.get(q("name")) for b in ext.doc.iter(q("bookmarkStart"))}:
            e_problems.append("external redline contains the summary page")
        if ext.comment_ids() - org.comment_ids():
            e_problems.append("external redline contains review comments")
        e_dangling, e_unanchored = comment_integrity(ext)
        if e_dangling or e_unanchored:
            e_problems.append(f"external comments broken: dangling {sorted(e_dangling)}, unanchored {sorted(e_unanchored)}")
        if revisions(ext.doc) != (red_revs, red_props):
            e_problems.append("external revisions differ from the internal redline")
        add("external", not e_problems, "; ".join(e_problems) or "external redline: revisions only")

    base = len(re.findall(r"\{\{|\}\}", "".join(para_texts(org.doc))))
    leftovers = []
    for label, p in pkgs.items():
        if label == "original":
            continue
        n = len(re.findall(r"\{\{|\}\}", "".join(para_texts(p.doc))))
        if n > base:
            leftovers.append(label)
    add("residue", not leftovers, f"new unfilled placeholders in {leftovers}" if leftovers else "no new placeholders")
    return results


def main(argv=None):
    ap = argparse.ArgumentParser(description="Blocking checks on a redline package.")
    ap.add_argument("plan")
    ap.add_argument("internal")
    ap.add_argument("clean")
    ap.add_argument("--original", required=True)
    ap.add_argument("--external")
    ap.add_argument("--refused", metavar="REPORT", help="refusal report from ooxml_redline.py --skip-unplaceable")
    ap.add_argument("--comment-refused", action="store_true", help="with --refused: the report comes from "
                    "ooxml_redline.py --comment-refused; expect the by-hand comments in the internal redline only")
    a = ap.parse_args(argv)
    if a.comment_refused and not a.refused:
        print(json.dumps({"error": "--comment-refused needs --refused"}), file=sys.stderr)
        return 2
    try:
        with open(a.plan, encoding="utf-8") as f:
            plan = json.load(f)
        refused = None
        if a.refused:
            with open(a.refused, encoding="utf-8") as f:
                refused = json.load(f)
    except (OSError, ValueError) as ex:
        print(json.dumps({"error": f"cannot read plan or report: {ex}"}), file=sys.stderr)
        return 2
    results = check(plan, a.internal, a.clean, a.original, a.external, refused, a.comment_refused)
    ok = all(r["ok"] for r in results)
    sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps({"ok": ok, "checks": results}, ensure_ascii=False, indent=1))
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
