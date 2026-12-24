# CI baseline, December 2026 (task 002, spec FR-01)

Measured 2026-12-23 with `scripts/ci/runner-minutes.py`, read-only, repository `spaarke-dev/spaarke`.
Window for minutes and C7: runs created **2026-12-16T17:40:00Z to 2026-12-23T17:40:00Z** (the window of the first
measurement; every run in it had finished). Minutes are wall-clock job time (`completed_at − started_at`), not billed
minutes. Skipped jobs and jobs that never got a runner count zero.

```
python scripts/ci/runner-minutes.py --since 2026-12-16T17:40:00Z --until 2026-12-23T17:40:00Z --steps --json
python scripts/ci/runner-minutes.py --tree-reuse 200
python scripts/ci/runner-minutes.py --since 2026-12-16T17:40:00Z --until 2026-12-23T17:40:00Z --diff-share
```

## 1. Headline numbers

| Number | Value |
|---|---|
| Runner-minutes, 7 days (1,447 runs, all read, 9,069 jobs) | **31,276** |
| Second unsampled run | 31,276 (every workflow 0.00% apart) |
| Tree-reuse hit rate, last 200 merge commits (master unmoved since the green run) | **24.0%** |
| Same, by the task's literal definition (merge tree = tree of the green run's head) | 12.5% |
| C7 share, runs that ran the unit-test shards | **2.1%** (2 of 95) |
| C7 share, all PR CI runs | 25.0% (35 of 140) |
| Tests in the six shards of one green master Router run | **78,665** (78,583 passed, 82 skipped, 0 failed) |

The two unsampled runs agreeing exactly shows the script is repeatable over a finished window, not that it is right.
Independent checks: the earlier one-off, 1-in-3 sample gave 29,800 (5% lower, inside its stated ±15%); local
`git log --first-parent` gives the same 200-merge window and the same tree matches (§4).

## 2. Minutes

| Split | Minutes | Share |
|---|---|---|
| Hosted Linux | 27,908 | 89.2% |
| Hosted Windows | 3,368 | 10.8% |
| Self-hosted | 0 | 0% |
| Pull request | 19,149 | 61.2% |
| Push to master | 7,916 | 25.3% |
| Schedule | 3,804 | 12.2% |
| Other triggers | 407 | 1.3% |
| In runs that ended cancelled | 2,128 | 6.8% |
| In runs that ended failed | 1,074 | 3.4% |

| Workflow | Minutes | Share | Jobs | Avg min |
|---|---|---|---|---|
| `ci-router.yml` | 17,954 | 57.4% | 3,539 | 5.1 |
| `ci-standalone-checks.yml` | 4,545 | 14.5% | 2,890 | 1.6 |
| `office-addins-tests.yml` | 3,981 | 12.7% | 978 | 4.1 |
| `nightly-health.yml` | 2,350 | 7.5% | 323 | 7.3 |
| `client-tests.yml` | 756 | 2.4% | 392 | 1.9 |
| `mutation-nightly.yml` | 575 | 1.8% | 16 | 35.9 |
| `pcf-build-prod-nightly.yml` | 280 | 0.9% | 147 | 1.9 |
| `client-lint.yml` | 176 | 0.6% | 152 | 1.2 |
| `master-ci-alert.yml` | 166 | 0.5% | 65 | 2.6 |
| `scoped-publish-lint.yml` | 127 | 0.4% | 142 | 0.9 |
| `publish-bff-artifact.yml` | 116 | 0.4% | 14 | 8.3 |
| 11 others | 250 | 0.8% | | |

| Day (run creation, UTC) | 16th (from 17:40) | 17th | 18th | 19th | 20th | 21st | 22nd | 23rd (to 17:40) |
|---|---|---|---|---|---|---|---|---|
| Minutes | 1,313 | 2,699 | 3,041 | 914 | 813 | 3,141 | 8,197 | 11,158 |

**Queue time** (job created to started, 9,069 jobs): median 7 s, p90 62 s, p99 567 s.

**Concurrency**, with each job's minutes placed in the clock hours it actually ran (112 hours had jobs): average
concurrent jobs median 3.2, p75 6.9, p90 12.3, p95 14.9, busiest hour **23.5** (2026-12-23 14:00 UTC). Next:
12-23 16:00 17.6, 12-22 19:00 17.2, 12-23 13:00 16.6, 12-23 17:00 15.0.

