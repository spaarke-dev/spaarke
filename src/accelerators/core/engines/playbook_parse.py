"""playbook_parse.py - parse a Markdown legal playbook into JSON and enforce the format contract.

Python 3 standard library only.

Usage:
  python playbook_parse.py PLAYBOOK.md --topics topics.json [--side <side> | --no-side] [--profile legal-profile.md]
         [--baseline] [--check-plan EDIT_PLAN.json] > playbook.json

House positions (--profile): the attorney's own positions, recorded by spaarke-accelerator-setup in the profile's
"## House positions" section, one per line as "<topic id>: <position>". They override the playbook's position on
their topic. A line whose id belongs to another practice (another prefix) is not for this review and is skipped; a
line with no topic id, or an unknown id of this practice, is reported under "unmapped_house_positions" for the skill
to place by judgment. Problems in the profile never fail the parse: the playbook is still valid.

Format (the Spaarke playbook format; playbook-format.md describes it in the skills that ship it):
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

Verbatim model language (--check-plan EDIT_PLAN.json): prints {"checked", "violations", "warnings", "unchecked",
"skipped"} instead of the playbook. A whole clause is find "*" with a replacement other than a deletion idiom
("Intentionally Omitted.", "[Intentionally Omitted]", "Reserved."), or an insertion ("after" + "insert") that adds
at least one full sentence (a capitalised run of 8 or more words ending in . ! or ?); an inserted phrase is not a
whole clause. A whole clause written for a topic with model language is judged sentence by sentence: each of its
sentences must be a model-language sentence word for word (case, whitespace, quote and dash styles, zero-width
characters, a leading enumeration such as "1.", "Section 5." or "(a)", and the outer punctuation are ignored), in
the model's order, none of them twice. All the model-language sentences pass. Only some of them, as a playbook's
"If missing" line may direct (its first sentence only), is listed in "warnings" ("partial model language"). Party
role names (Receiving Party / Recipient / Receiver, Disclosing Party / Discloser, with or without "the") may follow
the agreement's own defined terms, and a U.S. state name (District of Columbia included; a "<Name> County", Parish
or Borough beside one goes with it) may be another, a party's home state: each is listed in "warnings", the county
as not verified. Anything else is a violation: new wording or words added around the model language, a sentence out
of order or repeated, a heading, a changed county or jurisdiction with no state swapped, a literal placeholder such
as "<state>". Sentences break at . ! or ? before a capital letter; U.S.C., e.g., i.e., Inc., Ltd., St. and the like,
a leading enumeration, "§" and "(a)" do not end one.
An insertion of a full sentence on a topic whose model language is "n/a" (no clause is meant to exist) is listed in
"warnings": it may only narrow the document's own clause.
A whole clause with no topic, or a topic the playbook does not have, is listed in "unchecked". With --profile, a
topic that has a house position is not held to the playbook's model language: its edits are listed in "skipped".
Surgical find/replace edits are not checked.

Baseline (--baseline, or automatically for a shipped references/baseline-*.md or for a file whose text is one of
them, such as the package's copy in Playbook master; line endings and a BOM are ignored): the standards_line is the Spaarke
baseline line, "Spaarke baseline positions (not tailored) v<version>" for a mutual baseline and "Spaarke baseline
positions, <side> (not tailored) v<version>" for a one-sided one (for example receiving or disclosing), + ", applied to
a <side> review" when --side differs from the baseline's side, and the output carries "baseline": true.
Exit codes: 0 ok, 2 bad input, 3 playbook violates the format, 4 --check-plan found violations.
"""
import argparse
import json
import os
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


BASELINE_FILE_RE = re.compile(r"^baseline-[a-z0-9-]+\.md$", re.IGNORECASE)


def is_shipped_baseline(path):
    """True for the Spaarke baseline a skill ships: references/baseline-<side>.md."""
    full = os.path.abspath(path)
    return bool(BASELINE_FILE_RE.match(os.path.basename(full))) and \
        os.path.basename(os.path.dirname(full)).lower() == "references"


