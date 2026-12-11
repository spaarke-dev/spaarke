"""Validate the date edge-case golden corpus (task 002, spaarke-rules-engine-r1).

Usage (from the repository root):
    python content/docketing/golden/date-edge-cases/validate_corpus.py

Requires the `jsonschema` package (4.18 or later). The fixture calendars are validated against
content/docketing/schema/calendar.schema.json (task 001). Exit code 0 = all checks pass,
1 = at least one failure (each is printed). Task 200's Spaarke.Rules.Cli `golden`
command supersedes this script once it exists.
"""
import glob
import json
import os
import sys

from jsonschema import Draft202012Validator
from referencing import Registry, Resource

HERE = os.path.dirname(os.path.abspath(__file__))
SCHEMA_PATH = os.path.join(os.path.dirname(HERE), "golden-case-v1.schema.json")
# The fixture calendars use the production calendar format (task 001), which refers to shared $defs in rule.schema.json.
CONTENT_SCHEMA_DIR = os.path.join(os.path.dirname(os.path.dirname(HERE)), "schema")
CALENDAR_SCHEMA_PATH = os.path.join(CONTENT_SCHEMA_DIR, "calendar.schema.json")
RULE_SCHEMA_PATH = os.path.join(CONTENT_SCHEMA_DIR, "rule.schema.json")
RESERVED_OPS = {"plusBusinessDays", "nextFixedDate"}
MIN_CASES = 41
MUST_KEEP = {"case-017", "case-018", "case-038"}


