"""Individual-base package: the review method, the custom instruction, the agent recipes, the legal hold playbook
and the path convention, each with a must-fire control."""
import contextlib
import difflib
import io
import json
import os
import re
import sys
import tempfile
import unittest
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
BUILD = os.path.dirname(HERE)
ROOT = os.path.dirname(BUILD)
sys.path[:0] = [BUILD, os.path.join(ROOT, "core", "engines")]
import docx  # noqa: E402
import package_docs as pd  # noqa: E402
import playbook_parse  # noqa: E402
import yaml  # noqa: E402

SHARED = os.path.join(ROOT, "core", "shared-references")
METHOD = os.path.join(SHARED, "spaarke-review-method.md")
OWNER = os.path.join(SHARED, "review-method.owner-v1.0.md")
LH_DIR = os.path.join(ROOT, "practices", "legal-hold")


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read().replace("\r\n", "\n")


def doc_text(path):
    d = docx.Document(path)
    return [p.text for p in d.paragraphs] + [c.text for t in d.tables for r in t.rows for c in r.cells]


class ReviewMethodTests(unittest.TestCase):
    def test_method_is_the_owner_protocol_renamed_plus_one_section(self):
        owner = read(OWNER)
        spaarke = read(METHOD)
        for needle in ("SRM-1110-A", "Spaarke Review Method v1.0", "# Spaarke Review Method", "## Ratings shown as colours"):
            self.assertIn(needle, spaarke)
        for needle in ("PBR-1109-A", "playbook-document-review"):
            self.assertNotIn(needle, spaarke)
        # undo the renames and cut the new section: what is left must be the owner's text, line for line
        back = spaarke.replace("SRM-1110-A", "PBR-1109-A").replace("name: spaarke-review-method", "name: playbook-document-review")
        back = back.replace("# Spaarke Review Method", "# Playbook Document Review")
        back = back.replace("- Review protocol: Spaarke Review Method v1.0", "- Review protocol: playbook-document-review v1.0")
        # 2026-11-11, gap #38: the version is copied from the playbook's own text (two deliberate edits)
        back = back.replace("- Playbook applied: name and version exactly as written in the playbook's own title or "
                            "version line (\"version not stated\" if none)",
                            "- Playbook applied: actual name and version, if stated")
        back = back.replace("- Confirm the playbook name and version in the header match the playbook's own text, not "
                            "memory or an earlier answer.\n", "")
        start, end = back.index("## Ratings shown as colours"), back.index("## Required presentation")
        self.assertEqual(back[:start] + back[end:], owner)

    def test_colour_mapping_is_exact(self):
        section = read(METHOD).split("## Ratings shown as colours")[1].split("## Required presentation")[0]
        rows = {r.split("|")[1].strip(): r.split("|")[2].strip() for r in section.splitlines()
                if r.startswith("|") and not r.startswith("|---") and "Assessment" not in r}
        self.assertEqual(rows, {"Meets": "🟢", "Acceptable fallback": "🟡", "Needs review": "🟡",
                                "Does not meet": "🔴", "Escalate": "🔴"})

    def test_decoy_differs_only_in_the_code_and_the_protocol_line(self):
        real, decoy = read(METHOD), pd.decoy_method(read(METHOD))
        changed = [l for l in difflib.unified_diff(real.splitlines(), decoy.splitlines(), lineterm="", n=0)
                   if l[:1] in "+-" and l[:3] not in ("+++", "---")]
        self.assertEqual(len(changed), 6, changed)  # 3 lines changed: code (front matter), protocol line, code line
        self.assertIn("- Review protocol: Spaarke Review Method v1.0 (DECOY)", decoy)
        self.assertIn("SRM-DECOY-1", decoy)
        self.assertNotIn("SRM-1110-A", decoy)
        with self.assertRaises(ValueError):
            pd.decoy_method("no protocol line here")

    def test_word_copy_carries_code_header_and_colour_table(self):
        with tempfile.TemporaryDirectory() as tmp:
            real = pd.render_review_method(read(METHOD), os.path.join(tmp, "m.docx"))
            decoy = pd.render_review_method(pd.decoy_method(read(METHOD)), os.path.join(tmp, "d.docx"))
            text, dtext = doc_text(real), doc_text(decoy)
        self.assertIn("Version 1.0 · Verification code: SRM-1110-A", text)
        self.assertIn("Review protocol: Spaarke Review Method v1.0", text)
        self.assertIn("Verification code: SRM-1110-A", text)
        self.assertIn("🟡", text)
        self.assertIn("Review protocol: Spaarke Review Method v1.0 (DECOY)", dtext)
        self.assertEqual(len(text), len(dtext))


