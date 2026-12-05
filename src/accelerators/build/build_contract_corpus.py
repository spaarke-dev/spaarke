"""build_contract_corpus.py - build the synthetic golden sets for the contract practices (build-time; python-docx + lxml).

Usage: C:\\Python313\\python.exe build_contract_corpus.py [PRACTICE ...]   (default: every practice with
       evals/golden-*.yaml; output goes to that practice's evals/corpus/)

Each practices/<type>/evals/golden-NN.yaml is the single source for one golden set (D-A13, Phase 1 rows 23-24):
the synthetic contract, the pre-registered expected result per topic against the practice's position seed, and the
counterparty's markup. From it this script writes, into evals/corpus/:
  <id>-clean.docx        the contract as sent (no revisions)
  <id>-redline.docx      the same contract with the counterparty's tracked changes and comments
                         (w:ins, w:del, replace = w:del + w:ins, w:moveFrom/w:moveTo, w:rPrChange, comments)
  <id>-text-markup.md    the same changes as text markup: [-deleted-] and [+inserted+]; a move shows as a delete
                         and an insert; formatting changes and comments have no text-markup form
The markup list in the YAML is the expected change list for the markup reader (task 5). A move's `text` is the
sentence; in both files the move also carries the space that separates it from the text before it, so the reader
sees " <text>" at both ends. The `expected` rows judge the clean contract (expected_applies_to: clean).

Output is byte-reproducible (fixed core properties, comment dates and zip timestamps), so a test can rebuild the
corpus and compare it with the committed files. Every document is synthetic: fictional parties, text written for
this set, no client or third-party text.
"""
import datetime
import io
import os
import re
import sys
import zipfile

import docx
import yaml
from docx.shared import Pt
from lxml import etree

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
PRACTICES = os.path.join(ROOT, "practices")
W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
XS = "{http://www.w3.org/XML/1998/namespace}space"
FIXED = datetime.datetime(2026, 12, 5, 0, 0, 0)
STATUSES = {"compliant", "fallback", "deviation", "missing", "not-applicable"}
KINDS = {"insert", "delete", "replace", "move", "format"}


def q(tag):
    return "{%s}%s" % (W, tag)


# Keys each markup item must have (required) and may have (optional). An unquoted comma in a YAML flow mapping
# silently splits a value into a shorter value plus a stray key, so unknown keys are refused.
CHANGE_KEYS = {
    "insert": ({"id", "kind", "section", "after", "new"}, {"comment"}),
    "delete": ({"id", "kind", "section", "text"}, {"comment"}),
    "replace": ({"id", "kind", "section", "text", "new"}, {"comment"}),
    "move": ({"id", "kind", "section", "to_section", "text"}, {"comment"}),
    "format": ({"id", "kind", "section", "text"}, {"comment"}),
}
COMMENT_KEYS = {"id", "section", "at", "text"}
EXPECTED_KEYS = ({"topic", "clause", "status", "action"}, {"escalate"})


def _keys(item, required, optional, what):
    keys = set(item)
    if not required <= keys or not keys <= required | optional:
        raise ValueError(f"{what}: keys {sorted(keys)}; required {sorted(required)}, optional {sorted(optional)}")
    for k in keys:
        if k != "escalate" and not isinstance(item[k], str):
            raise ValueError(f"{what}: {k} must be a string, got {item[k]!r}")


