"""markup_reader.py - read the changes and comments in a marked-up agreement as one change list.

Python 3 standard library + lxml only. Deterministic: no rating, no LLM, no network.

Usage:
  python markup_reader.py MARKED_UP.docx|MARKED_UP.md [--clause-topics MAP.json] > changes.json

Input (the file is read once; the hash describes the bytes parsed):
  .docx  a WordprocessingML package (starts PK\\x03\\x04): tracked changes (w:ins, w:del, w:moveFrom/w:moveTo,
         w:rPrChange, w:pPrChange, paragraph-mark revisions) and comments in the body. Headers, footers and
         notes are not read (warning). Text-box content Word repeats in mc:Fallback is read once.
  other  UTF-8 text markup: [-deleted-] and [+inserted+]. Paragraphs are blocks separated by blank lines;
         HTML comments are removed first; '#' heading marks and '**' are removed. \\[ and \\] are literal
         brackets. An opener with no closer in its paragraph, or a closer with no opener, is kept as literal
         text (warning unmatched-markup); markup inside markup is refused. A deletion immediately followed by
         an insertion is a replace. A deletion and an insertion of the same text (at least 20 characters, in
         different paragraphs) are a move. A block that is all insertion is an inserted paragraph, all
         deletion a deleted one. Text markup has no authors, dates, formatting changes or comments.
         RTF, XML, legacy .doc and files named .docx/.doc/.xml/.rtf that are not a package are refused.
  --clause-topics  JSON object {clause number: [topic id, ...]}, clause numbers of the ORIGINAL document (for
                   example from the review's rows); each change gets the topics of its anchor's clause.

Paragraphs: `index` is the paragraph's position in the redline's body (every w:p, as segment_clauses.py counts
them); `original_index` / `accepted_index` its position in the document with every change rejected / accepted
(null when the paragraph is not in that document). `clause` is numbered on the original document,
`accepted_clause` on the accepted one. A paragraph-mark revision (paragraphs split or joined) is not a change:
it is the paragraph's `mark`.

Output (JSON on stdout): core/schemas/markup-changes.schema.json. Offsets count Unicode code points in the
paragraph texts the output lists. Exit codes: 0 ok, 2 bad input.
"""
import argparse
import hashlib
import io
import json
import os
import re
import sys
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
try:
    from lxml import etree
    import safe_docx
    import segment_clauses
except ImportError as _ex:
    print(json.dumps({"error": f"cannot load lxml/safe_docx/segment_clauses: {_ex}"}), file=sys.stderr)
    sys.exit(2)

READER_VERSION = "0.1.1"
SCHEMA_VERSION = "0.1.0"
W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
MC = "http://schemas.openxmlformats.org/markup-compatibility/2006"
MAX_TEXT_BYTES = 16 * 1024 * 1024
MAX_DOCX_BYTES = 64 * 1024 * 1024  # compressed; safe_docx caps the uncompressed size
MIN_MOVE_CHARS = 20
TOPIC_RE = re.compile(r"^[a-z]+\.[a-z0-9-]+$")
NOT_A_PACKAGE_EXT = (".docx", ".docm", ".dotx", ".dotm", ".doc", ".xml", ".rtf", ".odt")
COMMENT_STATE_PARTS = ("word/commentsExtended.xml", "word/commentsIds.xml", "word/commentsExtensible.xml")


def q(tag):
    return "{%s}%s" % (W, tag)


class MarkupError(ValueError):
    pass


# ---------- pieces ----------
# A paragraph is a list of pieces {"state", "text", "author", "date", "rev", "fmt"}. state is one of
#   same, ins, del, move-from, move-to, fmt (formatting change only), skip (inserted then deleted).
# original = same + del + move-from + fmt; accepted = same + ins + move-to + fmt; combined = every piece.
IN_ORIGINAL = {"same", "del", "move-from", "fmt"}
IN_ACCEPTED = {"same", "ins", "move-to", "fmt"}


def _meta(el):
    a, d = el.get(q("author")), el.get(q("date"))
    return (a or None), (d or None)


def _props(pr):
    """{local name: attributes} of a w:rPr / w:pPr, without its *Change child."""
    out = {}
    if pr is None:
        return out
    for c in pr:
        if not isinstance(c.tag, str) or c.tag.endswith("Change"):
            continue
        out[etree.QName(c).localname] = tuple(sorted((etree.QName(k).localname, v) for k, v in c.attrib.items()))
    return out


