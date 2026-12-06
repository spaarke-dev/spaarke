"""playbook_parse.py - parse a Markdown legal playbook into JSON and enforce the format contract.

Python 3 standard library only.

Usage:
  python playbook_parse.py PLAYBOOK.md --topics topics.json [--side <side> | --no-side] [--profile legal-profile.md] > playbook.json

House positions (--profile): the attorney's own positions, recorded by spaarke-accelerator-setup in the profile's
"## House positions" section, one per line as "<topic id>: <position>". They override the playbook's position on
their topic. A line whose id belongs to another practice (another prefix) is not for this review and is skipped; a
line with no topic id, or an unknown id of this practice, is reported under "unmapped_house_positions" for the skill
to place by judgment. Problems in the profile never fail the parse: the playbook is still valid.

Format (see references/playbook-format.md):
  # Playbook: NDA - Mutual
  Version: 1.0 | Owner: <name> | Effective: 2026-11-01 | Jurisdiction default: Delaware | Side: mutual | Status: <text>

  ## topic: nda.term
  Preferred: ...
  Fallback: ...
  Prohibited / escalate: ...
  If missing: ...          (optional: what to do when the agreement has no clause on the topic)
  Model language: "..."
  Rationale: ...
  Priority: High

Rules (closed sets; ambiguous input is rejected, never guessed):
  - every topic id must exist in the catalogue; duplicates are errors;
  - field labels are exactly those above; each topic needs Preferred and Priority;
  - Priority is High, Medium or Low;
  - header needs Version and Side; Side is one of the catalogue's sides, the union of its topics' sides (mutual,
    disclosing or receiving for NDAs; customer/supplier, customer/provider, licensor/licensee or controller/processor
    for other contract types). A catalogue whose topics declare no sides falls back to the NDA sides.
Catalogue topics the playbook does not cover are reported as "silent" (the skill must say so).
A field that holds only "n/a", "none" or "-" (any case) is empty. For Model language the topic then also carries
"model_language_na": true (set on purpose: the release gate treats it as complete, not missing).

Verbatim model language (--check-plan EDIT_PLAN.json): prints {"checked": n, "violations": [...]} instead of the
playbook. For every edit whose topic has model language and whose new text is a whole clause (an insertion with
"after", or find "*" with a replacement other than "Intentionally Omitted."), the model language must appear in that
text word for word (whitespace and curly/straight quotes ignored). Surgical find/replace edits are not checked.
Exit codes: 0 ok, 2 bad input, 3 playbook violates the format, 4 --check-plan found violations.
"""
import argparse
import json
import re
import sys

FIELDS = {
    "preferred": "preferred",
    "fallback": "fallback",
    "prohibited / escalate": "escalate",
    "if missing": "if_missing",
    "model language": "model_language",
    "rationale": "rationale",
    "priority": "priority",
}
HEADER_KEYS = {"version": "version", "owner": "owner", "effective": "effective",
               "jurisdiction default": "jurisdiction_default", "side": "side", "status": "status"}
SIDES = {"mutual", "disclosing", "receiving"}  # NDA sides; the fallback when a catalogue declares none
PRIORITIES = {"High", "Medium", "Low"}
TOPIC_RE = re.compile(r"^##\s+topic:\s*(?P<id>\S+)\s*$")
FIELD_RE = re.compile(r"^(?P<label>[A-Za-z][A-Za-z /]*?):\s*(?P<value>.*)$")


NA_VALUES = ("n/a", "none", "-")  # a field holding only one of these (any case) is empty on purpose


def is_na(value):
    return bool(value) and value.strip().lower() in NA_VALUES


class FormatError(Exception):
    pass


def allowed_sides(catalogue_ids):
    """The sides a playbook for this catalogue may name: the union of its topics' sides, or SIDES when none."""
    found = set().union(*catalogue_ids.values()) if catalogue_ids else set()
    return found or set(SIDES)


REPEATED_VERSION_RE = re.compile(r"(?i)\b(v\d+(?:\.\d+)*)(?:\s+\1(?!\.?\d))+")  # 'v1 v1.2' is not a repeat


def standards_line(title, version):
    """The provenance 'Standards:' text for a customer playbook, naming the version once.

    Playbook titles often end in their version ('Spaarke NDA – Mutual v1.2'), so '<title> v<version>'
    printed it twice ('v1.2 v1.2'). The skills copy this value instead of composing the line."""
    t, v = (title or "").strip(), (version or "").strip()
    if v and not re.search(r"(?i)(?:^|[\s(])(?:v|version\s*)?" + re.escape(v) + r"\)?$", t):
        t = f"{t} v{v}"
    return f"{t} (customer playbook)"


