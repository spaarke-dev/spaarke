"""Release gates: model-language completeness (design 5.7-14), the one version stamp, and what the NDA build ships
(library review in the plugin, one NDA standard, no transitional Word copy)."""
import contextlib
import io
import json
import os
import shutil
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

CAT = {"x.a": {"mutual"}, "x.b": {"mutual"}, "x.c": {"mutual"}}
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
        for status in ("release-candidate", "mvp-test", None):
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


class ShippedPlaybookTests(unittest.TestCase):
    """The gate applied to the real shipped files: today's standards have gaps, so a normal build warns and a build
    with status release would fail."""

    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp()
        cls.work = os.path.join(cls.tmp, "work")
        cls.spec = bp.PLAYBOOKS[0]  # the NDA library playbook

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
        self.assertIn("WARNING:", self.render("release-candidate"))
        with self.assertRaises(bp.GateFailure) as cm:
            self.render("release")
        self.assertIn("model language", str(cm.exception))

    def test_the_nda_build_fails_with_status_release_and_warns_otherwise(self):
        real = yaml.safe_load

        def as_release(stream):  # only accelerator.yaml has a playbooks list
            data = real(stream)
            return {**data, "status": "release"} if isinstance(data, dict) and "playbooks" in data else data
        out = io.StringIO()
        with mock.patch.object(ba.yaml, "safe_load", side_effect=as_release), contextlib.redirect_stdout(out):
            code = ba.main(["--practice", "nda", "--skip-tests", "--out", os.path.join(self.tmp, "release-build")])
        self.assertEqual(code, 1, out.getvalue())
        self.assertIn("BUILD FAILED: model language (release)", out.getvalue())
        self.assertIn("nda.oral-disclosure", out.getvalue())

    def test_the_nda_build_checks_the_playbooks_entry_but_not_the_sample(self):
        with open(os.path.join(ROOT, "practices", "nda", "accelerator.yaml"), encoding="utf-8") as f:
            acc = yaml.safe_load(f)
        entries = {os.path.basename(p["source"]): p for p in acc["playbooks"]}
        self.assertNotIn("sample", entries["Spaarke NDA – Mutual v1.2.md"])
        self.assertTrue(entries["acme-nda-disclosing.md"]["sample"])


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
        self.assertIn("WARNING: practices/nda/positions/Spaarke NDA \u2013 Mutual v1.2.md: model language missing on", self.log)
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
        self.assertEqual(manifest["plugin"]["version"], "1.0.0")  # the Teams manifest takes major.minor.patch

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
                                 "Spaarke NDA Playbook - Mutual (baseline).docx"])

    def test_the_skills_baseline_is_the_v1_2_standard(self):
        src = os.path.join(ROOT, "practices", "nda", "positions", "Spaarke NDA – Mutual v1.2.md")
        with open(src, "rb") as f:
            expected = f.read()
        for name in ("spaarke-nda-review", "spaarke-nda-library-review", "spaarke-accelerator-setup"):
            path = os.path.join(self.t0, "skills", name, "references", "baseline-mutual.md")
            with open(path, "rb") as f:
                self.assertEqual(f.read(), expected, name)
        self.assertFalse(os.path.exists(os.path.join(ROOT, "practices", "nda", "positions", "baseline-mutual.md")))

    def test_no_playbook_still_reads_as_the_spaarke_baseline(self):
        """With no customer playbook the provenance line is the baseline one, never the playbook's own title."""
        with open(os.path.join(self.t0, "skills", "spaarke-nda-review", "references", "standards-protocol.md"),
                  encoding="utf-8") as f:
            protocol = f.read()
        self.assertIn("Standards: Spaarke baseline positions (not tailored) v<version>", protocol)
        self.assertIn("never copy that one", protocol)  # the baseline file parses with a customer-playbook standards_line
        self.assertIn("None at levels 1–2:\nuse the baseline", protocol.replace("\r\n", "\n"))
        playbook_text = open(os.path.join(self.t0, "skills", "spaarke-nda-review", "references", "baseline-mutual.md"),
                             encoding="utf-8").read()
        cat = {t["id"]: set(t["sides"]) for t in json.load(
            open(os.path.join(self.tmp, "nda", "generated", "topics.json"), encoding="utf-8"))["topics"]}
        parsed = playbook_parse.parse(playbook_text, cat)
        self.assertEqual(parsed["meta"]["version"], "1.2")


class BuiltLegalHoldTests(unittest.TestCase):
    def test_legal_hold_skill_is_stamped_with_its_accelerator_version(self):
        tmp = tempfile.mkdtemp()
        try:
            dirs, ids = bp.build_legal_hold_skill(os.path.join(tmp, "work"), os.path.join(tmp, "skills"))
            version = str(bp.accelerator("legal-hold")["version"])
            self.assertEqual(version, "1.0.0-rc.1")
            self.assertEqual([m for r, m in gates.lint_skill(dirs[0], ids, version) if r == "version-stamp"], [])
            with open(os.path.join(dirs[0], "SKILL.md"), encoding="utf-8") as f:
                self.assertIn(f"Skill: spaarke-legal-hold-review v{version}", f.read())
        finally:
            shutil.rmtree(tmp)

    def test_package_version_names_the_zips(self):
        self.assertEqual(bp.VERSION, "1.0-rc1")
        self.assertEqual(bp.PACKAGE_ZIP, "Spaarke Legal Accelerator - Individual base v1.0-rc1.zip")
        self.assertEqual(bp.TEST_ZIP, "Spaarke test documents v1.0-rc1.zip")


if __name__ == "__main__":
    unittest.main()
