"""Must-fire / must-not-fire controls for scripts/quality/check-copilot-packages.py.

Run: python -m unittest discover -s scripts/quality/tests

Each case builds a throwaway git repo with a register file and manifest.json files and runs the script on it.
"""
import json
import os
import subprocess
import sys
import tempfile
import unittest
import zipfile

SCRIPT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "check-copilot-packages.py")
REGISTER = "projects/spaarke-ai-platform-consolidation-r1/coordination/tenant-inventory.md"
ID_A = "11111111-2222-3333-4444-555555555555"
ID_B = "66666666-7777-8888-9999-000000000000"


def git(cwd, *args):
    subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@t", *args], cwd=cwd,
                   capture_output=True, text=True, check=True)


def manifest(app_id=ID_A, short="Spaarke Probe Test", skills=("spaarke-test-x",), connectors=None, agents=False):
    m = {"manifestVersion": "1.30", "id": app_id, "name": {"short": short, "full": short}}
    if skills:
        m["agentSkills"] = [{"folder": f"skills/{s}"} for s in skills]
    if connectors is not None:
        m["agentConnectors"] = [{"id": "c", "toolSource": {"remoteMcpServer": {"mcpServerUrl": u}}} for u in connectors]
    if agents:
        m["copilotAgents"] = {"declarativeAgents": [{"id": "a", "file": "agent.json"}]}
    return m


class CopilotPackageGuard(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.root = self.tmp.name
        self.baseline = os.path.join(self.root, "baseline.txt")
        git(self.root, "init", "-q")
        self.put(REGISTER, f"| G1 | `x` (`{ID_A}`) | test |\n")

    def tearDown(self):
        self.tmp.cleanup()

    def put(self, rel, content):
        path = os.path.join(self.root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(content if isinstance(content, str) else json.dumps(content))
        git(self.root, "add", rel)

    def run_guard(self, *extra):
        out = subprocess.run([sys.executable, SCRIPT, "--root", self.root, "--baseline", self.baseline, *extra],
                             capture_output=True, text=True, timeout=30)
        return out.returncode, out.stdout

    # --- must not fire -------------------------------------------------------
    def test_registered_test_package_passes(self):
        self.put("projects/p/pkg/manifest.json", manifest())
        self.assertEqual(self.run_guard()[0], 0)

    def test_product_package_without_marker_passes(self):
        self.put("src/solutions/CopilotPlugins/spaarke/appPackage/manifest.json",
                 manifest(short="Spaarke", skills=("spaarke-decisions",)))
        self.assertEqual(self.run_guard()[0], 0)

    def test_placeholder_id_is_skipped(self):
        self.put("src/solutions/X/appPackage/manifest.json",
                 manifest(app_id="${{SPAARKE_AGENT_ID}}", short="Spaarke AI", skills=(), agents=True))
        self.assertEqual(self.run_guard()[0], 0)

    def test_non_copilot_manifest_is_ignored(self):
        self.put("src/solutions/TeamsApp/manifest.json", {"id": ID_B, "name": {"short": "Other"}})
        self.assertEqual(self.run_guard()[0], 0)

    def test_microsoft_samples_are_ignored(self):
        self.put("knowledge/samples/appPackage/manifest.json", manifest(app_id=ID_B, short="Trey Research"))
        self.assertEqual(self.run_guard()[0], 0)

    def test_third_party_connector_passes(self):
        self.put("projects/p/pkg/manifest.json", manifest(connectors=["https://learn.microsoft.com/api/mcp"]))
        self.assertEqual(self.run_guard()[0], 0)

    def test_baselined_finding_passes(self):
        self.put("projects/p/pkg/manifest.json", manifest(short="spaarke-legal-control"))
        with open(self.baseline, "w", encoding="utf-8") as f:
            f.write("projects/p/pkg/manifest.json|test-name\n")
        self.assertEqual(self.run_guard()[0], 0)

    # --- must fire -----------------------------------------------------------
    def test_unregistered_app_id_fails(self):
        self.put("projects/p/pkg/manifest.json", manifest(app_id=ID_B))
        code, out = self.run_guard()
        self.assertEqual(code, 1)
        self.assertIn("[register]", out)

    def test_spaarke_package_connector_fails(self):
        self.put("projects/p/pkg/manifest.json",
                 manifest(connectors=["https://spaarke-bff-dev.azurewebsites.net/mcp/legal-operations"]))
        code, out = self.run_guard()
        self.assertEqual(code, 1)
        self.assertIn("[connector]", out)

    def test_bad_skill_name_fails(self):
        self.put("projects/p/pkg/manifest.json", manifest(skills=("nda-review",)))
        code, out = self.run_guard()
        self.assertEqual(code, 1)
        self.assertIn("[name]", out)

    def test_short_name_without_spaarke_fails(self):
        self.put("projects/p/pkg/manifest.json", manifest(short="NDA Probe"))
        code, out = self.run_guard()
        self.assertEqual(code, 1)
        self.assertIn("[name]", out)

    def test_test_package_without_marker_fails(self):
        self.put("projects/p/pkg/manifest.json", manifest(short="spaarke-legal-control"))
        code, out = self.run_guard()
        self.assertEqual(code, 1)
        self.assertIn("[test-name]", out)

    def test_product_package_with_marker_fails(self):
        self.put("src/solutions/P/appPackage/manifest.json", manifest(short="Spaarke Spike"))
        code, out = self.run_guard()
        self.assertEqual(code, 1)
        self.assertIn("[test-name]", out)

    # --- --package mode ------------------------------------------------------
    def test_package_zip_registered_test_passes(self):
        zpath = os.path.join(self.root, "pkg.zip")
        with zipfile.ZipFile(zpath, "w") as z:
            z.writestr("manifest.json", json.dumps(manifest()))
        code, _ = self.run_guard("--package", zpath, "--register", os.path.join(self.root, REGISTER))
        self.assertEqual(code, 0)

    def test_package_zip_unregistered_fails(self):
        zpath = os.path.join(self.root, "pkg.zip")
        with zipfile.ZipFile(zpath, "w") as z:
            z.writestr("manifest.json", json.dumps(manifest(app_id=ID_B)))
        code, out = self.run_guard("--package", zpath, "--register", os.path.join(self.root, REGISTER))
        self.assertEqual(code, 1)
        self.assertIn("[register]", out)

    def test_package_product_flag_rejects_marker(self):
        folder = os.path.join(self.root, "built")
        os.makedirs(folder)
        with open(os.path.join(folder, "manifest.json"), "w", encoding="utf-8") as f:
            json.dump(manifest(short="Spaarke Word Probe"), f)
        code, out = self.run_guard("--package", folder, "--product", "--register", os.path.join(self.root, REGISTER))
        self.assertEqual(code, 1)
        self.assertIn("[test-name]", out)


if __name__ == "__main__":
    unittest.main()