def collapse_repeated_version(text):
    """'Mutual v1.2 v1.2' -> 'Mutual v1.2'. Renderers apply it to model-written provenance text."""
    return REPEATED_VERSION_RE.sub(r"\1", text) if isinstance(text, str) else text


def parse(text, catalogue_ids, side_filter=None, require_side=True):
    """require_side=False for a non-contract document type (no parties' sides, backlog X14): Side may be omitted,
    and silent topics are then computed over the whole catalogue."""
    errors, lines = [], text.splitlines()
    title, meta, topics, cur, field = None, {}, [], None, None
    intro = []  # free text between the header and the first topic (scope / introduction)
    for n, raw in enumerate(lines, 1):
        line = raw.rstrip()
        if not line.strip():
            field = None  # a field ends at a blank line
            continue
        if line.startswith("# ") and title is None:
            m = re.match(r"^#\s+Playbook:\s*(.+)$", line)
            if not m:
                errors.append(f"line {n}: title must be '# Playbook: <name>'")
            title = m.group(1).strip() if m else line[2:].strip()
            continue
        if title is not None and not meta and cur is None and (
                line.lower().startswith("version:") or "|" in line):
            for part in line.split("|"):
                if ":" not in part:
                    errors.append(f"line {n}: header part {part.strip()!r} has no label")
                    continue
                k, v = part.split(":", 1)
                key = HEADER_KEYS.get(k.strip().lower())
                if key is None:
                    errors.append(f"line {n}: unknown header label {k.strip()!r}")
                else:
                    meta[key] = v.strip()
            continue
        tm = TOPIC_RE.match(line)
        if tm:
            cur = {"id": tm.group("id"), "line": n}
            topics.append(cur)
            field = None
            continue
        if line.startswith("#"):
            errors.append(f"line {n}: unexpected heading {line[:40]!r} (topics use '## topic: <id>')")
            cur, field = None, None
            continue
        if cur is None:
            if title is not None:
                intro.append(line.strip())  # free text before the first topic is allowed (introduction)
            continue
        fm = FIELD_RE.match(line)
        if fm and fm.group("label").strip().lower() in FIELDS:
            field = FIELDS[fm.group("label").strip().lower()]
            if field in cur:
                errors.append(f"line {n}: topic {cur['id']} repeats field {fm.group('label')!r}")
            cur[field] = fm.group("value").strip()
        elif fm and field is None:
            errors.append(f"line {n}: unknown field label {fm.group('label')!r} in topic {cur['id']}")
        elif field is not None:
            cur[field] = (cur[field] + " " + line.strip()).strip()
        else:
            errors.append(f"line {n}: text outside a field in topic {cur['id']}")

    if title is None:
        errors.append("missing '# Playbook: <name>' title")
    for k in ("version", "side") if require_side else ("version",):
        if k not in meta:
            errors.append(f"header is missing {k!r}")
    sides = allowed_sides(catalogue_ids)
    if meta.get("side") and meta["side"].lower() not in sides:
        errors.append(f"side {meta['side']!r} is not one of {sorted(sides)}")
    elif (side_filter and meta.get("side") and meta["side"].lower() not in SIDES
          and side_filter.lower() != meta["side"].lower()):
        # A one-sided contract playbook (customer, licensee, ...) holds that side's positions only; using it for the
        # other side would apply the wrong positions silently. NDA sides keep their old behaviour (mutual playbooks).
        errors.append(f"playbook is for side {meta['side'].lower()!r}; it cannot be used for side {side_filter!r}")
    seen = set()
    for t in topics:
        tid = t["id"]
        if tid in seen:
            errors.append(f"line {t['line']}: duplicate topic {tid}")
        seen.add(tid)
        if tid not in catalogue_ids:
            errors.append(f"line {t['line']}: unknown topic id {tid} (not in topics catalogue)")
        if not t.get("preferred"):
            errors.append(f"line {t['line']}: topic {tid} has no Preferred position")
        if t.get("priority") not in PRIORITIES:
            errors.append(f"line {t['line']}: topic {tid} priority {t.get('priority')!r} is not High/Medium/Low")
        ml = t.get("model_language", "").strip().strip('"“”').strip()
        t["model_language"] = None if is_na(ml) else (ml or None)
        if is_na(ml):
            t["model_language_na"] = True  # deliberately "n/a": no model wording is meant to exist (release gate)
        for f in ("fallback", "escalate", "if_missing", "rationale"):
            t.setdefault(f, None)
            if t[f] and is_na(t[f]):
                t[f] = None
    if errors:
        raise FormatError(errors)
    side = meta["side"].lower() if meta.get("side") else None
    for_side = side_filter or side
    relevant = {i for i, sides in catalogue_ids.items() if for_side is None or for_side in sides}
    silent = sorted(relevant - seen)
    for t in topics:
        t.pop("line", None)
    if side:
        meta["side"] = side
    return {"title": title, "meta": meta, "standards_line": standards_line(title, meta.get("version")),
            "intro": " ".join(intro), "topics": topics, "silent_topics": silent}


