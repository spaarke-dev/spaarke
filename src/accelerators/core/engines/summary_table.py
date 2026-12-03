"""summary_table.py - insert the page-1 "Summary of Proposed Revisions" into a redline.

Python 3 standard library + lxml only. Produces the INTERNAL redline: never send it externally.

Usage:
  python summary_table.py PLAN.json REDLINE.docx [--out INTERNAL.docx] [--intro summary-intro.md]
         [--refused REPORT.json]

Reads from the plan:
  agreement {title, parties[]}, provenance (the standards + skill line, shown under the subtitle),
  review_basis {playbook, version, side, posture},
  edits[].summary {n, section, bookmark, issue, revision, priority}, unchanged[] (provisions
  reviewed with no change).
The intro file may use {{review_basis}}, {{side}}, {{posture}}, {{revision_count}} placeholders.

Optional ratings[] {topic, title, rating, action} (non-contract reviews, e.g. a legal hold notice): the page
is headed "Review summary" and holds # | Topic | Rating | Recommended action, with the Rating cell shaded by
ooxml_redline.RATING_FILLS (red FFC7CE, yellow FFEB9C, green C6EFCE). The revisions table follows only when
edits carry summary rows.

Layout (POC Appendix E): Arial; title 14 pt bold navy 1F3864; italic subtitle; intro; table
# | Section | Issue | Proposed Revision | Priority with grid 400/1900/2600/3100/880 twips,
navy header row repeated on each page, 8.5 pt body, alternate rows F2F2F2, horizontal rules
A6A6A6, cell margins 30/70 twips, Section cell hyperlinked to its bookmark, contrast-safe
priority colours; italic "no change" note; page break. Everything is wrapped in the bookmark
"Sprk_Summary" so check_outputs.py can find (and ignore) it.

--refused REPORT.json (written by ooxml_redline.py --skip-unplaceable): each refused edit that has a summary row
keeps its row, its Proposed Revision starting "Not applied – make this change by hand"; every refused edit also
gets a row in a "Changes to make by hand" table (# | Where | Change to make | Why not applied). A row whose
bookmark was refused shows its Section as plain text instead of a link.
Exit codes: 0 ok, 2 bad input (including a report that does not match the plan), 3 plan inconsistent with the
document.
"""
import argparse
import json
import os
import shutil
import sys
import tempfile
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import playbook_parse  # noqa: E402  (collapse_repeated_version for the provenance line)
try:
    from lxml import etree
    import safe_docx
    from ooxml_redline import EDIT_REFUSAL_CODES, RATING_FILLS, read_refusals
except ImportError as _ex:
    print(json.dumps({"error": f"cannot load lxml/safe_docx: {_ex}"}), file=sys.stderr)
    sys.exit(2)

W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
NAVY, RULE, ALT, LINK = "1F3864", "A6A6A6", "F2F2F2", "0563C1"
# High/Medium/Low pass 4.5:1 on white and on F2F2F2 (check_outputs.py verifies)
PRIORITY_COLOURS = {"High": "C00000", "Medium": "7F6000", "Low": "375623"}
GRID = [400, 1900, 2600, 3100, 880]
HEADERS = ["#", "Section", "Issue", "Proposed Revision", "Priority"]
RATINGS_GRID = [400, 2900, 1700, 3880]  # same total width as GRID
RATINGS_HEADERS = ["#", "Topic", "Rating", "Recommended action"]
MANUAL_GRID = [400, 2400, 4280, 1800]  # same total width as GRID
MANUAL_HEADERS = ["#", "Where", "Change to make", "Why not applied"]
MANUAL_HEADING = "Changes to make by hand"
NOT_APPLIED = "Not applied – make this change by hand: "
SUMMARY_BOOKMARK = "Sprk_Summary"
DEFAULT_RATINGS_INTRO = ("This page is an internal review aid. It rates each playbook topic against {{review_basis}}; "
                         "the colour of the Rating cell follows the rating. Draft for attorney review; not legal "
                         "advice. Remove this page and the margin comments before the document is used.")
DEFAULT_INTRO = ("This page is an internal review aid. It lists each proposed revision, linked to the clause, "
                 "based on {{review_basis}}, for the {{side}} party with a {{posture}} posture. "
                 "Remove this page and the margin comments before sending the agreement to the other side.")


class PlanMismatch(Exception):
    """The plan's summary rows do not fit the document (exit 3)."""


def q(tag):
    return "{%s}%s" % (W, tag)


def el(tag, attrs=None, children=()):
    e = etree.Element(q(tag))
    for k, v in (attrs or {}).items():
        e.set(q(k), str(v))
    for c in children:
        e.append(c)
    return e