# The skill's own references/ folder: this script ships in <skill>/scripts/, the baselines in <skill>/references/.
SHIPPED_REFERENCES = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "references")


def _same_text(text):
    """Text as compared with a shipped baseline: no BOM, LF line endings, no trailing whitespace at the end."""
    return text.lstrip("﻿").replace("\r\n", "\n").replace("\r", "\n").rstrip()


def matching_shipped_baseline(text, references=None):
    """The file name of the shipped references/baseline-*.md whose text equals this playbook's (line endings, a BOM
    and trailing whitespace at the end ignored), else None. A copy of a Spaarke baseline found elsewhere (the package's
    Playbook master folder) is then still the baseline, not a customer playbook."""
    folder = references or SHIPPED_REFERENCES
    try:
        names = sorted(n for n in os.listdir(folder) if BASELINE_FILE_RE.match(n))
    except OSError:
        return None
    want = _same_text(text)
    for name in names:
        try:
            with open(os.path.join(folder, name), encoding="utf-8-sig") as f:
                if _same_text(f.read()) == want:
                    return name
        except (OSError, UnicodeDecodeError):
            continue
    return None


def baseline_standards_line(version, baseline_side=None, review_side=None):
    """The provenance 'Standards:' text for the Spaarke baseline (standards-protocol.md), never 'customer playbook'.
    A one-sided baseline names its side ('Spaarke baseline positions, receiving (not tailored) v1.0'); the mutual one
    does not."""
    side = (baseline_side or "").strip().lower()
    label = "Spaarke baseline positions" + (f", {side}" if side and side != "mutual" else "")
    line = f"{label} (not tailored) v{(version or '').strip()}"
    if review_side and baseline_side and review_side.lower() != baseline_side.lower():
        line += f", applied to a {review_side.lower()} review"
    return line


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


_NORMALISE = str.maketrans({
    "‘": "'", "’": "'", "‚": "'", "‛": "'", "′": "'", "‹": "'", "›": "'",  # quotes, prime, single guillemets
    "“": '"', "”": '"', "„": '"', "‟": '"', "″": '"', "«": '"', "»": '"',  # double quotes, double prime, guillemets
    "‐": "-", "‑": "-", "‒": "-", "–": "-", "—": "-", "―": "-", "−": "-",  # hyphens, en/em dashes, minus
    "​": None, "‌": None, "‍": None, "⁠": None, "﻿": None, "­": None,  # invisible
})
DASH_SPACE_RE = re.compile(r"\s*-\s*")  # 'a — b', 'a—b' and 'a - b' read the same
# Deletion idioms: 'Intentionally Omitted.', '[Intentionally Omitted]', 'Reserved.', '[Reserved]' (any case)
OMITTED_RE = re.compile(r"^\[?\s*(?:intentionally\s+omitted|reserved)\s*\.?\s*\]?\s*\.?$", re.IGNORECASE)
SENTENCE_END_RE = re.compile(r"[.!?][\"')\]]*(?=\s|$)")
SENTENCE_START_RE = re.compile(r"^(?:\([A-Za-z0-9]{1,4}\)\s*)?[\"'(\[]*[A-Z]")  # '(a) The ...' starts a sentence
WORD_RE = re.compile(r"[A-Za-z0-9]+(?:['-][A-Za-z0-9]+)*")
MIN_SENTENCE_WORDS = 8
# Party role names an agreement may define in its own words; normalised to one token per role for the comparison
ROLE_RE = re.compile(r"\b(?:the\s+)?(receiving party|recipient|receiver|disclosing party|discloser)\b")
ROLE_TOKEN = {"receiving party": "<receiving-party>", "recipient": "<receiving-party>",
              "receiver": "<receiving-party>", "disclosing party": "<disclosing-party>",
              "discloser": "<disclosing-party>"}