def check_spec(spec):
    """Refuse a malformed spec: unknown or missing keys, non-string values, unknown kinds or statuses, duplicate
    ids, or a change that names a section the contract does not have."""
    nums = [s["num"] for s in spec["sections"]]
    if len(set(nums)) != len(nums):
        raise ValueError(f"{spec['id']}: duplicate section numbers")
    if spec.get("expected_applies_to") != "clean":
        raise ValueError(f"{spec['id']}: expected_applies_to must be 'clean' (the rows judge the clean contract)")
    markup = spec.get("markup") or {}
    # Without author and date every w:ins/w:del gets an empty attribute and comment dates fall back to the build
    # time, which breaks reproducibility.
    if not isinstance(markup.get("author"), str) or not markup["author"].strip():
        raise ValueError(f"{spec['id']}: markup.author is required")
    if not isinstance(markup.get("date"), str) or not re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ", markup["date"]):
        raise ValueError(f"{spec['id']}: markup.date must be a quoted UTC time like '2026-11-20T10:00:00Z'")
    for e in spec["expected"]:
        _keys(e, *EXPECTED_KEYS, f"{spec['id']} expected {e.get('topic')}")
        if e["status"] not in STATUSES:
            raise ValueError(f"{spec['id']} {e['topic']}: unknown status {e['status']!r}")
    ids = set()
    for c in markup.get("changes", []):
        if c.get("kind") not in KINDS:
            raise ValueError(f"{spec['id']} {c.get('id')}: unknown kind {c.get('kind')!r}")
        _keys(c, *CHANGE_KEYS[c["kind"]], f"{spec['id']} {c.get('id')}")
        targets = [c["section"]] + ([c["to_section"]] if c["kind"] == "move" else [])
        if any(t not in nums for t in targets) or c["id"] in ids:
            raise ValueError(f"{spec['id']} {c['id']}: unknown section or duplicate id")
        ids.add(c["id"])
    for k in markup.get("comments", []):
        _keys(k, COMMENT_KEYS, set(), f"{spec['id']} {k.get('id')}")
        if k["section"] not in nums or k["id"] in ids:
            raise ValueError(f"{spec['id']} {k['id']}: unknown section or duplicate id")
        ids.add(k["id"])
    return spec


def load_spec(path):
    with open(path, encoding="utf-8") as f:
        return check_spec(yaml.safe_load(f))


def golden_specs(practice):
    folder = os.path.join(PRACTICES, practice, "evals")
    if not os.path.isdir(folder):
        return []
    return [os.path.join(folder, n) for n in sorted(os.listdir(folder)) if re.match(r"golden-\d+\.ya?ml$", n)]


# ---------- locating changes in a section body ----------
def _once(body, phrase, what):
    i = body.find(phrase)
    if i < 0 or body.find(phrase, i + 1) >= 0:
        raise ValueError(f"{what}: {phrase!r} must occur exactly once in the section body")
    return i


def section_events(spec, num):
    """(position, end, kind, item) for every change or comment that touches section `num`, in body order.

    Spans (delete, replace, format, move source, comment) cover body[position:end]; points (insert, move
    destination) have end == position. A point sorts before a span that starts at the same position."""
    sec = next(s for s in spec["sections"] if s["num"] == num)
    body, events = sec["body"], []
    markup = spec.get("markup") or {}
    for c in markup.get("changes", []):
        if c["section"] == num:
            if c["kind"] == "insert":
                at = _once(body, c["after"], c["id"]) + len(c["after"])
                events.append((at, at, "insert", c))
            else:
                at = _once(body, c["text"], c["id"])
                end = at + len(c["text"])
                if c["kind"] == "move":
                    if at == 0 or body[at - 1] != " ":
                        raise ValueError(f"{c['id']}: a moved sentence must follow a space in its section, so the "
                                         "separating space can move with it")
                    at -= 1  # the separating space moves with the text (see moved_text)
                events.append((at, end, "move-from" if c["kind"] == "move" else c["kind"], c))
        if c["kind"] == "move" and c["to_section"] == num:
            events.append((len(body), len(body), "move-to", c))
    for k in markup.get("comments", []):
        if k["section"] == num:
            at = _once(body, k["at"], k["id"])
            events.append((at, at + len(k["at"]), "comment", k))
    events.sort(key=lambda e: (e[0], e[1] != e[0]))
    for a, b in zip(events, events[1:]):
        if a[1] > b[0] and a[1] != a[0]:
            raise ValueError(f"section {num}: {a[3]['id']} and {b[3]['id']} overlap")
    return body, events