def _formatting(now, before):
    return {"added": sorted(set(now) - set(before)), "removed": sorted(set(before) - set(now)),
            "changed": sorted(k for k in set(now) & set(before) if now[k] != before[k])}


def _layout(pieces):
    """Add original / accepted / combined offsets to each piece; return the paragraph's two texts."""
    o = a = c = 0
    for pc in pieces:
        n = len(pc["text"])
        pc["o"] = (o, o + n if pc["state"] in IN_ORIGINAL else o)
        pc["a"] = (a, a + n if pc["state"] in IN_ACCEPTED else a)
        pc["c"] = (c, c + n)
        o, a, c = pc["o"][1], pc["a"][1], c + n
    original = "".join(p["text"] for p in pieces if p["state"] in IN_ORIGINAL)
    accepted = "".join(p["text"] for p in pieces if p["state"] in IN_ACCEPTED)
    return original, accepted


def _merge(pieces):
    """Join neighbouring pieces of the same state, author, move name and formatting change. Word splits runs
    and gives each run its own revision id and, while typing, a new minute; the first date is kept."""
    out = []
    for pc in pieces:
        if not pc["text"]:
            continue
        prev = out[-1] if out else None
        if prev and all(prev[k] == pc[k] for k in ("state", "author", "rev", "fmt")):
            prev["text"] += pc["text"]
        else:
            out.append(dict(pc))
    return out


def _paragraph(pieces, **extra):
    merged = _merge(pieces)
    original, accepted = _layout(merged)
    p = {"pieces": merged, "original": original, "accepted": accepted, "mark": None, "joins_original": False,
         "joins_accepted": False, "next": None, "stuck": False, "row_ins": False,
         "row_del": False, "numpr_original": None, "numpr_accepted": None, "quiet": False, "txbx": False}
    p.update(extra)
    return p


# ---------- .docx ----------
# Same characters ooxml_redline.CHAR_CHILDREN reads (checked by a test), plus deleted text and symbols.
CHARS = {q("tab"): "\t", q("br"): "\n", q("cr"): "\n", q("noBreakHyphen"): "-"}
TEXT_TAGS = (q("t"), q("delText"), q("sym")) + tuple(CHARS)
COMMENT_MARKS = (q("commentRangeStart"), q("commentRangeEnd"), q("commentReference"))
MOVE_RANGES = (q("moveFromRangeStart"), q("moveFromRangeEnd"), q("moveToRangeStart"), q("moveToRangeEnd"))
REVISION_WRAPPERS = {q("ins"): "ins", q("del"): "del", q("moveFrom"): "move-from", q("moveTo"): "move-to"}
MARK_CHANGE = {q("ins"): "inserted", q("moveTo"): "inserted", q("del"): "deleted", q("moveFrom"): "deleted"}
NS = {"w": W}


def _owner(el):
    """Nearest ancestor w:p of el, and the revision wrappers between them (innermost first)."""
    wrappers = []
    for anc in el.iterancestors():
        if anc.tag == q("p"):
            return anc, wrappers
        if anc.tag in REVISION_WRAPPERS:
            wrappers.append(anc)
    return None, wrappers


def _sym(el):
    try:
        code = int(el.get(q("char")) or "", 16)
    except ValueError:
        return "�"
    # Symbol-font characters are stored in the private-use range F000-F0FF with no Unicode mapping.
    return "�" if 0xD800 <= code <= 0xDFFF or 0xE000 <= code <= 0xF8FF or code > 0x10FFFF else chr(code)


def _hidden(run):
    v = run.find("%s/%s" % (q("rPr"), q("vanish"))) if run is not None else None
    return v is not None and v.get(q("val"), "true") not in ("0", "false")


def _comments_part(parts):
    out = {}
    data = parts.get("word/comments.xml")
    if not data:
        return out
    for c in safe_docx.parse(data).iter(q("comment")):
        paras = ["".join(t.text or "" for t in p.iter(q("t"))) for p in c.iter(q("p"))]
        author, date = _meta(c)
        out[c.get(q("id"))] = {"author": author, "date": date, "text": "\n".join(paras)}
    return out


