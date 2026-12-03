"""build_accelerator.copilot_guard runs the Copilot registration guard on a built package (copilot-tenant.md R3/R4)."""
import json
import os
import shutil
import sys
import tempfile
import unittest
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import build_accelerator  # noqa: E402

APP_ID = "0f1e2d3c-4b5a-4968-8776-655443322110"


def package(folder, skill="spaarke-nda-review", full="Spaarke NDA Accelerator (MVP test build)", app_id=APP_ID):
    path = os.path.join(folder, f"{skill}-{len(os.listdir(folder))}.zip")
    manifest = {"id": app_id, "name": {"short": "Spaarke NDA (MVP)", "full": full},
                "agentSkills": [{"folder": f"./skills/{skill}"}]}
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("manifest.json", json.dumps(manifest))
    return path


class CopilotGuardTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.register = os.path.join(self.tmp, "register.md")
        with open(self.register, "w", encoding="utf-8") as f:
            f.write(f"| X | Spaarke NDA (MVP) | `{APP_ID}` |\n")

    def tearDown(self):
        shutil.rmtree(self.tmp)

    def test_must_not_fire_registered_test_package_with_spaarke_skill_names(self):
        passed, lines = build_accelerator.copilot_guard(package(self.tmp), register=self.register)
        self.assertTrue(passed, lines)

    def test_must_fire_skill_name_without_spaarke_prefix(self):
        passed, lines = build_accelerator.copilot_guard(package(self.tmp, skill="nda-review"), register=self.register)
        self.assertFalse(passed)
        self.assertTrue(any("[name]" in ln and "nda-review" in ln for ln in lines), lines)

    def test_must_fire_app_id_not_in_register(self):
        other = "11111111-2222-4333-8444-555555555555"
        passed, lines = build_accelerator.copilot_guard(package(self.tmp, app_id=other), register=self.register)
        self.assertFalse(passed)
        self.assertTrue(any("[register]" in ln for ln in lines), lines)

    def test_must_fire_test_package_without_test_marker(self):
        passed, lines = build_accelerator.copilot_guard(package(self.tmp, full="Spaarke NDA Accelerator"),
                                                        register=self.register)
        self.assertFalse(passed)
        self.assertTrue(any("[test-name]" in ln for ln in lines), lines)

    def test_missing_guard_script_fails_closed(self):
        saved = build_accelerator.COPILOT_GUARD
        build_accelerator.COPILOT_GUARD = os.path.join(self.tmp, "absent.py")
        try:
            passed, lines = build_accelerator.copilot_guard(package(self.tmp), register=self.register)
        finally:
            build_accelerator.COPILOT_GUARD = saved
        self.assertFalse(passed)
        self.assertIn("guard not found", lines[0])


if __name__ == "__main__":
    unittest.main()