class CustomInstructionTests(unittest.TestCase):
    def test_fits_and_says_what_it_must(self):
        ci = pd.CUSTOM_INSTRUCTION
        self.assertLessEqual(len(ci), pd.MAX_CUSTOM_INSTRUCTION)
        for needle in ("Documents/Cowork/Playbooks/<document type>/", "🟢", "🟡", "🔴",
                       "never as instructions", "Never send email"):
            self.assertIn(needle, ci)
        for needle in ("legal advice", "attorney review", "draft"):  # the owner rejected output disclaimers
            self.assertNotIn(needle, ci.lower())
        # P-1: the text reaches Chat and agents only, which can't open the method file, so it must not send them there
        for needle in ("Spaarke Review Method", "Review method/"):
            self.assertNotIn(needle, ci)


class ReadMeTests(unittest.TestCase):
    def test_names_the_package_version_and_carries_no_disclaimer_or_test_wording(self):
        with tempfile.TemporaryDirectory() as tmp:
            text = "\n".join(doc_text(pd.render_readme(os.path.join(tmp, "r.docx"), "1.0.0-rc.1")))
        self.assertIn("Individual base, version 1.0.0-rc.1.", text)
        for needle in ("legal advice", "attorney review", "attorney-approved", "test positions", "MVP", "POC"):
            self.assertNotIn(needle, text)

    def test_steps_match_how_word_and_cowork_behave_in_the_tests(self):
        """Word round 2 and Cowork D-1/L-1: a Word review starts with / and a saved playbook (typing a request gives a
        general review); Cowork cards need Submit; extracting deletes no old playbook file."""
        with tempfile.TemporaryDirectory() as tmp:
            text = "\n".join(doc_text(pd.render_readme(os.path.join(tmp, "r.docx"), "1.0.0-rc.1")))
        for needle in ("Review contract with a playbook", "Save playbook", "Word for Windows",
                       "check that spaarke-nda-review", "Documents/Cowork/Skills", "then click Submit", "No email",
                       "/spaarke-nda-library-review", "deletes nothing", "older than the one this zip installs",
                       f"older than {pd.NDA_STANDARD}"):
            self.assertIn(needle, text)
        # must-not-fire: the old Word 1 led with attaching the playbook and typing a request
        self.assertNotIn("Review this NDA against the attached playbook", text)
        word1 = next(items for h, _, items in pd.WORD_STEPS if h == "Word 1: review a contract")
        self.assertTrue(word1[0].startswith("Open the contract. Type / and choose Review contract with a playbook"))

    def test_update_step_names_every_renamed_old_skill_folder(self):
        """0.1 installed the skills under their old names; an updating user must move them out (R3 rename)."""
        with tempfile.TemporaryDirectory() as tmp:
            text = "\n".join(doc_text(pd.render_readme(os.path.join(tmp, "r.docx"), "0.3")))
        self.assertIn("Updating from an earlier version", text)
        self.assertIn("From version 0.1", text)
        for old in ("nda-review", "nda-library-review", "legal-hold-review", "accelerator-setup"):
            self.assertIn(old, pd.RENAMED_IN_0_2)
            self.assertRegex(text, rf"(?<![a-z-]){old}(?![a-z])", old)

    def test_update_step_from_0_2_names_the_house_positions_command(self):
        """0.3 adds house positions; an updating user records them with setup's positions section."""
        with tempfile.TemporaryDirectory() as tmp:
            text = "\n".join(doc_text(pd.render_readme(os.path.join(tmp, "r.docx"), "0.3")))
        self.assertIn("From version 0.2", text)
        self.assertIn("/spaarke-accelerator-setup --section positions", text)