def read_docx(data):
    parts = safe_docx.read_parts(io.BytesIO(data))
    doc = safe_docx.parse(parts["word/document.xml"])
    body = doc.find(q("body"))
    if body is None:
        raise MarkupError("word/document.xml has no body")
    els = list(body.iter(q("p")))
    index = {p: i for i, p in enumerate(els)}
    pieces = {i: [] for i in range(len(els))}
    marks = []  # (kind, comment id, paragraph, raw piece count when seen; None = end of the paragraph)
    open_moves = {"from": {}, "to": {}}  # range id -> name, while the range is open
    warnings, hidden = [], set()

    for el in body.iter(*(TEXT_TAGS + COMMENT_MARKS + MOVE_RANGES)):
        tag = el.tag
        if tag in MOVE_RANGES:
            side = open_moves["from" if "From" in tag else "to"]
            if tag.endswith("Start"):
                side[el.get(q("id"))] = el.get(q("name"))
            else:
                side.pop(el.get(q("id")), None)
            continue
        p, wrappers = _owner(el)
        kind = etree.QName(tag).localname
        if tag in COMMENT_MARKS:
            if p is None:  # a range mark between paragraphs (for example around a table)
                if kind == "commentRangeStart":
                    hit = el.xpath("following::w:p[1]", namespaces=NS)
                    if hit:
                        marks.append((kind, el.get(q("id")), index[hit[0]], 0))
                elif kind == "commentRangeEnd":
                    hit = el.xpath("preceding::w:p[1]", namespaces=NS)
                    if hit:
                        marks.append((kind, el.get(q("id")), index[hit[0]], None))
            else:
                marks.append((kind, el.get(q("id")), index[p], len(pieces[index[p]])))
            continue
        if p is None:
            continue
        pi = index[p]
        if tag in (q("t"), q("delText")):
            text = el.text or ""
        elif tag == q("sym"):
            text = _sym(el)
        elif tag == q("tab") and (el.getparent() is None or el.getparent().tag != q("r")):
            continue  # a tab stop in w:tabs, not a tab character
        else:
            text = CHARS[tag]
        kinds = [REVISION_WRAPPERS[w.tag] for w in wrappers]
        added = any(k in ("ins", "move-to") for k in kinds)
        removed = any(k in ("del", "move-from") for k in kinds)
        author = date = rev = fmt = None
        run = next(el.iterancestors(q("r")), None)
        if added and removed:
            state = "skip"
        elif kinds:
            if removed:
                state = "move-from" if "move-from" in kinds else "del"
            else:
                state = "move-to" if "move-to" in kinds else "ins"
            author, date = _meta(wrappers[0])
            if state in ("move-from", "move-to"):
                names = open_moves["from" if state == "move-from" else "to"]
                rev = (next(reversed(names.values()), None) if names else None) or "#" + (wrappers[0].get(q("id")) or "")
        else:
            state = "same"
            rpr = run.find(q("rPr")) if run is not None else None
            chg = rpr.find(q("rPrChange")) if rpr is not None else None
            if chg is not None:
                state = "fmt"
                author, date = _meta(chg)
                fmt = json.dumps(_formatting(_props(rpr), _props(chg.find(q("rPr")))), sort_keys=True)
        if _hidden(run) and text.strip():
            hidden.add(pi)
        pieces[pi].append({"state": state, "text": text, "author": author, "date": date, "rev": rev, "fmt": fmt})

    paras = []
    for pi, p in enumerate(els):
        raw = pieces[pi]
        bounds, c = [], 0
        for pc in raw:
            c += len(pc["text"])
            bounds.append(c)
        ppr = p.find(q("pPr"))
        mark, seen = None, set()
        if ppr is not None and ppr.find(q("rPr")) is not None:
            for m in ppr.find(q("rPr")):
                if m.tag in MARK_CHANGE:
                    seen.add(MARK_CHANGE[m.tag])
                    if mark is None:
                        author, date = _meta(m)
                        mark = {"change": MARK_CHANGE[m.tag], "author": author, "date": date}
            if len(seen) == 2:
                mark["change"] = "inserted-then-deleted"
        nxt = p.getnext()
        pchg = ppr.find(q("pPrChange")) if ppr is not None else None
        numpr_now = ppr.find(q("numPr")) if ppr is not None else None
        numpr_before = numpr_now
        if pchg is not None:
            old = pchg.find(q("pPr"))
            numpr_before = old.find(q("numPr")) if old is not None else None
        ancestors = list(p.iterancestors())
        row_ins = row_del = False
        for a in ancestors:
            if a.tag == q("tr") and a.find(q("trPr")) is not None:
                row_ins |= a.find(q("trPr")).find(q("ins")) is not None
                row_del |= a.find(q("trPr")).find(q("del")) is not None
            if a.tag == q("tc") and a.find(q("tcPr")) is not None:
                row_ins |= a.find(q("tcPr")).find(q("cellIns")) is not None
                row_del |= a.find(q("tcPr")).find(q("cellDel")) is not None
        para = _paragraph(raw, mark=mark, joins_original="inserted" in seen, joins_accepted="deleted" in seen,
                          next=index[nxt] if nxt is not None and nxt.tag == q("p") else None,
                          stuck=nxt is None or nxt.tag != q("p"),
                          row_ins=row_ins, row_del=row_del, numpr_original=numpr_before,
                          numpr_accepted=numpr_now, quiet=any(a.tag == "{%s}Fallback" % MC for a in ancestors),
                          txbx=any(a.tag == q("txbxContent") for a in ancestors))
        para["bounds"] = bounds
        if pchg is not None and not para["quiet"]:
            author, date = _meta(pchg)
            old = pchg.find(q("pPr"))
            own = {k: v for k, v in _props(ppr).items() if k not in ("rPr", "sectPr")}
            para["pformat"] = (author, date, _formatting(own, _props(old)))
        paras.append(para)
        if para["quiet"]:
            continue
        if any(pc["state"] == "skip" for pc in para["pieces"]):
            warnings.append({"code": "inserted-then-deleted", "paragraph": pi,
                             "message": "text both inserted and deleted is in neither text and is not reported"})
        if pi in hidden:
            warnings.append({"code": "hidden-text", "paragraph": pi,
                             "message": "the paragraph has text formatted as hidden: Word does not show it, the "
                                        "change list does; treat it as suspect"})

    comment_bodies = _comments_part(parts)
    positions = {}
    for kind, cid, pi, n in marks:
        if paras[pi]["quiet"]:
            continue
        bounds = paras[pi]["bounds"]
        off = (bounds[-1] if bounds else 0) if n is None else (bounds[n - 1] if n else 0)
        positions.setdefault(cid, {}).setdefault(kind, (pi, off))
    comments = []
    for cid, body_ in comment_bodies.items():
        pos = positions.get(cid, {})
        start = pos.get("commentRangeStart") or pos.get("commentReference")
        end = pos.get("commentRangeEnd") or pos.get("commentReference") or start
        if start is None:
            warnings.append({"code": "comment-not-anchored",
                             "message": f"comment {cid} has no range or reference in the body; left out"})
            continue
        comments.append({"start": start, "end": max(start, end), **body_})
    if any(n in parts for n in COMMENT_STATE_PARTS):
        warnings.append({"code": "comment-state-not-read",
                         "message": "the document records comment replies or resolved state "
                                    "(commentsExtended/commentsIds); every comment is listed as an open, "
                                    "top-level comment"})
    for n in sorted(parts):
        if segment_clauses.STORY_PART.match(n) and any(
                safe_docx.parse(parts[n]).find(".//" + q(t)) is not None for t in segment_clauses.REVISION_TAGS):
            warnings.append({"code": "revisions-outside-body",
                             "message": f"{n} has tracked changes; only the body is read"})
    return paras, comments, warnings


