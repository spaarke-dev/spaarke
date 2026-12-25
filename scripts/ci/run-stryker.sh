#!/usr/bin/env bash
# Run Stryker.NET 5 on a list of changed source files, in since-mode, against the
# Sprk.Bff.Api.Tests project. Used by .github/workflows/mutation-nightly.yml and
# runnable locally (set STRYKER_TOOL to the dotnet-stryker executable).
#
# usage: run-stryker.sh <label> <project.csproj> <project-dir-prefix> <changed-files.txt> <since-sha> [spans]
#   label               bff | dataverse (names the output directory)
#   project.csproj      the project to mutate, e.g. Sprk.Bff.Api.csproj
#   project-dir-prefix  repo-relative dir of that project, with trailing slash
#   changed-files.txt   repo-relative .cs paths to mutate, one per line
#   since-sha           Stryker `since` target: only files changed since it are mutated
#   spans               optional, for one file only: the parts of it to mutate, as Stryker character
#                       spans `{start..end}{start..end}` (from scripts/ci/mutation-scope.py)
#
# Writes <RUNNER_TEMP>/stryker-out-<label>/ (HTML + JSON reports) and, on success,
# <RUNNER_TEMP>/stryker-out-<label>/report.path pointing at the JSON report.
#
# Stryker 5.0.0 facts (2026-06-01 pilot): `coverage-analysis` and `test-case-filter` are
# accepted only in a config file, `output-path` is rejected there (use --output), and
# --skip-version-check avoids the newer-version probe.
#
# `ignore-methods: ConfigureAwait`: the boolean mutant `ConfigureAwait(false)` -> `(true)` is equivalent in tests (no
# synchronization context), so it can only survive; the 2026-11-23 run (#1821) had three such survivors on changed
# lines of SecureChildReconciliationJob.cs. Stryker's own configuration docs give this exact entry as the example.
set -euo pipefail

label="$1"; project="$2"; prefix="$3"; files="$4"; since="$5"; spans="${6:-}"

tmp="${RUNNER_TEMP:-/tmp}"
tool="${STRYKER_TOOL:-$tmp/stryker/dotnet-stryker}"
out="$tmp/stryker-out-$label"
cfg="$tmp/stryker-$label.json"
test_dir="tests/unit/Sprk.Bff.Api.Tests"

# Test set: only the tests that exercise the code being mutated, not the ADR-038 KEEP set.
# Stryker's initial test run must be green and must finish inside the job cap. Proof run
# 38509398853 (cap 100 min) used the broad KEEP set minus three host suites, 9,667 tests:
# the initial run alone took 71 min and the run was cancelled. A broad set that misses the
# direct suites (Filters, Services.Access, Infrastructure.Authentication/Errors were not in
# it) also reports false NoCoverage.
#
# So the filter is derived per run from the files being mutated:
#   1. SEEDS: the dedicated test namespaces of the allowlisted folders (always included).
#   2. REFERENCING CLASSES: every test class, in a Sprk.Bff.Api.Tests* namespace, declared
#      in a tests/**/*.cs file that names (whole word) a type declared in a mutated file.
# A night on which one filter changed therefore runs that filter's tests, not the suite.
# Limit: a test that reaches a mutated type only indirectly (never names it) is not in the
# set, so a mutant only that test would kill is reported as surviving / uncovered. Add a
# namespace to SEEDS below if a dedicated suite is missed.
ns="FullyQualifiedName~Sprk.Bff.Api.Tests."
case "$label" in
  bff)
    seeds="${ns}Filters.|${ns}Services.Access.|${ns}Infrastructure.Authentication.|${ns}Infrastructure.Errors."
    ;;
  *)
    seeds=""
    ;;
esac