def moved_text(dest_body, item):
    """The text a move inserts at the end of the destination section: the moved sentence with its separating
    space, as the move source marks it. Reject-all then gives the clean contract and accept-all leaves no stray
    space at either end."""
    return ("" if dest_body.endswith(" ") else " ") + item["text"]


# ---------- docx ----------
def heading_para(d, text, size=14):
    r = d.add_paragraph().add_run(text)
    r.bold = True
    r.font.size = Pt(size)


def section_head(d, num, heading):
    p = d.add_paragraph()
    r = p.add_run(f"{num}.")
    r.bold = True
    r = p.add_run()
    r.add_tab()
    r.add_text(f"{heading}.")
    r.bold = True
    return p


def _wrap(run, tag, attrs):
    el = run._r
    w = etree.Element(q(tag), attrs)
    el.addprevious(w)
    w.append(el)
    return w


def _to_del_text(run):
    for t in run._r.findall(q("t")):
        t.tag = q("delText")
        t.set(XS, "preserve")


def build_docx(spec, path, redline):
    d = docx.Document()
    if not hasattr(d, "add_comment"):
        raise RuntimeError("build_contract_corpus.py needs python-docx 1.2 or later (Document.add_comment)")
    heading_para(d, spec["title"])
    d.add_paragraph(spec["preamble"])
    markup = spec.get("markup") or {}
    author, date = markup.get("author", ""), markup.get("date", "")
    meta = {q("author"): author, q("date"): date}
    ids = iter(range(100, 1000))
    pending_comments = []  # (runs, text) for the current section
    for s in spec["sections"]:
        p = section_head(d, s["num"], s["heading"])
        body, events = section_events(spec, s["num"])
        if not redline:
            p.add_run(" " + body)
            continue
        pos, runs_by_change, wrappers = 0, {}, []

        def plain(text):
            if text:
                p.add_run(text)
        first = True
        for at, end, kind, item in events:
            seg = body[pos:at]
            plain((" " if first else "") + seg)
            first = False
            if kind == "comment":
                r = p.add_run(body[at:end])
                pending_comments.append(([r], item["text"]))
            elif kind == "insert":
                r = p.add_run(item["new"])
                wrappers.append((r, "ins"))
                runs_by_change.setdefault(item["id"], []).append(r)
            elif kind == "delete":
                r = p.add_run(body[at:end])
                wrappers.append((r, "del"))
                runs_by_change.setdefault(item["id"], []).append(r)
            elif kind == "replace":
                r1 = p.add_run(body[at:end])
                r2 = p.add_run(item["new"])
                wrappers += [(r1, "del"), (r2, "ins")]
                runs_by_change.setdefault(item["id"], []).extend([r1, r2])
            elif kind == "format":
                r = p.add_run(body[at:end])
                wrappers.append((r, "format"))
                runs_by_change.setdefault(item["id"], []).append(r)
            elif kind == "move-from":
                r = p.add_run(body[at:end])
                wrappers.append((r, ("moveFrom", item)))
                runs_by_change.setdefault(item["id"], []).append(r)
            elif kind == "move-to":
                r = p.add_run(moved_text(body, item))
                wrappers.append((r, ("moveTo", item)))
            pos = max(pos, end)
        plain((" " if first else "") + body[pos:])
        for cid, runs in runs_by_change.items():
            c = next(c for c in markup["changes"] if c["id"] == cid)
            if c.get("comment"):
                pending_comments.append((runs, c["comment"]))
        # Comments first, while the runs are still direct children of the paragraph: the range markers and the
        # reference run then sit outside the w:ins / w:del wrappers added below.
        for runs, text in pending_comments:
            d.add_comment(runs, text=text, author=author,
                          initials="".join(w[0] for w in author.split()[:2]).upper())
        pending_comments = []
        for run, how in wrappers:
            if how == "ins":
                _wrap(run, "ins", {q("id"): str(next(ids)), **meta})
            elif how == "del":
                _to_del_text(run)
                _wrap(run, "del", {q("id"): str(next(ids)), **meta})
            elif how == "format":
                run.bold = True
                rpr = run._r.get_or_add_rPr()
                chg = etree.SubElement(rpr, q("rPrChange"), {q("id"): str(next(ids)), **meta})
                etree.SubElement(chg, q("rPr"))
            else:
                tag, item = how
                rng = "moveFrom" if tag == "moveFrom" else "moveTo"
                rid = str(next(ids))
                w = _wrap(run, tag, {q("id"): str(next(ids)), **meta})
                w.addprevious(etree.Element(q(rng + "RangeStart"), {q("id"): rid, q("name"): item["id"], **meta}))
                w.addnext(etree.Element(q(rng + "RangeEnd"), {q("id"): rid}))
    d.add_paragraph(spec.get("closing", "IN WITNESS WHEREOF, the parties have executed this Agreement as of the "
                                          "Effective Date."))
    for party in spec["signatures"]:
        d.add_paragraph(f"{party}\tBy: ____________________\tName:\tTitle:")
    cp = d.core_properties
    cp.author = cp.last_modified_by = "Spaarke"
    cp.title = spec["title"].title()
    cp.subject = f"Spaarke golden set {spec['id']}"
    cp.comments = spec["source"]
    cp.created = cp.modified = cp.last_printed = FIXED
    cp.revision = 1
    buf = io.BytesIO()
    d.save(buf)
    _reproducible(buf.getvalue(), path, date)