# ---------- text markup ----------
TOKEN = re.compile(r"(\\\[|\\\]|\[-|-\]|\[\+|\+\])")
OPENERS = {"[-": "del", "[+": "ins"}
CLOSERS = {"-]": "del", "+]": "ins"}


def _strip_html_comments(text):
    out, pos = [], 0
    while True:
        i = text.find("<!--", pos)
        if i < 0:
            break
        j = text.find("-->", i + 4)
        if j < 0:
            break
        out.append(text[pos:i])
        pos = j + 3
    out.append(text[pos:])
    return "".join(out)


def _tokens(pi, line, warnings):
    """Pieces of one text-markup paragraph, in linear time."""
    toks = TOKEN.split(line)  # text, token, text, token, ...
    later = {"del": [False] * (len(toks) + 1), "ins": [False] * (len(toks) + 1)}  # a closer at or after k?
    for k in range(len(toks) - 1, -1, -1):
        for kind in later:
            later[kind][k] = later[kind][k + 1] or (k % 2 == 1 and CLOSERS.get(toks[k]) == kind)
    pair, open_at = {}, None
    for k in range(1, len(toks), 2):
        t = toks[k]
        if t in OPENERS:
            if open_at is not None:
                if later[OPENERS[toks[open_at]]][k]:
                    raise MarkupError(f"paragraph {pi}: markup inside markup near {line[:60]!r}; "
                                      "write a literal bracket as \\[ or \\]")
                # the earlier opener never closes: it is literal text
            open_at = k
        elif t in CLOSERS and open_at is not None and OPENERS[toks[open_at]] == CLOSERS[t]:
            pair[open_at], open_at = k, None
    pieces, state, close_at, unmatched = [], "same", None, False
    for k, t in enumerate(toks):
        if k % 2 == 0:
            pieces.append({"state": state, "text": t})
        elif k in pair:
            state, close_at = OPENERS[t], pair[k]
        elif k == close_at:
            state, close_at = "same", None
        elif t in ("\\[", "\\]"):
            pieces.append({"state": state, "text": t[1]})
        else:
            pieces.append({"state": state, "text": t})
            unmatched |= state == "same"
    if unmatched:
        warnings.append({"code": "unmatched-markup", "paragraph": pi,
                         "message": "a markup bracket with no partner in its paragraph is kept as literal text"})
    for pc in pieces:
        pc.update({"author": None, "date": None, "rev": None, "fmt": None})
    return pieces


