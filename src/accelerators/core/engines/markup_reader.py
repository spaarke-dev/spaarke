"""markup_reader.py - read the changes and comments in a marked-up agreement as one change list.

Python 3 standard library + lxml only. Deterministic: no rating, no LLM, no network.

Usage:
  python markup_reader.py MARKED_UP.docx|MARKED_UP.md [--clause-topics MAP.json] > changes.json

Input:
  .docx  tracked changes (w:ins, w:del, w:moveFrom/w:moveTo, w:rPrChange, w:pPrChange) and comments.
  other  UTF-8 text markup: [-deleted-] and [+inserted+]. Paragraphs are blocks separated by blank lines;
         a block that is only an HTML comment is left out; '#' heading marks and '**' are removed. A deletion
         immediately followed by an insertion is a replace. A deletion and an insertion of the same text (at
         least 20 characters, in different paragraphs) are a move. Text markup has no authors, dates,
         formatting changes or comments.
  --clause-topics  JSON object {clause number: [topic id, ...]} (for example from the review's rows); each
                   change gets the topics of its anchor's clause.

Output (JSON on stdout): core/schemas/markup-changes.schema.json. Offsets count Unicode code points in the
paragraph texts the output lists. Exit codes: 0 ok, 2 bad input.
"""
import argparse
import hashlib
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

READER_VERSION = "0.1.0"
SCHEMA_VERSION = "0.1.0"
W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
MAX_TEXT_BYTES = 16 * 1024 * 1024
MIN_MOVE_CHARS = 20


def q(tag):
    return "{%s}%s" % (W, tag)


class MarkupError(ValueError):
    pass


# ---------- pieces ----------
# A paragraph is a list of pieces: {"state", "text", "author", "date", "rev", "fmt"}. state is one of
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
    """Join neighbouring pieces of the same state, author, date and formatting change (Word splits runs)."""
    out = []
    for pc in pieces:
        if not pc["text"]:
            continue
        prev = out[-1] if out else None
        if prev and all(prev[k] == pc[k] for k in ("state", "author", "date", "rev", "fmt")):
            prev["text"] += pc["text"]
        else:
            out.append(dict(pc))
    return out


# ---------- .docx ----------
TEXT_TAGS = (q("t"), q("delText"), q("tab"), q("br"))
MARK_TAGS = (q("commentRangeStart"), q("commentRangeEnd"), q("commentReference"),
             q("moveFromRangeStart"), q("moveFromRangeEnd"), q("moveToRangeStart"), q("moveToRangeEnd"))
REVISION_WRAPPERS = {q("ins"): "ins", q("del"): "del", q("moveFrom"): "move-from", q("moveTo"): "move-to"}


def _owner(el, stop):
    """Nearest ancestor w:p of el, and the revision wrappers between them (innermost first)."""
    wrappers = []
    for anc in el.iterancestors():
        if anc.tag == q("p"):
            return anc, wrappers
        if anc.tag in REVISION_WRAPPERS:
            wrappers.append(anc)
        if anc is stop:
            break
    return None, wrappers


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


