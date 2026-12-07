"""Model language in playbook_parse: 'n/a' is empty on purpose (issue #3812), and --check-plan holds whole-clause
edits to the playbook's model language word for word (design rule 5.7-14). Each rule has must-fire and must-not-fire."""
import contextlib
import io
import json
import os
import re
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


PARAPHRASE = "Obligations under this Agreement last for two years from each disclosure date."  # 13 words
ANYTHING = "Anything at all may be written here without any model language at all."  # a full sentence


class CheckPlanTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        text = playbook(term=f'"{TERM_ML}"', remedies='"Each party may seek injunctive relief."', residuals="n/a")
        cls.topics = pp.parse(text, CAT)["topics"]

    def check(self, *edits):
        return pp.check_plan({"edits": list(edits)}, self.topics)

    def report(self, *edits, house=()):
        return pp.check_plan_report({"edits": list(edits)}, self.topics, house)

    def test_seeded_paraphrase_fails(self):
        checked, v = self.check(edit("nda.term", after="Term.", insert=PARAPHRASE))
        self.assertEqual((checked, [(x["edit"], x["topic"]) for x in v]), (1, [(0, "nda.term")]))

    def test_verbatim_use_passes_for_an_insertion_and_a_whole_paragraph_replacement(self):
        checked, v = self.check(edit("nda.term", after="Term.", insert=f"9. Term. {TERM_ML} Nothing else."),
                                edit("nda.remedies", find="*", replace="Each party may seek injunctive relief."))
        self.assertEqual((checked, v), (2, []))

    def test_case_whitespace_quotes_and_the_model_languages_edge_punctuation_are_ignored_but_wording_is_not(self):
        quoted = pp.parse(playbook(term='"The Party\'s duty under this Agreement survives its termination."'),
                          CAT)["topics"]
        for text, ok in (("The Party’s duty under this\nAgreement survives its termination.", True),
                         ("In addition, the party's duty under this Agreement survives its termination.", True),
                         ("The Party's duty under this Agreement survives its termination, and more follows here.", True),
                         ("The Party's duties under this Agreement survive its termination.", False)):
            _, v = pp.check_plan({"edits": [edit("nda.term", after="x", insert=text)]}, quoted)
            self.assertEqual(v == [], ok, text)
        curly = pp.parse(playbook(term='"Each “Party” agrees to keep the information strictly confidential."'),
                         CAT)["topics"]
        _, v = pp.check_plan({"edits": [edit("nda.term", after="x",
                                             insert='Each "Party" agrees to keep the information strictly confidential.')]},
                             curly)
        self.assertEqual(v, [])

    def test_primes_guillemets_zero_width_and_dashes_are_normalised(self):
        topics = pp.parse(playbook(term='"Each party\'s duty – including its “Representatives” duty – survives two years."'),
                          CAT)["topics"]
        for text in ("Each party′s duty — including its «Representatives» duty — survives two years.",
                     "Each party's du​ty - including its \"Representatives\" duty - survives two years.",
                     "Each party's duty—including its ″Representatives″ duty—survives two years."):
            checked, v = pp.check_plan({"edits": [edit("nda.term", after="x", insert=text)]}, topics)
            self.assertEqual((checked, v), (1, []), text)
        _, v = pp.check_plan({"edits": [edit("nda.term", after="x",
                                             insert="Each party's duty - including its agents' duty - survives two years.")]},
                             topics)
        self.assertEqual(len(v), 1)  # must-fire: different words still fail

    def test_an_inserted_phrase_is_not_checked_but_an_inserted_sentence_is(self):
        phrases = (", provided that obligations last two years from each disclosure",  # no sentence end
                   " and the obligations last for two years from each disclosure date.",  # completes a sentence
                   " Two years apply.",  # too short to be a sentence of its own
                   " as set out in Section 9.")
        for p in phrases:
            self.assertEqual(self.check(edit("nda.term", after="x", insert=p)), (0, []), p)
        for s in (" " + PARAPHRASE, "; and further. " + PARAPHRASE, "(a) " + PARAPHRASE):
            checked, v = self.check(edit("nda.term", after="x", insert=s))
            self.assertEqual((checked, len(v)), (1, 1), s)

    def test_party_role_names_that_follow_the_agreement_are_a_warning_not_a_violation(self):
        topics = pp.parse(playbook(term='"the Receiving Party shall give the Disclosing Party prompt written notice of '
                                        'any compelled disclosure"'), CAT)["topics"]
        for text in ("The Recipient shall give the Discloser prompt written notice of any compelled disclosure.",
                     "Receiver shall give Disclosing Party prompt written notice of any compelled disclosure."):
            rep = pp.check_plan_report({"edits": [edit("nda.term", after="x", insert=text)]}, topics)
            self.assertEqual((rep["checked"], rep["violations"], [w["edit"] for w in rep["warnings"]]), (1, [], [0]), text)
        # must-fire: the roles swapped is not a defined-term difference
        rep = pp.check_plan_report({"edits": [edit("nda.term", after="x", insert=(
            "The Discloser shall give the Recipient prompt written notice of any compelled disclosure."))]}, topics)
        self.assertEqual(([v["edit"] for v in rep["violations"]], rep["warnings"]), ([0], []))
        # must-not-fire: the playbook's own terms give no warning
        rep = pp.check_plan_report({"edits": [edit("nda.term", after="x", insert=(
            "The Receiving Party shall give the Disclosing Party prompt written notice of any compelled disclosure."))]},
            topics)
        self.assertEqual((rep["violations"], rep["warnings"]), ([], []))

    def test_surgical_edits_are_ignored(self):
        checked, v = self.check(
            edit("nda.term", find="three (3) years", replace="two (2) years"),
            edit("nda.term", find="three years", old="three", replace="two"),
            edit("nda.term", find="three years", replace="", comment="delete"),
            edit("nda.term", find="term", comment="comment only"))
        self.assertEqual((checked, v), (0, []))

    def test_a_topic_without_model_language_is_ignored(self):
        rep = self.report(edit("nda.assignment", after="x", insert=ANYTHING),  # no Model language line
                          edit("nda.residuals", after="x", insert=ANYTHING))  # n/a
        self.assertEqual((rep["checked"], rep["violations"], rep["unchecked"]), (0, [], []))

    def test_a_whole_clause_with_no_topic_or_an_unknown_topic_is_reported_unchecked(self):
        rep = self.report(edit("nda.unknown", after="x", insert=ANYTHING),
                          {"para": "p", "after": "x", "insert": ANYTHING},
                          {"para": "p", "find": "*", "replace": ANYTHING, "topic": ""},
                          {"para": "p", "after": "x", "insert": ", a phrase"},  # not a whole clause: not listed
                          edit("nda.term", after="x", insert=TERM_ML))
        self.assertEqual([(u["edit"], u["topic"]) for u in rep["unchecked"]], [(0, "nda.unknown"), (1, None), (2, None)])
        self.assertTrue(all(u["reason"] for u in rep["unchecked"]))
        self.assertEqual((rep["checked"], rep["violations"]), (1, []))

    def test_a_house_position_topic_is_skipped_and_listed(self):
        rep = self.report(edit("nda.term", after="x", insert=PARAPHRASE),
                          edit("nda.remedies", find="*", replace="Remedies are available to both parties at law and in equity."),
                          house=("nda.term",))
        self.assertEqual([(s["edit"], s["topic"]) for s in rep["skipped"]], [(0, "nda.term")])
        self.assertEqual([(v["edit"], v["topic"]) for v in rep["violations"]], [(1, "nda.remedies")])  # others still held
        self.assertEqual(rep["checked"], 1)

    def test_deleting_a_clause_is_not_new_wording(self):
        for idiom in ("Intentionally Omitted.", "intentionally omitted", "[Intentionally Omitted]", "Reserved.",
                      "[Reserved]", "RESERVED"):
            self.assertEqual(self.check(edit("nda.term", find="*", replace=idiom)), (0, []), idiom)
        # must-fire: a sentence that merely mentions it is new wording
        self.assertEqual(self.check(edit("nda.term", find="*", replace="Reserved for later negotiation.")),
                         (1, [{"edit": 0, "topic": "nda.term",
                               "reason": "the clause does not contain the playbook's model language word for word"}]))

    def test_only_the_failing_edits_are_listed_with_their_index(self):
        _, v = self.check(edit("nda.term", after="x", insert=TERM_ML),
                          edit("nda.remedies", find="*", replace="Remedies are available."),
                          edit("nda.term", find="a", replace="b"),
                          edit("nda.term", find="*", replace="Term: two years."))
        self.assertEqual([(x["edit"], x["topic"]) for x in v], [(1, "nda.remedies"), (3, "nda.term")])