def rpr(size_half_pts=17, bold=False, italic=False, colour=None, underline=False):
    kids = [el("rFonts", {"ascii": "Arial", "hAnsi": "Arial", "cs": "Arial"})]
    if bold:
        kids.append(el("b"))
    if italic:
        kids.append(el("i"))
    if colour:
        kids.append(el("color", {"val": colour}))
    kids.append(el("sz", {"val": size_half_pts}))
    kids.append(el("szCs", {"val": size_half_pts}))
    if underline:
        kids.append(el("u", {"val": "single"}))
    return el("rPr", children=kids)


def run(text, **fmt):
    t = el("t")
    t.text = text
    t.set("{http://www.w3.org/XML/1998/namespace}space", "preserve")
    return el("r", children=[rpr(**fmt), t])


def para(runs, after=80, keep_next=False):
    ppr = [el("spacing", {"before": 0, "after": after})]
    if keep_next:
        ppr.insert(0, el("keepNext"))
    return el("p", children=[el("pPr", children=ppr)] + list(runs))


def cell(width, content_runs, fill=None):
    tcpr = [el("tcW", {"w": width, "type": "dxa"})]
    if fill:
        tcpr.append(el("shd", {"val": "clear", "color": "auto", "fill": fill}))
    p = el("p", children=[el("pPr", children=[el("spacing", {"before": 0, "after": 0})])] + list(content_runs))
    return el("tc", children=[el("tcPr", children=tcpr), p])


def border(side):
    return el(side, {"val": "single", "sz": 4, "space": 0, "color": RULE})


def nil(side):
    return el(side, {"val": "nil"})


def build_table(rows):
    tbl = table_shell(GRID)
    head = el("tr", children=[el("trPr", children=[el("tblHeader"), el("cantSplit")])])
    for w, h in zip(GRID, HEADERS):
        head.append(cell(w, [run(h, bold=True, colour="FFFFFF")], fill=NAVY))
    tbl.append(head)
    for i, r in enumerate(rows):
        fill = ALT if i % 2 else None
        tr = el("tr", children=[el("trPr", children=[el("cantSplit")])])
        tr.append(cell(GRID[0], [run(str(r["n"]))], fill))
        if r.get("link", True):
            section = el("hyperlink", {"anchor": r["bookmark"], "history": 1},
                         children=[run(r["section"], colour=LINK, underline=True)])
        else:  # its bookmark was refused (skip mode): plain text, never a broken link
            section = run(r["section"])
        tr.append(cell(GRID[1], [section], fill))
        tr.append(cell(GRID[2], [run(r["issue"])], fill))
        tr.append(cell(GRID[3], [run(r["revision"])], fill))
        tr.append(cell(GRID[4], [run(r["priority"], bold=True, colour=PRIORITY_COLOURS[r["priority"]])], fill))
        tbl.append(tr)
    return tbl


def table_shell(grid):
    borders = el("tblBorders", children=[border("top"), nil("left"), border("bottom"), nil("right"),
                                         border("insideH"), nil("insideV")])
    margins = el("tblCellMar", children=[el("top", {"w": 30, "type": "dxa"}), el("left", {"w": 70, "type": "dxa"}),
                                         el("bottom", {"w": 30, "type": "dxa"}), el("right", {"w": 70, "type": "dxa"})])
    tblpr = el("tblPr", children=[el("tblW", {"w": sum(grid), "type": "dxa"}), borders,
                                  el("tblLayout", {"type": "fixed"}), margins,
                                  el("tblLook", {"val": "04A0", "firstRow": 1, "lastRow": 0, "firstColumn": 0,
                                                 "lastColumn": 0, "noHBand": 0, "noVBand": 1})])
    return el("tbl", children=[tblpr, el("tblGrid", children=[el("gridCol", {"w": w}) for w in grid])])


def build_ratings_table(ratings):
    """Review summary: # | Topic | Rating | Recommended action; the Rating cell is shaded (RATING_FILLS)."""
    tbl = table_shell(RATINGS_GRID)
    head = el("tr", children=[el("trPr", children=[el("tblHeader"), el("cantSplit")])])
    for w, h in zip(RATINGS_GRID, RATINGS_HEADERS):
        head.append(cell(w, [run(h, bold=True, colour="FFFFFF")], fill=NAVY))
    tbl.append(head)
    for i, r in enumerate(ratings, 1):
        tr = el("tr", children=[el("trPr", children=[el("cantSplit")])])
        tr.append(cell(RATINGS_GRID[0], [run(str(i))]))
        tr.append(cell(RATINGS_GRID[1], [run(r["title"]), run(f" ({r['topic']})", colour="595959", size_half_pts=15)]))
        tr.append(cell(RATINGS_GRID[2], [run(r["rating"], bold=True)], fill=RATING_FILLS[r["rating"]]))
        tr.append(cell(RATINGS_GRID[3], [run(r["action"])]))
        tbl.append(tr)
    return tbl