def read_docx(data, path):
    parts = safe_docx.read_parts(path)
    doc = safe_docx.parse(parts["word/document.xml"])
    body = doc.find(q("body"))
    if body is None:
        raise MarkupError("word/document.xml has no body")
    paras = list(body.iter(q("p")))
    index = {p: i for i, p in enumerate(paras)}
    pieces = {i: [] for i in range(len(paras))}
    marks = []  # (kind, id, paragraph, position in pieces[paragraph] when it was seen)
    open_moves = {"from": {}, "to": {}}  # range id -> name, while the range is open
    warnings = []

    for el in body.iter(*(TEXT_TAGS + MARK_TAGS)):
        tag = el.tag
        if tag in (q("moveFromRangeStart"), q("moveToRangeStart")):
            open_moves["from" if "From" in tag else "to"][el.get(q("id"))] = el.get(q("name"))
            continue
        if tag in (q("moveFromRangeEnd"), q("moveToRangeEnd")):
            open_moves["from" if "From" in tag else "to"].pop(el.get(q("id")), None)
            continue
        p, wrappers = _owner(el, body)
        if p is None:
            continue
        pi = index[p]
        if tag in (q("commentRangeStart"), q("commentRangeEnd"), q("commentReference")):
            marks.append((etree.QName(tag).localname, el.get(q("id")), pi, len(pieces[pi])))
            continue
        if tag == q("t") or tag == q("delText"):
            text = el.text or ""
        elif tag == q("tab"):
            if el.getparent() is not None and el.getparent().tag != q("r"):
                continue  # a tab stop in w:tabs, not a tab character
            text = "\t"
        else:
            text = "\n"
        kinds = [REVISION_WRAPPERS[w.tag] for w in wrappers]
        added = any(k in ("ins", "move-to") for k in kinds)
        removed = any(k in ("del", "move-from") for k in kinds)
        author = date = rev = None
        fmt = None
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
                rev = next(reversed(names.values()), None) if names else None
                rev = rev or "#" + (wrappers[0].get(q("id")) or "")
        else:
            state = "same"
            run = next((a for a in el.iterancestors(q("r"))), None)
            rpr = run.find(q("rPr")) if run is not None else None
            chg = rpr.find(q("rPrChange")) if rpr is not None else None
            if chg is not None:
                state = "fmt"
                author, date = _meta(chg)
                fmt = json.dumps(_formatting(_props(rpr), _props(chg.find(q("rPr")))), sort_keys=True)
                rev = chg.get(q("id"))
        pieces[pi].append({"state": state, "text": text, "author": author, "date": date, "rev": rev, "fmt": fmt})

    # Comment marks were recorded by piece count; turn them into combined offsets after merging.
    para_data = {}
    for pi in range(len(paras)):
        raw = pieces[pi]
        bounds = []  # combined offset after each raw piece
        c = 0
        for pc in raw:
            c += len(pc["text"])
            bounds.append(c)
        merged = _merge(raw)
        original, accepted = _layout(merged)
        para_data[pi] = {"pieces": merged, "original": original, "accepted": accepted, "bounds": bounds}
        if any(pc["state"] == "skip" for pc in merged):
            warnings.append({"code": "inserted-then-deleted", "paragraph": pi,
                             "message": "text both inserted and deleted is in neither text and is not reported"})

    ppr_changes = []
    for pi, p in enumerate(paras):
        ppr = p.find(q("pPr"))
        chg = ppr.find(q("pPrChange")) if ppr is not None else None
        if chg is not None:
            author, date = _meta(chg)
            ppr_changes.append((pi, author, date, _formatting(_props(ppr), _props(chg.find(q("pPr"))))))

    comment_bodies = _comments_part(parts)
    positions = {}
    for kind, cid, pi, n in marks:
        bounds = para_data[pi]["bounds"]
        off = bounds[n - 1] if n else 0
        positions.setdefault(cid, {})[kind] = (pi, off)
    comments = []
    for cid, body_ in comment_bodies.items():
        pos = positions.get(cid, {})
        start = pos.get("commentRangeStart") or pos.get("commentReference")
        end = pos.get("commentRangeEnd") or pos.get("commentReference") or start
        if start is None:
            warnings.append({"code": "comment-not-anchored",
                             "message": f"comment {cid} has no range or reference in the body; left out"})
            continue
        comments.append({"word_id": cid, "start": start, "end": end, **body_})

    revised_outside = [n for n in parts if segment_clauses.STORY_PART.match(n)
                       and any(safe_docx.parse(parts[n]).find(".//" + q(t)) is not None
                               for t in segment_clauses.REVISION_TAGS)]
    for n in sorted(revised_outside):
        warnings.append({"code": "revisions-outside-body",
                         "message": f"{n} has tracked changes; only the body is read"})

    clauses = docx_clauses(path, len(paras))
    return para_data, ppr_changes, comments, clauses, warnings