**Differences from the first measurement that affect the design.**

- It put each job in the hour its run *started*, giving busiest hours of 28 to 31 concurrent jobs (design §1, §2.6).
  Placed where they ran, the busiest hour averages 23.5. Both are hourly averages; instantaneous peaks were not measured.
- `nightly-health.yml` is 2,350 minutes, not 3,990: sampling every third run across all workflows over-counts a
  workflow that has only a few runs a week. Flake hunt and coverage shards together are 2,216, not 3,930.

## 3. Step timings (sizes cut C1)

Successful job executions; minutes as **median / average / p90**.

| Unit-test shard | Jobs read | Restore | Build | Test (pass 1 + retry) | Job avg, all executions |
|---|---|---|---|---|---|
| `rest` | 128 | 0.15 / 0.15 / 0.22 | 3.53 / 3.71 / 4.62 | 14.40 / 15.27 / 18.88 | 19.5 |
| `api-seam` | 130 | 0.13 / 0.15 / 0.22 | 3.63 / 3.83 / 4.77 | 9.62 / 9.64 / 11.60 | 14.2 |
| `api-ai-finance-external` | 131 | 0.15 / 0.16 / 0.23 | 3.67 / 3.84 / 4.68 | 6.70 / 6.90 / 8.47 | 11.7 |
| `api-insights-integration` | 134 | 0.15 / 0.15 / 0.22 | 3.62 / 3.83 / 4.75 | 3.60 / 3.59 / 4.33 | 8.5 |
| `office-version-save` | 136 | 0.15 / 0.15 / 0.22 | 3.65 / 3.84 / 4.77 | 1.62 / 1.73 / 2.10 | 6.7 |
| `api-office` | 136 | 0.15 / 0.15 / 0.22 | 3.67 / 3.83 / 4.67 | 1.50 / 1.47 / 1.73 | 6.5 |

| Other Tier 1 test job | Jobs read | Restore | Build | Test |
|---|---|---|---|---|
| BFF Seam Tests | 134 | (inside build) | 3.25 / 3.42 / 4.18 | 7.92 / 8.06 / 8.88 |
| Arch Tests | 151 | 0.13 / 0.13 / 0.20 | 1.97 / 2.07 / 2.50 | 6.53 / 6.65 / 8.08 |

- Over 7 days the six shards spent 123 minutes in restore, **3,126 in build** and 5,156 in test steps, of 9,337 job
  minutes. Seam Tests spent a further 480 minutes building and Arch Tests 335.
- Eval Gate, Compose Fidelity, Tenant Isolation and the five Office server legs run one `dotnet test` step that also
  restores and builds, so their build time **cannot be separated** from step timings.
- Office server legs: 2,871 minutes in all. `Classify Diff` plus the two `Start delay` jobs: 1,776.
  Windows Tier 1 gates: 2,737.

## 4. Tree reuse (decides C6)

Last 200 merge commits on master, 2026-12-08T05:22:58Z to 2026-12-23T19:22:25Z.

| Measure | Merges | Share |
|---|---|---|
| Merge tree = tree of the head of its last successful PR `ci-router.yml` run | 25 | 12.5% |
| Master unmoved since that run was created (the run tested head merged into the same master) | 48 | **24.0%** |
| No successful PR run on the merged head | 8 | 4.0% |

The second row is the condition of design cut C6 ("master had not moved since its last green run"). The first is the
task's wording, and undercounts: a branch that is behind master still tests the merged tree. Both are **below the
30% threshold** (spec FR-06). The second row relies on the previous master commit's committer date being the time it
reached master.

**Squash merges are not in "merge commits".** The same span holds about 100 squash-merged PRs on master's first-parent
line. A one-off check (not in the script) over the 98 in local `origin/master`: same tree 27 (27.6%), master unmoved
35 (35.7%), no green run 1. Merges and squashes together: **master unmoved 83 of 298 = 27.9%**, same tree 52 of 298 =
17.4%. Still below 30%, but close to it.

Local git reproduces the script: 27 of the 200 merges have the same tree as their second parent; 2 of those had no
successful PR run on that head, leaving 25.

## 5. Diff share (decides C7)

PR runs of `ci-router.yml` in the window. "No .NET file": nothing under `src/server/`, `tests/`, and none of
`Directory.Packages.props`, `Directory.Build.props`, `Spaarke.sln`, `global.json` (matched by file name anywhere).
The diff is the PR's base commit to the run's head commit. No run was unclassifiable.

