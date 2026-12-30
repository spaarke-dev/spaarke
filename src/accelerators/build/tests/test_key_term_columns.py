"""Key-term columns (practices/<type>/key-terms.yaml, D-A13 Phase 1 row 25): every contract practice has a column
list that follows core/shared-references/key-term-columns.md and the JSON Schema, links only to live topics of its
own catalogue, and keeps one id = one label, type and value list across practices. Must-fire controls show each
check catches a bad list."""
import copy
import json
import os
import re
import unittest

import yaml

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
PRACTICES = os.path.join(ROOT, "practices")
SCHEMA = os.path.join(ROOT, "core", "schemas", "key-term-columns.schema.json")
CONTRACT_PRACTICES = ("msa", "services", "licence", "dpa")
TYPES = {"text", "date", "duration", "amount", "percent", "choice", "yes-no"}
KEYS = {"id", "label", "capture", "type", "values", "multiple", "topic"}
ID = re.compile(r"^[a-z0-9]+(-[a-z0-9]+)*$")


def load_yaml(*parts):
    with open(os.path.join(PRACTICES, *parts), encoding="utf-8") as f:
        return yaml.safe_load(f)


def live_topics(practice):
    return {t["id"] for t in load_yaml(practice, "topics.yaml")["topics"] if t.get("status") != "retired"}


def problems(practice, data, topics):
    """Every rule of key-term-columns.md that can be checked in one file."""
    out = []
    if data.get("practice") != practice:
        out.append(f"practice is {data.get('practice')!r}, not {practice!r}")
    if data.get("status") not in ("mvp-test", "approved"):
        out.append(f"status {data.get('status')!r}")
    cols = data.get("columns") or []
    if not cols:
        out.append("no columns")
    for field in ("id", "label"):
        seen = [c.get(field) for c in cols]
        for dup in sorted({v for v in seen if seen.count(v) > 1}):
            out.append(f"duplicate {field} {dup!r}")
    for c in cols:
        cid = c.get("id")
        extra = set(c) - KEYS
        if extra:
            out.append(f"{cid}: unknown keys {sorted(extra)}")
        if not isinstance(cid, str) or not ID.match(cid):
            out.append(f"{cid!r}: id is not kebab-case")
        for field in ("label", "capture"):
            if not isinstance(c.get(field), str) or not c[field].strip():
                out.append(f"{cid}: {field} missing")
        if isinstance(c.get("capture"), str) and not c["capture"].rstrip().endswith("."):
            out.append(f"{cid}: capture is not a sentence ending in '.'")
        if c.get("type") not in TYPES:
            out.append(f"{cid}: type {c.get('type')!r}")
        values = c.get("values")
        if c.get("type") == "choice":
            if not isinstance(values, list) or len(values) < 2 or len(set(map(str, values))) != len(values):
                out.append(f"{cid}: choice needs 2+ distinct values")
            elif not all(isinstance(v, str) and v.strip() for v in values):
                out.append(f"{cid}: every value must be a string (quote yes/no/on/off in YAML)")
        elif values is not None:
            out.append(f"{cid}: values on a {c.get('type')} column")
        if "multiple" in c and (c.get("type") != "choice" or c["multiple"] is not True):
            out.append(f"{cid}: multiple is only 'true', on a choice column")
        if "topic" in c and c["topic"] not in topics:
            out.append(f"{cid}: topic {c['topic']!r} is not a live topic of {practice}")
    linked = [c["topic"] for c in cols if "topic" in c]
    for dup in sorted({t for t in linked if linked.count(t) > 1}):
        out.append(f"topic {dup} is linked from more than one column (one rating per topic per agreement)")
    return out


def shared_conflicts(files):
    """One id means one thing: the same label, type and values in every practice that uses it."""
    out, first = [], {}
    for practice, data in files.items():
        for c in data["columns"]:
            sig = (c["label"], c["type"], tuple(c.get("values") or ()), c.get("multiple", False))
            if c["id"] in first and first[c["id"]][1] != sig:
                out.append(f"{c['id']}: {first[c['id']][0]} has {first[c['id']][1]}, {practice} has {sig}")
            first.setdefault(c["id"], (practice, sig))
    return out