HOUSE_HEADING_RE = re.compile(r"^##\s+House positions\s*$", re.IGNORECASE)
SECTION_END_RE = re.compile(r"^#{1,2}\s")  # a '###' line inside the section is a note, not the end of it
# The id may come wrapped in Markdown emphasis or code (`nda.x`, **nda.x**) and in any case; it is normalised.
HOUSE_LINE_RE = re.compile(r"^[`*_]*(?P<id>[A-Za-z][A-Za-z0-9]*\.[A-Za-z0-9][A-Za-z0-9-]*)[`*_]*\s*:\s*(?P<text>\S.*)$")
LIST_MARKER_RE = re.compile(r"^(?:[-*•]|\d+[.)])\s+")
HOUSE_NONE = {"(none)", "none", "n/a", "-", "[pending]", "[default]"}
# Every practice the accelerator ships (topics.yaml id prefixes). A line whose prefix is one of these but not this
# review's belongs to another practice and is skipped quietly; any other prefix is a typo and is reported.
PRACTICE_PREFIXES = {"nda", "lh", "msa", "svc", "lic", "dpa"}


def house_positions(profile_text, catalogue_ids):
    """The profile's '## House positions' entries for this catalogue's practice.

    Returns (positions, unmapped, warnings): positions = [{topic, position}] in profile order (a repeated topic keeps
    the last line, with a warning); unmapped = lines the skill must place by judgment (no topic id, or an id of this
    practice that the catalogue does not know). Ids of another practice (prefix not in the catalogue) are skipped."""
    prefixes = {i.split(".", 1)[0] for i in catalogue_ids}
    by_topic, unmapped, warnings, inside = {}, [], [], False
    for raw in profile_text.splitlines():
        line = raw.strip()
        if HOUSE_HEADING_RE.match(line):
            inside = True
            continue
        if not inside:
            continue
        if SECTION_END_RE.match(line):
            break  # the next section ends it
        if line.startswith((">", "#")):
            continue  # a note (the template's explanation) or a sub-heading, never a position
        line = LIST_MARKER_RE.sub("", line).strip()
        line = re.sub(r"\s*\[(?:DEFAULT|PENDING)\]\s*$", "", line, flags=re.IGNORECASE).strip()  # setup's markers
        if not line or line.lower() in HOUSE_NONE:
            continue
        m = HOUSE_LINE_RE.match(line)
        if not m:
            unmapped.append(line)
            continue
        tid, text = m.group("id").lower(), m.group("text").strip()
        prefix = tid.split(".", 1)[0]
        if prefix not in prefixes:
            if prefix in PRACTICE_PREFIXES:
                continue  # another practice's house position
            warnings.append(f"house position {tid!r} has no known practice prefix ({', '.join(sorted(prefixes))}); "
                            f"check the topic id")
            unmapped.append(line)
            continue
        if tid not in catalogue_ids:
            warnings.append(f"house position topic {tid} is not in the topics catalogue")
            unmapped.append(line)
            continue
        if tid in by_topic:
            warnings.append(f"house position topic {tid} appears twice; the later line is used")
            del by_topic[tid]
        by_topic[tid] = text
    return [{"topic": t, "position": p} for t, p in by_topic.items()], unmapped, warnings


def apply_house_positions(result, positions, unmapped, warnings):
    """Add the house positions to a parse result: each matching topic carries 'house_position', and 'house_suffix'
    is the text the provenance line appends after the standards text (empty when there are none)."""
    by_topic = {h["topic"]: h["position"] for h in positions}
    for t in result["topics"]:
        if t["id"] in by_topic:
            t["house_position"] = by_topic[t["id"]]
    result["house_positions"] = positions
    result["unmapped_house_positions"] = unmapped
    result["house_position_warnings"] = warnings
    n = len(positions) + len(unmapped)
    result["house_suffix"] = (f" + {n} house position{'s' if n != 1 else ''}"
                              + (f" ({', '.join(h['topic'] for h in positions)})" if positions else "")) if n else ""
    return result


def load_catalogue(path):
    with open(path, encoding="utf-8") as f:
        cat = json.load(f)
    return {t["id"]: set(t.get("sides", [])) for t in cat["topics"] if t.get("status", "active") != "retired"}


_QUOTES = str.maketrans({"‘": "'", "’": "'", "‚": "'", "‛": "'",
                         "“": '"', "”": '"', "„": '"', "‟": '"'})