ACC = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
GOLDEN = os.path.join(ACC, "practices", "nda", "evals", "expected", "nda-01-golden-plan.json")


def nda_playbook(as_name=None):
    """A playbook named in practices/nda/accelerator.yaml (stdlib only): the declared standard (top-level
    `standard: { source: ... }`), or the file a skill reference ships as as_name (for example baseline-receiving.md)."""
    with open(os.path.join(ACC, "practices", "nda", "accelerator.yaml"), encoding="utf-8") as f:
        text = f.read()
    if as_name is None:
        m = re.search(r"^standard:\s*\{\s*source:\s*'([^']+)'", text, re.M)
    else:
        m = re.search(r"from:\s*'([^']+)',\s*as:\s*" + re.escape(as_name), text)
    return os.path.join(ACC, *m.group(1).split("/"))


STANDARD = nda_playbook()  # the declared NDA standard: the skills' baseline-mutual.md


def header_version(path):
    with open(path, encoding="utf-8") as f:
        return re.search(r"^Version:\s*([^|\s]+)", f.read(), re.M).group(1)


def nda_catalogue_json():
    """practices/nda/topics.yaml as the catalogue JSON playbook_parse reads (ids and sides; stdlib only)."""
    topics, cur = [], None
    with open(os.path.join(ACC, "practices", "nda", "topics.yaml"), encoding="utf-8") as f:
        for line in f:
            m = re.match(r"^\s*-\s+id:\s*(\S+)", line)
            if m:
                cur = {"id": m.group(1), "sides": []}
                topics.append(cur)
                continue
            m = re.match(r"^\s+sides:\s*\[(.*)\]", line)
            if m and cur is not None:
                cur["sides"] = [s.strip() for s in m.group(1).split(",") if s.strip()]
            m = re.match(r"^\s+status:\s*(\S+)", line)
            if m and cur is not None:
                cur["status"] = m.group(1)
    return json.dumps({"topics": topics})


