# CI runner-minutes by job — measurement of 2026-12-23

Read-only measurement behind `design.md` §1 and §2.6. Task 002 turns the method into a committed script and adds the three numbers this run did not collect.

## Method

- Source: GitHub Actions REST API, repository `spaarke-dev/spaarke`, runs created from 2026-12-16 17:40 UTC to 2026-12-23 17:40 UTC.
- All 1,447 runs were listed (one query per day, because a run listing stops at 1,000 results). The jobs of every third run, ordered by run id, were read: 483 runs, 3,437 jobs.
- A job's minutes are `completed_at − started_at`; skipped jobs count zero. Every total below is the sample multiplied by three.
- Accuracy: about ±15% on rows above 1,000 minutes, worse on small rows; rare long jobs (the 190-minute mutation run) are the least reliable. The research note's separate sample gave 4,800 minutes a day for a slightly different week; this one gives 4,260.
- Minutes are wall-clock job time on the runner the job used (hosted, 4 vCPU on a public repository). They are not billed minutes, which round each job up to a whole minute.

## Totals

| | Minutes, 7 days | Per day | Share |
|---|---|---|---|
| All | 29,800 | 4,260 | |
| Linux | 26,900 | | 90.3% |
| Windows | 2,900 | | 9.7% |
| Pull request | 16,690 | | 56.0% |
| Push to master | 7,190 | | 24.1% |
| Schedule | 5,720 | | 19.2% |
| In runs that ended cancelled | 2,735 | | 9.2% |

At private-repository hosted prices ($0.006 Linux, $0.010 Windows per minute), a month at this rate is about $690 + $125 = $815 before the plan's included amount.

## By day (run creation date, UTC)

| Day | Minutes |
|---|---|
| 2026-12-16 (from 17:40) | 1,740 |
| 2026-12-17 | 1,710 |
| 2026-12-18 | 2,260 |
| 2026-12-19 | 1,690 |
| 2026-12-20 | 1,290 |
| 2026-12-21 | 2,540 |
| 2026-12-22 | 6,070 |
| 2026-12-23 (to 17:40) | 12,500 |

## By workflow

| Workflow | Minutes | Share | Jobs | Avg min |
|---|---|---|---|---|
| `ci-router.yml` | 15,070 | 50.6% | 4,581 | 3.3 |
| `office-addins-tests.yml` | 4,090 | 13.7% | 1,041 | 3.9 |
| `ci-standalone-checks.yml` | 4,090 | 13.7% | 2,613 | 1.6 |
| `nightly-health.yml` | 3,990 | 13.4% | 564 | 7.1 |
| `client-tests.yml` | 670 | 2.3% | 336 | 2.0 |
| `mutation-nightly.yml` | 570 | 1.9% | 6 | 95 |
| `pcf-build-prod-nightly.yml` | 480 | 1.6% | 252 | 1.9 |
| `client-lint.yml` | 200 | 0.7% | 156 | 1.3 |
| `scoped-publish-lint.yml` | 140 | 0.5% | 159 | 0.9 |
| `master-ci-alert.yml` | 140 | 0.5% | 54 | 2.6 |
| `publish-bff-artifact.yml` (PR dry run) | 130 | 0.4% | 15 | 8.5 |
| 7 others | 235 | 0.8% | | |

By workflow and trigger: router on PR 10,310; router on push 4,760; standalone on PR 3,210; Office tests on PR 2,620; Office tests on push 1,470; standalone on push 870.

## Largest jobs

