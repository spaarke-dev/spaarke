"""Controls for the fix-status column of scripts/ci/render-issues-dashboard.py (the pinned dashboard, #1820).

The dashboard showed which quality alerts were failing but not whether anyone was fixing them. triage_status() reads
the claim comment and the PRs that name an alert, counting only activity since the alert last started failing.
Must fire: untriaged past 24h, a claim with no PR past 24h, a fix PR idle 48h, failing checks, a claim from an earlier
failing episode not counted. Must not fire: a PR that only mentions the alert ("see #n"), a longer number (#n1).
Run: python -m unittest discover -s scripts/ci/tests -v
"""
import importlib.util
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "render-issues-dashboard.py"
_spec = importlib.util.spec_from_file_location("render_issues_dashboard", SCRIPT)
dash = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(dash)

NOW = datetime(2026, 12, 11, 12, 0, tzinfo=timezone.utc)


def iso(dt):
    return dt.strftime("%Y-%m-%dT%H:%M:%SZ")


def ago(h):
    return iso(NOW - timedelta(hours=h))


def alert(n=4046, opened_h=2):
    return {"number": n, "createdAt": ago(opened_h)}


def claim(h, branch="fix/4046-host-budget-pattern"):
    return {"createdAt": ago(h), "body": f"{dash.CLAIM_MARKER}\nClaimed by the daily quality-alert task (2026-12-10); branch {branch}."}


def reopened(h):
    return {"createdAt": ago(h), "body": "Failing again (reopened): https://github.com/x/y/actions/runs/1"}


def pr(n, title="fix: something", body="", branch="feature/x", updated_h=1, rollup=(), merged_h=None, draft=False):
    p = {"number": n, "title": title, "body": body, "headRefName": branch, "updatedAt": ago(updated_h),
         "url": f"https://github.com/x/y/pull/{n}", "isDraft": draft,
         "rollup": list(rollup) if rollup is not None else None}
    if merged_h is not None:
        p["mergedAt"] = ago(merged_h)
    return p


OK = {"status": "COMPLETED", "conclusion": "SUCCESS"}
SKIP = {"status": "COMPLETED", "conclusion": "SKIPPED"}
FAIL = {"status": "COMPLETED", "conclusion": "FAILURE"}
RUNNING = {"status": "IN_PROGRESS", "conclusion": ""}
STATUS_PENDING = {"state": "PENDING"}


class TriageStatusTests(unittest.TestCase):
    def status(self, a, comments=(), open_prs=(), merged_prs=()):
        return dash.triage_status(a, list(comments), list(open_prs), list(merged_prs), NOW)

    # ---- no claim, no PR ----
    def test_new_alert_is_not_triaged_yet(self):
        self.assertEqual(self.status(alert(opened_h=3))[0], "🆕 not triaged yet")

    def test_alert_untriaged_past_24h_is_flagged(self):
        s, fix = self.status(alert(opened_h=50))
        self.assertEqual(s, "⚠️ untriaged for 2d")
        self.assertEqual(fix, "")

    def test_claim_from_an_earlier_failing_episode_does_not_count(self):
        # claimed 5 days ago, recovered, failing again (reopened) 30h ago, nobody claimed it since
        s, _ = self.status(alert(opened_h=24 * 6), [claim(24 * 5), reopened(30)])
        self.assertEqual(s, "⚠️ untriaged for 30h")

    # ---- claim ----
    def test_recent_claim_shows_branch_and_being_fixed(self):
        s, _ = self.status(alert(), [claim(1)])
        self.assertIn("🔍 claimed", s)
        self.assertIn("`fix/4046-host-budget-pattern`", s)
        self.assertIn("being fixed", s)

    def test_branch_with_dots_is_read_whole(self):
        self.assertEqual(dash.latest_claim([claim(1, branch="fix/identity-web-4.16.1")])[1], "fix/identity-web-4.16.1")

    def test_claim_without_pr_past_24h_is_flagged(self):
        s, _ = self.status(alert(opened_h=40), [claim(26)])
        self.assertTrue(s.startswith("⚠️ claimed"), s)
        self.assertIn("no PR after 26h", s)

    # ---- open fix PR ----
    def test_pr_naming_alert_in_title_with_passing_checks(self):
        s, fix = self.status(alert(), [claim(3)], [pr(4048, title="fix(ci): host budget (#4046)", rollup=[OK, SKIP])])
        self.assertEqual(s, "🔧 fix PR open")
        self.assertIn("[#4048]", fix)
        self.assertIn("✅ checks pass", fix)

    def test_pr_naming_alert_with_fixes_keyword_in_body(self):
        _, fix = self.status(alert(), [], [pr(4048, body="Fixes #4046 (`nightly-health/host-budget`).", rollup=[OK])])
        self.assertIn("[#4048]", fix)

    def test_pr_on_fix_branch_of_alert(self):
        _, fix = self.status(alert(), [], [pr(4048, branch="fix/4046-host-budget-pattern", rollup=[OK])])
        self.assertIn("[#4048]", fix)

    def test_pr_that_only_mentions_the_alert_is_not_its_fix(self):
        mention = pr(4045, title="feat(ebilling-r1): pending invoice count",
                     body="It is covered by the dependency-audit quality alert, see #4046.")
        self.assertEqual(self.status(alert(opened_h=3), [], [mention])[0], "🆕 not triaged yet")

    def test_longer_number_is_not_the_alert(self):
        self.assertFalse(dash.names_alert(pr(1, title="fix: #40461"), 4046))
        self.assertFalse(dash.names_alert(pr(1, body="fixes #40461"), 4046))
        self.assertFalse(dash.names_alert(pr(1, branch="fix/40461-x"), 4046))

    def test_failing_and_pending_checks_are_shown(self):
        _, fix = self.status(alert(), [], [pr(4048, title="(#4046)", rollup=[OK, FAIL, RUNNING])])
        self.assertIn("❌ 1 check(s) failing", fix)
        _, fix = self.status(alert(), [], [pr(4048, title="(#4046)", rollup=[OK, RUNNING, STATUS_PENDING])])
        self.assertIn("⏳ 2 check(s) pending", fix)

    def test_unreadable_checks_say_unknown_not_pass(self):
        _, fix = self.status(alert(), [], [pr(4048, title="(#4046)", rollup=None)])
        self.assertIn("checks unknown", fix)

    def test_idle_fix_pr_is_flagged_stalled(self):
        s, fix = self.status(alert(opened_h=24 * 5), [], [pr(4048, title="(#4046)", updated_h=72, rollup=[FAIL])])
        self.assertEqual(s, "🔧 fix PR open ⚠️ stalled")
        self.assertIn("⚠️ idle 3d", fix)

    # ---- merged fix ----
    def test_fix_merged_this_episode_waits_for_next_run(self):
        s, fix = self.status(alert(opened_h=30), [claim(28)], [], [pr(4049, title="(#4046)", merged_h=5)])
        self.assertTrue(s.startswith("✅ fix merged"), s)
        self.assertIn("[#4049]", fix)

    def test_fix_merged_before_the_alert_reopened_does_not_count(self):
        s, _ = self.status(alert(opened_h=24 * 6), [reopened(30)], [], [pr(4049, title="(#4046)", merged_h=48)])
        self.assertEqual(s, "⚠️ untriaged for 30h")


if __name__ == "__main__":
    unittest.main()