def docx_clauses(path, n):
    numbers = {s["index"]: s["number"] for s in segment_clauses.segment(path)["sections"]}
    return _inherit(numbers, n)


def _inherit(numbers, n):
    out, cur = [], None
    for i in range(n):
        if numbers.get(i):
            cur = numbers[i]
        out.append(cur)
    return out


# ---------- text markup ----------
TOKEN = re.compile(r"\[-(.*?)-\]|\[\+(.*?)\+\]", re.S)
HTML_COMMENT = re.compile(r"^\s*<!--.*?-->\s*$", re.S)


def read_text(data):
    try:
        text = data.decode("utf-8-sig")
    except UnicodeDecodeError as ex:
        raise MarkupError(f"text markup must be UTF-8: {ex}") from ex
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    blocks = [b for b in re.split(r"\n[ \t]*\n", text) if b.strip() and not HTML_COMMENT.match(b)]
    para_data, numbers = {}, {}
    for pi, block in enumerate(blocks):
        line = " ".join(s.strip() for s in block.strip().split("\n"))
        line = re.sub(r"^#{1,6}\s+", "", line).replace("**", "")
        pieces, pos = [], 0
        for m in TOKEN.finditer(line):
            inner = m.group(1) if m.group(1) is not None else m.group(2)
            if re.search(r"\[[-+]|[-+]\]", inner):
                raise MarkupError(f"paragraph {pi}: nested markup in {m.group(0)[:40]!r}")
            pieces.append({"state": "same", "text": line[pos:m.start()]})
            if m.group(1) is not None:
                pieces.append({"state": "del", "text": m.group(1)})
            else:
                pieces.append({"state": "ins", "text": m.group(2)})
            pos = m.end()
        pieces.append({"state": "same", "text": line[pos:]})
        for pc in pieces:
            if pc["state"] == "same" and re.search(r"\[[-+]|[-+]\]", pc["text"]):
                raise MarkupError(f"paragraph {pi}: unbalanced or nested markup near {pc['text'][:40]!r}")
            pc.update({"author": None, "date": None, "rev": None, "fmt": None})
        merged = _merge(pieces)
        original, accepted = _layout(merged)
        para_data[pi] = {"pieces": merged, "original": original, "accepted": accepted}
        m = segment_clauses.NUM_RE.match(original.strip() or accepted.strip())
        if m:
            numbers[pi] = m.group("num").rstrip(".")
    return para_data, _inherit(numbers, len(blocks))


# ---------- change list ----------
def _anchor(pi, clause, pcs):
    return {"paragraph": pi, "clause": clause,
            "original": {"start": pcs[0]["o"][0], "end": pcs[-1]["o"][1]},
            "accepted": {"start": pcs[0]["a"][0], "end": pcs[-1]["a"][1]}}