def read_text(data):
    try:
        text = data.decode("utf-8-sig")
    except UnicodeDecodeError as ex:
        raise MarkupError(f"text markup must be UTF-8: {ex}") from ex
    text = _strip_html_comments(text.replace("\r\n", "\n").replace("\r", "\n"))
    blocks = [b for b in re.split(r"\n[ \t]*\n", text) if b.strip()]
    paras, warnings = [], []
    for pi, block in enumerate(blocks):
        line = " ".join(s.strip() for s in block.strip().split("\n"))
        line = re.sub(r"^#{1,6}\s+", "", line).replace("**", "")
        para = _paragraph(_tokens(pi, line, warnings))
        if para["accepted"] and not para["original"]:
            para["mark"] = {"change": "inserted", "author": None, "date": None}
            para["joins_original"] = True
        elif para["original"] and not para["accepted"]:
            para["mark"] = {"change": "deleted", "author": None, "date": None}
            para["joins_accepted"] = True
        para["next"] = pi + 1 if pi + 1 < len(blocks) else None
        paras.append(para)
    return paras, warnings


# ---------- views: original / accepted index and clause ----------
def number_views(paras):
    """Set original_index, accepted_index, clause and accepted_clause on every paragraph.

    In a view, a paragraph whose mark that view removes (inserted mark when rejecting, deleted mark when
    accepting) joins the next sibling paragraph, as Word and ooxml_redline.accept_all join them; one with no
    text left in the view as well is not in it (index null). A .docx paragraph with no next sibling paragraph
    (before a table, last in a cell or in the body) cannot join: it stays, empty if nothing is left, as Word and
    accept_all / check_outputs.reject_all keep it. A paragraph in a row or cell the view removes is not in it
    (reject_all keeps an inserted row holding untracked text, an anomaly its check reports; the reader does
    not). Numbering follows segment_clauses.py on the joined paragraphs (Word numbering of the surviving,
    last paragraph's properties, else a typed number), and a paragraph not in the view takes the clause of the
    paragraph before it."""
    for view, joins, row, numpr in (("original", "joins_original", "row_ins", "numpr_original"),
                                    ("accepted", "joins_accepted", "row_del", "numpr_accepted")):
        groups, where, pending = [], {}, {}  # pending: next sibling index -> group it joins
        for i, p in enumerate(paras):
            carried = pending.pop(i, None)
            if p[row]:
                continue
            if p[joins] and not p[view] and not p["stuck"]:  # gone; a join into it passes to its next sibling
                if carried is not None and p["next"] is not None:
                    pending[p["next"]] = carried
                continue
            if carried is None:
                carried = len(groups)
                groups.append([])
            groups[carried].append(i)
            where[i] = carried
            if p[joins] and p["next"] is not None:
                pending[p["next"]] = carried
        numbers, counters, current = [], {}, None
        for members in groups:
            text = "".join(paras[i][view] for i in members).strip()
            if text and not any(paras[i]["txbx"] for i in members):
                num, _, _ = segment_clauses.clause_number(text, paras[members[-1]][numpr], counters)
                current = num or current
            numbers.append(current)
        last = None
        for i, p in enumerate(paras):
            g = where.get(i)
            if g is not None:
                last = numbers[g]
            p[view + "_index"] = g
            p["clause" if view == "original" else "accepted_clause"] = numbers[g] if g is not None else last


