"""Release gates: model-language completeness (design 5.7-14), the one version stamp, and what the NDA build ships
(library review in the plugin, one NDA standard, no transitional Word copy)."""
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
import zipfile
from unittest import mock

import yaml

HERE = os.path.dirname(os.path.abspath(__file__))
BUILD = os.path.dirname(HERE)
ROOT = os.path.dirname(BUILD)
sys.path[:0] = [BUILD, os.path.join(ROOT, "core", "engines")]
import build_accelerator as ba  # noqa: E402
import build_package as bp  # noqa: E402
import gates  # noqa: E402
import playbook_parse  # noqa: E402

NDA_DIR = os.path.join(ROOT, "practices", "nda")
CAT = {"x.a": {"mutual"}, "x.b": {"mutual"}, "x.c": {"mutual"}}


def nda_acc():
    """practices/nda/accelerator.yaml as written (the 'standard' token unresolved)."""
    return yaml.safe_load(ba.accelerator_text(NDA_DIR))


def declared_standard():
    """The NDA standard's path relative to src/accelerators, read through the top-level 'standard' key."""
    return ba.standard_source(nda_acc())


def nda_sides():
    with open(os.path.join(NDA_DIR, "topics.yaml"), encoding="utf-8") as f:
        return {t["id"]: set(t["sides"]) for t in yaml.safe_load(f)["topics"] if t.get("status") != "retired"}


def parsed(rel):
    with open(os.path.join(ROOT, rel), encoding="utf-8") as f:
        return playbook_parse.parse(f.read(), nda_sides())


def shipped_gaps():
    """{source: model-language gaps} for every non-sample NDA playbook the build checks."""
    acc = ba.resolve_standard(nda_acc())
    return {pb["source"]: gates.model_language_gaps(parsed(pb["source"]))
            for pb in acc["playbooks"] if not pb.get("sample")}
HEADER = "# Playbook: X\nVersion: 1.0 | Side: mutual\n\n"


def topic(tid, model=None):
    ml = f"Model language: {model}\n" if model is not None else ""
    return f"## topic: {tid}\nPreferred: p.\n{ml}Priority: High\n\n"


def parse(*topics):
    return playbook_parse.parse(HEADER + "".join(topics), CAT)


class ModelLanguageGateTests(unittest.TestCase):
    def test_release_with_missing_model_language_fails_and_lists_the_topics(self):
        pb = parse(topic("x.a", '"Wording A."'), topic("x.b"), topic("x.c"))
        level, msg = gates.model_language_gate(pb, "release", "pb.md")
        self.assertEqual(level, "fail")
        self.assertIn("2 of 3 topics", msg)
        self.assertIn("x.b, x.c", msg)
        with self.assertRaises(ba.GateFailure) as cm:
            ba.check_model_language(pb, "release", "pb.md")
        self.assertIn("x.b", str(cm.exception))

    def test_release_with_every_topic_covered_or_na_passes(self):
        pb = parse(topic("x.a", '"Wording A."'), topic("x.b", "n/a"), topic("x.c", "N/A"))
        self.assertEqual(gates.model_language_gate(pb, "release", "pb.md"), ("ok", None))
        self.assertEqual(ba.check_model_language(pb, "release", "pb.md"), "ok")

    def test_release_counts_a_topic_the_playbook_is_silent_on(self):
        pb = parse(topic("x.a", '"Wording A."'), topic("x.b", "n/a"))  # x.c is silent
        level, msg = gates.model_language_gate(pb, "release", "pb.md")
        self.assertEqual(level, "fail")
        self.assertIn("1 of 3 topics", msg)
        self.assertIn("x.c", msg)

    def test_other_statuses_only_warn_with_the_count_and_the_ids(self):
        pb = parse(topic("x.a", '"Wording A."'), topic("x.b"), topic("x.c"))
        for status in ("release-candidate", "mvp-test"):
            level, msg = gates.model_language_gate(pb, status, "pb.md")
            self.assertEqual(level, "warn", status)
            self.assertIn("2 of 3", msg)
            self.assertIn("x.b, x.c", msg)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(ba.check_model_language(pb, "release-candidate", "pb.md"), "warn")  # no exception
        self.assertIn("WARNING: pb.md: model language missing on 2 of 3 topics", out.getvalue())

    def test_na_is_not_the_same_as_empty(self):
        pb = parse(topic("x.a", "n/a"), topic("x.b", '""'), topic("x.c"))
        self.assertEqual(gates.model_language_gaps(pb), ["x.b", "x.c"])


class StatusTests(unittest.TestCase):
    """Finding 6: a status outside the closed set (a typo such as 'Release' or 'relase') must not pass as a
    non-release status and only warn."""

    def test_must_fire_on_any_status_outside_the_closed_set(self):
        pb = parse(topic("x.a", '"A."'), topic("x.b", '"B."'), topic("x.c", '"C."'))  # complete: only status can fail
        for status in ("Release", "relase", "rc", "", None, "release "):
            self.assertIsNotNone(gates.status_problem(status), status)
            level, msg = gates.model_language_gate(pb, status, "pb.md")
            self.assertEqual(level, "fail", status)
            self.assertIn("is not one of mvp-test, release-candidate, release", msg)
            with self.assertRaises(ba.GateFailure):
                ba.check_model_language(pb, status, "pb.md")

    def test_must_not_fire_on_the_three_statuses(self):
        for status in ("mvp-test", "release-candidate", "release"):
            self.assertIsNone(gates.status_problem(status), status)

    def test_the_nda_build_fails_on_an_unknown_status(self):
        real = yaml.safe_load

        def typo(stream):
            data = real(stream)
            return {**data, "status": "relase"} if isinstance(data, dict) and "playbooks" in data else data
        tmp = tempfile.mkdtemp()
        try:
            out = io.StringIO()
            with mock.patch.object(ba.yaml, "safe_load", side_effect=typo), contextlib.redirect_stdout(out):
                code = ba.main(["--practice", "nda", "--skip-tests", "--out", tmp])
        finally:
            shutil.rmtree(tmp)
        self.assertEqual(code, 1, out.getvalue())
        self.assertIn("BUILD FAILED: practices/nda/accelerator.yaml: status 'relase' is not one of", out.getvalue())

    def test_the_package_build_fails_on_an_unknown_status(self):
        real = yaml.safe_load
        with mock.patch.object(bp.yaml, "safe_load", side_effect=lambda s: {**real(s), "status": "Release"}):
            with self.assertRaises(bp.GateFailure) as cm:
                bp.accelerator("legal-hold")
        self.assertIn("status 'Release'", str(cm.exception))