def collect(para_data, clauses, ppr_changes=()):
    """Group revision pieces into changes. Returns (changes, spans): spans[i] = [(paragraph, c0, c1), ...]."""
    raw = []  # dicts with kind, pieces, paragraph
    for pi in sorted(para_data):
        pcs = para_data[pi]["pieces"]
        i = 0
        while i < len(pcs):
            pc = pcs[i]
            st = pc["state"]
            if st in ("same", "skip"):
                i += 1
                continue
            nxt = pcs[i + 1] if i + 1 < len(pcs) else None
            if (st in ("del", "ins") and nxt is not None and {st, nxt["state"]} == {"del", "ins"}
                    and nxt["author"] == pc["author"]):
                raw.append({"kind": "replace", "pi": pi, "pcs": [pc, nxt]})
                i += 2
                continue
            kind = {"ins": "insert", "del": "delete", "fmt": "format", "move-from": "move-from",
                    "move-to": "move-to"}[st]
            raw.append({"kind": kind, "pi": pi, "pcs": [pc]})
            i += 1
    warnings = []
    # Pair moves: .docx by range name; text markup by identical text (MIN_MOVE_CHARS or more, other paragraph).
    froms = [r for r in raw if r["kind"] == "move-from"]
    tos = [r for r in raw if r["kind"] == "move-to"]
    for r in froms:
        mate = next((t for t in tos if t["pcs"][0]["rev"] == r["pcs"][0]["rev"] and not t.get("mate")), None)
        if mate is not None:
            r["mate"], mate["mate"] = mate, r
            r["kind"] = "move"
        else:
            r["kind"] = "delete"
            warnings.append({"code": "unpaired-move", "paragraph": r["pi"],
                             "message": "moved-from text with no moved-to text; reported as a delete"})
    for t in tos:
        if not t.get("mate"):
            t["kind"] = "insert"
            warnings.append({"code": "unpaired-move", "paragraph": t["pi"],
                             "message": "moved-to text with no moved-from text; reported as an insert"})
    if not froms and not tos:  # text markup (or a .docx without moves): infer moves from identical text
        dels = [r for r in raw if r["kind"] == "delete" and r["pcs"][0]["author"] is None]
        inss = [r for r in raw if r["kind"] == "insert" and r["pcs"][0]["author"] is None]
        for d in dels:
            key = d["pcs"][0]["text"].strip()
            if len(key) < MIN_MOVE_CHARS:
                continue
            mate = next((n for n in inss if not n.get("mate") and n["pi"] != d["pi"]
                         and n["pcs"][0]["text"].strip() == key), None)
            if mate is not None:
                d["kind"], d["mate"], mate["mate"] = "move", mate, d
    raw = [r for r in raw if not (r.get("mate") and r["kind"] != "move")]  # destinations live on the move
    for pi, author, date, fmt in ppr_changes:
        text = para_data[pi]["accepted"]
        fake = {"o": (0, len(para_data[pi]["original"])), "a": (0, len(text)), "c": (0, 0),
                "author": author, "date": date, "text": text}
        raw.append({"kind": "format", "pi": pi, "pcs": [fake], "pformat": fmt})
    raw.sort(key=lambda r: (r["pi"], r["pcs"][0]["c"][0], r["kind"] != "format"))

    changes, spans = [], []
    for n, r in enumerate(raw, 1):
        pcs, kind = r["pcs"], r["kind"]
        first = pcs[0]
        removed = "".join(p["text"] for p in pcs if p.get("state") in ("del", "move-from"))
        added = "".join(p["text"] for p in pcs if p.get("state") in ("ins", "move-to"))
        to = None
        span = [(r["pi"], pcs[0]["c"][0], pcs[-1]["c"][1])]
        if kind == "move":
            m = r["mate"]
            to = _anchor(m["pi"], clauses[m["pi"]], m["pcs"])
            added = m["pcs"][0]["text"]
            span.append((m["pi"], m["pcs"][0]["c"][0], m["pcs"][-1]["c"][1]))
        if kind == "format":
            removed = added = first["text"]
            fmt = r.get("pformat") or json.loads(first["fmt"])
        else:
            fmt = None
        changes.append({
            "id": f"c{n}", "kind": kind, "format_only": kind == "format",
            "anchor": _anchor(r["pi"], clauses[r["pi"]], pcs), "to": to, "topics": [],
            "old_text": removed if kind in ("delete", "replace", "move", "format") else None,
            "new_text": added if kind in ("insert", "replace", "move", "format") else None,
            "author": first["author"], "date": first["date"], "formatting": fmt, "comments": [],
        })
        spans.append(span)
    return changes, spans, warnings