# ---------- change list ----------
def _anchor(pi, para, o0, o1, a0, a1):
    return {"paragraph": pi, "clause": para["clause"], "accepted_clause": para["accepted_clause"],
            "original": {"start": o0, "end": o1}, "accepted": {"start": a0, "end": a1}}


def collect(paras, infer_moves=False):
    """Group revision pieces into changes. Returns (changes, spans, warnings); spans[i] lists the combined
    (paragraph, start, end) ranges change i covers, for attaching comments."""
    raw, last_move = [], {}
    for pi, para in enumerate(paras):
        if para["quiet"]:
            continue
        pcs = para["pieces"]
        i = 0
        while i < len(pcs):
            pc, st = pcs[i], pcs[i]["state"]
            if st in ("same", "skip"):
                i += 1
                continue
            nxt = pcs[i + 1] if i + 1 < len(pcs) else None
            if (st in ("del", "ins") and nxt is not None and {st, nxt["state"]} == {"del", "ins"}
                    and nxt["author"] == pc["author"]):
                raw.append({"kind": "replace", "pi": pi, "first": i, "last": i + 1})
                i += 2
                continue
            kind = {"ins": "insert", "del": "delete", "fmt": "format"}.get(st, st)
            prev = last_move.get((pi, kind, pc["rev"])) if kind in ("move-from", "move-to") else None
            if prev is not None:
                prev["last"] = i  # one move range in one paragraph, even with an edit inside it
            else:
                raw.append({"kind": kind, "pi": pi, "first": i, "last": i})
                if kind in ("move-from", "move-to"):
                    last_move[(pi, kind, pc["rev"])] = raw[-1]
            i += 1
    warnings = []
    by_name = {}
    for r in raw:
        if r["kind"] in ("move-from", "move-to"):
            by_name.setdefault(paras[r["pi"]]["pieces"][r["first"]]["rev"], {"move-from": [], "move-to": []})[
                r["kind"]].append(r)
    for sides in by_name.values():
        for src, dst in zip(sides["move-from"], sides["move-to"]):
            src["kind"], src["mate"], dst["mate"] = "move", dst, src
        for r in sides["move-from"][len(sides["move-to"]):] + sides["move-to"][len(sides["move-from"]):]:
            r["kind"] = "delete" if r["kind"] == "move-from" else "insert"
            warnings.append({"code": "unpaired-move", "paragraph": r["pi"],
                             "message": f"moved text with no other end; reported as {'a delete' if r['kind'] == 'delete' else 'an insert'}"})
    if infer_moves:  # text markup only: identical text deleted and inserted is a move
        def text_of(r):
            return paras[r["pi"]]["pieces"][r["first"]]["text"].strip()
        anonymous = [r for r in raw if paras[r["pi"]]["pieces"][r["first"]]["author"] is None]
        inss = [r for r in anonymous if r["kind"] == "insert"]
        for d in (r for r in anonymous if r["kind"] == "delete"):
            if len(text_of(d)) < MIN_MOVE_CHARS:
                continue
            mate = next((n for n in inss if not n.get("mate") and n["pi"] != d["pi"] and text_of(n) == text_of(d)),
                        None)
            if mate is not None:
                d["kind"], d["mate"], mate["mate"] = "move", mate, d
    raw = [r for r in raw if not (r.get("mate") and r["kind"] != "move")]  # destinations live on the move
    for pi, para in enumerate(paras):
        if para.get("pformat"):
            raw.append({"kind": "format", "pi": pi, "first": None, "last": None, "pformat": para["pformat"]})
    raw.sort(key=lambda r: (r["pi"], -1 if r["first"] is None else r["first"]))

    def span(r):
        para = paras[r["pi"]]
        if r["first"] is None:  # the whole paragraph
            comb = para["pieces"][-1]["c"][1] if para["pieces"] else 0
            return (0, len(para["original"]), 0, len(para["accepted"]), 0, comb)
        a, b = para["pieces"][r["first"]], para["pieces"][r["last"]]
        return (a["o"][0], b["o"][1], a["a"][0], b["a"][1], a["c"][0], b["c"][1])

    changes, spans = [], []
    for n, r in enumerate(raw, 1):
        para, kind = paras[r["pi"]], r["kind"]
        o0, o1, a0, a1, c0, c1 = span(r)
        first = para["pieces"][r["first"]] if r["first"] is not None else None
        author, date = (r["pformat"][0], r["pformat"][1]) if first is None else (first["author"], first["date"])
        old = para["original"][o0:o1] if kind in ("delete", "replace", "move", "format") else None
        new = para["accepted"][a0:a1] if kind in ("insert", "replace", "format") else None
        to, cover = None, [(r["pi"], c0, c1)]
        if kind == "move":
            m = r["mate"]
            mo0, mo1, ma0, ma1, mc0, mc1 = span(m)
            to = _anchor(m["pi"], paras[m["pi"]], mo0, mo1, ma0, ma1)
            new = paras[m["pi"]]["accepted"][ma0:ma1]
            cover.append((m["pi"], mc0, mc1))
        fmt = None
        if kind == "format":
            fmt = r["pformat"][2] if first is None else json.loads(first["fmt"])
        changes.append({
            "id": f"c{n}", "kind": kind, "format_only": kind == "format",
            "anchor": _anchor(r["pi"], para, o0, o1, a0, a1), "to": to, "topics": [],
            "old_text": old, "new_text": new, "author": author, "date": date, "formatting": fmt, "comments": [],
        })
        spans.append(cover)
    return changes, spans, warnings