class ManifestVersionTests(unittest.TestCase):
    """Finding 8: rc.1, rc.2 and 1.0.0 all became manifest 1.0.0, so a later upload did not sort higher."""

    def test_release_candidates_sort_between_the_old_uploads_and_the_release(self):
        mapped = [ba.manifest_version(v) for v in ("1.0.0-rc.1", "1.0.0-rc.2", "1.0.0-rc.10", "1.0.0")]
        self.assertEqual(mapped, ["0.99.1", "0.99.2", "0.99.10", "1.0.0"])
        ordered = [tuple(int(n) for n in v.split(".")) for v in ["0.1.9"] + mapped]  # 0.1.x: the uploads before
        self.assertEqual(ordered, sorted(ordered))
        self.assertEqual(len(set(ordered)), len(ordered))
        self.assertEqual(ba.manifest_version("2.0.0-rc.3"), "1.99.3")
        self.assertEqual(ba.manifest_version("1.2.3"), "1.2.3")

    def test_a_shape_it_cannot_order_fails(self):
        for v in ("1.0.0-beta.1", "1.1.0-rc.1", "0.0.0-rc.1", "1.0", "v1.0.0", "1.0.0-rc1"):
            with self.assertRaises(ba.GateFailure, msg=v):
                ba.manifest_version(v)


class PracticeEvalsTests(unittest.TestCase):
    """A practice without evals/ (Legal Hold) builds as mvp-test only; Build-Accelerator used to crash on it."""

    def test_mvp_test_practice_without_evals_builds(self):
        with tempfile.TemporaryDirectory() as d:
            self.assertFalse(ba.practice_has_evals(d, "mvp-test"))

    def test_product_practice_without_evals_fails(self):
        with tempfile.TemporaryDirectory() as d:
            for status in ba.PRODUCT_STATUSES:
                with self.assertRaises(ba.GateFailure):
                    ba.practice_has_evals(d, status)

    def test_practice_with_evals_runs_them(self):
        with tempfile.TemporaryDirectory() as d:
            os.makedirs(os.path.join(d, "evals"))
            self.assertTrue(ba.practice_has_evals(d, "release-candidate"))

    def test_real_practices(self):
        practices = os.path.join(ROOT, "practices")
        self.assertTrue(ba.practice_has_evals(os.path.join(practices, "nda"), "release-candidate"))
        self.assertFalse(ba.practice_has_evals(os.path.join(practices, "legal-hold"), "mvp-test"))


class ShippedPlaybookTests(unittest.TestCase):
    """The gate applied to the real shipped files: a standard with gaps warns in a normal build and fails a build
    with status release; a standard with none passes both."""

    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp()
        cls.work = os.path.join(cls.tmp, "work")
        cls.spec = bp.playbooks()[0]  # the NDA library playbook: the declared standard
        cls.gaps = shipped_gaps()

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.tmp)

    def render(self, status):
        out = io.StringIO()
        lk = os.path.join(self.tmp, status or "none")
        with mock.patch.object(bp, "accelerator", return_value={"status": status}), contextlib.redirect_stdout(out):
            bp.render_playbook(self.spec, self.work, lk)
        return out.getvalue()

    def test_package_build_warns_for_release_candidate_and_fails_for_release(self):
        self.assertEqual(self.spec["source"], os.path.join(ROOT, declared_standard()))
        if self.gaps[declared_standard()]:
            self.assertIn("WARNING:", self.render("release-candidate"))
            with self.assertRaises(bp.GateFailure) as cm:
                self.render("release")
            self.assertIn("model language", str(cm.exception))
        else:  # complete model language (n/a where none is meant): neither a warning nor a failure
            self.assertNotIn("WARNING:", self.render("release-candidate"))
            self.assertNotIn("WARNING:", self.render("release"))

    def test_the_nda_build_fails_with_status_release_and_warns_otherwise(self):
        real = yaml.safe_load

        def as_release(stream):  # only accelerator.yaml has a playbooks list
            data = real(stream)
            return {**data, "status": "release"} if isinstance(data, dict) and "playbooks" in data else data
        out = io.StringIO()
        with mock.patch.object(ba.yaml, "safe_load", side_effect=as_release), contextlib.redirect_stdout(out):
            code = ba.main(["--practice", "nda", "--skip-tests", "--out", os.path.join(self.tmp, "release-build")])
        first_gap = next(([s, g[0]] for s, g in self.gaps.items() if g), None)
        if first_gap:
            self.assertEqual(code, 1, out.getvalue())
            self.assertIn("BUILD FAILED: model language (release)", out.getvalue())
            self.assertIn(first_gap[1], out.getvalue())
        else:
            self.assertEqual(code, 0, out.getvalue())
            self.assertNotIn("model language", out.getvalue())

    def test_the_nda_build_checks_the_playbooks_entry_but_not_the_sample(self):
        acc = ba.resolve_standard(nda_acc())
        entries = {os.path.basename(p["source"]): p for p in acc["playbooks"]}
        for name in (os.path.basename(declared_standard()), "Spaarke NDA – Receiving v1.0.md",
                     "Spaarke NDA – Disclosing v1.0.md"):
            self.assertNotIn("sample", entries[name])
        self.assertTrue(entries["acme-nda-disclosing.md"]["sample"])

    def test_the_one_sided_baselines_have_no_model_language_gaps(self):
        """Receiving and Disclosing mark 'Model language: n/a' where none is meant (3 and 4 topics): not gaps."""
        for name, side, topics, na in (("Receiving v1.0", "receiving", 20, 3), ("Disclosing v1.0", "disclosing", 24, 4)):
            rel = f"practices/nda/positions/Spaarke NDA – {name}.md"
            pb = parsed(rel)
            self.assertEqual((pb["meta"]["side"], len(pb["topics"]), pb["silent_topics"]), (side, topics, []), name)
            self.assertEqual(sum(1 for t in pb["topics"] if t.get("model_language_na")), na, name)
            self.assertEqual(self.gaps[rel], [], name)
        receiving = {t["id"] for t in parsed("practices/nda/positions/Spaarke NDA – Receiving v1.0.md")["topics"]}
        self.assertEqual(set(nda_sides()) - receiving, {"nda.one-sided-carveouts", "nda.reverse-engineering",
                                                        "nda.data-use-licence-back", "nda.trade-secret-preservation"})