| Workflow | Job | Minutes | Runs | Avg min |
|---|---|---|---|---|
| router / Tier 2 | Full Unit Tests / `rest` | 2,300 | 117 | 19.7 |
| router / Tier 2 | Full Unit Tests / `api-seam` | 1,650 | 117 | 14.1 |
| router / Tier 1 | BFF Seam Tests (blocking) | 1,390 | 141 | 9.9 |
| router / Tier 2 | Full Unit Tests / `api-ai-finance-external` | 1,320 | 117 | 11.3 |
| router / Tier 1 | Arch Tests (full suite, blocking) | 1,270 | 141 | 9.0 |
| router / Tier 2 | Full Unit Tests / `api-insights-integration` | 970 | 117 | 8.3 |
| router / Tier 1 | Compose Fidelity Gate (Windows) | 950 | 141 | 6.8 |
| Office tests | Server tests / `rest` | 820 | 114 | 7.2 |
| router / Tier 2 | Full Unit Tests / `office-version-save` | 790 | 117 | 6.7 |
| router / Tier 1 | Eval Gate (Windows) | 760 | 141 | 5.4 |
| router / Tier 2 | Full Unit Tests / `api-office` | 740 | 117 | 6.3 |
| standalone | Release build + BFF publish | 720 | 159 | 4.5 |
| nightly | Flake hunt, 18 legs | 2,490 | | 5.5 to 19.7 |
| router | Classify Diff (includes the 300 s delay on PRs) | 710 | 207 | 3.4 |
| router / Tier 1 | Compile (Debug) | 640 | 141 | 4.6 |
| standalone | Start delay | 590 | 159 | 3.7 |
| standalone | Compose Client Gate | 580 | 159 | 3.6 |
| mutation nightly | Mutate changed security code | 570 | 3 | 190 |
| router / Tier 1 | Tenant Isolation (Windows) | 570 | 141 | 4.0 |
| Office tests | Server tests, four other legs | 2,200 | 114 each | 4.7 to 4.9 |
| nightly | Coverage shards, 7 | 1,465 | 12 each | 11.7 to 25.3 |
| standalone | Agent guard tests (Windows) | 400 | 159 | 2.5 |
| Office tests | Start delay | 350 | 117 | 3.0 |

Groups used in the design: six unit-test shards 7,780; five Office server legs 3,020; sleeping jobs (Classify Diff + two Start delay jobs) 1,650; Windows Tier 1 gates 2,280.

Successful-job durations: unit-test shard median 9.8 min, p90 18.4; Compile 4.6 / 5.5; Arch Tests 9.1 / 11.3; BFF Seam 11.9 / 13.2; Release build 4.7 / 5.6; Office server leg 5.3 / 7.3.

## Concurrency

Job minutes bucketed by the hour the run was created; minutes ÷ 60 is the average number of jobs running in that hour (an approximation: a job belongs to the hour its run started).

| | Minutes in the hour | Average concurrent jobs |
|---|---|---|
| Median active hour (81 of 168 hours had activity) | 204 | 3.4 |
| 75th percentile | 559 | 9.3 |
| 90th percentile | 977 | 16.3 |
| 95th percentile | 1,078 | 18.0 |
| Busiest: 2026-12-23 05:00 UTC | 1,844 | 30.7 |
| Second: 2026-12-23 13:00 UTC | 1,712 | 28.5 |

Average concurrent jobs by hour of day (UTC, mean over the 7 days): 04:00 and 05:00 5.2; **06:00 9.8** (the nightlies start at 06:00); 13:00 5.4; 14:00 to 16:00 about 4; 20:00 5.8; 10:00 1.0; 11:00 0.0.

Queue time on hosted runners (job created to job started, non-skipped jobs): median 7 s, p90 75 s, p99 588 s.

## Run counts

Router on PR: 140 runs on 70 branches (median 1 per branch, most 7); 102 succeeded, 30 cancelled, 5 failed. Router on push: 65. Standalone on PR: 124 (13 cancelled, 11 failed). Office tests: 83 on PR, 31 on push.

## Not measured here (task 002)

1. Per-step time inside the test jobs (restore, build, test), which sizes cut C1.
2. How often a master merge commit has the same tree as the last green PR run, which decides cut C6.
3. The share of PR runs whose diff touches no file under `src/server/**`, `tests/**` or the build props, which decides whether C7 is worth a task.