def _reproducible(data, path, comment_date):
    """Fixed zip timestamps and comment dates, so the same YAML always gives the same bytes."""
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        parts = [(n, z.read(n)) for n in z.namelist()]
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as zo:
        for n, blob in parts:
            if n == "word/comments.xml" and comment_date:
                root = etree.fromstring(blob)
                for c in root.iter(q("comment")):
                    c.set(q("date"), comment_date)
                blob = etree.tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)
            info = zipfile.ZipInfo(n, date_time=(1980, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            zo.writestr(info, blob)


# ---------- text markup ----------
def text_markup(spec):
    out = [f"<!-- {spec['source']} -->", "", f"# {spec['title']}", "", spec["preamble"], ""]
    for s in spec["sections"]:
        body, events = section_events(spec, s["num"])
        pieces, pos = [], 0
        for at, end, kind, item in events:
            pieces.append(body[pos:at])
            if kind == "insert":
                pieces.append(f"[+{item['new']}+]")
            elif kind in ("delete", "move-from"):
                pieces.append(f"[-{body[at:end]}-]")
            elif kind == "replace":
                pieces.append(f"[-{body[at:end]}-][+{item['new']}+]")
            elif kind == "move-to":
                pieces.append(f"[+{moved_text(body, item)}+]")
            else:  # format, comment: no text-markup form
                pieces.append(body[at:end])
            pos = max(pos, end)
        pieces.append(body[pos:])
        out += [f"**{s['num']}. {s['heading']}.** {''.join(pieces)}", ""]
    return "\n".join(out)


def build(spec_path, out=None):
    """Write the three corpus files for one spec into `out` (default: the spec's evals/corpus/)."""
    spec = load_spec(spec_path)
    out = out or os.path.join(os.path.dirname(spec_path), "corpus")
    os.makedirs(out, exist_ok=True)
    written = []
    for suffix, redline in (("clean", False), ("redline", True)):
        path = os.path.join(out, f"{spec['id']}-{suffix}.docx")
        build_docx(spec, path, redline)
        written.append(path)
    path = os.path.join(out, f"{spec['id']}-text-markup.md")
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text_markup(spec))
    written.append(path)
    return written


def main(argv):
    practices = argv[1:] or sorted(p for p in os.listdir(PRACTICES) if golden_specs(p))
    for practice in practices:
        for spec_path in golden_specs(practice):
            for path in build(spec_path):
                print(path)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