def quoted(text, limit=160):
    text = " ".join(text.split())
    return "“" + (text if len(text) <= limit else text[:limit - 1] + "…") + "”"


def describe_change(e):
    """The change an attorney makes by hand, in words, from one plan edit."""
    if "after" in e:
        change = f"Insert {quoted(e['insert'], 400)} after {quoted(e['after'])}"
    elif "replace" not in e:
        change = f"Add a comment at {quoted(e['find'])}"
    elif e["find"] == "*":
        change = f"Replace the clause text with {quoted(e['replace'], 400)}" if e["replace"] \
            else "Delete the clause text after its number and heading"
    else:
        old = e.get("old", e["find"])
        where = f" in {quoted(e['find'])}" if "old" in e else ""
        change = f"Replace {quoted(old)}{where} with {quoted(e['replace'], 400)}" if e["replace"] \
            else f"Delete {quoted(old)}{where}"
    if e.get("comment"):
        change += f". Comment: {e['comment']}"
    return change


def build_manual_table(plan, refused_edits):
    """Changes to make by hand: one row per refused edit, in plan order."""
    tbl = table_shell(MANUAL_GRID)
    head = el("tr", children=[el("trPr", children=[el("tblHeader"), el("cantSplit")])])
    for w, h in zip(MANUAL_GRID, MANUAL_HEADERS):
        head.append(cell(w, [run(h, bold=True, colour="FFFFFF")], fill=NAVY))
    tbl.append(head)
    edits = plan.get("edits", [])
    for n, i in enumerate(sorted(refused_edits), 1):
        e = edits[i]
        where = e["summary"]["section"] if e.get("summary") else " ".join(e["para"].split())[:80]
        fill = ALT if (n - 1) % 2 else None
        tr = el("tr", children=[el("trPr", children=[el("cantSplit")])])
        tr.append(cell(MANUAL_GRID[0], [run(str(n))], fill))
        tr.append(cell(MANUAL_GRID[1], [run(where)], fill))
        tr.append(cell(MANUAL_GRID[2], [run(describe_change(e))], fill))
        tr.append(cell(MANUAL_GRID[3], [run(EDIT_REFUSAL_CODES[refused_edits[i]].capitalize())], fill))
        tbl.append(tr)
    return tbl


def collect_rows(plan, bookmark_names, refused_edits=None, refused_marks=None):
    refused_edits, refused_marks = refused_edits or {}, refused_marks or {}
    rows = []
    for i, e in enumerate(plan.get("edits", [])):
        if not e.get("summary"):
            continue
        r = dict(e["summary"])
        if i in refused_edits and r.get("revision"):
            r["revision"] = NOT_APPLIED + r["revision"]
        if r.get("bookmark") in refused_marks:
            r["link"] = False
        rows.append(r)
    errors = []
    for r in rows:
        for k in ("n", "section", "bookmark", "issue", "revision", "priority"):
            if r.get(k) in (None, ""):
                errors.append(f"summary row {r.get('n')!r} is missing {k!r}")
        if r.get("priority") not in PRIORITY_COLOURS:
            errors.append(f"summary row {r.get('n')!r} priority {r.get('priority')!r} is not High/Medium/Low")
        if r.get("link", True) and r.get("bookmark") and r["bookmark"] not in bookmark_names:
            errors.append(f"summary row {r.get('n')!r} links to bookmark {r.get('bookmark')!r}, which the document lacks")
    ns = [r.get("n") for r in rows]
    if ns != list(range(1, len(rows) + 1)):
        errors.append(f"summary rows must be numbered 1..{len(rows)} in plan order; got {ns}")
    return rows, errors


def fill_intro(template, plan, count):
    rb = plan.get("review_basis", {})
    if rb.get("playbook"):
        basis = f"the {rb['playbook']} playbook (version {rb.get('version') or 'unversioned'})"
    elif rb.get("source") == "spaarke-baseline":
        basis = f"the Spaarke baseline positions, not tailored to your organisation (version {rb.get('version') or 'unversioned'})"
    else:
        basis = "general practice (no firm playbook available)"
    values = {"review_basis": basis, "side": rb.get("side", "unspecified"),
              "posture": rb.get("posture", "balanced"), "revision_count": str(count)}
    for k, v in values.items():
        template = template.replace("{{%s}}" % k, v)
    return template.strip()


