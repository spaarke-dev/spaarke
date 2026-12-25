#!/usr/bin/env python3
"""Print a Trivy SARIF report as a markdown findings table, most severe first.

Used by the Trivy jobs in ci-standalone-checks.yml, build-intake-engine-image.yml and
build-provisioning-sidecar.yml, which append stdout to $GITHUB_STEP_SUMMARY. Reporting only: the callers
warn on a non-zero exit (unreadable report) and carry on.

  trivy-sarif-summary.py <report.sarif>
"""
import collections
import json
import re
import sys

ORDER = ["CRITICAL", "HIGH", "MEDIUM", "LOW", "UNKNOWN"]
LIMIT = 200  # a step summary is capped at 1 MiB; the artifact holds every finding


def field(text, name):
    match = re.search(rf"^{name}: (.*)$", text, re.M)
    return match.group(1).strip() if match else ""


def read_rows(path):
    rows = []
    with open(path, encoding="utf-8") as report:
        for run in json.load(report)["runs"]:
            for result in run.get("results") or []:
                text = result.get("message", {}).get("text", "")
                location = (result.get("locations") or [{}])[0].get("physicalLocation", {})
                severity = field(text, "Severity")
                rows.append((severity if severity in ORDER else "UNKNOWN", result.get("ruleId", ""),
                             field(text, "Package"), field(text, "Installed Version"), field(text, "Fixed Version"),
                             location.get("artifactLocation", {}).get("uri", "")))
    rows.sort(key=lambda row: (ORDER.index(row[0]), row[5], row[2], row[1]))
    return rows


def main(path):
    rows = read_rows(path)
    print("### Trivy findings\n")
    if not rows:
        print("No findings.")
        return
    counts = collections.Counter(row[0] for row in rows)
    print(f"{len(rows)} finding(s): " + ", ".join(f"{s} {counts[s]}" for s in ORDER if counts[s]) + "\n")
    print("| Severity | ID | Package | Installed | Fixed | Location |\n|---|---|---|---|---|---|")
    for row in rows[:LIMIT]:
        print("| " + " | ".join(value.replace("|", "\\|") or "-" for value in row) + " |")
    if len(rows) > LIMIT:
        print(f"\nFirst {LIMIT} shown, most severe first. The run artifact holds all {len(rows)}.")


if __name__ == "__main__":
    main(sys.argv[1])