class StandardGuardTests(unittest.TestCase):
    """The declared standard is the only mutual playbook accelerator.yaml names (comments included); one-sided
    playbooks may be named freely."""

    def setUp(self):
        self.acc, self.text = nda_acc(), ba.accelerator_text(NDA_DIR)
        self.others = [n for n in sorted(os.listdir(os.path.join(NDA_DIR, "positions")))
                       if ba.playbook_side(os.path.join(NDA_DIR, "positions", n)) == "mutual"
                       and f"practices/nda/positions/{n}" != declared_standard()]

    def test_must_not_fire_on_the_real_file(self):
        self.assertEqual(ba.standard_problems(NDA_DIR, self.acc, self.text), [])
        self.assertEqual(self.text.count(os.path.splitext(os.path.basename(declared_standard()))[0]), 1)
        for name in self.others:  # today: the next standard waits in positions/, named nowhere in accelerator.yaml
            self.assertNotIn(os.path.splitext(name)[0], self.text)

    def test_must_not_fire_on_the_one_sided_playbooks(self):
        text = self.text + "\n# Spaarke NDA – Receiving v1.0 and Spaarke NDA – Disclosing v1.0 ship beside it\n"
        self.assertEqual(ba.standard_problems(NDA_DIR, self.acc, text), [])

    def test_must_fire_on_another_mutual_playbook_in_a_comment_or_entry(self):
        with tempfile.TemporaryDirectory() as practice:  # a practice folder whose positions/ holds a second mutual file
            os.makedirs(os.path.join(practice, "positions"))
            for name in ("Spaarke NDA – Mutual v9.9.md", "Spaarke NDA – Receiving v1.0.md"):
                src = declared_standard() if "Mutual" in name else "practices/nda/positions/" + name
                shutil.copy2(os.path.join(ROOT, src), os.path.join(practice, "positions", name))
            self.assertEqual(ba.standard_problems(practice, self.acc, self.text), [])
            for text in (self.text + "\n# next: Spaarke NDA – Mutual v9.9\n",
                         self.text + "\n  - source: 'practices/nda/positions/Spaarke NDA – Mutual v9.9.md'\n"):
                problems = ba.standard_problems(practice, self.acc, text)
                self.assertEqual(len(problems), 1, problems)
                self.assertIn("Spaarke NDA – Mutual v9.9.md", problems[0])
            self.assertEqual(ba.standard_problems(practice, self.acc, self.text + "\n# Spaarke NDA – Receiving v1.0\n"), [])

    def test_must_fire_on_a_missing_or_one_sided_declared_standard(self):
        for source, why in (("practices/nda/positions/absent.md", "does not exist"),
                            ("practices/nda/positions/Spaarke NDA – Receiving v1.0.md", "is not a mutual playbook")):
            acc = {**self.acc, "standard": {"source": source}}
            self.assertTrue(any(why in p for p in ba.standard_problems(NDA_DIR, acc, self.text)), source)

    def test_the_build_stops_on_the_guard(self):
        if not self.others:
            self.skipTest("no second mutual playbook in practices/nda/positions")
        stem = os.path.splitext(self.others[0])[0]
        out = io.StringIO()
        with mock.patch.object(ba, "accelerator_text", return_value=self.text + f"\n# {stem}\n"), \
                contextlib.redirect_stdout(out), tempfile.TemporaryDirectory() as tmp:
            code = ba.main(["--practice", "nda", "--skip-tests", "--out", tmp])
        self.assertEqual(code, 1, out.getvalue())
        self.assertIn("BUILD FAILED: standard: accelerator.yaml names the mutual playbook", out.getvalue())

    def test_must_fire_on_a_yaml_escape_of_another_mutual_playbook(self):
        """Review K2: a double-quoted YAML source spelling the dash as \\u2013 named no stem in the text, so the guard
        let another mutual playbook ship. The resolved sources are checked too."""
        with tempfile.TemporaryDirectory() as practice:
            os.makedirs(os.path.join(practice, "positions"))
            other = os.path.join(practice, "positions", "Spaarke NDA – Mutual v9.9.md")
            shutil.copy2(os.path.join(ROOT, declared_standard()), other)
            escaped = other.replace("\\", "/").replace("–", "\\u2013")
            for entry in (f'\nplaybooks:\n  - source: "{escaped}"\n    word: x.docx\n',
                          f'\nskills:\n  - name: s\n    references:\n      - {{ from: "{escaped}", as: b.md }}\n'):
                text = self.text + entry
                acc = {**self.acc, **yaml.safe_load(entry)}
                self.assertNotIn("Spaarke NDA – Mutual v9.9", text)  # the text alone does not name the stem
                problems = ba.standard_problems(practice, acc, text)
                self.assertEqual(len(problems), 1, problems)
                self.assertIn("Mutual v9.9.md", problems[0])
            # must not fire: the same escape naming a one-sided playbook, or the declared standard itself
            one_sided = os.path.join(ROOT, "practices", "nda", "positions", "Spaarke NDA – Receiving v1.0.md")
            for path in (one_sided, os.path.join(ROOT, declared_standard())):
                spelled = path.replace("\\", "/").replace("–", "\\u2013")
                entry = f'\nplaybooks:\n  - source: "{spelled}"\n'
                acc = {**self.acc, **yaml.safe_load(entry)}
                self.assertEqual(ba.standard_problems(practice, acc, self.text + entry), [], path)

    def test_a_longer_version_is_not_a_match(self):
        """Review K2: the stem 'Mutual v1.3' matched inside 'Mutual v1.30'. A stem must end at a version boundary."""
        with tempfile.TemporaryDirectory() as practice:
            os.makedirs(os.path.join(practice, "positions"))
            for v in ("1.3", "1.30"):
                shutil.copy2(os.path.join(ROOT, declared_standard()),
                             os.path.join(practice, "positions", f"Spaarke NDA – Mutual v{v}.md"))
            declared = os.path.join(practice, "positions", "Spaarke NDA – Mutual v1.30.md").replace("\\", "/")
            acc = {"standard": {"source": declared}}
            text = f"standard: {{ source: '{declared}' }}\n# Spaarke NDA – Mutual v1.3.1 is a draft\n"
            self.assertEqual(ba.standard_problems(practice, acc, text), [])
            for named in ("Spaarke NDA – Mutual v1.3\n", "Spaarke NDA – Mutual v1.3.md\n", "Spaarke NDA – Mutual v1.3, "):
                problems = ba.standard_problems(practice, acc, text + "# " + named)
                self.assertEqual(len(problems), 1, named)
                self.assertIn("Mutual v1.3.md", problems[0])

    def test_the_token_needs_a_declaration(self):
        acc = {k: v for k, v in self.acc.items() if k != "standard"}
        with self.assertRaises(ba.GateFailure):
            ba.resolve_standard(acc)
        self.assertEqual(ba.resolve_source(acc, "core/x.md"), "core/x.md")
        for bad in ("x", {"path": "x"}, {"source": ""}):
            with self.assertRaises(ba.GateFailure):
                ba.standard_source({"standard": bad})

    def test_every_reference_to_the_mutual_standard_goes_through_the_token(self):
        skills = {s["name"]: s for s in self.acc["skills"]}
        for name in ("spaarke-nda-review", "spaarke-nda-library-review", "spaarke-accelerator-setup"):
            refs = [r for r in skills[name]["references"] if isinstance(r, dict) and r["as"] == "baseline-mutual.md"]
            self.assertEqual([r["from"] for r in refs], [ba.STANDARD_TOKEN], name)
        self.assertEqual(self.acc["playbooks"][0]["source"], ba.STANDARD_TOKEN)


