"""Validate the synthetic notice corpus (task 012, spaarke-rules-engine-r1).

Usage (from the repository root):
    python -I tests/fixtures/docketing/notices/validate_corpus.py

Requires the `jsonschema` package (4.18 or later). Exit code 0 = every check passes,
1 = at least one failure (each is printed). This is a fixture checker, not test code
(ADR-038): the CI corpus test that reads these files belongs to tasks 209, 013 and 509.

Checks:
  1. Every item validates against labels.schema.json.
  2. File name is {id}.json; positives sit in a folder named after their Action type code;
     negatives sit in _negatives/{negativeCategory}/; ids are unique.
  3. Every label span points at real text: part[start:end] equals span.text.
  4. Dates, numbers and signals agree with their span text. For labelled fields the check follows the
     value, not the field name: an ISO date value must equal the date in its span; an ISO-8601 duration
     (P3M, P30D) must equal the count and unit in the span ("three months", "thirty (30) days"); a
     numeric value or a list of numbers and claim ranges must equal the numbers and ranges in the span;
     a group value "A:1-6" must have its range in the span. Enumerated codes (NO_REPLY, SECTION_8_15)
     and the mark text are NOT compared: a code is a normalised name for a paraphrase, so it has no
     verbatim text to compare, and the span quote check (3) is their only grounding check.
  5. Counts: at least 15 Action types with at least 8 positives each, and negatives are at
     least 20 percent of all items; every negative category is present.
  6. Synthetic guard: every address ends in .example; no phone-number or national-id shape.
"""
import datetime as dt
import glob
import json
import os
import re
import sys
from collections import Counter, defaultdict

from jsonschema import Draft202012Validator

HERE = os.path.dirname(os.path.abspath(__file__))
SCHEMA_PATH = os.path.join(HERE, "labels.schema.json")
MIN_TYPES = 15
MIN_PER_TYPE = 8
MIN_NEG_SHARE = 0.20
NUMBER_WORDS = {"one": 1, "two": 2, "three": 3, "four": 4, "five": 5, "six": 6, "seven": 7, "eight": 8,
                "nine": 9, "ten": 10, "eleven": 11, "twelve": 12, "thirty": 30, "sixty": 60, "ninety": 90}
UNITS = {"day": "D", "week": "W", "month": "M", "year": "Y"}
ISO_DATE = re.compile(r"\d{4}-\d{2}-\d{2}")
ISO_DURATION = re.compile(r"P(\d+)([DWMY])")
NUM_TOKEN = re.compile(r"\d+(?:\.\d+)?(?:-\d+)?")
GROUP_VALUE = re.compile(r"[A-Za-z0-9]+:(\d+-\d+)")
MONTHS = ["january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
          "november", "december"]
ADDRESS = re.compile(r"[A-Za-z0-9._%+-]+@([A-Za-z0-9.-]+)")
PHONE = re.compile(r"(?<!\d)(\+?\d{1,2}[ .-])?\(?\d{3}\)?[ .-]\d{3}[ .-]\d{4}(?!\d)")
SSN = re.compile(r"(?<!\d)\d{3}-\d{2}-\d{4}(?!\d)")