def _offset_in(pcs, c, which):
    """Map a combined offset to an original ('o') or accepted ('a') offset."""
    for pc in pcs:
        c0, c1 = pc["c"]
        if c <= c1:
            lo, hi = pc[which]
            return min(lo + max(0, c - c0), hi)
    return pcs[-1][which][1] if pcs else 0


def attach_comments(raw_comments, changes, spans, para_data, clauses):
    out = []
    raw_comments = sorted(raw_comments, key=lambda k: (k["start"], k["end"]))
    for n, k in enumerate(raw_comments, 1):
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
            pcs = para_data[pi]["pieces"]
            lo = cs if pi == ps else 0
            hi = ce if pi == pe else (pcs[-1]["c"][1] if pcs else 0)
            quoted.append("".join(pc["text"][max(0, lo - pc["c"][0]):max(0, hi - pc["c"][0])]
                                  for pc in pcs if pc["state"] in IN_ORIGINAL))
        sp_ps, sp_pe = para_data[ps]["pieces"], para_data[pe]["pieces"]
        out.append({
            "id": kid, "author": k["author"], "date": k["date"], "text": k["text"],
            "anchor": {"paragraph": ps, "clause": clauses[ps], "end_paragraph": pe,
                       "original": {"start": _offset_in(sp_ps, cs, "o"), "end": _offset_in(sp_pe, ce, "o")},
                       "accepted": {"start": _offset_in(sp_ps, cs, "a"), "end": _offset_in(sp_pe, ce, "a")}},
            "quoted": "\n".join(quoted), "changes": hits,
        })
    return out


def read(path, clause_topics=None):
    with open(path, "rb") as f:
        data = f.read()
    is_docx = data[:2] == b"PK"
    ppr_changes, raw_comments, warnings = (), [], []
    if is_docx:
        para_data, ppr_changes, raw_comments, clauses, warnings = read_docx(data, path)
    else:
        if len(data) > MAX_TEXT_BYTES:
            raise MarkupError(f"text markup is {len(data)} bytes (limit {MAX_TEXT_BYTES})")
        para_data, clauses = read_text(data)
    changes, spans, move_warnings = collect(para_data, clauses, ppr_changes)
    comments = attach_comments(raw_comments, changes, spans, para_data, clauses)
    for ch in changes:
        ch["topics"] = list(dict.fromkeys((clause_topics or {}).get(ch["anchor"]["clause"] or "", [])))
    touched = set()
    for sp in spans:
        touched.update(pi for pi, _, _ in sp)
    for k in comments:
        touched.update(range(k["anchor"]["paragraph"], k["anchor"]["end_paragraph"] + 1))
    return {
        "schema_version": SCHEMA_VERSION, "reader_version": READER_VERSION,
        "source": {"format": "docx" if is_docx else "text-markup", "sha256": hashlib.sha256(data).hexdigest(),
                   "bytes": len(data)},
        "paragraphs": [{"index": pi, "clause": clauses[pi], "original": para_data[pi]["original"],
                        "accepted": para_data[pi]["accepted"]} for pi in sorted(touched)],
        "changes": changes, "comments": comments,
        "warnings": sorted(warnings + move_warnings, key=lambda w: (w.get("paragraph", -1), w["code"])),
    }


def load_clause_topics(path):
    with open(path, encoding="utf-8") as f:
        m = json.load(f)
    if not isinstance(m, dict) or not all(isinstance(k, str) and isinstance(v, list)
                                          and all(isinstance(t, str) for t in v) for k, v in m.items()):
        raise MarkupError("--clause-topics must be a JSON object {clause: [topic id, ...]}")
    return m


def main(argv=None):
    ap = argparse.ArgumentParser(description="Read the tracked changes and comments in a marked-up agreement.")
    ap.add_argument("input", help=".docx with tracked changes, or a UTF-8 text file with [-…-] / [+…+] markup")
    ap.add_argument("--clause-topics", help="JSON {clause number: [topic id, ...]}")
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