def load(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def chain_refs(chain):
    """Calendars named by steps, whether a reserved construct is used, and names referenced before they are saved."""
    cals, reserved, saved, dangling = set(), False, set(), []
    for s in chain or []:
        if "calendar" in s:
            cals.add(s["calendar"])
        if s.get("op") in RESERVED_OPS or "actionFact" in s or "periodFact" in s:
            reserved = True
        for ref in list(s.get("refs", [])) + [s[k] for k in ("ref", "open", "close") if k in s]:
            if ref not in saved:
                dangling.append(ref)
        if "as" in s:
            saved.add(s["as"])
    return cals, reserved, dangling


def main():
    errors = []
    schema = load(SCHEMA_PATH)
    Draft202012Validator.check_schema(schema)
    calendar_schema = load(CALENDAR_SCHEMA_PATH)
    rule_schema = load(RULE_SCHEMA_PATH)
    Draft202012Validator.check_schema(calendar_schema)
    registry = Registry().with_resources([
        (schema["$id"], Resource.from_contents(schema)),
        (calendar_schema["$id"], Resource.from_contents(calendar_schema)),
        (rule_schema["$id"], Resource.from_contents(rule_schema)),
    ])
    case_validator = Draft202012Validator(schema, registry=registry)
    cal_validator = Draft202012Validator(calendar_schema, registry=registry)

    calendars = {}
    for path in sorted(glob.glob(os.path.join(HERE, "calendars", "*.json"))):
        name = os.path.basename(path)
        cal = load(path)
        for e in cal_validator.iter_errors(cal):
            errors.append("%s: %s at %s" % (name, e.message, list(e.absolute_path)))
        if name != cal.get("calendarId", "") + ".json":
            errors.append("%s: file name must be <calendarId>.json" % name)
        calendars[cal.get("calendarId")] = cal
        dates = [e.get("date") for e in cal.get("closedDays", [])]
        for d in sorted({d for d in dates if dates.count(d) > 1}):
            errors.append("%s: more than one closed day for %s" % (name, d))
        # Loader checks the schema cannot express (task 104 CalendarLoader): every sourceRef names an entry of sources.
        source_ids = {s.get("id") for s in cal.get("sources", [])}
        for i, item in enumerate(cal.get("closedDays", []) + cal.get("notificationFictions", [])):
            if item.get("sourceRef") not in source_ids:
                errors.append("%s: sourceRef %s (item %d) is not an id in sources" % (name, item.get("sourceRef"), i))
    for cid, cal in calendars.items():
        for member in cal.get("members", []):
            if member not in calendars:
                errors.append("%s: union member %s does not exist" % (cid, member))
            elif calendars[member].get("kind") != "office":
                errors.append("%s: union member %s must be an office calendar" % (cid, member))

    case_paths = sorted(glob.glob(os.path.join(HERE, "case-*.json")))
    ids = set()
    counts = {"active": 0, "reserved": 0, "unconfirmed": 0, "phase3": 0, "variants": 0}
    for path in case_paths:
        name = os.path.basename(path)
        case = load(path)
        for e in case_validator.iter_errors(case):
            errors.append("%s: %s at %s" % (name, e.message, list(e.absolute_path)))
        cid = case.get("id")
        ids.add(cid)
        if name != "%s.json" % cid:
            errors.append("%s: file name must be <id>.json" % name)
        status = case.get("status")
        counts[status] = counts.get(status, 0) + 1
        if case.get("phase") == 3:
            counts["phase3"] += 1
        if not case.get("source"):
            errors.append("%s: empty source" % name)
        exp = case.get("expected", {})
        if status != "reserved" and (exp.get("computed") is None or exp.get("rolled") is None):
            errors.append("%s: expected.computed and expected.rolled are required unless status is reserved" % name)

        scenarios = [("<primary>", case.get("operatorChain"), case.get("calendarRefs", []), case.get("inputs", {}), case.get("expected", {}), status)]
        for v in case.get("variants", []):
            counts["variants"] += 1
            scenarios.append((v["key"], v.get("operatorChain", case.get("operatorChain")), v.get("calendarRefs", case.get("calendarRefs", [])),
                              v.get("inputs", case.get("inputs", {})), v["expected"], v.get("status", status)))
        for key, chain, refs, inputs, expd, st in scenarios:
            chain = chain or []
            used, reserved, dangling = chain_refs(chain)
            for rv in inputs.get("ruleVersions", []) or []:
                u2, r2, d2 = chain_refs(rv.get("operatorChain"))
                used |= u2
                reserved = reserved or r2
                dangling += d2
            for ref in dangling:
                errors.append("%s [%s]: step refers to name %s that no earlier step saves with 'as'" % (name, key, ref))
            if st == "active" and expd.get("outcome", "date") == "date" and (expd.get("computed") is None or expd.get("rolled") is None):
                errors.append("%s [%s]: an active date scenario needs computed and rolled" % (name, key))
            for c in sorted(set(refs) | used):
                if c not in calendars:
                    errors.append("%s [%s]: calendar %s does not exist under calendars/" % (name, key, c))
            for c in sorted(used - set(refs)):
                errors.append("%s [%s]: calendar %s used by a step but missing from calendarRefs" % (name, key, c))
            if reserved and st != "reserved":
                errors.append("%s [%s]: uses a construct reserved in v1 but status is %s" % (name, key, st))
            last_roll = [s for s in chain if s.get("op") == "roll"]
            if (not last_roll or last_roll[-1]["mode"] == "none") and expd.get("computed") != expd.get("rolled"):
                errors.append("%s [%s]: no forward/backward roll, so computed must equal rolled" % (name, key))

    if len(case_paths) < MIN_CASES:
        errors.append("only %d case files; at least %d required" % (len(case_paths), MIN_CASES))
    for n in range(1, 39):
        if "case-%03d" % n not in ids:
            errors.append("research case %d (case-%03d) is missing" % (n, n))
    for cid in sorted(MUST_KEEP):
        if cid not in ids:
            errors.append("%s must be present" % cid)

    for e in errors:
        print("FAIL " + e)
    print("cases=%d variants=%d active=%d reserved=%d unconfirmed=%d phase3=%d calendars=%d errors=%d" % (
        len(case_paths), counts["variants"], counts.get("active", 0), counts.get("reserved", 0), counts.get("unconfirmed", 0),
        counts["phase3"], len(calendars), len(errors)))
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