def load(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def parts_of(item):
    p = {}
    if "email" in item:
        p["email.subject"] = item["email"]["subject"]
        p["email.body"] = item["email"]["body"]
    for i, a in enumerate(item.get("attachments", [])):
        p["attachment.%d" % i] = a["text"]
    if "document" in item:
        p["document"] = item["document"]["text"]
    return p


def parse_date(text):
    """Return an ISO date for the four display formats the corpus uses, or None."""
    t = text.strip()
    m = re.fullmatch(r"(\d{4})-(\d{2})-(\d{2})", t)
    if m:
        return dt.date(int(m[1]), int(m[2]), int(m[3])).isoformat()
    m = re.fullmatch(r"(\d{2})/(\d{2})/(\d{4})", t)
    if m:
        return dt.date(int(m[3]), int(m[1]), int(m[2])).isoformat()
    m = re.fullmatch(r"([A-Za-z]+) (\d{1,2}), (\d{4})", t)
    if m and m[1].lower() in MONTHS:
        return dt.date(int(m[3]), MONTHS.index(m[1].lower()) + 1, int(m[2])).isoformat()
    m = re.fullmatch(r"(\d{1,2}) ([A-Za-z]{3}) (\d{4})", t)
    if m:
        names = [x[:3] for x in MONTHS]
        if m[2].lower() in names:
            return dt.date(int(m[3]), names.index(m[2].lower()) + 1, int(m[1])).isoformat()
    return None


def normalise_number(text):
    t = re.sub(r"^US ", "", text.strip())
    t = re.sub(r" B[12]$", "", t)
    return re.sub(r"[^A-Za-z0-9]", "", t).upper()


def parse_period(text):
    """Return (count, unit letter) for "three months", "6 months", "thirty (30) days", else None."""
    words = "|".join(NUMBER_WORDS)
    m = re.search(r"\b(\d+|%s)\s*(?:\((\d+)\)\s*)?(day|week|month|year)s?\b" % words, text, re.IGNORECASE)
    if not m:
        return None
    n = int(m[1]) if m[1].isdigit() else NUMBER_WORDS[m[1].lower()]
    if m[2] and int(m[2]) != n:
        return None
    return n, UNITS[m[3].lower()]


def check_field_value(name, value, span_text):
    """Return an error text when a labelled value disagrees with its span text, else None."""
    values = value if isinstance(value, list) else [value]
    strs = [str(v) for v in values if not isinstance(v, bool)]
    if len(strs) != len(values):
        return None
    if len(strs) == 1 and ISO_DATE.fullmatch(strs[0]):
        try:
            got = parse_date(span_text)
        except ValueError:
            got = None
        return None if got == strs[0] else "date %s does not match span text %r (reads %s)" % (strs[0], span_text, got)
    if len(strs) == 1 and ISO_DURATION.fullmatch(strs[0]):
        m = ISO_DURATION.fullmatch(strs[0])
        got = parse_period(span_text)
        if got == (int(m[1]), m[2]):
            return None
        return "period %s does not match span text %r (reads %s)" % (strs[0], span_text, got)
    if strs and all(re.fullmatch(NUM_TOKEN.pattern, v) for v in strs):
        found = set(NUM_TOKEN.findall(re.sub(r"(?<=\d)\s+(?:through|thru|to)\s+(?=\d)", "-", span_text)))
        if found == set(strs):
            return None
        return "number(s) %s do not match span text %r (reads %s)" % (sorted(strs), span_text, sorted(found))
    groups = [GROUP_VALUE.fullmatch(v) for v in strs]
    if strs and all(groups):
        missing = [v for v, g in zip(strs, groups) if g[1] not in span_text]
        if missing:
            return "group(s) %s have no matching range in span text %r" % (missing, span_text)
    return None


def check_span(item, span, where, errors, fid):
    parts = parts_of(item)
    p = span["part"]
    if p not in parts:
        errors.append("%s: %s names part %s which the item does not have" % (fid, where, p))
        return
    s, e = span["start"], span["end"]
    if e <= s or e > len(parts[p]):
        errors.append("%s: %s offsets %d-%d are outside %s (length %d)" % (fid, where, s, e, p, len(parts[p])))
        return
    if parts[p][s:e] != span["text"]:
        errors.append("%s: %s span text %r does not equal %s[%d:%d] = %r" % (fid, where, span["text"], p, s, e, parts[p][s:e]))


def check_number(item, ref, where, errors, fid):
    check_span(item, ref["span"], where, errors, fid)
    got = normalise_number(ref["span"]["text"])
    if got != ref["normalised"]:
        errors.append("%s: %s normalised %s does not match span text %r (%s)" % (fid, where, ref["normalised"], ref["span"]["text"], got))


def main():
    errors = []
    schema = load(SCHEMA_PATH)
    Draft202012Validator.check_schema(schema)
    validator = Draft202012Validator(schema)

    files = sorted(glob.glob(os.path.join(HERE, "**", "*.json"), recursive=True))
    files = [f for f in files if os.path.basename(f) != "labels.schema.json"]
    seen = {}
    per_type = Counter()
    per_category = Counter()
    per_recognition = Counter()
    n_pos = n_neg = 0

    for path in files:
        rel = os.path.relpath(path, HERE).replace(os.sep, "/")
        try:
            item = load(path)
        except ValueError as ex:
            errors.append("%s: not valid JSON (%s)" % (rel, ex))
            continue
        errs = sorted(validator.iter_errors(item), key=lambda e: list(e.absolute_path))
        for e in errs[:5]:
            errors.append("%s: schema: %s at %s" % (rel, e.message[:200], "/".join(str(x) for x in e.absolute_path)))
        if errs:
            continue
        fid = item["id"]
        if os.path.basename(path) != fid + ".json":
            errors.append("%s: file name must be %s.json" % (rel, fid))
        if fid in seen:
            errors.append("%s: duplicate id also in %s" % (rel, seen[fid]))
        seen[fid] = rel
        label = item["label"]
        folder = rel.split("/")
        if label["kind"] == "positive":
            n_pos += 1
            per_type[label["actionTypeCode"]] += 1
            per_recognition[label["recognition"]["expected"]] += 1
            if len(folder) != 2 or folder[0] != label["actionTypeCode"]:
                errors.append("%s: positive item must sit in a folder named %s" % (rel, label["actionTypeCode"]))
            ip = "PAT" if label["ipType"] == "PATENT" else "TM"
            if label["actionTypeCode"].split(".")[1] != ip:
                errors.append("%s: ipType %s does not match code %s" % (rel, label["ipType"], label["actionTypeCode"]))
            for sg in label["recognition"]["signals"]:
                check_span(item, sg["span"], "signal %s" % sg["kind"], errors, fid)
                if sg["span"]["text"].lower() != sg["value"].lower():
                    errors.append("%s: signal value %r differs from its span text %r" % (rel, sg["value"], sg["span"]["text"]))
            bd = label["baseDate"]
            check_span(item, bd["span"], "baseDate", errors, fid)
            if parse_date(bd["span"]["text"]) != bd["value"]:
                errors.append("%s: baseDate %s does not match span text %r" % (rel, bd["value"], bd["span"]["text"]))
            names = set()
            for fld in label["fields"]:
                check_span(item, fld["span"], "field %s" % fld["name"], errors, fid)
                if fld["name"] in names:
                    errors.append("%s: duplicate field %s" % (rel, fld["name"]))
                names.add(fld["name"])
                msg = check_field_value(fld["name"], fld["value"], fld["span"]["text"])
                if msg:
                    errors.append("%s: field %s: %s" % (rel, fld["name"], msg))
            am = label["assetMatch"]
            check_number(item, am, "assetMatch", errors, fid)
            for k in ("alternates", "distractors"):
                for ref in am.get(k, []):
                    check_number(item, ref, "assetMatch.%s" % k, errors, fid)
            if any(d["normalised"] == am["normalised"] for d in am.get("distractors", [])):
                errors.append("%s: a distractor equals the expected number" % rel)
        else:
            n_neg += 1
            per_category[label["negativeCategory"]] += 1
            if len(folder) != 3 or folder[0] != "_negatives" or folder[1] != label["negativeCategory"]:
                errors.append("%s: negative item must sit in _negatives/%s/" % (rel, label["negativeCategory"]))
            if "assetMatch" in label:
                check_number(item, label["assetMatch"], "assetMatch", errors, fid)

        # synthetic guard
        for pname, text in parts_of(item).items():
            for m in ADDRESS.finditer(text):
                if not m[1].endswith(".example"):
                    errors.append("%s: %s holds an address outside .example: %s" % (rel, pname, m[0]))
            if PHONE.search(text):
                errors.append("%s: %s holds a phone-number shape" % (rel, pname))
            if SSN.search(text):
                errors.append("%s: %s holds a national-id shape" % (rel, pname))

    total = n_pos + n_neg
    full_types = [t for t, c in per_type.items() if c >= MIN_PER_TYPE]
    if len(full_types) < MIN_TYPES:
        errors.append("need at least %d Action types with %d items each; have %d" % (MIN_TYPES, MIN_PER_TYPE, len(full_types)))
    for t, c in sorted(per_type.items()):
        if c < MIN_PER_TYPE:
            errors.append("Action type %s has %d items; need %d" % (t, c, MIN_PER_TYPE))
    if total == 0 or n_neg / float(total) < MIN_NEG_SHARE:
        errors.append("negatives are %d of %d items; need at least %d percent" % (n_neg, total, MIN_NEG_SHARE * 100))
    for c in ["associate-report", "client-instruction", "marketing", "other-court", "office-lookalike"]:
        if per_category[c] == 0:
            errors.append("no negatives in category %s" % c)

    print("items: %d (positive %d, negative %d = %.1f%%); Action types: %d (all with >= %d items: %s)" % (
        total, n_pos, n_neg, 100.0 * n_neg / max(total, 1), len(per_type), MIN_PER_TYPE, len(full_types) == len(per_type)))
    print("recognition tiers:", dict(sorted(per_recognition.items())))
    print("negative categories:", dict(sorted(per_category.items())))
    if errors:
        print("\nFAILED: %d problem(s)" % len(errors))
        for e in errors[:100]:
            print("  - " + e)
        return 1
    print("OK: every item validates and every span, date, number and signal checks out")
    return 0


if __name__ == "__main__":
    sys.exit(main())
