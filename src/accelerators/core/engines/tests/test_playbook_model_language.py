"""Model language in playbook_parse: 'n/a' is empty on purpose (issue #3812), and --check-plan holds whole-clause
edits to the playbook's model language word for word (design rule 5.7-14). Each rule has must-fire and must-not-fire."""
import contextlib
import io
import json
import os
import shutil
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import playbook_parse as pp  # noqa: E402

CAT = {"nda.term": {"mutual"}, "nda.remedies": {"mutual"}, "nda.residuals": {"mutual"}, "nda.assignment": {"mutual"}}
TERM_ML = "The obligations in this Agreement survive for two (2) years after the date of disclosure."
HEADER = "# Playbook: T\nVersion: 1.0 | Side: mutual\n\n"


def playbook(**model):
    """A playbook with one topic per catalogue id; model = {topic suffix: raw 'Model language:' value or None}."""
    out = HEADER
    for tid in CAT:
        ml = model.get(tid.split(".")[1])
        out += f"## topic: {tid}\nPreferred: p.\n" + (f"Model language: {ml}\n" if ml is not None else "") + "Priority: High\n\n"
    return out


class ModelLanguageNaTests(unittest.TestCase):
    def topic(self, text, tid="nda.term"):
        return next(t for t in pp.parse(text, CAT)["topics"] if t["id"] == tid)

    def test_na_in_any_case_is_empty_and_marked_deliberate(self):
        for raw in ("n/a", "N/A", "None", "-", '"n/a"', "  n/A  "):
            t = self.topic(playbook(term=raw))
            self.assertIsNone(t["model_language"], raw)
            self.assertIs(t["model_language_na"], True, raw)

    def test_real_wording_is_kept_and_not_marked_na(self):
        for raw, want in (('"Two years."', "Two years."), ("Two years.", "Two years."),
                          ('"n/a is not wording, but this is"', "n/a is not wording, but this is"),
                          ('"Not applicable in New York."', "Not applicable in New York.")):
            t = self.topic(playbook(term=raw))
            self.assertEqual(t["model_language"], want)
            self.assertNotIn("model_language_na", t)

    def test_a_topic_without_the_line_is_empty_but_not_marked_na(self):
        t = self.topic(playbook())
        self.assertIsNone(t["model_language"])
        self.assertNotIn("model_language_na", t)

    def test_the_other_na_fields_behave_as_before(self):
        text = HEADER + ("## topic: nda.term\nPreferred: p.\nFallback: N/A\nProhibited / escalate: none\nIf missing: -\n"
                         "Rationale: n/a\nPriority: High\n")
        t = pp.parse(text, {"nda.term": {"mutual"}})["topics"][0]
        self.assertEqual((t["fallback"], t["escalate"], t["if_missing"], t["rationale"]), (None,) * 4)
        self.assertNotIn("model_language_na", t)


class Capture(io.StringIO):
    def reconfigure(self, **kw):  # main() reconfigures the real stdout for UTF-8
        pass


def edit(topic, **kw):
    return {"para": "p", "topic": topic, **kw}


class CheckPlanTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        text = playbook(term=f'"{TERM_ML}"', remedies='"Each party may seek injunctive relief."', residuals="n/a")
        cls.topics = pp.parse(text, CAT)["topics"]

    def check(self, *edits):
        return pp.check_plan({"edits": list(edits)}, self.topics)

    def test_seeded_paraphrase_fails(self):
        checked, v = self.check(edit("nda.term", after="Term.", insert="Obligations last two years from disclosure."))
        self.assertEqual((checked, [(x["edit"], x["topic"]) for x in v]), (1, [(0, "nda.term")]))

    def test_verbatim_use_passes_for_an_insertion_and_a_whole_paragraph_replacement(self):
        checked, v = self.check(edit("nda.term", after="Term.", insert=f"9. Term. {TERM_ML} Nothing else."),
                                edit("nda.remedies", find="*", replace="Each party may seek injunctive relief."))
        self.assertEqual((checked, v), (2, []))

    def test_whitespace_and_curly_quotes_are_ignored_but_wording_and_case_are_not(self):
        quoted = pp.parse(playbook(term='"The Party\'s duty   survives."'), CAT)["topics"]
        for text, ok in (("The Party’s duty\nsurvives.", True), ("the Party's duty survives.", False),
                         ("The Party's duties survive.", False)):
            _, v = pp.check_plan({"edits": [edit("nda.term", after="x", insert=text)]}, quoted)
            self.assertEqual(v == [], ok, text)
        curly = pp.parse(playbook(term='"Each “Party” agrees."'), CAT)["topics"]
        _, v = pp.check_plan({"edits": [edit("nda.term", after="x", insert='Each "Party" agrees.')]}, curly)
        self.assertEqual(v, [])

    def test_surgical_edits_are_ignored(self):
        checked, v = self.check(
            edit("nda.term", find="three (3) years", replace="two (2) years"),
            edit("nda.term", find="three years", old="three", replace="two"),
            edit("nda.term", find="three years", replace="", comment="delete"),
            edit("nda.term", find="term", comment="comment only"))
        self.assertEqual((checked, v), (0, []))

    def test_a_topic_without_model_language_is_ignored(self):
        checked, v = self.check(edit("nda.assignment", after="x", insert="anything at all"),  # no Model language line
                                edit("nda.residuals", after="x", insert="anything at all"),  # n/a
                                edit("nda.unknown", after="x", insert="anything at all"),
                                {"para": "p", "after": "x", "insert": "no topic key"})
        self.assertEqual((checked, v), (0, []))

    def test_deleting_a_clause_is_not_new_wording(self):
        checked, v = self.check(edit("nda.term", find="*", replace="Intentionally Omitted."),
                                edit("nda.term", find="*", replace="intentionally omitted"))
        self.assertEqual((checked, v), (0, []))

    def test_only_the_failing_edits_are_listed_with_their_index(self):
        _, v = self.check(edit("nda.term", after="x", insert=TERM_ML),
                          edit("nda.remedies", find="*", replace="Remedies are available."),
                          edit("nda.term", find="a", replace="b"),
                          edit("nda.term", find="*", replace="Term: two years."))
        self.assertEqual([(x["edit"], x["topic"]) for x in v], [(1, "nda.remedies"), (3, "nda.term")])


class CheckPlanCliTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.pb = self.write("pb.md", playbook(term=f'"{TERM_ML}"'))
        self.topics = self.write("topics.json", json.dumps({"topics": [{"id": t, "sides": ["mutual"]} for t in CAT]}))

    def tearDown(self):
        shutil.rmtree(self.tmp)

    def write(self, name, text):
        path = os.path.join(self.tmp, name)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
        return path

    def run_cli(self, plan):
        args = [self.pb, "--topics", self.topics, "--side", "mutual"]
        if plan is not None:
            args += ["--check-plan", plan]
        out, err = Capture(), Capture()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = pp.main(args)
        return code, out.getvalue(), err.getvalue()

    def test_exit_4_lists_the_violations(self):
        plan = self.write("bad.json", json.dumps({"edits": [edit("nda.term", after="x", insert="paraphrase")]}))
        code, out, err = self.run_cli(plan)
        self.assertEqual(code, 4)
        self.assertEqual(json.loads(out), {"checked": 1, "violations": [
            {"edit": 0, "topic": "nda.term",
             "reason": "the clause does not contain the playbook's model language word for word"}]})
        self.assertIn("edits[0] topic nda.term", err)

    def test_exit_0_when_every_checked_clause_is_verbatim(self):
        plan = self.write("ok.json", json.dumps({"edits": [edit("nda.term", after="x", insert=TERM_ML)]}))
        code, out, err = self.run_cli(plan)
        self.assertEqual((code, json.loads(out), err), (0, {"checked": 1, "violations": []}, ""))

    def test_without_the_flag_the_playbook_is_printed_as_before(self):
        code, out, _ = self.run_cli(None)
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["topics"][0]["model_language"], TERM_ML)

    def test_an_unreadable_plan_is_bad_input(self):
        for name, text in (("notjson.json", "{"), ("list.json", "[]"), ("edits.json", '{"edits": 3}')):
            code, _, err = self.run_cli(self.write(name, text))
            self.assertEqual(code, 2, name)
            self.assertIn("edit plan", err)
        self.assertEqual(self.run_cli(os.path.join(self.tmp, "absent.json"))[0], 2)


if __name__ == "__main__":
    unittest.main()