# Top-level types declared in the mutated files (plus the file stems, e.g.
# SecureRootInheritance.Cascade.cs). Nested types are left out: a test reaches one through
# its outer type's name (SecureChildLineage.Table), which is already in the list, and a
# nested name is often a common word. #1821: the nested `Table` record matched 196 test
# files, selected 9,341 tests and the night was cancelled at the job cap; the nested
# `Outcome` record did the same the night before. A top-level declaration is the least
# indented one in its file (column 0 under a file-scoped namespace, 4 under a block one).
# `record struct X` / `record class X` name X: without the optional second keyword the
# name read was the word `struct`, which matches ~2,250 test files (RecordShareLevels.cs,
# SecureChildShareSynchronizer.cs and SecureDesignationRemoval.cs each declare one).
types="$(
  while IFS= read -r f; do
    basename "$f" .cs | sed 's/\..*$//'
    grep -hoE '^[[:space:]]*(public|internal)?[[:space:]]*((sealed|static|abstract|partial|readonly|ref)[[:space:]]+)*(class|interface|record([[:space:]]+(class|struct))?|enum|struct)[[:space:]]+[A-Za-z_][A-Za-z0-9_]*' "$f" |
      awk '{ match($0, /^[ \t]*/); indent[NR] = RLENGTH; name[NR] = $NF; if (NR == 1 || RLENGTH < min) min = RLENGTH }
           END { for (i = 1; i <= NR; i++) if (indent[i] == min) print name[i] }'
  done < "$files" | sort -u
)"
type_re="($(echo "$types" | paste -sd'|'))"

# Contract tests (tests/integration/contract/**) are left out of the referencing classes. Most
# boot the whole API host per class, and an access filter is named by many of them: on
# 2026-11-24 (#1821) EntityAccessFilter selected 42 classes, 28 of them contract classes from
# 13 files, the initial test run took 42 min instead of ~12 and the night hit the 190-min cap
# with 135 mutants untested; without them the same night selects 14 classes. The dedicated suites (SEEDS, tests/integration/auth/**) still
# run. Cost: a mutant only a contract test would kill is reported as surviving, which raises
# an alert rather than hiding one.
#
# The record-creation seam suites (tests/integration/seam/RecordCreation/**) are left out for
# the same reason. RecordCreationServiceMappingSeamTests and RecordCreationServicePipelineSeamTests
# are partial classes spread over ~25 files that drive the whole create pipeline over every
# table, and a shared helper in each names an access type: on 2026-12-03 (#1821)
# `SecureChildLineage.IsChild` in those helpers pulled both suites in, the selection grew from
# ~440 tests to 4,213, the initial test run took 80 min and the night hit the 190-min cap with
# 293 mutants untested. The direct suites (tests/unit/domain/Access/SecureChildLineageTests and
# the SEEDS) still run. Only this folder: the other seam suites are small, and some are the
# direct tests of an allowlisted folder (Seam.Auth covers Infrastructure/Authentication).
contract_dir="tests/integration/contract/"
seam_dir="tests/integration/seam/RecordCreation/"
classes="$(
  { grep -rlwE "$type_re" tests --include='*.cs' || true; } | sort -u | while IFS= read -r tf; do
    case "$tf" in "$contract_dir"*|"$seam_dir"*) continue ;; esac
    tns="$(grep -m1 -oE '^namespace[[:space:]]+[A-Za-z0-9_.]+' "$tf" | awk '{print $2}')"
    case "$tns" in
      Sprk.Bff.Api.Tests|Sprk.Bff.Api.Tests.*) ;;
      *) continue ;;
    esac
    grep -oE '^[[:space:]]*(public|internal)[[:space:]]+((sealed|static|abstract|partial)[[:space:]]+)*class[[:space:]]+[A-Za-z0-9_]+' "$tf" | awk -v n="$tns" '{print n"."$NF}'
  done | sort -u
)"
class_count="$(printf '%s\n' "$classes" | grep -c . || true)"
include="$seeds"
while IFS= read -r c; do
  [ -n "$c" ] || continue
  include+="${include:+|}FullyQualifiedName~${c}"
done <<<"$classes"
contract_files="$({ grep -rlwE "$type_re" "$contract_dir" --include='*.cs' 2>/dev/null || true; } | grep -c . || true)"
seam_files="$({ grep -rlwE "$type_re" "$seam_dir" --include='*.cs' 2>/dev/null || true; } | grep -c . || true)"
echo "Test selection for ${label}: types=[$(echo "$types" | paste -sd, )] referencing-test-classes=${class_count} contract-files-left-out=${contract_files} record-creation-seam-files-left-out=${seam_files}"
# A selection this large usually means a type name is a common word; the initial test run
# alone then nears the job cap (#1821: 249 classes, cancelled). Say so where it is visible.
if [ "$class_count" -gt 150 ]; then
  echo "::warning::Stryker test selection for ${label} is ${class_count} classes; a type name above may be a common word matching unrelated tests (#1821)."