class StandardKeyFormTests(unittest.TestCase):
    """Review F4: every reader of the key (build, package, tests) takes any YAML spelling of it."""

    def test_every_spelling_resolves_in_the_build_and_the_package(self):
        text = ba.accelerator_text(NDA_DIR)
        line = next(ln for ln in text.splitlines() if ln.startswith("standard:"))
        path = declared_standard()
        forms = {"single quotes": f"standard: {{ source: '{path}' }}",
                 "double quotes": f'standard: {{ source: "{path}" }}',
                 "no quotes": f"standard: {{ source: {path} }}",
                 "block": f"standard:\n  source: {path}",
                 "block, escaped dash": 'standard:\n  source: "' + path.replace("–", "\\u2013") + '"'}
        for name, spelled in forms.items():
            with self.subTest(form=name):
                variant = text.replace(line, spelled)
                acc = yaml.safe_load(variant)
                self.assertEqual(ba.standard_source(acc), path)
                self.assertEqual(ba.standard_problems(NDA_DIR, acc, variant), [])
                with mock.patch.object(ba, "accelerator_text", return_value=variant):
                    self.assertEqual(ba.standard_name("nda"), os.path.splitext(os.path.basename(path))[0])
                    self.assertEqual(bp.playbooks()[0]["source"], os.path.join(ROOT, path))
                    self.assertEqual(bp.accelerator("nda")["playbooks"][0]["source"], path)


class ChildOutputEncodingTests(unittest.TestCase):
    """Review item 10: run_py decoded a child's output as UTF-8 while the child wrote the console's code page, so a
    build on a cp437/cp1252 console died (UnicodeDecodeError, then TypeError)."""

    def test_non_ascii_child_output_survives_a_legacy_code_page(self):
        with tempfile.TemporaryDirectory() as d:
            script = os.path.join(d, "say.py")
            with open(script, "w", encoding="utf-8") as f:
                f.write('print("Spaarke NDA \\u2013 Mutual")\n')
            env = {k: v for k, v in os.environ.items() if k not in ("PYTHONIOENCODING", "PYTHONUTF8")}
            env["PYTHONUTF8"] = "0"
            with mock.patch.dict(os.environ, env, clear=True), contextlib.redirect_stdout(io.StringIO()):
                tail = ba.run_py([script], "say")
        self.assertEqual(tail, ["Spaarke NDA – Mutual"])
        self.assertEqual(ba.child_env()["PYTHONIOENCODING"], "utf-8")