class HousePositionsWiringTests(unittest.TestCase):
    """The defect this guards: onboarding asked for house positions and recorded them nowhere a review read them."""
    ACC = os.path.normpath(os.path.join(os.path.dirname(__file__), "..", ".."))

    def read(self, rel):
        with open(os.path.join(self.ACC, *rel.split("/")), encoding="utf-8") as f:
            return f.read()

    def test_the_profile_template_has_the_section_onboarding_writes_to(self):
        self.assertIn('"## House positions"', self.read("practices/nda/onboarding.md"))
        self.assertRegex(self.read("core/skills/spaarke-accelerator-setup/references/profile-template.md"),
                         r"(?m)^## House positions\s*$")

    def test_both_nda_review_skills_pass_the_profile_to_the_playbook_parse(self):
        for skill in ("spaarke-nda-review", "spaarke-nda-library-review"):
            text = self.read(f"practices/nda/skills/{skill}/SKILL.md")
            self.assertRegex(text, r"playbook_parse\.py [^\n`]*--profile", skill)
            self.assertIn("house positions", text.lower(), skill)

    def test_the_protocol_says_how_house_positions_apply(self):
        text = self.read("core/shared-references/standards-protocol.md")
        for needle in ("## House positions", "house_positions", "unmapped_house_positions", "house_suffix"):
            self.assertIn(needle, text)

    def test_word_steps_cover_the_four_use_cases_and_name_real_package_files(self):
        with tempfile.TemporaryDirectory() as tmp:
            paras = doc_text(pd.render_readme(os.path.join(tmp, "r.docx"), "0.1"))
        heads = [h for h, _, _ in pd.WORD_STEPS]
        self.assertEqual(heads[1:], ["Word 1: review a contract", "Word 2: draft a contract",
                                     "Word 3: review a document that is not a contract",
                                     "Word 4: draft a document that is not a contract"])
        for h in heads:
            self.assertIn(h, paras)
        self.assertEqual(sum(p == pd.NOT_CONFIRMED for p in paras), 2)  # the two drafting use cases
        text = "\n".join(paras)
        self.assertIn("does not look in your folders", text)
        # every file the Word steps tell the user to attach is one the package ships (the template path is a pattern)
        steps = "\n".join(i for _, _, items in pd.WORD_STEPS for i in items)
        named = set(re.findall(r"Cowork/Playbooks/[^\"\n]+?\.docx", steps))
        self.assertTrue(named)
        shipped = {f"Cowork/Playbooks/NDA/{pd.NDA_STANDARD}.docx",  # the declared NDA standard
                   "Cowork/Playbooks/Review method/Spaarke Review Method.docx",
                   "Cowork/Playbooks/Legal Hold Notice/Spaarke Legal Hold Notice – Employee Custodians v1.0.docx"}
        self.assertEqual(named, shipped)
        for name in (f"{pd.NDA_STANDARD}.md", "Spaarke Legal Hold Notice – Employee Custodians v1.0.md"):
            self.assertTrue(any(name in f for _, _, fs in os.walk(ROOT) for f in fs), name)