class KeyTermColumnTests(unittest.TestCase):
    def files(self):
        return {p: load_yaml(p, "key-terms.yaml") for p in CONTRACT_PRACTICES}

    def test_every_contract_practice_has_a_clean_column_list(self):
        for practice, data in self.files().items():
            with self.subTest(practice=practice):
                self.assertEqual(problems(practice, data, live_topics(practice)), [])

    def test_shared_ids_mean_the_same_everywhere(self):
        self.assertEqual(shared_conflicts(self.files()), [])

    def test_every_list_starts_with_counterparty_and_effective_date(self):
        for practice, data in self.files().items():
            with self.subTest(practice=practice):
                self.assertEqual([c["id"] for c in data["columns"][:2]], ["counterparty", "effective-date"])

    def test_files_match_the_schema(self):
        try:
            import jsonschema
        except ImportError:
            self.skipTest("jsonschema is not installed; the structural checks above still ran")
        with open(SCHEMA, encoding="utf-8") as f:
            schema = json.load(f)
        jsonschema.Draft202012Validator.check_schema(schema)
        for practice, data in self.files().items():
            with self.subTest(practice=practice):
                errors = [e.message for e in jsonschema.Draft202012Validator(schema).iter_errors(data)]
                self.assertEqual(errors, [])
        bad = copy.deepcopy(self.files()["msa"])
        next(c for c in bad["columns"] if c["type"] == "choice").pop("values")
        bad["columns"][0]["values"] = ["a", "b"]
        bad["columns"][1]["type"] = "string"
        with self.subTest(control="schema must fire"):
            self.assertGreaterEqual(len(list(jsonschema.Draft202012Validator(schema).iter_errors(bad))), 3)

    def test_schema_types_match_the_checker(self):
        with open(SCHEMA, encoding="utf-8") as f:
            schema = json.load(f)
        column = schema["$defs"]["column"]
        self.assertEqual(set(column["properties"]["type"]["enum"]), TYPES)
        self.assertEqual(set(column["properties"]), KEYS)


class KeyTermControls(unittest.TestCase):
    """Must-fire controls: each rule catches a bad list; the base list passes."""

    def base(self):
        return copy.deepcopy(load_yaml("msa", "key-terms.yaml")), live_topics("msa")

    def assertFires(self, data, topics, needle, practice="msa"):
        found = problems(practice, data, topics)
        self.assertTrue(any(needle in p for p in found), f"{needle!r} not in {found}")

    def test_base_passes(self):
        data, topics = self.base()
        self.assertEqual(problems("msa", data, topics), [])

    def test_bad_columns_fire(self):
        cases = [
            (lambda c: c[1].update(id=c[0]["id"]), "duplicate id"),
            (lambda c: c[1].update(label=c[0]["label"]), "duplicate label"),
            (lambda c: c[0].update(id="Counter_Party"), "not kebab-case"),
            (lambda c: c[0].update(type="string"), "type 'string'"),
            (lambda c: c[0].update(capture="no full stop"), "ending in '.'"),
            (lambda c: c[0].update(colour="red"), "unknown keys"),
            (lambda c: c[0].update(values=["a", "b"]), "values on a text column"),
            (lambda c: next(x for x in c if x["type"] == "choice").pop("values"), "choice needs"),
            (lambda c: c[2].update(topic="msa.no-such-topic"), "not a live topic"),
            (lambda c: c[2].update(topic="svc.acceptance"), "not a live topic"),
            (lambda c: c[3].update(topic=c[2]["topic"]), "more than one column"),
            (lambda c: next(x for x in c if x["type"] == "choice")["values"].append(False), "must be a string"),
            (lambda c: c[0].update(multiple=True), "multiple is only"),
            (lambda c: next(x for x in c if x["type"] == "choice").update(multiple="yes"), "multiple is only"),
        ]
        for change, needle in cases:
            with self.subTest(needle=needle):
                data, topics = self.base()
                change(data["columns"])
                self.assertFires(data, topics, needle)

    def test_wrong_practice_and_status_fire(self):
        data, topics = self.base()
        data["status"] = "draft"
        self.assertFires(data, topics, "status 'draft'")
        self.assertFires(self.base()[0], topics, "not 'services'", practice="services")

    def test_shared_id_conflict_fires(self):
        files = {p: load_yaml(p, "key-terms.yaml") for p in CONTRACT_PRACTICES}
        next(c for c in files["dpa"]["columns"] if c["id"] == "data-use")["values"][0] = "None"
        self.assertTrue(any(c.startswith("data-use:") for c in shared_conflicts(files)))


if __name__ == "__main__":
    unittest.main()