FLIP_TO = "practices/nda/positions/Spaarke NDA – Mutual v1.3.md"


class StandardFlipTests(unittest.TestCase):
    """Step 2 of the standard change: flipping only the 'standard:' line moves the whole accelerator. Simulated on a
    copy of accelerator.yaml's text with the key pointing at FLIP_TO."""

    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp()
        real_text = ba.accelerator_text
        text = real_text(NDA_DIR)
        assert text.count(declared_standard()) == 1, "the declared path appears once: in the key"
        cls.old_stem = os.path.splitext(os.path.basename(declared_standard()))[0]
        cls.flipped = text.replace(declared_standard(), FLIP_TO)  # whatever YAML spelling the key uses
        cls.patch = mock.patch.object(ba, "accelerator_text", side_effect=lambda d: cls.flipped if os.path.normcase(
            os.path.abspath(d)) == os.path.normcase(os.path.abspath(NDA_DIR)) else real_text(d))
        cls.patch.start()
        with contextlib.redirect_stdout(io.StringIO()) as log:
            cls.code = ba.main(["--practice", "nda", "--skip-tests", "--out", cls.tmp])
        cls.log = log.getvalue()
        cls.t0 = os.path.join(cls.tmp, "nda", "t0")
        with open(os.path.join(ROOT, FLIP_TO), "rb") as f:
            cls.expected = f.read()

    @classmethod
    def tearDownClass(cls):
        cls.patch.stop()
        shutil.rmtree(cls.tmp)

    def test_the_flipped_file_names_only_the_new_standard(self):
        self.assertEqual(ba.standard_source(yaml.safe_load(self.flipped)), FLIP_TO)
        self.assertEqual(ba.standard_problems(NDA_DIR, yaml.safe_load(self.flipped), self.flipped), [])

    def test_the_build_passes_and_every_skill_ships_the_new_standard(self):
        self.assertEqual(self.code, 0, self.log)
        for name in ("spaarke-nda-review", "spaarke-nda-library-review", "spaarke-accelerator-setup"):
            with open(os.path.join(self.t0, "skills", name, "references", "baseline-mutual.md"), "rb") as f:
                self.assertEqual(f.read(), self.expected, name)
        with open(os.path.join(self.tmp, "nda", "manifest.json"), encoding="utf-8") as f:
            self.assertEqual(json.load(f)["standard"], FLIP_TO)
        self.assertIn("Spaarke NDA Playbook - Mutual (baseline).docx", os.listdir(os.path.join(self.t0, "word-playbooks")))

    def test_the_package_playbook_and_recipe_follow(self):
        specs = bp.playbooks()
        self.assertEqual(specs[0]["source"], os.path.join(ROOT, FLIP_TO))
        self.assertEqual(sum(1 for s in specs if s["practice"] == "nda" and s["standard"]), 1)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            stem, _ = bp.render_playbook(specs[0], os.path.join(self.tmp, "work"), os.path.join(self.tmp, "lk"))
        self.assertEqual(stem, os.path.splitext(os.path.basename(FLIP_TO))[0])
        self.assertEqual(ba.standard_name("nda"), stem)
        self.assertIn(f'"{stem} (agent knowledge).docx"', bp.recipe_text("nda"))

    def test_the_package_documents_follow(self):
        """Review K3: package_docs fixed NDA_STANDARD, AGENTS and WORD_STEPS at import, so a process that imported it
        before the key changed kept the old name. They are read from the key at each use (this module imported
        package_docs, through build_package, before the patch started)."""
        stem = os.path.splitext(os.path.basename(FLIP_TO))[0]
        self.assertEqual(bp.docs.NDA_STANDARD, stem)
        self.assertEqual(bp.docs.AGENTS["nda"]["knowledge"], f"{stem} (agent knowledge).docx")
        steps = "\n".join(i for _, _, items in bp.docs.WORD_STEPS for i in items)
        self.assertIn(f"Cowork/Playbooks/NDA/{stem}.docx", steps)
        if self.old_stem != stem:  # equal when the real key already names FLIP_TO
            self.assertNotIn(self.old_stem, steps)
            self.assertNotIn(self.old_stem, bp.docs.AGENTS["nda"]["knowledge"])
        problems = bp.docs.recipe_problems("nda", bp.recipe_text("nda"))
        self.assertEqual(problems, [])

    def test_the_golden_plan_passes_the_local_end_to_end_run(self):
        scripts = os.path.join(self.t0, "skills", "spaarke-nda-review", "scripts")
        p = subprocess.run([sys.executable, "-B", os.path.join(NDA_DIR, "evals", "run_local_e2e.py"), scripts,
                            os.path.join(self.tmp, "e2e")], capture_output=True, text=True, encoding="utf-8")
        self.assertEqual(p.returncode, 0, p.stdout[-2000:] + p.stderr[-2000:])
        self.assertIn("violations 0", p.stdout)
        with open(os.path.join(self.tmp, "e2e", "nda-01-bluefin-harbor-mutual.plan.json"), encoding="utf-8") as f:
            plan = json.load(f)
        # Review F3: the whole clauses are the new standard's own model language, and --check-plan holds both
        topics = {t["id"]: t for t in parsed(FLIP_TO)["topics"]}
        for topic in ("nda.representatives", "nda.governing-law-venue"):
            self.assertIn({"find": "*", "replace": topics[topic]["model_language"]},
                          [{k: e.get(k) for k in ("find", "replace")} for e in plan["edits"] if e.get("topic") == topic])
        self.assertIn("checked 2, violations 0, warnings 0", p.stdout)
        self.assertNotIn("wording not checked", p.stdout)
        term = next(e for e in plan["edits"] if e.get("topic") == "nda.term" and e.get("summary"))
        want = e2e_module().term_position(next(t["preferred"] for t in parsed(FLIP_TO)["topics"] if t["id"] == "nda.term"))
        self.assertTrue(term["replace"].startswith(f"survive for {want},"), term["replace"])
        self.assertNotIn("{{", json.dumps(plan, ensure_ascii=False))