def insert_summary(doc, plan, intro, refusals=None):
    """refusals: (refused edits, refused bookmarks) from ooxml_redline.read_refusals, or None."""
    body = doc.find(q("body"))
    names = {b.get(q("name")) for b in doc.iter(q("bookmarkStart"))}
    if SUMMARY_BOOKMARK in names:
        raise ValueError("document already has a summary page")
    refused_edits, refused_marks = refusals or ({}, {})
    rows, errors = collect_rows(plan, names, refused_edits, refused_marks)
    if errors:
        raise PlanMismatch(errors)
    ag = plan.get("agreement", {})
    ratings = plan.get("ratings")
    if ratings and intro is DEFAULT_INTRO:
        intro = DEFAULT_RATINGS_INTRO
    heading = "Review summary" if ratings else "Summary of Proposed Revisions"
    block = [para([run(heading, size_half_pts=28, bold=True, colour=NAVY)], after=60)]
    sub = ag.get("title", "Agreement")
    if ag.get("parties"):
        sub += " – " + " and ".join(ag["parties"])
    block.append(para([run(sub, size_half_pts=18, italic=True)], after=60))
    if plan.get("provenance"):
        block.append(para([run(playbook_parse.collapse_repeated_version(plan["provenance"]), size_half_pts=16, italic=True, colour="404040")], after=60))
    block.append(para([run(fill_intro(intro, plan, len(rows)), size_half_pts=17)], after=120))
    if ratings:
        block.append(build_ratings_table(ratings))
        if rows:  # a paragraph must separate two tables, or Word merges them
            block.append(para([run("Proposed revisions", size_half_pts=22, bold=True, colour=NAVY)], after=60,
                              keep_next=True))
    if rows or not ratings:
        block.append(build_table(rows))
    if refused_edits:  # the heading paragraph also keeps Word from merging this table with the one above
        block.append(para([run(MANUAL_HEADING, size_half_pts=22, bold=True, colour=NAVY)], after=60, keep_next=True))
        block.append(build_manual_table(plan, refused_edits))
    unchanged = plan.get("unchanged") or []
    if unchanged:
        block.append(para([run("Reviewed with no change: " + "; ".join(unchanged) + ".", size_half_pts=16,
                               italic=True)], after=0))
    brk = el("r", children=[el("br", {"type": "page"})])
    block.append(el("p", children=[brk]))
    first = body[0]
    for b in block:
        first.addprevious(b)
    bid = str(max([int(v) for v in doc.xpath("//@w:id", namespaces={"w": W}) if v.lstrip("-").isdigit()] + [0]) + 1)
    start_p = block[0]
    start_p.insert(1, el("bookmarkStart", {"id": bid, "name": SUMMARY_BOOKMARK}))
    block[-1].append(el("bookmarkEnd", {"id": bid}))
    return len(rows)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Insert the page-1 summary of proposed revisions.")
    ap.add_argument("plan")
    ap.add_argument("redline")
    ap.add_argument("--out", help="write here instead of updating REDLINE in place")
    ap.add_argument("--intro", help="intro template (assets/summary-intro.md)")
    ap.add_argument("--refused", metavar="REPORT", help="refusal report from ooxml_redline.py --skip-unplaceable")
    a = ap.parse_args(argv)
    try:
        with open(a.plan, encoding="utf-8") as f:
            plan = json.load(f)
        intro = DEFAULT_INTRO
        if a.intro:
            with open(a.intro, encoding="utf-8") as f:
                intro = f.read()
        refusals = None
        if a.refused:
            with open(a.refused, encoding="utf-8") as f:
                refusals = read_refusals(json.load(f), plan)
        parts = safe_docx.read_parts(a.redline)
        doc = safe_docx.parse(parts["word/document.xml"])
        count = insert_summary(doc, plan, intro, refusals)
    except PlanMismatch as ex:
        print(json.dumps({"error": "plan does not fit the document", "details": ex.args[0]}), file=sys.stderr)
        return 3
    except (OSError, ValueError, KeyError, zipfile.BadZipFile, etree.XMLSyntaxError) as ex:
        print(json.dumps({"error": str(ex)}), file=sys.stderr)
        return 2
    parts["word/document.xml"] = etree.tostring(doc, xml_declaration=True, encoding="UTF-8", standalone=True)
    target = a.out or a.redline
    with tempfile.NamedTemporaryFile(delete=False, suffix=".docx") as tmp:
        tmp_path = tmp.name
    safe_docx.write_parts(tmp_path, parts)  # reproducible: same input, same bytes, on any machine
    shutil.move(tmp_path, target)
    print(json.dumps({"rows": count, "out": target}))
    return 0


if __name__ == "__main__":
    sys.exit(main())