def normalise_wording(text):
    """Whitespace collapsed; quote, prime, guillemet and dash styles unified; zero-width characters removed: wording
    compares the way a reader reads it."""
    return DASH_SPACE_RE.sub("-", " ".join((text or "").translate(_NORMALISE).split()))


def adds_full_sentence(text):
    """True when the text holds at least one full sentence: a capitalised run of MIN_SENTENCE_WORDS or more words
    ending in . ! or ?. A phrase completing the agreement's own sentence is not one."""
    t, start = normalise_wording(text), 0
    for m in SENTENCE_END_RE.finditer(t):
        segment, start = t[start:m.end()].strip(), m.end()
        if SENTENCE_START_RE.match(segment) and len(WORD_RE.findall(segment)) >= MIN_SENTENCE_WORDS:
            return True
    return False


def whole_clause_text(edit):
    """The new text of an edit that writes a whole clause, else None.

    A whole clause is a whole-paragraph replacement ('find' '*' with a non-empty 'replace') or an insertion ('after' +
    'insert') that adds at least one full sentence. An inserted phrase, a surgical find/replace inside a paragraph, a
    deletion, a comment-only entry and the deletion idioms (OMITTED_RE) are not whole-clause wording."""
    if edit.get("after") and isinstance(edit.get("insert"), str) and adds_full_sentence(edit["insert"]):
        return edit["insert"]
    if edit.get("find") == "*" and isinstance(edit.get("replace"), str) and edit["replace"].strip() \
            and not OMITTED_RE.match(edit["replace"].strip()):
        return edit["replace"]
    return None


def _comparable(text):
    return normalise_wording(text).lower()


def _model_key(model_language):
    """The model language as compared: lower case, without its leading and trailing punctuation and whitespace."""
    return re.sub(r"^[\W_]+|[\W_]+$", "", _comparable(model_language))


def _roles(text):
    return ROLE_RE.sub(lambda m: ROLE_TOKEN[m.group(1)], text)


# A playbook's Preferred or "If missing" line may direct the home state of a party in place of the model language's
# state. Only these names count as a jurisdiction (a fixed list, never any proper noun); a county counts next to a
# state name.
US_STATES = (
    "Alabama", "Alaska", "Arizona", "Arkansas", "California", "Colorado", "Connecticut", "Delaware", "Florida",
    "Georgia", "Hawaii", "Idaho", "Illinois", "Indiana", "Iowa", "Kansas", "Kentucky", "Louisiana", "Maine", "Maryland",
    "Massachusetts", "Michigan", "Minnesota", "Mississippi", "Missouri", "Montana", "Nebraska", "Nevada",
    "New Hampshire", "New Jersey", "New Mexico", "New York", "North Carolina", "North Dakota", "Ohio", "Oklahoma",
    "Oregon", "Pennsylvania", "Rhode Island", "South Carolina", "South Dakota", "Tennessee", "Texas", "Utah", "Vermont",
    "Virginia", "Washington", "West Virginia", "Wisconsin", "Wyoming", "District of Columbia")
_STATE_ALT = "|".join(re.escape(s) for s in sorted(US_STATES, key=len, reverse=True))
STATE_RE = re.compile(r"\b(" + _STATE_ALT + r")\b", re.IGNORECASE)
# "<Name> County" (or Parish, Borough) beside a state name: "New Castle County, Delaware", "St. Louis County, Missouri"
COUNTY_RE = re.compile(r"\b((?:(?:St\.|[A-Z][A-Za-z'-]+)\s){1,2}(?:County|Parish|Borough))(?=,?\s+(?:"
                       + _STATE_ALT + r")\b)")
