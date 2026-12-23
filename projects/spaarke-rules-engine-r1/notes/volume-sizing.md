# Volume sizing: M1–M8 measurements and the D-DK-19 decision (tasks 015, 016, 017)

> Status: **measured 2026-12-22; D-DK-19 decided 2026-12-23: a separate Container Apps Job** (§3). Model: `volume-model.md` (task 014). Results here are **DEV, not representative, provisional** (see §1).

## 1. Owner decisions and deviations (recorded 2026-12-22)

| Item | Decision | Source |
|---|---|---|
| Data CLI push (onboarding 002 generator, 015 plants) | Push both branches and open PRs; the owner merges them | Owner in chat, 2026-12-22 |
| 015 gate "onboarding 002 merged" | 015 is built stacked on the unmerged 002 branch (`work/source-shaped-generator`, spaarke-dev/spaarke-data-cli#1), with the owner's OK; it merges after #1 | Owner in chat, 2026-12-22 |
| A7 performance environment | **DEV (`spaarkedev1`), provisional.** This overrides the 016/017 POML constraint "never DEV". All figures are labelled "DEV, not representative". The figures are re-checked on a customer-sized environment (onboarding D-ON-09) before go-live | Owner in chat, 2026-12-22 |
| Loads into DEV | OK to load synthetic rows and delete them after measuring. uac-r2 notified before the first write | Owner in chat, 2026-12-22 |
| M4 / M7 subject | The docket build (415) and impact preview (414) do not exist yet. M4 and M7 are measured with a **prototype harness**: real paged reads, the pure `Spaarke.Rules` core and real bulk writes, plus a forced kill and resume. The figure is a floor for the shape, not a measurement of product code | Main session (directional steps) |
| D-DK-19 host | **A separate job, outside the BFF** (§3). The owner's concern: a large run must not slow daily use | Owner in chat, 2026-12-23 |
| Identity | The harness runs as an interactive operator account through the Dataverse SDK, not as the BFF application user, so per-user limits apply to that user. Noted as a known limit | Main session |
| `IBulkRecordWriter` (onboarding 014) | Not on master on 2026-12-22 (it is on the onboarding branch). The harness uses the SDK bulk messages directly (CreateMultiple), with the onboarding 003 retry pattern | Main session |

### 1.1 uac-r2 conditions for the DEV load (2026-12-22, no objection)

uac-r2 accepted raw SDK writes to `sprk_event`, because a copy table would not measure the real indexes or row sizes. Its conditions:
1. Start no write until uac-r2 sends GATE for DEV BFF build 95. Tell uac-r2 before each later run.
2. Nothing on DEV may turn the creates into BFF work: no webhook or service-endpoint step, and no engine/IP job acting on the rows. Exclude the rows or pause the job, telling uac-r2 first. A BFF-setting pause is uac-r2's to do.
3. Leave `sprk_source` unset (never Engine) and the engine stamps unset, unless the measurement needs them. If it does, expect "unverified holder" warnings and refusal counts.
4. Self-contained: no synthetic row may reference a real record, and no real row may reference a synthetic one. Before cleanup, the count of untagged rows with a tagged parent must be 0. Delete children before parents, by tag only, with counts before and after.
5. The M8 tables are a schema change: create them in the default solution only, with throwaway names, never in SpaarkeMaster, then drop them and confirm they are gone.
6. Touch no security: no field security, sharing, teams, roles or secure flags. The operator account owns the rows.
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
| (a) after #4435 (piece 414a, 2026-12-23) | The hosts pass `CompiledRuleIndex.RulesForAction`: **24,849/s at 5,000 (scaled)**, 86,447/s at 1,491, 6,966/s at 17,213 (scaled). The same run with every rule: 338/s, 3,582/s and 36/s (the PC was shared, so compare within the run) | **Pass** |
| (b) preview compute p95 ≤ 10 ms | Real busiest key 66 µs; 573 candidates 270 µs; production path 0.56 ms (1,491 rules), 7.7 ms (5,000), 89 ms (17,213) | **Pass** up to 5,000 rules; failed beyond until #4435 was fixed. After: p95 0.10 ms (5,000) and 0.27 ms (17,213) |
| (c) compiled index ≤ 200 MB | Retained 10.6 MB (real), 21.2 MB (5,000), 57.6 MB (71,729 entries); about 3 KB per rule | **Pass** |

Other findings:
- **Cold load:** the bundle read takes 0.4–1.2 s but allocates 94–869 MB of transient memory per load. That matters for any host that reloads per chunk.
- **Scaling:** with server GC it scales 13–16× on 32 threads; with workstation GC it stalls at 4–6×. A build host should use server GC.
- **Mostly the rejection path:** the golden fixtures rarely satisfy rule tests (0.18 intents per call on the busiest key), so these figures mostly measure rejection. A hit-heavy mix would be slower.

**For D-DK-19:** compute is not the constraint. A Mid Base build makes about 1.38 million Action evaluations: about 2.2 hours on one core at today's 173/s (5,000 rules), and under 4 minutes at the 6,000/s measured with only the candidate rules passed. So #4435 has to be fixed first. The decision turns on reads (M2) and writes (M3).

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
- **Second load (run v1), owner's OK in chat 2026-12-22 on "about 20,500 rows" and "about 19,000 permanent audit entries":** 7,500 families and rights, 2,001 events, and 11,000 rows in the two throwaway M8 tables. A 50-row pilot (run p1, deleted before the load) went first: after 18 minutes, and at least one run of every daytime job, no pilot row had been modified, shared or re-owned, no `sprk_userentityassociation` row had been created and no queue handler had run. Checked with a control id that does appear in the same telemetry.

- **Effect of run v1 on DEV:** the External-team pass reached its 500-row cap on 4 runs (20:06 to 20:12 UTC), wrote nothing and listed 0 again from 20:16, so the backlog lasted about 8 minutes. BFF calls to Dataverse had no 429s. Their p95 was 107 to 153 ms before, 110 ms during M4, and **430 ms from 20:15 to 20:30** (58 calls), while M8 was bulk-deleting rows and dropping its tables. The cause was not isolated, and it fell back to 139 ms from 20:30. Schema changes and bulk deletes on a live environment may be felt by users; keep them out of working hours.

### 2.5 M2: portfolio read (016; DEV, provisional)

5,000 rights, page 500, three repeats. The table is small and warm, so these are upper bounds.

| Parallel reads | Rows/s |
|---|---|
| 1 | 1,904 to 2,629 |
| 2 | 3,487 to 4,819 |
| 4 | 6,573 to 8,835 |
| 8 | 8,691 to 14,926 |
| 16 | 13,417 to 21,868 |

Target 3,000 rows/s: **pass from 2 parallel reads**, fail on one. The stretch target of 6,000 passes from 4. Only the rights were read; no Action rows were loaded.

### 2.6 M4: docket build prototype with kill and resume (017; prototype, DEV, provisional)

400 rights in 8 chunks of 50, 2,000 events, CreateMultiple 100 per request, DOP 4, one chunk at a time.

- **Speed:** the resume run wrote 900 rows at 115 rows/s in the write phase and **102 rows/s end to end**. Reading and evaluating took under 1 s of 8.8 s; writing is the cost.
- **Kill and resume:** the process was killed in chunk 4; 100 of that chunk's 250 rows had reached Dataverse. The resume redid that one chunk, skipped those 100 rows and finished. `m4-verify` then found 2,000 of 2,000 rows, 0 missing, 0 extra and 1 chunk redone (its console output was not kept). **Pass.** Duplicates cannot occur in this design, because row ids come from the right and the intent; the product needs the same property.
- **Extrapolated** at 102 rows/s, open Tasks only: Small (24,052) about 4 minutes against 1 h; Mid Base (221,250) about 36 minutes and Mid Stress (442,500) about 1.2 h against 8 h. A real build also writes diff rows and run records, which are not included. **Neither profile was run in full**, and the run lasted seconds, so throttling over an hour is untested.

### 2.7 M5: interference (017; prototype, DEV, provisional)

One update and one retrieve, 5 per second for 40 s, alone and then alongside M4.

| Call | p95 alone | p95, whole run with M4 | p95 inside M4's 19 s of work |
|---|---|---|---|
| Update | 176.9 ms | 176.3 ms | 144.8 ms (94 calls) |
| Retrieve | 128.4 ms | 130.9 ms | 86.6 ms (94 calls) |

No 429s. Within the +10% limit, but this is weak evidence: the overlap was 19 s, and both sides ran as an interactive operator account rather than the BFF's application user, whose limits are its own.

### 2.8 M7: impact preview prototype (017; prototype, DEV, provisional)

Two runs, "all US patent rules" changed in two ways (every rule shifted by a day; every rule disabled). No Dataverse writes.

| Run | Sample | Evaluate and compare | Read | Extrapolated to Mid (95,000 rights) |
|---|---|---|---|---|
| DEV, `m7-v1` | 5,000 rights, **all trademarks**: the first 5,000 of the Small profile | 16.2 s | 3.0 s | 6.1 min |
| Offline, `m7-dry-eval-mixed` | 5,000 rights spread evenly over trademarks, patents and designs | 4.9 s | none (in memory) | 1.6 min of compute |

- The DEV sample held no patents, so its 2.8% affected share is not a finding. The offline run covers the modelled mix with a 100% US share: **35% of rights affected** (1,749 of 5,000).
- The two times differ through sample, chunk size and machine load, so read the result as **a few minutes for Mid, excluding result rows, against 15**.
- **Not included:** the per-right result rows that uac-r2 requires for task 414. At 35% affected, Mid writes about 33,000 rows, or about 5 minutes at M4's 115 rows/s, which fits. In the worst case (all 95,000) it is about 14 minutes, which could miss the target. M3 reached 267 rows/s at 100 x 8, but only in one 4-second burst; a sustained rate is unproven.

### 2.9 M8: table type for the delivery log and staging rows (016; DEV, provisional)

**Only the Standard type was measured.** DEV answered the elastic create request with success but made a Standard table, twice, the second time with Microsoft's documented request order. The cause is unknown. So the 5,000-row run compared two Standard tables, and the harness now stops when the type is wrong.

| Standard table, auditing off | Rows/s |
|---|---|
| CreateMultiple, 1,000 x 8, 5,000 rows (two runs) | 342 and 399 (target 150: **pass**) |
| Bulk delete, 5,000 rows (two runs) | 13.7 and 15.0 |

- **Removal is the problem.** At about 14 rows/s, clearing a Mid Stress build's 1,106,250 staging rows would take about 22 hours. The rate comes from small, single jobs, so treat it as an order of magnitude.
- **Reminder delivery log: Standard**, by owner ruling on 2026-12-22 (`task-306-reminder-table.md`). The write rate measured here supports it.
- **Import staging table: still open.** The ruling does not cover it. An elastic table's rows can expire on their own (`ttlinseconds`), which would avoid the removal problem, but that is unmeasured. If staging is Standard, plan a removal method other than one bulk delete job.
- **Harness defects found and fixed.** An independent review found four more after the runs: cleanup had no row-count confirmation and accepted mistyped options, tags differing only in case overlapped, a sweep stopped by throttling was reported as within budget, and the M5 comparison misread its baseline file. None changed a figure here: there was no throttling, and the M5 figures were read from the raw files.
- **The first of them:** a plain metadata read returned a stale 404 after the create, so the first attempt reported a table as "verified gone" while it was still on DEV. It was removed at 20:10 UTC. Metadata checks now use strongly consistent reads.


## 3. D-DK-19 decision (owner, 2026-12-23)

**Decision: docket build and impact preview run in a separate Container Apps Job, outside the BFF.** The BFF starts a run and shows its results. It is the rules engine's **own job**, not an extension of the onboarding project's import job (owner, 2026-12-23, after the onboarding session advised against extending: that job exists only during a migration, is started by an operator for an import batch, and can write records). Plan, in review: `rules-job-replan.md`.

**This replaces the first proposal** (2026-12-22), which kept both in the BFF as chunked ADR-004 jobs. On the prototype figures it would probably meet the time targets, but it had not looked at the customer server size. The owner asked whether users would notice a large run. They probably would:

| Finding | Source |
|---|---|
| A new customer's BFF defaults to one **S1** instance (1 core, 1.75 GB). `customer.bicep` sets no autoscale. The prototype ran on a 16-core workstation, so its CPU figures do not carry over | `infrastructure/bicep/customer.bicep` (`appServiceSku`); size from the App Service S1 tier |
| Loading the rules allocates 94 to 869 MB of transient memory | §2.1 |
| The main job queue runs 5 jobs at a time by default, so chunks would compete with other background work | `ServiceBusOptions.MaxConcurrentCalls` |
| Dataverse limits apply per user, so a job on the BFF's identity shares the BFF's allowance | design §8.4 |

BFF CPU and memory under this load were **not measured**. The decision rests on the server size and the figures above, not on an observed slowdown. Design §15.1 Step 5 expected a measured breach before choosing a separate host; the owner chose it without one.

**ADR-052 signals.** For a separate host: bursty, heavy work (F2) and isolation from interactive traffic (F4). Against it: the work needs BFF domain code (B2), and a host is one more thing to deploy per customer stamp. The owner accepted that cost. Durable Task is not needed: a run is one checkpointed job, as onboarding decided for the import. The job must not reference `Sprk.Bff.Api`; it uses `Spaarke.Rules` and the bulk write entry in `Spaarke.Dataverse`.

**What a separate job does not fix**
- It still writes to the customer's live Dataverse. Writes need a rate limit, and large ones belong outside working hours.
- **The access-job backlog (#4471) must be solved before task 415.** The External-team pass takes 500 changed events every 2 minutes, so a Mid Base build would keep it busy for about **15 hours** (221,250 / 500 x 2 min) while real access changes wait.

**Conditions**
1. **#4435 is fixed first,** so evaluation uses the rule index.
2. The build **calculates and reviews in staging**, outside Dataverse, and writes only the approved Tasks.
3. A stopped run resumes and creates no duplicates, as the prototype did (§2.6).
4. **Re-measured on a customer-sized environment** (onboarding D-ON-09) before go-live: a full Mid build and preview from the job, with M5 alongside and the preview writing its result rows. Targets: Mid build ≤ 8 h, Mid preview ≤ 15 min, interactive p95 up by no more than 10%, no 429s for users.

**Staging in a second Dataverse environment** (owner's question). Microsoft's environment copy replaces the whole target and cannot target a production environment, although a sandbox can be promoted to production afterwards ([copy an environment](https://learn.microsoft.com/en-us/power-platform/admin/copy-environment)). So it can serve a customer who is not live yet, or a rehearsal. It cannot add records to a live customer; moving them one by one means the same writes to live.

**Still open**
- The job's identity for this work, with security sign-off (D-DK-22, ADR-028). Onboarding's migration role is meant to be removable after cutover, but impact previews continue after it.
- Which BFF code, such as record ownership, must move to shared libraries.
- Where impact preview stores its per-right result rows (owner and uac-r2). Task 414 stays blocked on this.
- Tasks 414, 415 and 416 are written for the BFF and must be re-planned before they start.