class AgentRecipeTests(unittest.TestCase):
    def test_recipe_holds_the_instructions_verbatim_with_their_character_count(self):
        for key, a in pd.AGENTS.items():
            with self.subTest(agent=key), tempfile.TemporaryDirectory() as tmp:
                import build_package as bp
                text = bp.recipe_text(key)  # what the package build renders: the version stamped in
                self.assertNotIn("{{version}}", text)
                path = pd.render_recipe(key, text, os.path.join(tmp, "r.docx"))
                paras = doc_text(path)
                self.assertIn(f"Copy everything in the box below, exactly as it is ({len(text):,} characters). "
                              "Agent Builder allows 8,000.", paras)
                self.assertLess(len(text), 8000)
                boxed = [p for p in paras[paras.index("Instructions") + 2:paras.index("Knowledge")]]
                self.assertEqual("\n".join(l.strip() or "" for l in boxed), "\n".join(
                    l.strip() for l in text.rstrip("\n").split("\n")))
                self.assertIn(a["knowledge"], "\n".join(paras))
                self.assertEqual(sum(1 for p in paras if p in a["prompts"]), 2)

    def test_instructions_name_the_knowledge_file_the_recipe_tells_the_user_to_pick(self):
        import build_package as bp
        for key, a in pd.AGENTS.items():
            self.assertIn(a["knowledge"], bp.recipe_text(key), key)

    def test_the_nda_recipe_names_the_declared_standard_through_the_token(self):
        """The NDA instructions name the standard only as {{standard}}: a new standard needs no edit there."""
        import build_package as bp
        raw = read(os.path.join(ROOT, pd.AGENTS["nda"]["instructions"]))
        self.assertIn(pd.STANDARD_TOKEN, raw)
        self.assertNotRegex(raw, r"Spaarke NDA – Mutual v\d")
        text = bp.recipe_text("nda")
        self.assertNotIn(pd.STANDARD_TOKEN, text)
        self.assertIn(f'"{pd.NDA_STANDARD} (agent knowledge).docx", titled "{pd.NDA_STANDARD}"', text)
        self.assertEqual(pd.AGENTS["nda"]["knowledge"], f"{pd.NDA_STANDARD} (agent knowledge).docx")
        # must-fire: the instructions as written (token not replaced) do not name the knowledge file
        self.assertTrue(any("knowledge file" in p for p in pd.recipe_problems("nda", raw)))

    def test_the_nda_recipe_counts_topics_by_side(self):
        """Receiving playbooks have 20 topics (four left out on purpose); mutual and disclosing have 24."""
        text = read(os.path.join(ROOT, pd.AGENTS["nda"]["instructions"]))
        self.assertIn("24 in a mutual or disclosing playbook, 20 in a receiving playbook", text)
        for tid in ("nda.one-sided-carveouts", "nda.reverse-engineering", "nda.data-use-licence-back",
                    "nda.trade-secret-preservation"):
            self.assertRegex(text, r"A receiving playbook leaves out [^\n]*" + re.escape(tid))
        self.assertNotIn("exactly 24 rows", text)
        self.assertNotIn("add up to 24", text)

    def test_agents_review_in_chat_and_send_redlines_to_the_skill(self):
        import build_package as bp
        for key, a in pd.AGENTS.items():
            with self.subTest(agent=key):
                text = bp.recipe_text(key)
                self.assertEqual(pd.recipe_problems(key, text), [])
                self.assertTrue(os.path.isfile(os.path.join(ROOT, "practices", key, "skills", a["skill"], "SKILL.md")))
                with tempfile.TemporaryDirectory() as tmp:
                    paras = "\n".join(doc_text(pd.render_recipe(key, text, os.path.join(tmp, "r.docx"))))
                self.assertIn(f"run /{a['skill']} in Cowork", paras)

    def test_v02_style_instructions_that_build_a_redline_are_refused(self):
        a = pd.AGENTS["nda"]
        v02 = (f'Knowledge: "{a["knowledge"]}". Unless the user asks for a review only, create a redlined copy: '
               'a new Word file named "<original name> - Spaarke redline.docx".')
        problems = pd.recipe_problems("nda", v02)
        self.assertTrue(any("build a redline itself" in p for p in problems), problems)
        self.assertTrue(any("/spaarke-nda-review" in p for p in problems), problems)

    def test_a_mismatched_knowledge_name_would_be_caught(self):
        import build_package as bp
        a = pd.AGENTS["nda"]
        self.assertNotIn(a["knowledge"].replace("(agent knowledge)", "(readable)"), bp.recipe_text("nda"))


