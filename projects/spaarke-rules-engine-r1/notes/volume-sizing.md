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

_To be filled: M2, M3, M6, M8 (016), M4, M5, M7 (017)._

## 3. D-DK-19 proposal

_To be filled._