fi
if [ -z "$include" ]; then
  echo "::error::no test selected for ${label}: no seed namespace and no test names a mutated type"
  exit 1
fi

# Excluded: Compose tests parse Git-LFS .docx fixtures, which this job does not fetch (an
# LFS pointer fails the initial run), except ComposeDocumentAuthorizationFilterTests, a
# pure authorization-filter unit test with no fixture.
filter="(${include})&(FullyQualifiedName!~Compose|FullyQualifiedName~ComposeDocumentAuthorizationFilterTests)&Category!=Flaky"

# Local check of the selection without running Stryker.
if [ "${STRYKER_PRINT_FILTER_ONLY:-}" = "1" ]; then echo "$filter"; exit 0; fi

# Stryker globs are matched inside the project directory.
if [ -n "$spans" ] && [ "$(grep -c . "$files")" != "1" ]; then
  echo "::error::spans apply to exactly one file"
  exit 1
fi
mutate_json="$(sed "s#^${prefix}#**/#; s#\$#${spans}#" "$files" | jq -R . | jq -sc .)"
if [ "$mutate_json" = "[]" ]; then
  echo "::error::no files to mutate for ${label}"
  exit 1
fi

rm -rf "$out"
mkdir -p "$out"

jq -n \
  --arg project "$project" \
  --argjson mutate "$mutate_json" \
  --arg since "$since" \
  --arg filter "$filter" \
  --argjson concurrency "2" \
  '{
    "stryker-config": {
      "project": $project,
      "test-projects": ["Sprk.Bff.Api.Tests.csproj"],
      "mutate": $mutate,
      "reporters": ["html", "json", "cleartext"],
      "thresholds": { "high": 80, "low": 60, "break": 0 },
      "concurrency": $concurrency,
      "coverage-analysis": "perTest",
      "ignore-methods": ["ConfigureAwait"],
      "test-case-filter": $filter,
      "since": { "enabled": true, "target": $since },
      "verbosity": "info"
    }
  }' > "$cfg"

echo "Stryker config for ${label}:"
cat "$cfg"

# Full paths for the compiler (#1821). Most tests here are compiled from other folders through
# `<Compile Include="..\..\integration\...">`, and Stryker 5.0.0 keeps such a file under the
# un-normalised path (".../Sprk.Bff.Api.Tests/../../integration/..."). After the initial test run it
# matches each test to its file by comparing that path with the one test discovery reports, which
# has no "..": no linked file ever matches, and it falls back to walking every test file's syntax
# tree once per test. Measured 2026-12-23 on 4,244 selected tests: about 80 of the job's 190 minutes
# on the runner (the night was cancelled), and locally still running after 19 min against 2 min 40 s
# with the paths made full. The targets file is read by this run only: MSBuild imports the file this
# property names after Microsoft.Common.targets, and an environment variable is an MSBuild property.
targets="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/stryker-compile-full-paths.targets"
if [ ! -f "$targets" ]; then
  echo "::error::missing $targets"
  exit 1
fi
if command -v cygpath >/dev/null 2>&1; then targets="$(cygpath -w "$targets")"; fi
export CustomAfterMicrosoftCommonTargets="$targets"

cfg_rel="$(realpath --relative-to="$test_dir" "$cfg")"
(
  cd "$test_dir"
  "$tool" --config-file "$cfg_rel" --output "$out" --skip-version-check
)

report="$(find "$out" -name 'mutation-report.json' | sort | tail -1)"
if [ -z "$report" ]; then
  echo "::error::Stryker finished but wrote no mutation-report.json under $out"
  exit 1
fi
# Must-not-regress check for the full-path import above: a test file still keyed by a ".." path
# means Stryker is back on its per-test search of the whole test project.
linked="$(jq -r '(.testFiles // {}) | keys[]' "$report" | grep -c '[/\\]\.\.[/\\]' || true)"
if [ "$linked" != "0" ]; then
  echo "::warning::Stryker recorded ${linked} test file(s) under an un-normalised '..' path: scripts/ci/stryker-compile-full-paths.targets is not taking effect, so the run pays the per-test file search again (#1821)."
fi
echo "$report" > "$out/report.path"
echo "Report: $report"