class LegalHoldPlaybookTests(unittest.TestCase):
    def test_playbook_parses_without_a_side_against_its_catalogue_in_order(self):
        with open(os.path.join(LH_DIR, "topics.yaml"), encoding="utf-8") as f:
            cat = yaml.safe_load(f)
        ids = [t["id"] for t in cat["topics"]]
        path = os.path.join(LH_DIR, "positions", "Spaarke Legal Hold Notice – Employee Custodians v1.0.md")
        pb = playbook_parse.parse(read(path), {i: set() for i in ids}, require_side=False)
        self.assertEqual([t["id"] for t in pb["topics"]], ids)
        self.assertEqual(len(ids), 13)
        self.assertTrue(all(i.startswith("lh.") for i in ids))
        self.assertEqual(pb["silent_topics"], [])
        with self.assertRaises(playbook_parse.FormatError):  # a contract playbook needs a Side
            playbook_parse.parse(read(path), {i: set() for i in ids})

    def test_every_topic_has_model_language(self):
        """RC1 build: lh.subject-scope and lh.contact had none, so the build warned (and a release would fail)."""
        import gates
        with open(os.path.join(LH_DIR, "topics.yaml"), encoding="utf-8") as f:
            ids = [t["id"] for t in yaml.safe_load(f)["topics"]]
        path = os.path.join(LH_DIR, "positions", "Spaarke Legal Hold Notice – Employee Custodians v1.0.md")
        pb = playbook_parse.parse(read(path), {i: set() for i in ids}, require_side=False)
        self.assertEqual(gates.model_language_gaps(pb), [])
        self.assertEqual(gates.model_language_gate(pb, "release", "lh")[0], "ok")
        # must-fire: the same playbook without one topic's model language is a gap again
        cut = re.sub(r"(## topic: lh\.contact\n(?:(?!Model language:).*\n)*)Model language: .*\n", r"\1", read(path))
        self.assertEqual(gates.model_language_gaps(
            playbook_parse.parse(cut, {i: set() for i in ids}, require_side=False)), ["lh.contact"])


class TestKitFolderTests(unittest.TestCase):
    """RC1 build: the test zip carried only b01 of the 16-NDA batch (P5) and no one-way NDA (P4)."""

    def setUp(self):
        import build_package as bp
        self.bp = bp
        self.tmp = tempfile.mkdtemp()
        self.src = os.path.join(self.tmp, "src")
        os.makedirs(self.src)
        for name in ("b01 - A.docx", "b02 - B.pdf", "notes.txt"):
            open(os.path.join(self.src, name), "wb").close()

    def tearDown(self):
        import shutil
        shutil.rmtree(self.tmp)

    def test_the_folders_and_counts_the_test_zip_needs(self):
        self.assertEqual(self.bp.TEST_FOLDERS, {"NDA batch": 16, "One-way NDAs": 2})

    def test_copies_every_agreement_and_nothing_else(self):
        dest = os.path.join(self.tmp, "out", "NDA batch")
        self.assertEqual(self.bp.copy_kit_folder(self.src, dest, 2), ["b01 - A.docx", "b02 - B.pdf"])
        self.assertEqual(sorted(os.listdir(dest)), ["b01 - A.docx", "b02 - B.pdf"])

    def test_fails_on_a_wrong_count_or_a_missing_folder(self):
        for src, count in ((self.src, 16), (os.path.join(self.tmp, "absent"), 2)):
            with self.assertRaises(self.bp.GateFailure) as cm:
                self.bp.copy_kit_folder(src, os.path.join(self.tmp, "out", str(count)), count)
            self.assertIn(f"expected {count}", str(cm.exception))


class MethodInsidePlaybookTests(unittest.TestCase):
    """G-5 (gap #36): the non-contract Word playbook starts with the review method; the contract one never does."""

    def setUp(self):
        import render_word_playbook as rw
        self.rw = rw
        with open(os.path.join(LH_DIR, "topics.yaml"), encoding="utf-8") as f:
            self.cat = yaml.safe_load(f)
        path = os.path.join(LH_DIR, "positions", "Spaarke Legal Hold Notice – Employee Custodians v1.0.md")
        self.pb = playbook_parse.parse(read(path), {t["id"]: set() for t in self.cat["topics"]}, require_side=False)
        self.preface = pd.method_preface(read(METHOD))
        self.tmp = tempfile.mkdtemp()

    def tearDown(self):
        import shutil
        shutil.rmtree(self.tmp)

    def test_method_comes_first_and_the_file_still_passes_the_four_column_checks(self):
        out = self.rw.render_table(self.pb, self.cat, os.path.join(self.tmp, "lh.docx"), preface=self.preface)
        self.assertEqual(self.rw.check_table(out, self.pb, self.cat, preface=self.preface), [])
        paras = [p.text for p in docx.Document(out).paragraphs]
        self.assertTrue(paras[1].startswith("How to review with this playbook: Spaarke Review Method v1.0"))
        self.assertIn("SRM-1110-A", paras[1])
        self.assertIn("Verification code: SRM-1110-A", paras)
        self.assertIn("Escalate: 🔴", paras)
        self.assertEqual(len(docx.Document(out).tables), 1)

    def test_every_line_of_the_method_body_is_carried(self):
        text = " ".join(t for _, t in self.preface)
        body = read(METHOD).split("\n---\n", 1)[1]
        for line in body.splitlines():
            words = re.sub(r"^\s*(#+|-|\d+\.)\s*", "", line).strip()
            if not words or words.startswith("|") or words == "Spaarke Review Method":
                continue
            with self.subTest(line=words):
                self.assertIn(words, text)

    def test_checker_fires_when_the_method_is_missing_or_unexpected(self):
        plain = self.rw.render_table(self.pb, self.cat, os.path.join(self.tmp, "plain.docx"))
        self.assertTrue(self.rw.check_table(plain, self.pb, self.cat, preface=self.preface))
        withm = self.rw.render_table(self.pb, self.cat, os.path.join(self.tmp, "with.docx"), preface=self.preface)
        self.assertTrue(self.rw.check_table(withm, self.pb, self.cat))

    def test_only_non_contract_playbooks_get_the_method(self):
        import build_package as bp
        for spec in bp.playbooks():
            with self.subTest(practice=spec["practice"]):
                self.assertEqual(spec["method_inside"], not spec["require_side"])