COUNTY_GAP_RE = re.compile(r",?\s+")
# A literal placeholder such as "<state>", "<County>" or "<receiving-party>" is not wording a clause may carry
PLACEHOLDER_RE = re.compile(r"<\s*[A-Za-z][A-Za-z _-]*>")
# A leading enumeration: "1.", "5.2.", "Section 5.", "§ 5.", "(a)". It is not a sentence and is not compared.
ENUMERATION_RE = re.compile(r"^(?:(?:section|§)\s*\d+(?:\.\d+)*\.|\d+(?:\.\d+)*\.|\([A-Za-z0-9]{1,4}\))(?=\s|$)",
                            re.IGNORECASE)
# Words that end with a period but do not end a sentence (checked lower case, with the period)
NOT_SENTENCE_END = {"u.s.c.", "u.s.", "e.g.", "i.e.", "inc.", "ltd.", "co.", "corp.", "no.", "nos.", "etc.",
                    "v.", "vs.", "jr.", "sr.", "st.", "mr.", "ms.", "dr."}
SENTENCE_BREAK_RE = re.compile(r"[.!?][\"')\]]*(?=\s+(?:\([A-Za-z0-9]{1,4}\)\s*)?[\"'(\[]*[A-Z]|\s*$)")


def _is_enumeration(text):
    m = ENUMERATION_RE.match(text)
    return bool(m) and m.end() == len(text)


def _strip_enumeration(sentence):
    """The sentence without its leading enumerations ("1.", "Section 5.", "(a)")."""
    s = sentence.strip()
    m = ENUMERATION_RE.match(s)
    while m:
        s = s[m.end():].strip()
        m = ENUMERATION_RE.match(s)
    return s


def split_sentences(text):
    """The sentences of a clause (normalised wording): a break is '.', '!' or '?' followed by a capital letter or the
    end. Abbreviations (U.S.C., e.g., i.e., Inc., Ltd., St. ...) do not end a sentence, and a leading enumeration
    ("1.", "Section 5.") stays with the sentence it numbers; '§' and list markers such as '(a)' never end one, since
    they carry no full stop."""
    t, out, start = normalise_wording(text), [], 0
    for m in SENTENCE_BREAK_RE.finditer(t):
        word = t[:m.start() + 1].rsplit(None, 1)[-1].lstrip("\"'([").lower()
        if word in NOT_SENTENCE_END:
            continue
        sentence = t[start:m.end()].strip()
        if _is_enumeration(sentence):
            continue
        if sentence:
            out.append(sentence)
        start = m.end()
    rest = t[start:].strip()
    if rest:
        out.append(rest)
    return out


def _jurisdictions(sentence):
    """The state names of a sentence in order, each as (state, the county written beside it or None). A county's own
    words are not read as a state: "Washington County, Texas" is Texas."""
    counties = [(m.end(1), m.group(1)) for m in COUNTY_RE.finditer(sentence)]
    blanked = COUNTY_RE.sub(lambda m: " " * len(m.group(0)), sentence)
    return [(m.group(1), next((name for end, name in counties if COUNTY_GAP_RE.fullmatch(sentence[end:m.start()])),
                              None))
            for m in STATE_RE.finditer(blanked)]


def _sentence_keys(sentence):
    """Comparison keys of one sentence, loosest last: (word for word, party role names as tokens, county and state
    names as tokens, both). Each is lower case, without a leading enumeration or the sentence's outer punctuation."""
    s = _strip_enumeration(normalise_wording(sentence))
    exact = _model_key(s)
    places = _model_key(STATE_RE.sub("<state>", COUNTY_RE.sub("<county>", s)))
    return exact, _roles(exact), places, _roles(places)


def _state_swaps(model_sentence, sentence):
    """The state names a sentence has in place of the model sentence's: [(model state, clause state, clause county or
    None), ...]. A county changed with its state unchanged is not a swap."""
    pairs = zip(_jurisdictions(_strip_enumeration(normalise_wording(model_sentence))),
                _jurisdictions(_strip_enumeration(normalise_wording(sentence))))
    return [(a, b, county) for (a, _), (b, county) in pairs if a.lower() != b.lower()]


