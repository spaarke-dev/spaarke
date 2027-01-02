"""Model language in playbook_parse: 'n/a' is empty on purpose (issue #3812), and --check-plan holds whole-clause
edits to the playbook's model language word for word (design rule 5.7-14). Each rule has must-fire and must-not-fire."""
import contextlib
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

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
        checked, v = self.check(edit("nda.term", after="Term.", insert=f"9. {TERM_ML}"),
                                edit("nda.remedies", find="*", replace="Each party may seek injunctive relief."))
        self.assertEqual((checked, v), (2, []))
        # must-fire (re-check item 2): a heading and a sentence of new wording around the model language
        checked, v = self.check(edit("nda.term", after="Term.", insert=f"9. Term. {TERM_ML} Nothing else."))
        self.assertEqual((checked, [x["topic"] for x in v]), (1, ["nda.term"]))

    def test_case_whitespace_quotes_and_the_model_languages_edge_punctuation_are_ignored_but_wording_is_not(self):
        quoted = pp.parse(playbook(term='"The Party\'s duty under this Agreement survives its termination."'),
                          CAT)["topics"]
        for text, ok in (("The Party’s duty under this\nAgreement survives its termination.", True),
                         # words around the model language are new wording (re-check item 2)
                         ("In addition, the party's duty under this Agreement survives its termination.", False),
                         ("The Party's duty under this Agreement survives its termination, and more follows here.", False),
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

    def test_must_fire_an_inserted_clause_on_an_na_topic_is_a_warning(self):
        """n/a means that no clause is meant to exist; an insertion may only narrow the document's own clause."""
        rep = self.report(edit("nda.residuals", after="x", insert=ANYTHING))
        self.assertEqual([(w["edit"], w["topic"], w["reason"]) for w in rep["warnings"]],
                         [(0, "nda.residuals", pp.NO_CLAUSE_WARNING)])
        self.assertEqual((rep["checked"], rep["violations"]), (0, []))

    def test_must_not_fire_other_edits_on_an_na_topic_or_insertions_on_other_topics(self):
        for e in (edit("nda.residuals", find="*", replace="Intentionally Omitted."),  # the clause deleted
                  edit("nda.residuals", find="*", replace=ANYTHING),  # the document's own clause rewritten
                  edit("nda.residuals", find="any person", replace="either party"),
                  edit("nda.residuals", find="residuals", comment="escalated"),
                  edit("nda.residuals", after="x", insert=", for both parties"),  # a phrase, not a clause
                  edit("nda.assignment", after="x", insert=ANYTHING)):  # no Model language line: drafting is allowed
            self.assertEqual(self.report(e)["warnings"], [], e)
        self.assertEqual(self.report(edit("nda.residuals", after="x", insert=ANYTHING),
                                     house=("nda.residuals",))["warnings"], [])  # the attorney's position wins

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
GOLDEN = os.path.join(ACC, "practices", "nda", "evals", "expected", "nda-01-golden-plan.template.json")


def _e2e_module():
    """practices/nda/evals/run_local_e2e.py: it fills the golden plan template from a standard."""
    import importlib.util
    spec = importlib.util.spec_from_file_location(
        "run_local_e2e", os.path.join(ACC, "practices", "nda", "evals", "run_local_e2e.py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


E2E = _e2e_module()


def nda_playbook(as_name=None, text=None):
    """A playbook named in practices/nda/accelerator.yaml (or in text, a version of that file), read the way the build
    reads it (YAML, build_accelerator's resolver), so any YAML spelling of the key works: the declared standard (the
    top-level `standard:` key), or the file a skill reference ships as as_name (for example baseline-receiving.md)."""
    import yaml  # the build's own dependencies: these tests run under the build's Python
    sys.path.insert(0, os.path.join(ACC, "build"))
    import build_accelerator as ba
    if text is None:
        text = ba.accelerator_text(os.path.join(ACC, "practices", "nda"))
    acc = yaml.safe_load(text)
    if as_name is None:
        rel = ba.standard_source(acc)
    else:
        rel = next(r["from"] for s in ba.resolve_standard(acc)["skills"] for r in s.get("references", [])
                   if isinstance(r, dict) and r.get("as") == as_name)
    return os.path.join(ACC, *rel.split("/"))


STANDARD = nda_playbook()  # the declared NDA standard: the skills' baseline-mutual.md


class StandardKeyFormTests(unittest.TestCase):
    """Review F4: the key was read with a regex that took single quotes only. Every YAML spelling of it resolves."""

    PATH = "practices/nda/positions/Spaarke NDA – Mutual v1.3.md"

    def forms(self):
        with open(os.path.join(ACC, "practices", "nda", "accelerator.yaml"), encoding="utf-8") as f:
            base = f.read()
        line = next(ln for ln in base.splitlines() if ln.startswith("standard:"))
        return {
            "single quotes": f"standard: {{ source: '{self.PATH}' }}",
            "double quotes": f'standard: {{ source: "{self.PATH}" }}',
            "no quotes": f"standard: {{ source: {self.PATH} }}",
            "block": f"standard:\n  source: {self.PATH}",
            "block, quoted": f'standard:\n  source: "{self.PATH}"',
            "escaped dash": 'standard: { source: "practices/nda/positions/Spaarke NDA \\u2013 Mutual v1.3.md" }',
        }, base, line

    def test_every_spelling_of_the_key_resolves(self):
        forms, base, line = self.forms()
        want = os.path.join(ACC, *self.PATH.split("/"))
        for name, spelled in forms.items():
            with self.subTest(form=name):
                text = base.replace(line, spelled)
                self.assertEqual(nda_playbook(text=text), want)
                self.assertEqual(nda_playbook("baseline-mutual.md", text=text), want)
                self.assertTrue(os.path.isfile(nda_playbook(text=text)))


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
        self.plan = self.golden(STANDARD)

    def golden(self, standard):
        """The golden plan filled for a standard, as run_local_e2e.py fills it from the shipped baseline."""
        with open(GOLDEN, encoding="utf-8") as f:
            template = json.load(f)
        with open(standard, encoding="utf-8") as f:
            topics = pp.parse(f.read(), pp.load_catalogue(self.topics))["topics"]
        term = E2E.term_position(next(t["preferred"] for t in topics if t["id"] == "nda.term"))
        return E2E.golden_plan(template, topics, term)

    def run_cli(self, plan, standard=STANDARD):
        path = os.path.join(self.tmp, "plan.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump(plan, f, ensure_ascii=False)
        out, err = Capture(), Capture()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = pp.main([standard, "--topics", self.topics, "--side", "mutual", "--check-plan", path])
        return code, json.loads(out.getvalue()) if out.getvalue() else None, err.getvalue()

    def test_must_not_fire_the_golden_plan_passes(self):
        code, rep, err = self.run_cli(self.plan)
        self.assertEqual(code, 0, err)
        self.assertEqual((rep["violations"], rep["unchecked"]), ([], []))
        self.assertGreaterEqual(rep["checked"], 1)  # the Representatives edit is held to the model language

    def test_the_plan_follows_each_mutual_standard(self):
        """Review F3: the whole-clause edits are the standard's own model language, filled in for each mutual
        standard in positions/, and --check-plan holds them to it (warnings none: the wording is the standard's)."""
        positions = os.path.join(ACC, "practices", "nda", "positions")
        known = {"Spaarke NDA – Mutual v1.3.md": 1}  # whole clauses checked
        seen = 0
        for name in sorted(os.listdir(positions)):
            path = os.path.join(positions, name)
            with open(path, encoding="utf-8") as f:
                if not re.search(r"^Version:.*\bSide:\s*mutual\b", f.read(), re.M):
                    continue
            with self.subTest(standard=name):
                seen += 1
                plan = self.golden(path)
                code, rep, err = self.run_cli(plan, path)
                self.assertEqual(code, 0, err)
                self.assertEqual((rep["violations"], rep["warnings"], rep["unchecked"]), ([], [], []))
                with open(path, encoding="utf-8") as f:
                    topics = {t["id"]: t for t in pp.parse(f.read(), pp.load_catalogue(self.topics))["topics"]}
                reps = [e for e in plan["edits"] if e.get("topic") == "nda.representatives"]
                self.assertEqual(len(reps), 1)
                self.assertEqual(pp.whole_clause_text(reps[0]).strip(), topics["nda.representatives"]["model_language"])
                law = [e for e in plan["edits"] if e.get("topic") == "nda.governing-law-venue"]
                # The law is edited to a party's home state; the venue is asked about in a comment, never edited.
                self.assertEqual([(e["find"], e.get("replace")) for e in law],
                                 [("Travis County, Texas", None), ("State of Texas.", "Delaware")])
                if name in known:
                    self.assertEqual(rep["checked"], known[name])
                text = json.dumps(plan, ensure_ascii=False)
                self.assertNotIn("{{", text)
                self.assertNotIn("choose", plan["edits"][0])
        self.assertGreaterEqual(seen, 1)

    def test_no_comment_says_that_we_would_accept_less(self):
        """A comment can reach the other side, so none names our fallback (the plan and the skill's comment library)."""
        names = re.compile(r"\b(our|standard) (standard )?fallback\b|accept any version|would accept", re.I)
        self.assertRegex("30 days, our standard fallback.", names)  # must fire
        for e in self.plan["edits"]:
            self.assertNotRegex(e.get("comment") or "", names)
        with open(os.path.join(ACC, "practices", "nda", "skills", "spaarke-nda-review", "references",
                               "comment-library.md"), encoding="utf-8") as f:
            examples = [ln for ln in f if ln.startswith("|")]
        self.assertGreater(len(examples), 5)
        for line in examples:
            self.assertNotRegex(line, names)

    def test_the_representatives_sentence_is_not_said_twice(self):
        """Review F3: the plan appended the v1.2 responsibility sentence to the v1.3 clause, saying the point twice."""
        with open(GOLDEN, encoding="utf-8") as f:
            raw = f.read()
        self.assertNotIn("Each party is responsible for any breach", raw)
        self.assertNotIn("remains responsible for its Representatives", raw)

    def test_a_topic_without_model_language_fails_loudly(self):
        with open(STANDARD, encoding="utf-8") as f:
            topics = pp.parse(f.read(), pp.load_catalogue(self.topics))["topics"]
        none = next(t["id"] for t in topics if not t.get("model_language"))
        template = {"edits": [{"para": "x", "find": "*", "replace": "{{model_language:%s}}" % none, "topic": none}]}
        with self.assertRaises(ValueError) as cm:
            E2E.golden_plan(template, topics, "two (2) years")
        self.assertIn(none, str(cm.exception))
        with self.assertRaises(ValueError):  # a choose with no alternative that holds
            E2E.golden_plan({"edits": [{"choose": [{"when_model_language": none, "edits": []}]}]}, topics, "t")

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


class PartialModelLanguageTests(unittest.TestCase):
    """Review F2: a playbook's If missing line may direct part of the model language (v1.3 whistleblower: the first
    sentence; governing law: a party's home state in place of Delaware). That is a warning, not a violation; a
    sentence of new wording, or no model-language sentence, stays a violation."""

    V13 = os.path.join(ACC, "practices", "nda", "positions", "Spaarke NDA – Mutual v1.3.md")

    @classmethod
    def setUpClass(cls):
        tmp = tempfile.mkdtemp()
        try:
            path = os.path.join(tmp, "topics.json")
            with open(path, "w", encoding="utf-8") as f:
                f.write(nda_catalogue_json())
            with open(cls.V13, encoding="utf-8") as f:
                cls.topics = pp.parse(f.read(), pp.load_catalogue(path))["topics"]
        finally:
            shutil.rmtree(tmp)
        cls.ml = {t["id"]: t["model_language"] for t in cls.topics if t.get("model_language")}

    def check(self, topic, text):
        return pp.check_plan_report({"edits": [{"para": "x", "find": "*", "replace": text, "topic": topic}]},
                                    self.topics)

    def reasons(self, rep):
        return [w["reason"] for w in rep["warnings"]]

    def test_sentence_splitting_keeps_abbreviations_sections_and_lists(self):
        whistle = pp.split_sentences(self.ml["nda.whistleblower-dtsa"])
        self.assertEqual(len(whistle), 3, whistle)
        self.assertIn("18 U.S.C. § 1833(b), that an individual", whistle[1])
        self.assertIn("(a) is made (i) in confidence", whistle[1])
        self.assertEqual(pp.split_sentences("Under 18 U.S.C. Section 1833 and e.g. Rule 5, i.e. The Act, it holds. "
                                            "Acme Inc. Beta Ltd. and Gamma Co. agree. (a) The first. Done."),
                         ["Under 18 U.S.C. Section 1833 and e.g. Rule 5, i.e. The Act, it holds.",
                          "Acme Inc. Beta Ltd. and Gamma Co. agree.", "(a) The first.", "Done."])

    def test_must_not_fire_the_whistleblower_first_sentence_alone(self):
        first = pp.split_sentences(self.ml["nda.whistleblower-dtsa"])[0]
        rep = self.check("nda.whistleblower-dtsa", first)
        self.assertEqual((rep["checked"], rep["violations"]), (1, []))
        self.assertEqual(self.reasons(rep), [pp.PARTIAL_WARNING])

    def test_must_not_fire_the_governing_law_clause_in_another_state(self):
        law = self.ml["nda.governing-law-venue"]
        rep = self.check("nda.governing-law-venue", law.replace("Delaware", "California"))
        self.assertEqual(rep["violations"], [])
        self.assertEqual(len(rep["warnings"]), 1)
        self.assertIn("jurisdiction swapped: Delaware -> California", rep["warnings"][0]["reason"])
        # a county beside the state, swapped with it
        county = "The state and federal courts located in New Castle County, Delaware have exclusive jurisdiction."
        model = [{"id": "nda.governing-law-venue", "model_language": county}]
        rep = pp.check_plan_report({"edits": [{"para": "x", "find": "*", "topic": "nda.governing-law-venue",
                                               "replace": "The state and federal courts located in Travis County, "
                                                          "Texas have exclusive jurisdiction."}]}, model)
        self.assertEqual(rep["violations"], [])
        self.assertEqual(self.reasons(rep),
                         ["jurisdiction swapped: Delaware -> Texas (county 'Travis County' not verified); confirm "
                          "it is the home state the playbook's Preferred or If missing line names"])

    def test_must_not_fire_the_venue_kept_and_the_state_changed(self):
        first, second = pp.split_sentences(self.ml["nda.governing-law-venue"])
        rep = self.check("nda.governing-law-venue", first.replace("Delaware", "New York") + " " + second)
        self.assertEqual(rep["violations"], [])
        self.assertEqual(len(rep["warnings"]), 1)
        self.assertIn("Delaware -> New York", rep["warnings"][0]["reason"])

    def test_must_fire_a_paraphrase_with_no_model_language_sentence(self):
        rep = self.check("nda.whistleblower-dtsa", "Nothing here stops anyone from talking to a regulator about a "
                                                   "possible breach of the law, and no consent is needed first.")
        self.assertEqual([v["topic"] for v in rep["violations"]], ["nda.whistleblower-dtsa"])

    def test_must_fire_one_verbatim_sentence_plus_new_wording(self):
        first = pp.split_sentences(self.ml["nda.whistleblower-dtsa"])[0]
        rep = self.check("nda.whistleblower-dtsa", first + " Each party may also tell its auditors anything it likes "
                                                           "about this Agreement.")
        self.assertEqual([v["topic"] for v in rep["violations"]], ["nda.whistleblower-dtsa"])
        self.assertEqual(rep["warnings"], [])

    def test_must_fire_a_state_outside_the_list_or_another_noun(self):
        first, second = pp.split_sentences(self.ml["nda.governing-law-venue"])
        for place in ("Ontario", "England"):
            rep = self.check("nda.governing-law-venue", first.replace("Delaware", place) + " " + second)
            self.assertEqual(len(rep["violations"]), 1, place)

    def test_role_names_and_a_partial_insert_together(self):
        sentence = pp.split_sentences(self.ml["nda.representatives"])[0].replace("The Receiving Party", "The Recipient")
        rep = self.check("nda.representatives", sentence)
        self.assertEqual(rep["violations"], [])
        self.assertEqual(sorted(self.reasons(rep)), sorted([pp.PARTIAL_WARNING, pp.ROLE_WARNING]))

    # Re-check of the F2 fix: every whole clause is judged sentence by sentence, parametrised over the v1.3 topics
    # that have model language. Each case is one clause for one topic.

    COUNTY_ML = "The state and federal courts located in New Castle County, Delaware have exclusive jurisdiction."
    COUNTY_TOPIC = "nda.governing-law-venue"

    def insert(self, topic, text):
        return pp.check_plan_report({"edits": [{"para": "x", "after": "x", "insert": text, "topic": topic}]},
                                    self.topics)

    def cases(self, make, min_sentences=1):
        """[(topic, clause)] for each v1.3 topic with model language whose sentences make() turns into a clause
        (make returns None to skip the topic); at least one topic must give a case."""
        out = []
        for topic, ml in sorted(self.ml.items()):
            sentences = pp.split_sentences(ml)
            if len(sentences) < min_sentences:
                continue
            text = make(ml, sentences)
            if text is not None:
                out.append((topic, text))
        self.assertTrue(out, "no v1.3 topic gives a case")
        return out

    def assert_fires(self, cases, how="replace"):
        for topic, text in cases:
            with self.subTest(topic=topic, clause=text[:80]):
                rep = self.check(topic, text) if how == "replace" else self.insert(topic, text)
                self.assertEqual(rep["checked"], 1)
                self.assertEqual([v["topic"] for v in rep["violations"]], [topic])

    def assert_passes(self, cases, warnings=()):
        for topic, text in cases:
            with self.subTest(topic=topic, clause=text[:80]):
                rep = self.check(topic, text)
                self.assertEqual((rep["checked"], rep["violations"]), (1, []))
                self.assertEqual(self.reasons(rep), list(warnings))

    def test_must_not_fire_the_whole_model_language_of_every_topic(self):
        self.assert_passes(self.cases(lambda ml, s: ml))

    def test_must_fire_a_negation_added_or_removed(self):
        added = self.cases(lambda ml, s: re.sub(r"\b(shall|may|will|must|is|are)\b", r"\1 not", ml, count=1)
                           if re.search(r"\b(shall|may|will|must|is|are)\b", ml) else None)
        removed = self.cases(lambda ml, s: re.sub(r"\b(not|no|never)\s+", "", ml, count=1)
                             if re.search(r"\b(not|no|never)\s+", ml) else None)
        self.assert_fires(added + removed)

    def test_must_fire_a_number_changed(self):
        self.assert_fires(self.cases(lambda ml, s: re.sub(r"\d+", lambda m: str(int(m.group()) + 1), ml, count=1)
                                     if re.search(r"\d", ml) else None))

    def test_must_fire_the_roles_swapped_in_a_partial_insert(self):
        def swap(ml, sentences):
            s = next((x for x in sentences if "Receiving Party" in x or "Disclosing Party" in x), None)
            if s is None:
                return None
            return (s.replace("Receiving Party", "\0").replace("Disclosing Party", "Receiving Party")
                    .replace("\0", "Disclosing Party"))
        self.assert_fires(self.cases(swap), how="insert")

    def test_must_fire_a_truncation_mid_sentence(self):
        def cut(ml, sentences):
            words = sentences[-1].split()
            return " ".join(sentences[:-1] + [" ".join(words[:-3]).rstrip(",;:") + "."])
        self.assert_fires(self.cases(cut))
        # the clause starting mid-sentence (its first two words dropped; "The" alone is a role-name spelling)
        self.assert_fires(self.cases(lambda ml, s: ml.split(None, 2)[2][0].upper() + ml.split(None, 2)[2][1:]))

    def test_must_fire_the_partial_warning_for_a_strict_prefix_or_suffix(self):
        self.assert_passes(self.cases(lambda ml, s: " ".join(s[:-1]), min_sentences=2), [pp.PARTIAL_WARNING])
        self.assert_passes(self.cases(lambda ml, s: " ".join(s[1:]), min_sentences=2), [pp.PARTIAL_WARNING])

    def test_must_fire_sentences_out_of_order(self):
        self.assert_fires(self.cases(lambda ml, s: " ".join([s[1], s[0]] + s[2:]), min_sentences=2))
        self.assert_fires(self.cases(lambda ml, s: " ".join(s[1:] + [s[0]]), min_sentences=2))

    def test_must_fire_a_sentence_said_twice(self):
        self.assert_fires(self.cases(lambda ml, s: " ".join([s[0]] + s)))  # s1 s1 s2 ... (s1 s1 for one sentence)
        self.assert_fires(self.cases(lambda ml, s: " ".join(s + [s[-1]])))

    def test_must_fire_wording_added_around_the_whole_model_language(self):
        def end_changed(ml, sentences):  # its final period replaced by " and the like."
            return re.sub(r"[.!?]['\"”’)]*\s*$", "", ml.rstrip()) + " and the like."
        self.assert_fires(self.cases(end_changed))
        self.assert_fires(self.cases(lambda ml, s: "The parties agree as follows. " + ml))
        self.assert_fires(self.cases(lambda ml, s: ml + " This applies to each party's affiliates as well."))
        self.assert_fires(self.cases(lambda ml, s: "In addition, " + ml[0].lower() + ml[1:]))
        self.assert_fires(self.cases(lambda ml, s: "Assignment. " + ml))  # a heading is not model language

    def test_must_fire_a_literal_placeholder(self):
        law = self.ml[self.COUNTY_TOPIC]
        self.assert_fires([(self.COUNTY_TOPIC, law.replace("Delaware", p)) for p in ("<state>", "<State>", "<STATE>")]
                          + [(self.COUNTY_TOPIC, pp.split_sentences(law)[0].replace("Delaware", "<state>"))])
        self.assert_fires(self.cases(lambda ml, s: ml.replace("The Receiving Party", "<receiving-party>", 1)
                                     if "The Receiving Party" in ml else None))
        model = [{"id": self.COUNTY_TOPIC, "model_language": self.COUNTY_ML}]
        rep = pp.check_plan_report({"edits": [{"para": "x", "find": "*", "topic": self.COUNTY_TOPIC,
                                               "replace": self.COUNTY_ML.replace("New Castle County", "<county>")}]},
                                   model)
        self.assertEqual(len(rep["violations"]), 1)

    def county(self, replace, ml=None):
        model = [{"id": self.COUNTY_TOPIC, "model_language": ml or self.COUNTY_ML}]
        return pp.check_plan_report({"edits": [{"para": "x", "find": "*", "topic": self.COUNTY_TOPIC,
                                                "replace": replace}]}, model)

    def test_must_fire_the_county_warning_names_the_state_and_the_unverified_county(self):
        for county, state in (("Washington County", "Texas"), ("Evil Tax County", "Texas")):
            with self.subTest(county=county):
                rep = self.county(self.COUNTY_ML.replace("New Castle County, Delaware", f"{county}, {state}"))
                self.assertEqual(rep["violations"], [])
                self.assertEqual(self.reasons(rep), [f"jurisdiction swapped: Delaware -> {state} (county '{county}' "
                                                     "not verified); confirm it is the home state the playbook's "
                                                     "Preferred or If missing line names"])

    def test_must_fire_a_jurisdiction_change_with_no_state_swapped(self):
        rep = self.county(self.COUNTY_ML.replace("New Castle County", "Kent County"))  # Delaware kept
        self.assertEqual(len(rep["violations"]), 1)
        self.assertEqual(rep["warnings"], [])

    def test_must_not_fire_st_louis_county_or_a_parish_or_borough(self):
        for place, state in (("St. Louis County", "Missouri"), ("Orleans Parish", "Louisiana"),
                             ("Matanuska-Susitna Borough", "Alaska")):
            with self.subTest(place=place):
                rep = self.county(self.COUNTY_ML.replace("New Castle County, Delaware", f"{place}, {state}"))
                self.assertEqual(rep["violations"], [])
                self.assertEqual(self.reasons(rep), [f"jurisdiction swapped: Delaware -> {state} (county '{place}' "
                                                     "not verified); confirm it is the home state the playbook's "
                                                     "Preferred or If missing line names"])
        st_louis = ("The state and federal courts located in St. Louis County, Missouri have exclusive jurisdiction. "
                    "Each party consents to that jurisdiction.")
        self.assertEqual(len(pp.split_sentences(st_louis)), 2)
        rep = self.county(st_louis, ml=st_louis)
        self.assertEqual((rep["violations"], rep["warnings"]), ([], []))

    def test_must_not_fire_a_leading_enumeration(self):
        for mark in ("1. ", "5. ", "Section 5. ", "(a) "):
            with self.subTest(mark=mark):
                self.assert_passes(self.cases(lambda ml, s: mark + ml))
                self.assert_passes(self.cases(lambda ml, s: mark + s[0], min_sentences=2), [pp.PARTIAL_WARNING])
        self.assertEqual(pp.split_sentences("1. Neither party may assign it. Section 5. The rest follows."),
                         ["1. Neither party may assign it.", "Section 5. The rest follows."])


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
        """No shipped baseline beside the script (this source tree has no references/ next to core/engines): a copy of
        the standard is read as a customer playbook, whatever its name or folder."""
        for rel in (("Playbook master", os.path.basename(STANDARD)), ("Playbook master", "baseline-mutual.md"),
                    ("references", "acme-mutual.md")):
            r = self.run_cli(self.place(*rel), "--side", "mutual")
            self.assertEqual(r["standards_line"], f"{self.stem} (customer playbook)", rel)
            self.assertNotIn("baseline", r)

    def shipped(self):
        """A skill's references/ folder holding the three NDA baselines, as the build ships them."""
        refs = os.path.join(self.tmp, "skill", "references")
        for side in ("mutual", "receiving", "disclosing"):
            self.place("skill", "references", f"baseline-{side}.md", source=nda_playbook(f"baseline-{side}.md"))
        return refs

    def test_a_spaarke_playbook_in_playbook_master_is_the_baseline(self):
        """Review F1: the package's own playbooks in Playbook master were labelled '(customer playbook)'. A file whose
        text is a shipped baseline (line endings and a BOM ignored) is the baseline."""
        refs = self.shipped()
        master = self.place("Playbook master", os.path.basename(STANDARD))
        with open(master, encoding="utf-8") as f:
            text = f.read()
        crlf = os.path.join(self.tmp, "Playbook master", "crlf-bom.md")
        with open(crlf, "w", encoding="utf-8-sig", newline="\r\n") as f:
            f.write(text)
        with mock.patch.object(pp, "SHIPPED_REFERENCES", refs):
            for path in (master, crlf):
                r = self.run_cli(path, "--side", "mutual")
                self.assertEqual((r["standards_line"], r["baseline"]),
                                 (f"Spaarke baseline positions (not tailored) v{self.version}", True), path)
            receiving = self.place("Playbook master", "Spaarke NDA – Receiving.md",
                                   source=nda_playbook("baseline-receiving.md"))
            r = self.run_cli(receiving, "--side", "receiving")
            self.assertEqual(r["standards_line"],
                             f"Spaarke baseline positions, receiving (not tailored) v{header_version(receiving)}")
            # must not fire: one changed word makes it the user's own playbook
            edited = os.path.join(self.tmp, "Playbook master", "edited.md")
            with open(edited, "w", encoding="utf-8") as f:
                f.write(text.replace("Priority: High", "Priority: Medium", 1))
            r = self.run_cli(edited, "--side", "mutual")
            self.assertEqual(r["standards_line"], f"{self.stem} (customer playbook)")
            self.assertNotIn("baseline", r)

    def test_the_script_finds_the_references_beside_it(self):
        """In a built skill, scripts/playbook_parse.py compares with <skill>/references/, found from its own path."""
        self.shipped()
        scripts = os.path.join(self.tmp, "skill", "scripts")
        os.makedirs(scripts)
        shutil.copy2(os.path.join(os.path.dirname(HERE), "playbook_parse.py"), scripts)
        master = self.place("Playbook master", os.path.basename(STANDARD))
        p = subprocess.run([sys.executable, "-B", os.path.join(scripts, "playbook_parse.py"), master, "--topics",
                            self.topics, "--side", "mutual"], capture_output=True, text=True, encoding="utf-8")
        self.assertEqual(p.returncode, 0, p.stderr)
        r = json.loads(p.stdout)
        self.assertEqual((r["standards_line"], r.get("baseline")),
                         (f"Spaarke baseline positions (not tailored) v{self.version}", True))


if __name__ == "__main__":
    unittest.main()
