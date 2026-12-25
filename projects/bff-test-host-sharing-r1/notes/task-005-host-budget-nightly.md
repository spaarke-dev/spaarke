# Task 005 — host budget file and nightly comparison

## What shipped

| File | Purpose |
|---|---|
| `tests/unit/Sprk.Bff.Api.Tests/host-budget.json` | 113 rows (every class with more than one BFF host), each with `maxHosts` and `reason`; default 1 per unlisted class |
| `scripts/quality/Compare-TestHostBudget.ps1` | Reads ledger file(s) + budget; table output; exit 0 pass, 1 over budget (classes named), 2 cannot compare |
| `tests/scripts/Compare-TestHostBudget.Tests.ps1` | 19 Pester tests (must-fire and must-not-fire, below) |
| `.github/workflows/nightly-health.yml` | Ledger env on the coverage run, ledger upload, `host-budget` job, `nightly-health/host-budget` alert |

## Step 1 — conflict-check for nightly-health.yml

38 open PRs scanned with `gh api --paginate .../pulls/N/files`. One touches the file: #909 (dependabot, `actions/setup-node` 4 to 7 in
the `bundle-size` job, stale since 2026-09-30). Different jobs from the ones changed here: soft overlap, proceed. Master's last
change to the file (#3993) is already in this branch.

## Step 2 — fresh full ledger run vs the 2026-12-09 baseline

Full `Sprk.Bff.Api.Tests` run (Release, `--no-build`, default parallelism, 1 h 22 m, SPRK_TEST_HOST_LEDGER set):
61,273 tests, 61,223 passed, 47 skipped, 3 failed. The 3 failures are timeouts of 1.5 to 3 minutes under machine load, not host
counts (`ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut...`,
`ChatMessageStreamingContractTests.SendMessage_ModelThrowsAfterTwoTokens...`,
`RagEndpointsAuthorizationContractTests.IndexFile_...(mode: "not-a-guid")`). They are unrelated to this task (no `src/**` or test
change touches them); the master Tier 2 run is the place that judges them.

Ledger: 1,222 BFF hosts, 366 classes, 35 BFF hosts with no class (`-`). Classes with more than one BFF host: **113, 935 hosts**.
**Identical to the baseline table, class for class and count for count** (compared by script; no class only in one list, no count
differs). No difference to explain.

## Step 3 — reasons

The row reason names the owning conversion task, found by matching each class's short name in `tasks/*.poml` (close-out, building-block
and wrap-up tasks excluded). All 113 classes are named by a conversion task; none is unassigned. `TestHostReleaseTests` is a
keeps-own-host class by design (task 051, FR-05) and says so.

## Step 4 — script and tests

Exit codes: 0 within budget (a class under its row prints "Can be lowered", information only); 1 over budget; 2 cannot compare.
Exit 2 covers: no ledger file (or fewer than `-MinLedgerFiles`), a ledger with no BFF start line, a start line with fewer than 7
columns, an unknown host kind, a malformed budget (bad JSON, version not 1, missing reason, duplicate class, negative count).
A comparison with no data is never a pass.

Pester (19): over-budget listed class; unlisted class with 2 hosts; every over-budget class named; counts added across ledger files
(glob); no BFF start line; fewer files than `-MinLedgerFiles`; missing ledger; malformed start line; bad budget (JSON, version,
reason); duplicate row; within budget; under budget ("can be lowered"); listed class with no host; slim hosts ignored; hosts with no
class informational; relative path; the checked-in budget is valid and accepts exactly its own counts and rejects one more host; a
pin of the ledger's start-line format against `TestHostStartLedger.cs`.

Evidence: with the final `exit` replaced by `exit 0` the suite fails 5 of 19 (the must-fire tests); restored, 19 of 19 pass. Real
ledger of this run against the budget: PASS. The 2026-12-09 ledger plus 1 host on a listed class and 2 on an unlisted class: FAIL,
both named, exit 1. Pester 5.7.1 was used (Pester 6.2.0 is installed here and fails every Pester file in the repo, including
`Master-Ci-Verdict.Tests.ps1`; CI installs 5.x).

## Step 5 — workflow

- `coverage-shard` "Run tests with coverage": step env `SPRK_TEST_HOST_LEDGER=${{ runner.temp }}/host-ledger-<shard>.tsv`. No new
  test run, no filter change. Ledger cost: one appended line per host event (a few thousand lines per shard), no reads.
- New step "Upload host ledger" (artifact `nightly-host-ledger-<shard>`, 14 days; skipped for `other-projects`).
- New job `host-budget` (needs `coverage-shard`): sparse checkout of 4 files, downloads the ledgers, runs the comparison with
  `-MinLedgerFiles 6`, then the script's Pester tests. No restore, no build, no test run: about 1 minute on ubuntu-latest.
  New alert `nightly-health/host-budget` (job result decides: a failed comparison, a cannot-compare, or a failed Pester run raises it).
- Unchanged: shard filters, matrices, `EXPECTED_SHARDS`, `ci-tier2-advisory.yml`, `ci-tier1-blocking.yml`,
  `ci-standalone-checks.yml`, everything under `src/**`.
- `TestShardFilterSyncGuardTests`: 4 of 4 pass.
- YAML: no `actionlint` on this machine; parsed with PyYAML (jobs, needs, matrix, steps as intended). The workflow cannot run until
  the first nightly after merge: that run is the real check (record its link in 008's PR or the Phase 1 close-out).

## Deviations from the POML

1. Step 5 "ensure the Pester file is picked up where tests/scripts tests already run, or run it in the same nightly job": took the
   second option. `ci-standalone-checks.yml` lists its Pester files by name; adding to it would be the POML's escalation trigger
   (another workflow file, PR CI cost). The nightly job runs the tests instead.
2. Step 7 (TASK-INDEX, POML status, `check-task-status-drift.ps1`) not done by this run: the main session owns those writes.
3. The brief said "one comparison step/job"; a job (`host-budget`) rather than a step in `coverage-observation`, so a budget failure
   raises its own alert and never the "coverage" one (coverage is observation-only, ADR-038).
4. Escalation trigger 1 (coverage numbers or duration change): not measurable before a CI run. The ledger only appends lines to a
   file outside `coverage-results/` and outside coverlet's instrumented assemblies; judge from the first nightly's shard durations
   (previous run: 4.5 to 20.4 min per shard against a 45-minute cap).

## Known limits (K class) and risks

- K2: hosts started by a fixture constructor or static initializer carry no class (`-`, 35 today). They are reported as information,
  never failed. A fixture that starts a host per test from its constructor would not be seen. After the conversions every class
  fixture host becomes a `-` host, so a budget row for `-` would rise with each conversion; the information line is the better
  signal. (The script honours a `-` row if one is ever added.)
- Risk: this ledger comes from a local run where about a thousand LFS-corpus tests fail early; CI pulls LFS and runs them. The
  counts matched the baseline (also local) but a class whose tests need the corpus could start more hosts in CI. If the first
  nightly names a class over budget with a count above its row, raise that row to the nightly count with a reason, in a close-out edit;
  do not read it as a regression before checking the class.
- The nightly runs the suite once per night, so a class that goes over budget is found the next morning, not on its PR (design
  section 4.7, approved).

rework: none task 005
