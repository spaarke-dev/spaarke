# Volume sizing: M1–M8 measurements and the D-DK-19 decision (tasks 015, 016, 017)

> Status: **in progress** (2026-12-22). Model: `volume-model.md` (task 014). Results here are **DEV, not representative, provisional** (see §1).

## 1. Owner decisions and deviations (recorded 2026-12-22)

| Item | Decision | Source |
|---|---|---|
| Data CLI push (onboarding 002 generator, 015 plants) | Push both branches and open PRs; the owner merges them | Owner in chat, 2026-12-22 |
| 015 gate "onboarding 002 merged" | 015 is built stacked on the unmerged 002 branch (`work/source-shaped-generator`, spaarke-dev/spaarke-data-cli#1), with the owner's OK; it merges after #1 | Owner in chat, 2026-12-22 |
| A7 performance environment | **DEV (`spaarkedev1`), provisional.** This overrides the 016/017 POML constraint "never DEV". All figures are labelled "DEV, not representative". D-DK-19 is recorded as **provisional** and re-checked on a customer-sized environment (onboarding D-ON-09) before go-live | Owner in chat, 2026-12-22 |
| Loads into DEV | OK to load synthetic rows and delete them after measuring. uac-r2 notified before the first write | Owner in chat, 2026-12-22 |
| M4 / M7 subject | The docket build (415) and impact preview (414) do not exist yet. M4 and M7 are measured with a **prototype harness**: real paged reads, the pure `Spaarke.Rules` core and real bulk writes, plus a forced kill and resume. The figure is a floor for the shape, not a measurement of product code | Main session (directional steps) |
| Identity | The harness runs as the signed-in admin through the Dataverse SDK, not as the BFF application user, so per-user limits apply to that user. Noted as a known limit | Main session |
| `IBulkRecordWriter` (onboarding 014) | Not on master on 2026-12-22 (it is on the onboarding branch). The harness uses the SDK bulk messages directly (CreateMultiple), with the onboarding 003 retry pattern | Main session |

### 1.1 uac-r2 conditions for the DEV load (2026-12-22, no objection)

uac-r2 accepted raw SDK writes to `sprk_event`, because a copy table would not measure the real indexes or row sizes. Its conditions:
1. Start no write until uac-r2 sends GATE for DEV BFF build 95. Tell uac-r2 before each later run.
2. Nothing on DEV may turn the creates into BFF work: no webhook or service-endpoint step, and no engine/IP job acting on the rows. Exclude the rows or pause the job, telling uac-r2 first. A BFF-setting pause is uac-r2's to do.
3. Leave `sprk_source` unset (never Engine) and the engine stamps unset, unless the measurement needs them. If it does, expect "unverified holder" warnings and refusal counts.
4. Self-contained: no synthetic row may reference a real record, and no real row may reference a synthetic one. Before cleanup, the count of untagged rows with a tagged parent must be 0. Delete children before parents, by tag only, with counts before and after.
5. The M8 tables are a schema change: create them in the default solution only, with throwaway names, never in SpaarkeMaster, then drop them and confirm they are gone.
6. Touch no security: no field security, sharing, teams, roles or secure flags. The admin user owns the rows.
7. After cleanup, report the final counts to uac-r2: tagged rows 0, throwaway tables gone.

Platform check (read-only, 2026-12-22):
- `sprk_event`, `sprk_ipright` and `sprk_ipfamily` carry only Microsoft platform steps: "ObjectModel Implementation" and the hidden `Microsoft.CDS.DataArchival.Plugins.ArchivePlugin`.
- There are no custom plugin steps, no webhook or service-endpoint steps and no active workflows. The one service endpoint is Microsoft's "Managed Data Lake".
- BFF background jobs (code map of every `IScheduledJob` and queue handler; DEV app settings read 2026-12-22):
  - `RecordRepairPassJob` **would act**: `RecordRepair__Pass__GoLive` = 2026-12-07T06:13Z is set on `spaarke-bff-dev`, and the pass repairs `sprk_event` rows created by a non-product principal after go-live. Avoided by setting `overriddencreatedon` = 2026-12-01 on every synthetic row; the pass scans only `createdon` from go-live onwards (`RecordRepairPassJob.cs` remarks, `:563`). No BFF setting changes.
  - `TodoGenerationService` (Rules 1 and 3, daily at 02:00 UTC) reads open events with due dates. `TodoGeneration:EnableEventSourcedGeneration` is not set on DEV (default false), so it only queries and logs "WOULD create"; it writes no to-dos and sends no notifications.
  - `CoreAncestorStampReconciliationJob` reacts only to rows with a source or regarding link; synthetic events leave every `sprk_regarding*` column null.
  - `MissSweepJob` needs `sprk_source = Engine` and `createdby` = the BFF app, so it does not match. Nothing else selects these tables.

## 2. Results

### 2.1 M1: engine compute (017; local, not DEV)

Measured 2026-12-22 on an AMD Ryzen 9 9950X (16 cores), 61.7 GB RAM, Windows 11, .NET 10.0.16, Release. The machine was shared, so expect about ±15%.
- Harness and raw output: `tests/perf/docketing/Benchmarks/` and its `results/` folder (BenchmarkDotNet reports, `data-profile.md`, `retained-size.md`, the latency and parallel files).
- The benchmark runs the real `Evaluator.Evaluate`, the real bundle reader and `CompiledRuleIndex`, and the 11 golden fact fixtures.

**Real content vs the model.** The real release `2027.Q1-full-draft2` has 1,491 rule versions and 6,427 index entries. Its busiest key has 165 candidates and the mean key 28.3. The model's 5,000 rules, 71,720 instances, 573 max and 65 mean candidates were reached by cloning real rules under new keys; those rows are marked *scaled*.

| Target (volume-model §7) | Result | Verdict |
|---|---|---|
| (a) ≥ 1,000 single-asset evaluations/s per core, busiest key (573 candidates) | One Action, 573 candidates (scaled): about 6,000–7,000/s. Real busiest key (165): 26,000/s. Index lookup path: about 133,000/s | **Pass** for the evaluator. If "asset" means every one of the key's 129 Action types at once, which does not happen, the scaled key gives 285–332/s (fail) |
| (a) as the BFF calls it today | `ActionPlanEvaluator` passes the whole release: 2,782/s at 1,491 rules, **173/s at 5,000 (scaled)**, 25/s at 17,213 (scaled) | **Fail at scale.** Defect filed as #4435: `CompiledRuleIndex.RulesFor` is never used |
| (b) preview compute p95 ≤ 10 ms | Real busiest key 66 µs; 573 candidates 270 µs; production path 0.56 ms (1,491 rules), 7.7 ms (5,000), 89 ms (17,213) | **Pass** up to 5,000 rules; fails beyond until #4435 is fixed |
| (c) compiled index ≤ 200 MB | Retained 10.6 MB (real), 21.2 MB (5,000), 57.6 MB (71,729 entries); about 3 KB per rule | **Pass** |

Other findings:
- **Cold load:** the bundle read takes 0.4–1.2 s but allocates 94–869 MB of transient memory per load. That matters for any host that reloads per chunk.
- **Scaling:** with server GC it scales 13–16× on 32 threads; with workstation GC it stalls at 4–6×. A build host should use server GC.
- **Mostly the rejection path:** the golden fixtures rarely satisfy rule tests (0.18 intents per call on the busiest key), so these figures mostly measure rejection. A hit-heavy mix would be slower.

**For D-DK-19:** compute is not the constraint. A Mid build evaluates 95,000 assets, and even at 173/s on one core that is about 9 minutes; it is seconds on several cores, or once #4435 is fixed. The decision turns on reads (M2) and writes (M3).

### 2.2 M3: write throughput into `sprk_event` (016; DEV, not representative, provisional)

Run r1, 2026-12-22 16:19-16:33 UTC, 53,600 tagged rows in 32 cells. 0 throttles, 0 failed requests. Raw: `tests/perf/docketing/Harness/results/m3-r1-*.csv`.

| Path | Batch x DOP | Rows/s |
|---|---|---|
| CreateMultiple | 100 x 4 / 8 / 16 / 32 | 175 / 267 / 413 / 993 |
| CreateMultiple | 500 x 1 / 2 / 4 / 8 | 59 / 95 / 192 / 333 |
| CreateMultiple | 1,000 x 1 / 2 / 4 | 43 / 125 / 243 |
| ExecuteMultiple | 100 x 16 / 32 | 259 / 125 |
| ExecuteMultiple | 500 x 8; 1,000 x 4 | 156; 69 |
| Single create | 1 x 1 / 8 / 16 / 32 | 8 / 66 / 109 / 238 |

- **Recommendation: CreateMultiple, batch 100, DOP 4 to 16.** It meets the 150 rows/s target from DOP 4.
- **Limits:** each cell is a burst of 3 to 128 s with 1 to 32 requests on the bulk paths, so no sustained rate is proven. 10 larger cells were skipped (4,000-row cell cap). `$batch` and UpsertMultiple were not measured.
- **BFF during the run** (App Insights, `spaarke-bff-dev` calls to Dataverse): 0 429s, 0 timeouts; p95 239 ms before, 128 ms during M3, 187 ms during cleanup (low traffic, 229 to 492 calls per window).
- **Deletes are the slow side:** bulk delete removed the 53,600 rows in 2,019 s, **26.6 rows/s**.

### 2.3 M6: sweep queries (016; DEV, provisional)

Run on r1's rows before cleanup: 53,751 `sprk_event` rows in the table. All open Tasks: 53,620 rows in 7.4 to 9.8 s. Miss sweep: 2,192 rows in 0.3 to 0.4 s. Reminder horizon: 30 days 0.3 s, 90 days (6,524 rows) 0.9 to 1.3 s. All are far inside the 5-minute budget. The planned 100,000 to 500,000 event sizes were not loaded; larger figures are linear extrapolations (`m6-r1-*.csv`).

### 2.4 Load size and auditing (2026-12-22)

- Auditing is on for the org and for `sprk_event`, `sprk_ipright` and `sprk_ipfamily`, with retention -1 (never expires). Every synthetic create and delete leaves a permanent audit row: about 107,000 from r1.
- The full Small load (496,584 rows) is **on hold**: the main session had told uac-r2 "tens of thousands of events" and had not given the owner a row count. At the measured delete rate its cleanup alone would take about 5 hours. A reduced load needs the owner's OK on a stated number.

- **Side effect of r1 on DEV access jobs.** `SecureChildShareReconciliationJob`'s External-team pass lists at most 500 changed rows per table every 2 minutes, oldest change first, with no filter on owner or parent (`ExternalTeamShareSynchronizer.cs:507-537`). r1's rows filled it: it logged the 500-row cap on `sprk_event` 24 times from 16:22 to 17:08 UTC, and its runs peaked at 119.5 s (21 to 30 s before). It listed 0 again from 17:10. The only untagged event modified since 16:15 was changed at 16:17:47, before r1 started, so no real event is known to have waited.
- **What this means for product code:** a docket build that writes many events quickly puts the same backlog in front of real access updates. The host decision does not change that; it needs its own answer before 415.
- **Revised load (waiting for the owner):** 7,500 families and rights, which no covered job reads, plus 2,001 events, plus 11,000 rows in the two throwaway M8 tables. The event backlog is at most about 5 runs (10 minutes).

_To be filled: M2, M8 (016), M4, M5, M7 (017)._

## 3. D-DK-19 proposal

_To be filled._