OMITTED_RE = re.compile(r"^intentionally omitted\.?$", re.IGNORECASE)


def normalise_wording(text):
    """Whitespace collapsed and curly quotes made straight, so wording compares the way a reader reads it."""
    return " ".join((text or "").translate(_QUOTES).split())


def whole_clause_text(edit):
    """The new text of an edit that writes a whole clause, else None.

    A whole clause is an insertion ('after' + 'insert') or a whole-paragraph replacement ('find' '*' with a non-empty
    'replace'). A surgical find/replace inside a paragraph, a deletion, a comment-only entry and the deletion idiom
    'Intentionally Omitted.' are not whole-clause wording."""
    if edit.get("after") and edit.get("insert"):
        return edit["insert"]
    if edit.get("find") == "*" and edit.get("replace") and not OMITTED_RE.match(edit["replace"].strip()):
        return edit["replace"]
    return None


def check_plan(plan, topics):
    """Design rule 5.7-14: a whole clause written for a topic that has model language uses it word for word.

    topics = the parsed playbook's topics. Returns (checked, violations): checked = whole-clause edits whose topic
    has model language; violations = [{edit, topic, reason}] (edit = index in plan['edits'], from 0)."""
    model = {t["id"]: normalise_wording(t["model_language"]) for t in topics if t.get("model_language")}
    checked, violations = 0, []
    for i, edit in enumerate(plan.get("edits", [])):
        topic = edit.get("topic")
        text = whole_clause_text(edit) if topic in model else None
        if text is None:
            continue
        checked += 1
        if model[topic] not in normalise_wording(text):
            violations.append({"edit": i, "topic": topic,
                               "reason": "the clause does not contain the playbook's model language word for word"})
    return checked, violations


def main(argv=None):
    ap = argparse.ArgumentParser(description="Parse and validate a Markdown legal playbook.")
    ap.add_argument("playbook")
    ap.add_argument("--topics", required=True, help="topics.json catalogue shipped in the skill's references/")
    ap.add_argument("--side", help="report silent topics for this side (one of the catalogue's sides)")
    ap.add_argument("--no-side", action="store_true",
                    help="non-contract document type (for example a legal hold notice): the header needs no Side")
    ap.add_argument("--profile", help="the attorney profile (legal-profile.md): apply its '## House positions'")
    ap.add_argument("--check-plan", metavar="EDIT_PLAN.json",
                    help="instead of printing the playbook, check the edit plan: every whole clause written for a topic "
                         "with model language must contain it verbatim (exit 4 lists the violations)")
    a = ap.parse_args(argv)
    try:
        with open(a.playbook, encoding="utf-8-sig") as f:
            text = f.read()
        cat = load_catalogue(a.topics)
    except (OSError, ValueError, KeyError) as ex:
        print(json.dumps({"error": str(ex)}), file=sys.stderr)
        return 2
    if a.side is not None:
        a.side = a.side.lower()
        if a.side not in allowed_sides(cat):
            print(json.dumps({"error": f"--side {a.side!r} is not one of {sorted(allowed_sides(cat))}"}),
                  file=sys.stderr)
            return 2
    try:
        result = parse(text, cat, a.side, require_side=not a.no_side)
    except FormatError as ex:
        print(json.dumps({"error": "playbook format", "details": ex.args[0]}, indent=1), file=sys.stderr)
        return 3
    if a.check_plan:
        try:
            with open(a.check_plan, encoding="utf-8-sig") as f:
                plan = json.load(f)
            if not isinstance(plan, dict) or not isinstance(plan.get("edits", []), list):
                raise ValueError("the edit plan must be an object with an 'edits' list")
        except (OSError, ValueError) as ex:
            print(json.dumps({"error": f"edit plan {a.check_plan}: {ex}"}), file=sys.stderr)
            return 2
        checked, violations = check_plan(plan, result["topics"])
        sys.stdout.reconfigure(encoding="utf-8")
        print(json.dumps({"checked": checked, "violations": violations}, ensure_ascii=False, indent=1))
        for v in violations:
            print(f"edits[{v['edit']}] topic {v['topic']}: {v['reason']}", file=sys.stderr)
        return 4 if violations else 0
    if a.profile:
        # Problems in the profile never fail the parse: the playbook is valid, so the review goes on without them.
        try:
            with open(a.profile, encoding="utf-8-sig") as f:
                found = house_positions(f.read(), cat)
        except (OSError, UnicodeDecodeError) as ex:
            found = ([], [], [f"profile {a.profile} could not be read ({type(ex).__name__}: {ex}); "
                              f"no house positions applied"])
        apply_house_positions(result, *found)
    sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