class GoldenPlanAgainstTheShippedStandardTests(unittest.TestCase):
    """The real golden plan against the declared standard (the defect: normal small insertions failed with exit 4)."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp)
        self.topics = os.path.join(self.tmp, "topics.json")
        with open(self.topics, "w", encoding="utf-8") as f:
            f.write(nda_catalogue_json())
        with open(GOLDEN, encoding="utf-8") as f:
            self.plan = json.load(f)

    def run_cli(self, plan):
        path = os.path.join(self.tmp, "plan.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump(plan, f, ensure_ascii=False)
        out, err = Capture(), Capture()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = pp.main([STANDARD, "--topics", self.topics, "--side", "mutual", "--check-plan", path])
        return code, json.loads(out.getvalue()) if out.getvalue() else None, err.getvalue()

    def test_must_not_fire_the_golden_plan_passes(self):
        code, rep, err = self.run_cli(self.plan)
        self.assertEqual(code, 0, err)
        self.assertEqual((rep["violations"], rep["unchecked"]), ([], []))
        self.assertGreaterEqual(rep["checked"], 1)  # the Representatives sentence is held to the model language

    def test_must_fire_a_whole_clause_that_paraphrases_fails(self):
        reps = next(i for i, e in enumerate(self.plan["edits"]) if e.get("topic") == "nda.representatives")
        key = "insert" if "after" in self.plan["edits"][reps] else "replace"  # the text the whole-clause edit writes
        self.plan["edits"][reps][key] = (" Representatives must keep the information confidential, and each "
                                         "party answers for anything its Representatives do in breach.")
        self.plan["edits"].append({"para": "6. Compelled Disclosure.", "find": "*", "topic": "nda.compelled-disclosure",
                                   "replace": "If compelled by law, the Recipient may disclose what the order requires "
                                              "after telling the other party."})
        code, rep, err = self.run_cli(self.plan)
        self.assertEqual(code, 4)
        self.assertEqual([(v["edit"], v["topic"]) for v in rep["violations"]],
                         [(reps, "nda.representatives"), (len(self.plan["edits"]) - 1, "nda.compelled-disclosure")])
        self.assertIn(f"edits[{reps}] topic nda.representatives", err)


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

    def run_cli(self, plan, *extra):
        args = [self.pb, "--topics", self.topics, "--side", "mutual", *extra]
        if plan is not None:
            args += ["--check-plan", plan]
        out, err = Capture(), Capture()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = pp.main(args)
        return code, out.getvalue(), err.getvalue()

    def test_exit_4_lists_the_violations(self):
        plan = self.write("bad.json", json.dumps({"edits": [edit("nda.term", after="x", insert=PARAPHRASE)]}))
        code, out, err = self.run_cli(plan)
        self.assertEqual(code, 4)
        self.assertEqual(json.loads(out), {"checked": 1, "violations": [
            {"edit": 0, "topic": "nda.term",
             "reason": "the clause does not contain the playbook's model language word for word"}],
            "warnings": [], "unchecked": [], "skipped": []})
        self.assertIn("edits[0] topic nda.term", err)

    def test_exit_0_when_every_checked_clause_is_verbatim(self):
        plan = self.write("ok.json", json.dumps({"edits": [edit("nda.term", after="x", insert=TERM_ML)]}))
        code, out, err = self.run_cli(plan)
        self.assertEqual((code, json.loads(out), err),
                         (0, {"checked": 1, "violations": [], "warnings": [], "unchecked": [], "skipped": []}, ""))

    def test_unchecked_and_warnings_do_not_change_the_exit_code(self):
        plan = self.write("u.json", json.dumps({"edits": [{"para": "p", "after": "x", "insert": ANYTHING}]}))
        code, out, _ = self.run_cli(plan)
        self.assertEqual((code, [u["edit"] for u in json.loads(out)["unchecked"]]), (0, [0]))

    def test_profile_applies_house_positions_to_the_check(self):
        """The defect: --profile was ignored with --check-plan, so a house-position clause was held to the playbook."""
        plan = self.write("h.json", json.dumps({"edits": [edit("nda.term", after="x", insert=PARAPHRASE)]}))
        prof = self.write("profile.md", "# Legal profile\n\n## House positions\nnda.term: Never longer than 18 months.\n")
        code, out, _ = self.run_cli(plan, "--profile", prof)
        rep = json.loads(out)
        self.assertEqual(code, 0)
        self.assertEqual(([(s["edit"], s["topic"]) for s in rep["skipped"]], rep["violations"], rep["checked"]),
                         ([(0, "nda.term")], [], 0))
        self.assertEqual(rep["house_position_warnings"], [])
        # must-fire: a profile without a position on the topic leaves the check in force
        other = self.write("other.md", "## House positions\nnda.remedies: Injunctions only.\n")
        self.assertEqual(self.run_cli(plan, "--profile", other)[0], 4)

    def test_without_the_flag_the_playbook_is_printed_as_before(self):
        code, out, _ = self.run_cli(None)
        self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["topics"][0]["model_language"], TERM_ML)

    def test_an_unreadable_plan_is_bad_input(self):
        for name, text in (("notjson.json", "{"), ("list.json", "[]"), ("edits.json", '{"edits": 3}'),
                           ("strings.json", '{"edits": ["x", {"para": "p"}]}'), ("null.json", '{"edits": [null]}')):
            code, _, err = self.run_cli(self.write(name, text))
            self.assertEqual(code, 2, name)
            self.assertIn("edit plan", err)
        self.assertEqual(self.run_cli(os.path.join(self.tmp, "absent.json"))[0], 2)


class BaselineStandardsLineTests(unittest.TestCase):
    """Finding 7: the parser, not prose, writes the baseline's standards line (never 'customer playbook')."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp)
        self.topics = os.path.join(self.tmp, "topics.json")
        with open(self.topics, "w", encoding="utf-8") as f:
            f.write(nda_catalogue_json())
        self.version = header_version(STANDARD)
        self.stem = os.path.splitext(os.path.basename(STANDARD))[0]

    def place(self, *rel, source=STANDARD):
        with open(source, encoding="utf-8") as f:
            text = f.read()
        path = os.path.join(self.tmp, *rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
        return path

    def run_cli(self, path, *extra):
        out, err = Capture(), Capture()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = pp.main([path, "--topics", self.topics, *extra])
        self.assertEqual(code, 0, err.getvalue())
        return json.loads(out.getvalue())

    def test_the_shipped_baseline_gets_the_baseline_line_automatically(self):
        r = self.run_cli(self.place("skill", "references", "baseline-mutual.md"), "--side", "mutual")
        self.assertEqual((r["standards_line"], r["baseline"]),
                         (f"Spaarke baseline positions (not tailored) v{self.version}", True))

    def test_another_review_side_is_named(self):
        r = self.run_cli(self.place("skill", "references", "baseline-mutual.md"), "--side", "receiving")
        self.assertEqual(r["standards_line"],
                         f"Spaarke baseline positions (not tailored) v{self.version}, applied to a receiving review")

    def test_the_flag_marks_any_file_as_the_baseline(self):
        r = self.run_cli(self.place("elsewhere", "standard.md"), "--side", "mutual", "--baseline")
        self.assertEqual(r["standards_line"], f"Spaarke baseline positions (not tailored) v{self.version}")

    def test_the_one_sided_baselines_name_their_side(self):
        """The shipped Receiving and Disclosing baselines get a baseline line that says which side they hold."""
        for side in ("receiving", "disclosing"):
            with self.subTest(side=side):
                source = nda_playbook(f"baseline-{side}.md")
                version = header_version(source)
                path = self.place("skill", "references", f"baseline-{side}.md", source=source)
                r = self.run_cli(path, "--side", side)
                self.assertEqual((r["standards_line"], r["baseline"], r["meta"]["side"]),
                                 (f"Spaarke baseline positions, {side} (not tailored) v{version}", True, side))
                self.assertEqual(self.run_cli(path, "--side", "mutual")["standards_line"],
                                 f"Spaarke baseline positions, {side} (not tailored) v{version}, applied to a mutual review")

    def test_must_not_fire_a_customer_playbook_keeps_its_own_line(self):
        for rel in (("Playbook master", os.path.basename(STANDARD)), ("Playbook master", "baseline-mutual.md"),
                    ("references", "acme-mutual.md")):
            r = self.run_cli(self.place(*rel), "--side", "mutual")
            self.assertEqual(r["standards_line"], f"{self.stem} (customer playbook)", rel)
            self.assertNotIn("baseline", r)


if __name__ == "__main__":
    unittest.main()