def judge_model_language(clause_text, model_language):
    """How a whole clause uses the model language, judged sentence by sentence, or None when it does not.

    Every sentence of the clause must be a model-language sentence (word for word, or differing only in party role
    names, or only in U.S. state names, District of Columbia included, with a county beside one), in the model's
    order, none of them twice. A sentence that differs only in jurisdiction must name another state. Returns
    {"partial": bool (some model-language sentences are left out), "roles": bool, "swaps": [(model state, clause
    state, clause county or None), ...]}; None when a sentence is new wording, out of order or repeated, when a
    jurisdiction differs with no state swapped, or when the clause carries a literal placeholder such as <state>."""
    if PLACEHOLDER_RE.search(normalise_wording(clause_text)):
        return None
    model = [(s, _sentence_keys(s)) for s in split_sentences(model_language)]
    clause = split_sentences(clause_text)
    if not clause or not model:
        return None
    last, roles, swaps = -1, False, []
    for sentence in clause:
        keys = _sentence_keys(sentence)
        level, hit = next(((lv, j) for lv in range(4) for j in range(last + 1, len(model))
                           if model[j][1][lv] == keys[lv]), (None, None))
        if hit is None:
            return None  # new wording, or a model-language sentence out of order or said twice
        last = hit
        model_sentence, model_keys = model[hit]
        if level in (1, 3) and keys[0 if level == 1 else 2] != model_keys[0 if level == 1 else 2]:
            roles = True  # the role names differ (at level 3, once the places are tokens)
        if level >= 2:
            changed = _state_swaps(model_sentence, sentence)
            if not changed:
                return None  # a county or a state's spelling changed, but no state was swapped
            swaps.extend(s for s in changed if s not in swaps)
    return {"partial": len(clause) < len(model), "roles": roles, "swaps": swaps}


def swap_reason(swap):
    """The warning for a jurisdiction swap; a county the clause names beside the new state is not verified."""
    a, b, county = swap
    where = f" (county '{county}' not verified)" if county else ""
    return (f"jurisdiction swapped: {a} -> {b}{where}; confirm it is the home state the playbook's Preferred or "
            "If missing line names")


ROLE_WARNING = ("the clause uses the model language with other party role names; confirm they are the agreement's own "
                "defined terms")
PARTIAL_WARNING = "partial model language: confirm the playbook's If missing allows it"
NO_CLAUSE_WARNING = ("the playbook's model language is n/a, so no clause is meant to exist: remove the insertion unless "
                     "it only narrows the document's own clause")