def _offset_in(pcs, c, which):
    """Map a combined offset to an original ('o') or accepted ('a') offset."""
    for pc in pcs:
        c0, c1 = pc["c"]
        if c <= c1:
            lo, hi = pc[which]
            return min(lo + max(0, c - c0), hi)
    return pcs[-1][which][1] if pcs else 0


def attach_comments(raw_comments, changes, spans, paras):
    out = []
    for n, k in enumerate(sorted(raw_comments, key=lambda k: (k["start"], k["end"])), 1):
        kid = f"k{n}"
        (ps, cs), (pe, ce) = k["start"], k["end"]
        hits = []
        for ch, sp in zip(changes, spans):
            for pi, a, b in sp:
                if (ps, cs) == (pe, ce):
                    hit = (pi, a) <= (ps, cs) <= (pi, b)
                else:
                    hit = (pi, a) < (pe, ce) and (ps, cs) < (pi, b)
                if hit:
                    hits.append(ch["id"])
                    ch["comments"].append(kid)
                    break
        quoted = []
        for pi in range(ps, pe + 1):
            pcs = paras[pi]["pieces"]
            lo = cs if pi == ps else 0
            hi = ce if pi == pe else (pcs[-1]["c"][1] if pcs else 0)
            quoted.append("".join(pc["text"][max(0, lo - pc["c"][0]):max(0, hi - pc["c"][0])]
                                  for pc in pcs if pc["state"] in IN_ORIGINAL))
        start, end = paras[ps], paras[pe]
        out.append({
            "id": kid, "author": k["author"], "date": k["date"], "text": k["text"],
            "anchor": {"paragraph": ps, "clause": start["clause"], "accepted_clause": start["accepted_clause"],
                       "end_paragraph": pe,
                       "original": {"start": _offset_in(start["pieces"], cs, "o"), "end": _offset_in(end["pieces"], ce, "o")},
                       "accepted": {"start": _offset_in(start["pieces"], cs, "a"), "end": _offset_in(end["pieces"], ce, "a")}},
            "quoted": "\n".join(quoted), "changes": hits,
        })
    return out