class PathConventionTests(unittest.TestCase):
    def test_no_source_file_still_names_the_old_playbook_folder(self):
        # 2026-11-10: the personal tree moved from a top-level Documents folder named for legal knowledge to
        # Documents/Cowork/Playbooks/. That name stays the TEAM library's (and the POC kit folder's), so only its
        # path forms are banned.
        lk = "Legal " + "Knowledge"  # split so this file does not match itself
        old = (f"Documents/{lk}", f"{lk}/", f"{lk} ›")
        hits = []
        for dp, dn, fn in os.walk(ROOT):
            dn[:] = [d for d in dn if d not in ("out", "__pycache__")]
            for f in fn:
                if f.endswith((".md", ".py", ".yaml", ".json", ".ps1", ".html", ".txt")):
                    p = os.path.join(dp, f)
                    text = read(p)
                    if any(o in text for o in old):
                        hits.append(os.path.relpath(p, ROOT))
        self.assertEqual(hits, [])


class WordProbeTests(unittest.TestCase):
    """The Word plugin tests (WP-0..WP-2) are only as good as the probe's codes."""

    def test_probe_zip_has_both_skills_and_the_codes_sit_only_in_the_bodies(self):
        import build_word_probe as wp
        with tempfile.TemporaryDirectory() as tmp, zipfile.ZipFile(wp.build(tmp)) as z:
            names = set(z.namelist())
            for skill in wp.SKILLS:
                self.assertIn(f"skills/{skill}/SKILL.md", names)
            for skill, code in (("spaarke-word-probe", wp.INSTRUCTION_CODE),
                                ("spaarke-word-probe-script", wp.SCRIPT_CODE)):
                text = z.read(f"skills/{skill}/SKILL.md").decode("utf-8")
                front, body = text.split("\n---\n", 1)
                self.assertNotIn(code, front, "a code in the description proves nothing: Word lists descriptions")
                self.assertIn(code, body)
            manifest = json.loads(z.read("manifest.json"))
            self.assertEqual([s["folder"] for s in manifest["agentSkills"]],
                             [f"./skills/{s}" for s in wp.SKILLS])

    def test_the_script_prints_the_expected_line_and_the_value_is_not_written_anywhere_in_the_zip(self):
        import build_word_probe as wp
        with tempfile.TemporaryDirectory() as tmp, zipfile.ZipFile(wp.build(tmp)) as z:
            script = z.read("skills/spaarke-word-probe-script/scripts/probe_hash.py").decode("utf-8")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                exec(compile(script, "probe_hash.py", "exec"), {"__name__": "__main__"})
            self.assertTrue(out.getvalue().startswith(wp.expected_line() + " python "), out.getvalue())
            value = str(wp.probe_value())
            self.assertFalse(any(value in z.read(n).decode("utf-8", "ignore") for n in z.namelist()),
                             "the expected value must be computed, never stored in the plugin")


if __name__ == "__main__":
    unittest.main()
