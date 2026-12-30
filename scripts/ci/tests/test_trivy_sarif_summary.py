"""Controls for scripts/ci/trivy-sarif-summary.py: the job-summary findings table of the three Trivy scans.

The script is run as the workflows run it (path in, markdown on stdout), on SARIF files built here.
Run: python -m unittest discover -s scripts/ci/tests -v
"""
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "trivy-sarif-summary.py"

HEADER = "| Severity | ID | Package | Installed | Fixed | Location |"


def result(rule, severity="HIGH", package="pkg", installed="1.0", fixed="1.1", uri="package-lock.json"):
    lines = [f"Package: {package}", f"Installed Version: {installed}", f"Vulnerability {rule}"]
    if severity is not None:
        lines.append(f"Severity: {severity}")
    lines.append(f"Fixed Version: {fixed}")
    return {
        "ruleId": rule,
        "message": {"text": "\n".join(lines)},
        "locations": [{"physicalLocation": {"artifactLocation": {"uri": uri}}}],
    }


def run_script(content):
    with tempfile.TemporaryDirectory() as folder:
        path = Path(folder) / "report.sarif"
        path.write_text(content, encoding="utf-8")
        return subprocess.run([sys.executable, str(SCRIPT), str(path)], capture_output=True, text=True,
                              encoding="utf-8", timeout=60)


def summary(results):
    done = run_script(json.dumps({"runs": [{"results": results}]}))
    if done.returncode != 0:
        raise AssertionError(f"exit {done.returncode}: {done.stderr}")
    return done.stdout


def rows(output):
    return [line for line in output.splitlines() if line.startswith("| ")][1:]  # without the header row


class TrivySarifSummaryTests(unittest.TestCase):
    def test_findings_are_sorted_most_severe_first_under_a_count_line(self):
        out = summary([result("CVE-4", "LOW"), result("CVE-2", "HIGH"), result("CVE-1", "CRITICAL"),
                       result("CVE-3", "MEDIUM"), result("CVE-5", "HIGH")])

        self.assertTrue(out.startswith("### Trivy findings\n\n"), out)
        self.assertIn("\n5 finding(s): CRITICAL 1, HIGH 2, MEDIUM 1, LOW 1\n\n" + HEADER + "\n", out)
        self.assertEqual([row.split(" | ")[1] for row in rows(out)], ["CVE-1", "CVE-2", "CVE-5", "CVE-3", "CVE-4"])
        self.assertEqual(rows(out)[0], "| CRITICAL | CVE-1 | pkg | 1.0 | 1.1 | package-lock.json |")

    def test_no_findings(self):
        self.assertEqual(summary([]), "### Trivy findings\n\nNo findings.\n")

    def test_null_results_means_no_findings(self):
        self.assertEqual(summary(None), "### Trivy findings\n\nNo findings.\n")

    def test_message_without_a_severity_line_is_unknown_and_empty_values_are_dashes(self):
        out = summary([{"ruleId": "secret-1", "message": {"text": "a secret was found"}}])

        self.assertIn("1 finding(s): UNKNOWN 1", out)
        self.assertEqual(rows(out), ["| UNKNOWN | secret-1 | - | - | - | - |"])

    def test_pipe_in_a_value_is_escaped(self):
        out = summary([result("CVE-1", package="a|b")])

        self.assertEqual(rows(out), ["| HIGH | CVE-1 | a\\|b | 1.0 | 1.1 | package-lock.json |"])

    def test_more_than_200_rows_are_truncated_with_the_note(self):
        out = summary([result(f"CVE-{n:04}", "LOW") for n in range(204)] + [result("CVE-LAST", "CRITICAL")])

        self.assertIn("205 finding(s): CRITICAL 1, LOW 204", out)
        self.assertEqual(len(rows(out)), 200)
        self.assertIn("CVE-LAST", rows(out)[0])
        self.assertTrue(out.endswith("\nFirst 200 shown, most severe first. The run artifact holds all 205.\n"), out)

    def test_exactly_200_rows_carry_no_truncation_note(self):
        out = summary([result(f"CVE-{n:04}") for n in range(200)])

        self.assertEqual(len(rows(out)), 200)
        self.assertNotIn("shown, most severe first", out)

    def test_corrupt_file_exits_non_zero_and_prints_no_table(self):
        done = run_script('{"runs": [')

        self.assertNotEqual(done.returncode, 0)
        self.assertEqual(done.stdout, "")
        self.assertIn("JSONDecodeError", done.stderr)


if __name__ == "__main__":
    unittest.main()