def check_plan_report(plan, topics, house_topics=()):
    """Design rule 5.7-14: a whole clause written for a topic that has model language uses it word for word.

    Each clause is judged sentence by sentence (judge_model_language): every sentence a model-language sentence (word
    for word, or differing only in party role names or in a swapped state), in the model's order, none twice. All of
    them passes; some of them passes with "partial model language" (a playbook's If missing line may direct that).
    Other role names and each state swap add a warning. Anything else is a violation: a new sentence or words added
    around the model language, a sentence out of order or repeated, a heading, a literal placeholder.

    topics = the parsed playbook's topics; house_topics = topic ids with a house position (the attorney's position
    replaces the playbook's there, so its model language is not enforced). Returns {checked, violations, warnings,
    unchecked, skipped}; each list entry is {edit, topic, reason} (edit = index in plan['edits'], from 0)."""
    known = {t["id"] for t in topics}
    raw_model = {t["id"]: t["model_language"] for t in topics if t.get("model_language")}
    model = {t["id"]: _model_key(t["model_language"]) for t in topics if t.get("model_language")}
    no_clause = {t["id"] for t in topics if t.get("model_language_na")}
    house = set(house_topics)
    rep = {"checked": 0, "violations": [], "warnings": [], "unchecked": [], "skipped": []}
    for i, edit in enumerate(plan.get("edits", [])):
        text = whole_clause_text(edit)
        if text is None:
            continue
        topic = edit.get("topic")
        if not topic:
            rep["unchecked"].append({"edit": i, "topic": None, "reason": "the whole clause has no topic, so its "
                                     "wording cannot be checked against the playbook's model language"})
            continue
        if topic not in known:
            rep["unchecked"].append({"edit": i, "topic": topic, "reason": f"topic {topic} is not in the playbook, so "
                                     "the clause's wording cannot be checked against model language"})
            continue
        if topic not in model or not model[topic]:
            # No model language: drafted wording is allowed (the comment says so). On an n/a topic it may only narrow the
            # document's own clause, which a script cannot judge, so an insertion there is a warning.
            if topic in no_clause and topic not in house and edit.get("after"):
                rep["warnings"].append({"edit": i, "topic": topic, "reason": NO_CLAUSE_WARNING})
            continue
        if topic in house:
            rep["skipped"].append({"edit": i, "topic": topic, "reason": "the topic has a house position, which "
                                   "replaces the playbook's position and its model language"})
            continue
        rep["checked"] += 1
        judged = judge_model_language(text, raw_model[topic])
        if judged is None:
            rep["violations"].append({"edit": i, "topic": topic, "reason": "the clause does not contain the "
                                      "playbook's model language word for word"})
            continue
        if judged["partial"]:
            rep["warnings"].append({"edit": i, "topic": topic, "reason": PARTIAL_WARNING})
        if judged["roles"]:
            rep["warnings"].append({"edit": i, "topic": topic, "reason": ROLE_WARNING})
        for swap in judged["swaps"]:
            rep["warnings"].append({"edit": i, "topic": topic, "reason": swap_reason(swap)})
    return rep


def check_plan(plan, topics, house_topics=()):
    """(checked, violations) of check_plan_report."""
    rep = check_plan_report(plan, topics, house_topics)
    return rep["checked"], rep["violations"]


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
    ap.add_argument("--baseline", action="store_true",
                    help="the playbook is the Spaarke baseline: standards_line is the baseline line (automatic for a "
                         "shipped references/baseline-*.md)")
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
    if a.baseline or is_shipped_baseline(a.playbook) or matching_shipped_baseline(text):
        result["baseline"] = True
        result["standards_line"] = baseline_standards_line(result["meta"].get("version"), result["meta"].get("side"),
                                                           a.side)
    plan = None
    if a.check_plan:
        try:
            with open(a.check_plan, encoding="utf-8-sig") as f:
                plan = json.load(f)
            if not isinstance(plan, dict) or not isinstance(plan.get("edits", []), list):
                raise ValueError("the edit plan must be an object with an 'edits' list")
            bad = [i for i, e in enumerate(plan.get("edits", [])) if not isinstance(e, dict)]
            if bad:
                raise ValueError(f"edits {bad} are not objects")
        except (OSError, ValueError) as ex:
            print(json.dumps({"error": f"edit plan {a.check_plan}: {ex}"}), file=sys.stderr)
            return 2
    if a.profile:
        # Problems in the profile never fail the parse: the playbook is valid, so the review goes on without them.
        try:
            with open(a.profile, encoding="utf-8-sig") as f:
                found = house_positions(f.read(), cat)
        except (OSError, UnicodeDecodeError) as ex:
            found = ([], [], [f"profile {a.profile} could not be read ({type(ex).__name__}: {ex}); "
                              f"no house positions applied"])
        apply_house_positions(result, *found)
    if plan is not None:
        rep = check_plan_report(plan, result["topics"], [h["topic"] for h in result.get("house_positions", [])])
        if a.profile:
            rep["house_position_warnings"] = result["house_position_warnings"]
        sys.stdout.reconfigure(encoding="utf-8")
        print(json.dumps(rep, ensure_ascii=False, indent=1))
        for v in rep["violations"]:
            print(f"edits[{v['edit']}] topic {v['topic']}: {v['reason']}", file=sys.stderr)
        return 4 if rep["violations"] else 0
    sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
