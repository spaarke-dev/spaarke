"""Must-fire / must-not-fire controls for scripts/quality/guard-tenant-admin-browse.py.

Run: python -m unittest discover -s scripts/quality/tests
"""
import json
import os
import subprocess
import sys
import unittest

SCRIPT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "guard-tenant-admin-browse.py")


def run_hook(tool_name, url=None, raw=None):
    payload = raw if raw is not None else json.dumps({"tool_name": tool_name, "tool_input": {"url": url}})
    out = subprocess.run([sys.executable, SCRIPT], input=payload, capture_output=True, text=True, timeout=10)
    decision = None
    if out.stdout.strip():
        decision = json.loads(out.stdout)["hookSpecificOutput"]["permissionDecision"]
    return out.returncode, decision


class TenantAdminBrowseGuard(unittest.TestCase):
    # --- must fire (ask) -----------------------------------------------------
    def test_admin_center_asks(self):
        self.assertEqual(run_hook("mcp__Claude_Browser__navigate",
                                  "https://admin.cloud.microsoft/?#/agents/all")[1], "ask")

    def test_azure_portal_without_scheme_asks(self):
        self.assertEqual(run_hook("mcp__claude-in-chrome__navigate", "portal.azure.com/#home")[1], "ask")

    def test_copilot_studio_preview_start_asks(self):
        self.assertEqual(run_hook("mcp__Claude_Browser__preview_start",
                                  "https://copilotstudio.microsoft.com/environments/x")[1], "ask")

    def test_entra_subdomain_asks(self):
        self.assertEqual(run_hook("mcp__remote-devices__Claude_Browser__navigate",
                                  "https://x.entra.microsoft.com/")[1], "ask")

    def test_teams_dev_portal_asks(self):
        self.assertEqual(run_hook("mcp__Claude_Browser__navigate", "https://dev.teams.microsoft.com/apps")[1], "ask")

    # --- must not fire -------------------------------------------------------
    def test_ordinary_site_passes(self):
        self.assertEqual(run_hook("mcp__Claude_Browser__navigate", "https://learn.microsoft.com/")[1], None)

    def test_maker_portal_passes(self):
        self.assertEqual(run_hook("mcp__Claude_Browser__navigate", "https://make.powerapps.com/")[1], None)

    def test_lookalike_host_passes(self):
        self.assertEqual(run_hook("mcp__Claude_Browser__navigate", "https://notportal.azure.com.evil.test/")[1], None)

    def test_back_passes(self):
        self.assertEqual(run_hook("mcp__Claude_Browser__navigate", "back")[1], None)

    def test_other_tool_passes(self):
        self.assertEqual(run_hook("Bash", "https://portal.azure.com/")[1], None)

    def test_bad_input_fails_open(self):
        self.assertEqual(run_hook(None, raw="not json"), (0, None))


if __name__ == "__main__":
    unittest.main()