def e2e_module():
    import importlib.util
    spec = importlib.util.spec_from_file_location("run_local_e2e", os.path.join(NDA_DIR, "evals", "run_local_e2e.py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


class LiteralGoldenPlanContractTests(unittest.TestCase):
    """nda-01-golden-plan.json is a SHARED file: intake's engine job tests (src/server/services/Sprk.Intake.EngineJob)
    and tests/fixtures/intake/nda-harness/generate_fixtures.py feed it to the redliner as it is. It must stay a
    literal plan (no template tokens, no 'choose'); the standard-following version is nda-01-golden-plan.template.json,
    which only run_local_e2e.py fills. Change the literal plan only with a shared-change notice to intake."""

    LITERAL = os.path.join(NDA_DIR, "evals", "expected", "nda-01-golden-plan.json")

    def test_the_literal_plan_has_no_template_constructs(self):
        with open(self.LITERAL, encoding="utf-8") as f:
            raw = f.read()
        self.assertNotIn("{{", raw)
        self.assertNotIn('"choose"', raw)

    def test_the_literal_plan_matches_the_edit_plan_schema(self):
        import jsonschema  # noqa: PLC0415 (the engines' tests use it too)
        with open(self.LITERAL, encoding="utf-8") as f:
            plan = json.load(f)
        with open(os.path.join(ROOT, "core", "schemas", "edit-plan.schema.json"), encoding="utf-8") as f:
            jsonschema.validate(plan, json.load(f))

    def test_the_literal_plan_fits_its_document(self):
        with tempfile.TemporaryDirectory() as d:
            p = subprocess.run([sys.executable, "-B", os.path.join(ROOT, "core", "engines", "ooxml_redline.py"),
                                self.LITERAL, os.path.join(NDA_DIR, "evals", "corpus", "nda-01-bluefin-harbor-mutual.docx"),
                                os.path.join(d, "redline.docx"), "--dry-run"],
                               capture_output=True, text=True, encoding="utf-8", errors="replace", cwd=d)
        self.assertEqual(p.returncode, 0, p.stdout + p.stderr)


class GoldenPlanTermTests(unittest.TestCase):
    """The golden plan proposes the declared standard's term position, not a fixed number (it once said 3 years)."""

    def test_the_plan_holds_the_term_as_a_token(self):
        with open(os.path.join(NDA_DIR, "evals", "expected", "nda-01-golden-plan.template.json"), encoding="utf-8") as f:
            raw = f.read()
        self.assertEqual(raw.count(e2e_module().TERM_TOKEN), 3)  # replacement, comment, summary revision
        self.assertNotRegex(raw, r"(?i)\b(three|3)\b[^\"]*years?")

    def test_each_mutual_standard_gives_its_own_term(self):
        mod = e2e_module()
        terms = {}
        for name in sorted(os.listdir(os.path.join(NDA_DIR, "positions"))):
            rel = f"practices/nda/positions/{name}"
            pb = parsed(rel)
            if pb["meta"]["side"] == "mutual":
                terms[name] = mod.term_position(next(t["preferred"] for t in pb["topics"] if t["id"] == "nda.term"))
        self.assertIn(os.path.basename(declared_standard()), terms)
        expected = {"Spaarke NDA – Mutual v1.2.md": "two (2) years after the date of each disclosure",
                    "Spaarke NDA – Mutual v1.3.md": "two (2) years after this Agreement expires or is terminated"}
        for name, want in expected.items():
            if name in terms:
                self.assertEqual(terms[name], want, name)

    def test_an_unknown_term_position_fails_the_run(self):
        mod = e2e_module()
        for bad in ("Obligations last a reasonable time.", "", None, "Protected for 9 years after disclosure."):
            with self.assertRaises(ValueError):
                mod.term_position(bad)
        self.assertEqual(mod.term_position("Protected for 1 year after disclosure."), "one (1) year after the date of "
                                                                                      "each disclosure")


class BuiltNdaTests(unittest.TestCase):
    """One real NDA build (no tests, no e2e): version stamp, plugin contents, Word copies, the one NDA standard."""

    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp()
        with open(os.path.join(ROOT, "practices", "nda", "accelerator.yaml"), encoding="utf-8") as f:
            cls.acc = yaml.safe_load(f)
        with contextlib.redirect_stdout(io.StringIO()) as log:
            cls.code = ba.main(["--practice", "nda", "--skip-tests", "--out", cls.tmp])
        cls.log = log.getvalue()
        cls.t0 = os.path.join(cls.tmp, "nda", "t0")

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.tmp)

    def test_build_passes_and_warns_about_the_model_language_gaps(self):
        self.assertEqual(self.code, 0, self.log)
        for source, gaps in shipped_gaps().items():  # a warning for each shipped playbook with gaps, none otherwise
            warning = f"WARNING: {source}: model language missing on"
            (self.assertIn if gaps else self.assertNotIn)(warning, self.log)
        self.assertNotIn("acme-nda-disclosing.md: model language", self.log)  # the sample is not checked

    def test_every_built_skill_shows_the_accelerator_version_and_no_other(self):
        version = str(self.acc["version"])
        self.assertEqual(version, "1.0.0-rc.1")
        skills = os.path.join(self.t0, "skills")
        names = sorted(n for n in os.listdir(skills) if os.path.isdir(os.path.join(skills, n)))
        self.assertEqual(names, ["spaarke-accelerator-setup", "spaarke-nda-library-review", "spaarke-nda-review"])
        for name in names:
            folder = os.path.join(skills, name)
            fm, _ = gates.read_frontmatter(os.path.join(folder, "SKILL.md"))
            self.assertEqual(fm["metadata"]["version"], version, name)
            self.assertEqual([p for p in gates.lint_skill(folder, set(), version) if p[0] == "version-stamp"], [], name)
        with open(os.path.join(skills, "spaarke-nda-review", "scripts", "review_visuals.py"), encoding="utf-8") as f:
            self.assertIn(f'VERSION = "{version}"', f.read())
        with open(os.path.join(skills, "spaarke-nda-library-review", "SKILL.md"), encoding="utf-8") as f:
            self.assertIn(f"version `{version}`", f.read())
        with open(os.path.join(self.tmp, "nda", "manifest.json"), encoding="utf-8") as f:
            manifest = json.load(f)
        self.assertEqual(manifest["version"], version)
        self.assertEqual(manifest["plugin"]["version"], "0.99.1")  # Teams: numbers only; rc.1 sorts below 1.0.0
        with open(os.path.join(self.t0, "claude-plugin", "spaarke-nda", ".claude-plugin", "plugin.json"),
                  encoding="utf-8") as f:
            self.assertEqual(json.load(f)["version"], version)  # semver: the skills' own version

    def test_library_review_is_in_the_plugin(self):
        with open(os.path.join(self.tmp, "nda", "manifest.json"), encoding="utf-8") as f:
            manifest = json.load(f)
        self.assertIn("./skills/spaarke-nda-library-review", manifest["plugin"]["skills"])
        self.assertEqual(manifest["personal_skills"], [])
        self.assertTrue(os.path.isfile(os.path.join(self.t0, "spaarke-nda.zip")))
        with zipfile.ZipFile(os.path.join(self.t0, "spaarke-nda.zip")) as z:
            self.assertIn("skills/spaarke-nda-library-review/SKILL.md", z.namelist())
            plugin = json.loads(z.read("manifest.json"))
        self.assertEqual(plugin["name"], {"short": "Spaarke NDA", "full": "Spaarke NDA Accelerator"})

    def test_product_labels_have_no_mvp_poc_test_build_or_disclaimer(self):
        with zipfile.ZipFile(os.path.join(self.t0, "spaarke-nda.zip")) as z:
            plugin = json.loads(z.read("manifest.json"))
        shown = json.dumps([plugin["name"], plugin["description"]]).lower()
        for needle in ("mvp", "poc", "test build", "not legal advice", "attorney review", "attorney-approved", "test positions"):
            self.assertNotIn(needle, shown)

    def test_no_transitional_headings_copy_of_the_word_playbooks(self):
        names = sorted(os.listdir(os.path.join(self.t0, "word-playbooks")))
        self.assertEqual(names, ["Acme NDA Playbook - Disclosing (sample).docx",
                                 "Spaarke NDA Playbook - Disclosing (baseline).docx",
                                 "Spaarke NDA Playbook - Mutual (baseline).docx",
                                 "Spaarke NDA Playbook - Receiving (baseline).docx"])

    def test_the_skills_baseline_is_the_declared_standard(self):
        def read_bytes(path):
            with open(path, "rb") as f:
                return f.read()
        expected = read_bytes(os.path.join(ROOT, declared_standard()))
        for name in ("spaarke-nda-review", "spaarke-nda-library-review", "spaarke-accelerator-setup"):
            path = os.path.join(self.t0, "skills", name, "references", "baseline-mutual.md")
            self.assertEqual(read_bytes(path), expected, name)
        self.assertFalse(os.path.exists(os.path.join(ROOT, "practices", "nda", "positions", "baseline-mutual.md")))
        with open(os.path.join(self.tmp, "nda", "manifest.json"), encoding="utf-8") as f:
            self.assertEqual(json.load(f)["standard"], declared_standard())

    def test_nda_review_stays_within_the_companion_cap_and_names_only_what_it_ships(self):
        """Owner decision 2026-12-06: nda-review drops review-checklist.md and playbook-format.md to fit the side
        baselines under the 20-file cap; the library review keeps both."""
        skill = os.path.join(self.t0, "skills", "spaarke-nda-review")
        refs = set(os.listdir(os.path.join(skill, "references")))
        self.assertFalse({"review-checklist.md", "playbook-format.md"} & refs)
        companions = sum(len(fn) for _, _, fn in os.walk(skill)) - 1
        self.assertLessEqual(companions, gates.MAX_COMPANIONS)
        self.assertEqual(gates.MAX_COMPANIONS, 20)
        self.assertEqual([p for p in gates.lint_skill(skill, set(nda_sides())) if p[0] == "missing-reference"], [])
        with open(os.path.join(skill, "SKILL.md"), encoding="utf-8") as f:
            text = f.read()
        for field in ("`question`", "`look_for`", "`sides`", "`default_priority`"):
            self.assertIn(field, text)
        library = set(os.listdir(os.path.join(self.t0, "skills", "spaarke-nda-library-review", "references")))
        self.assertTrue({"review-checklist.md", "playbook-format.md"} <= library)

    def test_the_review_skills_ship_the_one_sided_baselines(self):
        """The two review skills carry Receiving and Disclosing as baseline-<side>.md; setup needs only the mutual."""
        for side in ("receiving", "disclosing"):
            src = os.path.join(ROOT, "practices", "nda", "positions", f"Spaarke NDA – {side.title()} v1.0.md")
            with open(src, "rb") as f:
                expected = f.read()
            for name in ("spaarke-nda-review", "spaarke-nda-library-review"):
                with open(os.path.join(self.t0, "skills", name, "references", f"baseline-{side}.md"), "rb") as f:
                    self.assertEqual(f.read(), expected, (name, side))
            self.assertFalse(os.path.exists(os.path.join(self.t0, "skills", "spaarke-accelerator-setup", "references",
                                                         f"baseline-{side}.md")))

    def test_no_playbook_still_reads_as_the_spaarke_baseline(self):
        """With no customer playbook the provenance line is the baseline one, never the playbook's own title."""
        with open(os.path.join(self.t0, "skills", "spaarke-nda-review", "references", "standards-protocol.md"),
                  encoding="utf-8") as f:
            protocol = f.read()
        self.assertIn("copying `standards_line` from the `playbook_parse.py` output word\n  for word; never write it "
                      "yourself", protocol.replace("\r\n", "\n"))
        self.assertIn("None at levels 1–2:\nuse the baseline for the user's side", protocol.replace("\r\n", "\n"))
        for side in ("mutual", "receiving", "disclosing"):  # the baseline is chosen by the side the user represents
            self.assertIn(f"{side} → `references/baseline-{side}.md`", protocol)
        # the parser, not the model, writes the baseline line (finding 7): run the shipped script on the shipped files
        skill = os.path.join(self.t0, "skills", "spaarke-nda-review")
        v = parsed(declared_standard())["meta"]["version"]
        for file, side, want, version in (
                ("baseline-mutual.md", "mutual", f"Spaarke baseline positions (not tailored) v{v}", v),
                ("baseline-mutual.md", "receiving",
                 f"Spaarke baseline positions (not tailored) v{v}, applied to a receiving review", v),
                ("baseline-receiving.md", "receiving", "Spaarke baseline positions, receiving (not tailored) v1.0", "1.0"),
                ("baseline-disclosing.md", "disclosing", "Spaarke baseline positions, disclosing (not tailored) v1.0",
                 "1.0")):
            p = subprocess.run([sys.executable, "-B", os.path.join(skill, "scripts", "playbook_parse.py"),
                                os.path.join(skill, "references", file),
                                "--topics", os.path.join(skill, "references", "topics.json"), "--side", side],
                               capture_output=True, text=True, encoding="utf-8")
            self.assertEqual(p.returncode, 0, p.stderr)
            out = json.loads(p.stdout)
            self.assertEqual((out["standards_line"], out["baseline"], out["meta"]["version"]), (want, True, version))
            self.assertNotIn("customer playbook", out["standards_line"])


class BuiltLegalHoldTests(unittest.TestCase):
    def test_legal_hold_skill_is_stamped_with_its_accelerator_version(self):
        tmp = tempfile.mkdtemp()
        try:
            dirs, ids = bp.build_legal_hold_skill(os.path.join(tmp, "work"), os.path.join(tmp, "skills"))
            version = str(bp.accelerator("legal-hold")["version"])
            self.assertEqual(version, "1.0.0-rc.1")
            self.assertEqual([m for r, m in gates.lint_skill(dirs[0], ids, version) if r == "version-stamp"], [])
            with open(os.path.join(dirs[0], "SKILL.md"), encoding="utf-8") as f:
                text = f.read()
            self.assertIn(f"Skill: spaarke-legal-hold-review v{version}", text)
            # one version only (finding 3: a hard-coded v0.1.0 sat beside the stamped one)
            self.assertEqual(set(re.findall(r"spaarke-legal-hold-review v([0-9][0-9A-Za-z.-]*[0-9A-Za-z])", text)),
                             {version})
            self.assertNotIn("v0.1.0", text)
        finally:
            shutil.rmtree(tmp)

    def test_package_version_is_the_accelerator_version_and_names_the_zips(self):
        version = str(bp.accelerator("nda")["version"])
        self.assertEqual(bp.VERSION, version)
        self.assertEqual(bp.PACKAGE_ZIP, f"Spaarke Legal Accelerator - Individual base v{version}.zip")
        self.assertEqual(bp.TEST_ZIP, f"Spaarke test documents v{version}.zip")
        self.assertIsNone(bp.check_one_version())  # NDA and Legal Hold share it

    def test_a_practice_with_another_version_fails_the_package(self):
        real = bp.accelerator
        with mock.patch.object(bp, "accelerator", side_effect=lambda p: {**real(p), "version": "1.0.0-rc.2"}
                               if p == "legal-hold" else real(p)):
            with self.assertRaises(bp.GateFailure) as cm:
                bp.check_one_version()
        self.assertIn("practices/legal-hold/accelerator.yaml has '1.0.0-rc.2'", str(cm.exception))

    def test_agent_recipes_show_the_accelerator_version(self):
        """Finding 9: the recipes said 'v0.3' while the skills said 1.0.0-rc.1."""
        for key, title in (("nda", "Spaarke NDA Review"), ("legal-hold", "Spaarke Legal Hold Review")):
            text = bp.recipe_text(key)
            self.assertIn(f"- Agent: {title} v{bp.accelerator(key)['version']} ·", text)
            self.assertNotIn(gates.VERSION_TOKEN, text)
            self.assertNotRegex(text, r"\bv0\.\d")


if __name__ == "__main__":
    unittest.main()