def check_clause_topics(m):
    if not isinstance(m, dict) or not all(
            isinstance(k, str) and isinstance(v, list) and all(isinstance(t, str) and TOPIC_RE.match(t) for t in v)
            for k, v in m.items()):
        raise MarkupError("--clause-topics must be a JSON object {clause number: [topic id, ...]} with topic ids "
                          "like msa.liability-cap")
    return m


def detect(path, data):
    if data[:4] == b"PK\x03\x04":
        return "docx"
    head = data.lstrip(b"\xef\xbb\xbf \t\r\n")[:8]
    markup_like = head.startswith(b"<") and not head.startswith(b"<!--")  # XML / Flat OPC; an HTML comment is fine
    if path.lower().endswith(NOT_A_PACKAGE_EXT) or markup_like or head.startswith((b"{\\rtf", b"\xd0\xcf\x11\xe0")):
        raise MarkupError("not a .docx package and not text markup (RTF, XML, legacy .doc or a damaged file?); "
                          "save it from Word as .docx")
    return "text-markup"


def read(path, clause_topics=None):
    size = os.path.getsize(path)
    if size > max(MAX_DOCX_BYTES, MAX_TEXT_BYTES):
        raise MarkupError(f"input is {size} bytes (limit {MAX_DOCX_BYTES})")
    with open(path, "rb") as f:
        data = f.read()
    fmt = detect(path, data)
    comments_raw, warnings = [], []
    if fmt == "docx":
        paras, comments_raw, warnings = read_docx(data)
    else:
        if len(data) > MAX_TEXT_BYTES:
            raise MarkupError(f"text markup is {len(data)} bytes (limit {MAX_TEXT_BYTES})")
        paras, warnings = read_text(data)
    number_views(paras)
    changes, spans, move_warnings = collect(paras, infer_moves=fmt == "text-markup")
    comments = attach_comments(comments_raw, changes, spans, paras)
    topics = check_clause_topics(clause_topics or {})
    for ch in changes:
        ch["topics"] = list(dict.fromkeys(topics.get(ch["anchor"]["clause"] or "", [])))
    present = {p["clause"] for p in paras if p["clause"]}
    unmatched = sorted(k for k in topics if k not in present)
    if unmatched:
        warnings.append({"code": "clause-topics-unmatched",
                         "message": f"--clause-topics names clauses the document does not have: {', '.join(unmatched)}"})
    touched = {pi for pi, p in enumerate(paras) if p["mark"] and not p["quiet"]}
    for sp in spans:
        touched.update(pi for pi, _, _ in sp)
    for k in comments:
        touched.update(range(k["anchor"]["paragraph"], k["anchor"]["end_paragraph"] + 1))
    return {
        "schema_version": SCHEMA_VERSION, "reader_version": READER_VERSION, "offset_unit": "codepoint",
        "source": {"format": fmt, "sha256": hashlib.sha256(data).hexdigest(), "bytes": len(data)},
        "paragraphs": [{"index": pi, "original_index": paras[pi]["original_index"],
                        "accepted_index": paras[pi]["accepted_index"], "clause": paras[pi]["clause"],
                        "accepted_clause": paras[pi]["accepted_clause"], "mark": paras[pi]["mark"],
                        "original": paras[pi]["original"], "accepted": paras[pi]["accepted"]}
                       for pi in sorted(touched)],
        "changes": changes, "comments": comments,
        "warnings": sorted(warnings + move_warnings, key=lambda w: (w.get("paragraph", -1), w["code"])),
    }


def load_clause_topics(path):
    with open(path, encoding="utf-8") as f:
        return check_clause_topics(json.load(f))


def main(argv=None):
    ap = argparse.ArgumentParser(description="Read the tracked changes and comments in a marked-up agreement.")
    ap.add_argument("input", help=".docx with tracked changes, or a UTF-8 text file with [-…-] / [+…+] markup")
    ap.add_argument("--clause-topics", help="JSON {clause number of the original document: [topic id, ...]}")
    a = ap.parse_args(argv)
    try:
        topics = load_clause_topics(a.clause_topics) if a.clause_topics else None
        result = read(a.input, topics)
    except (OSError, ValueError, json.JSONDecodeError, zipfile.BadZipFile, etree.XMLSyntaxError) as ex:
        print(json.dumps({"error": str(ex)}), file=sys.stderr)
        return 2
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