| Runs | Count | No .NET file | Share |
|---|---|---|---|
| All PR CI runs | 140 | 35 | 25.0% |
| Runs that ran the unit-test shards | 95 | 2 | **2.1%** |

Read the second row. C7 would skip shards, and 33 of the 35 runs with no .NET file already skipped them (draft or
classification). By that row C7 is **below the 10% threshold**.

## 6. Test count per Router run (NFR-01 baseline)

From the `dotnet test` summary lines in the job logs. Master push run **51410626499**, commit `d58574d0ec`, attempt 1.

| Shard | Total | Skipped |
|---|---|---|
| `rest` | 56,957 | 43 |
| `api-insights-integration` | 7,432 | 7 |
| `api-ai-finance-external` | 7,381 | 0 |
| `api-seam` | 5,757 | 25 |
| `api-office` | 680 | 7 |
| `office-version-save` | 458 | 0 |
| **Six shards** | **78,665** | 82 |

`rest` by assembly: Sprk.Bff.Api.Tests 47,295 · Sprk.Provisioning.ControlPlane.Tests 5,467 · Spaarke.Rules.Tests 2,715 ·
Spe.Integration.Tests 454 · Sprk.Bff.Api.IntegrationTests 406 · Spaarke.Rules.Migration.Tests 275 ·
Spaarke.Rules.Cli.Tests 183 · Spaarke.Scheduling.Tests 90 · Spaarke.Core.Tests 64 · ControlPlane.LoadTests 5 ·
ControlPlane.NightlyTests 3.

Tier 1 jobs of the same run repeat some of those tests and are listed separately: Arch Tests 3,642 · BFF Seam Tests
3,562 (20 skipped) · Eval Gate 158 · Tenant Isolation 55 · Compose Fidelity 39. MCP conformance is not counted here.

The count is per commit. For scale, PR run 51406448590 (commit `c74cfd9167`) had 80,571 in the six shards.

## 7. Weekly report section and sampling error

`report-workflow-health.yml` runs the script with `--sample auto` (the script picks the smallest stride that fits the calls left; it was a fixed `--sample 4` when the figures below were measured), because `GITHUB_TOKEN` allows 1,000 calls an hour for
the repository and an unsampled week needs about 1,470. **The weekly figures are estimates.** Measured on the window
above against the unsampled totals, over every possible starting offset:

| Method, 1 in 4 | Total error | `ci-router` | `office-addins-tests` | `nightly-health` |
|---|---|---|---|---|
| Every 4th run across all workflows | up to 12% | up to 9% | up to 31% | up to 100% (missed) |
| Every 4th run of each workflow, ≤ 10 runs read in full (used) | up to 8% | up to 12% | up to 11% | 0% |

FR-01's "within 5% of an unsampled recount" is met by the unsampled script, not by the weekly section. For a decision,
run the script unsampled.

## 8. Deviations and choices

- Window given as times, not dates, so it is complete and comparable with the first measurement.
- `--sample N` samples within each workflow (§7), not every Nth run overall.
- Pacing reads the rate-limit headers of the script's own responses. On 2026-12-23 `gh api rate_limit` showed about
  50 calls used while those headers showed over 1,900 on the same token, so it is not a safe check of the shared budget.
- Test counts come from job logs, not from downloaded TRX artifacts.
- `ci-standalone-checks.yml`: the `verdict-script-tests` step already discovers `scripts/ci/tests/test_*.py`; only its
  comment changed.
- `report-workflow-health.yml`: also `actions: read` (the permissions block omitted it; needed once the repository is
  private) and the job timeout 10 → 20 minutes. If the script fails, the rest of the report is still posted.
- Tests beyond the cases the task names, one reason each: re-run de-duplication (would double-count minutes) · job
  cancelled while queued (GitHub gives it a duration) · rate-limit pacing (protects the shared token) · hour split and
  queue time, step timing, tree reuse, diff classification (each produces a number this note reports).

## 9. Not measured or not verified

- Build time inside single-step test jobs (§3).
- Instantaneous peak concurrency.
- The workflow has not run on GitHub: the step was executed locally (both paths). `GITHUB_TOKEN` limits and headers
  there, and the posted comment, are unverified until a `workflow_dispatch` or the Monday run.
- `actionlint` is not installed on this machine; the two workflow files were not linted with it.
