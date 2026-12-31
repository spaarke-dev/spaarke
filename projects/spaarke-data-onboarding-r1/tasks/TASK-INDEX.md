# Task Index — spaarke-data-onboarding-r1

> Generated 2026-12-07 by project-pipeline Step 3 (task-create). Status cells carry a bracketed ASCII token (task-create Step 5). After any status write run `pwsh scripts/check-task-status-drift.ps1`.
> Spec: `../spec.md` · Plan: `../plan.md` · Project manual: `../CLAUDE.md`

## Tasks

| ID | Title | Phase | Status | Dependencies | Parallel | Tier / effort | Rigor | Gate |
|----|-------|-------|--------|--------------|----------|---------------|-------|------|
| 001 | Research Dataverse throughput expectations and draft Microsoft request | 0 | ✅ [done] | none | Group A | sonnet / high | STANDARD | startable |
| 002 | Source-shaped synthetic generator in SPAARKE-DATA-CLI | 0 | 🔄 [wip] | none | Group A | sonnet / high | FULL | built + committed locally on work/source-shaped-generator (Data CLI worktree); push/PR pending owner OK |
| 003 | Throughput spike harness (bulk messages, DOP, keys) | 0 | 🔄 [wip] | none | Group A | sonnet / xhigh | FULL | harness + scripts built, build 0 warnings, selftest 22/22, dry runs clean; DEV table create, load and delete each pending owner OK (commands in notes/003-throughput-spike.md §4) |
| 004 | Measure Phase 0 and decide defaults | 0 | 🔲 [open] | 001, 002, 003 | serial | opus / high | STANDARD | owner OK: customer-sized env (D-ON-09) |
| 010 | WP-7 amendment and invariant registry contract | 1 | ✅ [done] | none | serial (.claude/) | opus / high | STANDARD | agreed 2026-12-10: write-path owners plus the owner ("all recommended"); ADR-002 WP-1/WP-3/WP-7 amended |
| 011 | Schema: `sprk_importbatch` and `sprk_processingjob` additions | 1 | ✅ [done] | none | Group A | sonnet / high | STANDARD | Done 2026-12-08. Applied on DEV with D-ON-23 (3 live runs, then the entity set fix); `-VerifyOnly` passes. The 9 lookups are audited (owner OK). SpaarkeMaster components come from the DEV export (8ed25693fa, D-242), with `prvAppendTosprk_importbatch` granted. Record: `notes/011-batch-schema.md` |
| 012 | Schema: landing columns, alternate keys, choice values, labels | 1 | 🔄 [wip] | 011 | Group B | sonnet / high | STANDARD | script, Pester and docs done; Q-O5 decided 2026-12-10: sprk_externalidentifier dropped (remove from script and tests); live apply after 011. D-ON-23 amendment (`-IncludeDontMonitorFlag`, 10 tables; memo out per ontology-r1 2026-12-08; Writer, Stamp and Reader profiles; `sprk_budgetrevision` branch pending ontology owner) ships in 041's PR; owner OK per table |
| 013 | Bulk-message primitives on `IGenericEntityService` | 1 | ✅ [done] | none | Group A | opus / high | FULL | startable |
| 014 | `IBulkRecordWriter` with ledger and resume | 1 | ✅ [done] | 013 | Group B | opus / high | FULL | rev. 4 rework done (keyed read, Create/Update builders, owner seam, send guard, census green); publish delta +57 KB |
| 015 | Invariant registry and extraction with parity tests | 1 | 🔄 [wip] | 010, 014 | Group C | opus / high | FULL | step 1 done: contract types merged to master in PR 4078 (338384f220; also here at 328c1c2bd9 and the review-fix commit). Steps 2+ (moving BFF checks) unblocked: task 010 agreed 2026-12-10 |
| 016 | `MigrationGuard`, consumer checks and ArchTest | 1 | 🔄 [wip] | 011 | Group C | opus / high | FULL | startable after 011; D-ON-23: Baselining suppressed, Signals readers guarded by 041 (016 does not edit `Services/Signals`), post-release To Do generators escalated; 2026-12-15 parts A-C done (E-2..E-5 and Q-O5 applied); the only remaining reason it is not done: E-1, the Signals/rules subsystem test, waits for task 041 and PR #4263 (notes/016-migration-guard.md) |
| 017 | `Sprk.Onboarding.Job` skeleton and CI workflow | 1 | 🔄 [wip] | none | Group A | sonnet / high | FULL | code, tests, ArchTest, Dockerfile, workflow done; image build, in-image noop run and Trivy not run (no Docker here) - first CI run covers them. D-ON-23 amendment (conditional adopt on run id + batch id, no person args, rollback-role lock) after 036b round 2 and 042 |
| 018 | Bicep: onboarding job, identity and staging modules | 1 | 🔄 [wip] | 017 | Group B | sonnet / high | STANDARD | modules and customer.bicep wiring done offline; what-ifs need owner OK (notes/018) |
| 019 | `IStagingStore` and Blob implementation | 1 | ✅ [done] | 017 | Group B | sonnet / high | FULL | code, 180 tests on Azurite + in-memory, workflow Azurite step; first CI run pending (notes/019) |
| 020 | SQL staging store and Azure SQL Bicep module | 1 | 🔲 [open] | 018, 019 | Group C | sonnet / high | FULL | owner approves Azure SQL resource type (D-ON-06) |
| 021 | Migration identity, application user and role scripts | 1 | 🔄 [wip] | 011, 012 | Group C | opus / high | FULL | Built + tested under uac-r2 rulings; pending owner OK: live role/user apply (task 022), notes/021-migration-identity-notes.md |
| 022 | Deploy Phase 1 to DEV | 1 | 🔲 [open] | 012, 016, 018, 021 | serial | sonnet / high | STANDARD | owner OK per live change; BFF via uac-r2 gate |
| 030 | Registries and table descriptors | 2 | ✅ [done] | 012, 017, 040 | Group C | opus / high | FULL | done 2026-12-25 (b1b6b7a8db) (D-ON-23: descriptor `triggerPolicy` block) |
| 031 | Source adapters and canonical import format | 2 | ✅ [done] | 017, 030, 036 | Group D | sonnet / high | FULL | done 2026-12-26 (PR #4726, 2b99622153) |
| 032 | Mapping definition schema, versioning and transforms | 2 | ✅ [done] | 030 | Group D | opus / high | FULL | done 2026-12-26 (a542bde940, 53387160e3; PR #4695) |
| 033 | Code-list translation and load order | 2 | ✅ [done] | 032 | Group E | sonnet / high | FULL | done 2026-12-26 (PR #4731, 5c90ea8bb1) |
| 034 | Validation stage and report | 2 | ✅ [done] | 015, 019, 033, 040, 048 | Group F | sonnet / xhigh | FULL | Done 2026-12-30 in ten slices, last PR #4988 (b0f80ce5bb); uac-r2 agreed to each (D-ON-23: expands and validates the policy request, hash in the report) |
| 035 | Users and owners mapping | 2 | ✅ [done] | 032 | Group E | sonnet / high | FULL | part 1 merged 2026-12-27 (PR #4750, f69fa8b7e8); part 2, the fallback team, merged 2026-12-28 (PR #4809, 32ccf61ab0); its three DEV columns go with the live step of 049, after 042 (owner's go) |
| 036 | Batch state machine and approval endpoint | 2 | ✅ [done] | 011, 040 | Group C | opus / high | FULL | Done 2026-12-09 in three parts (notes/036-split-and-rulings.md): 036a platform, 036b state model + round 2, 036c approve route (notes/task-036c-approve.md). Two adversarial passes, ebilling-r1 OK, uac-r2 APPROVED (conditions met; K-c pinned in 042/045). Owner open: who creates batches (f); approver role on DEV + export (Read on importbatch/storedfile/processingjob; no Write on importbatch/processingjob, no Create on decisionrecord). |
| 037 | Load stage | 2 | 🔲 [open] | 014, 034, 036, 044, 049 | Group G | sonnet / xhigh | FULL | startable after deps (D-ON-23: policy hash check, policy to the writer, flagged count) |
| 038 | Lineage store and Correction batches | 2 | 🔲 [open] | 037 | Group H | opus / high | FULL | startable after 037 |
| 039 | Deploy Phase 2 to DEV and integration tests | 2 | 🔲 [open] | 002, 022, 031, 035, 038 | serial | sonnet / high | STANDARD | owner OK per live change |
| 040 | `ImportTriggerPolicy` shared contract: RowFacts, LiveDecision, validator, presets, hash | 2 | ✅ [done] | none | Group M | opus / high | FULL | done 2026-12-09 (7643e51dd4); signatures + gate sent to rules-engine-r1; notes/040-trigger-policy.md |
| 041 | Signals baseline mode, Baselined resolution, batch and Don't Monitor guard terms | 4 | 🔲 [open] | 012, 040 | Group N | opus / high | FULL | after 012's Don't Monitor section (same PR); built on our branch, ontology-r1 reviews `Services/Signals/**`; Baselined option value and `sprk_dontmonitor` checked read-only on DEV at execution; "not flagged" never inside `notExists`; fail-closed probe (Reader profile on every evaluating identity); live acceptance check on DEV pending owner OK (release blocker) |
| 042 | BFF stage-start route: person committed, stage run created, job started with the batch id only | 2 | ✅ [done] | 036, 048 | Group O (after 048, 043) | opus / high | FULL | done 2026-12-31 (#5007, #5034, #5049, #5077); criteria on load in 037, on rollback in 062; first live start waits for 049 and 047 (owner go) |
| 043 | Don't Monitor server-only lock and the "Monitoring administrators" team | 4 | 🔲 [open] | 012, 036 | Group O | opus / high | FULL | after 012's Don't Monitor section; uac-r2 review; team creation per environment owner OK; owner sets membership; tell ebilling, intake, comms projects before the column lands |
| 044 | Bulk writer's Create-only Don't Monitor stamp, flagged count and one Decision Record per batch | 2 | 🔲 [open] | 012, 014, 021, 036, 040 | Group P | opus / high | FULL | after deps; uac-r2 reviews the Create-only stamp |
| 045 | Batch baseline pass: queued handler, policy hash check, N baselined / M will raise | 4 | 🔲 [open] | 036, 040, 041 | Group Q | opus / high | FULL | after 041 and 036 round 2 |
| 046 | Don't Monitor set/clear route: Write as the user, Monitoring administrators, reason, Decision Record, baseline on clear | 4 | 🔲 [open] | 036, 041, 043 | Group R | opus / high | FULL | after 041 and 043; uac-r2 gate before merge (route census, DR lineage rows); two adversarial passes; owns the two DR budget lookups (ontology owner approves the live apply; schema → roles → BFF); live deploy via the uac-r2 BFF gate |
| 047 | Bicep: custom "onboarding job start" role on the one job, assigned to the BFF identity | 2 | 🔄 [wip] | 018 | Group O | opus / high | FULL | code and tests done 2026-12-25 (09470d4a0c; uac-r2 AGREE); what-if and deploy each need the owner's go |
| 048 | BFF batch create and trigger-policy request routes | 2 | ✅ [done] | 036, 040 | Group O | opus / high | FULL | Done 2026-12-09 (0393f05620..3aa55ff0b8): two Opus adversarial passes; uac-r2 gate ACCEPTED F1(A) (`sprk_triggerpolicyrequestedby`, four-eyes bars the request author). Owner open: DEV schema run + SpaarkeMaster export before any deploy of this BFF; K3 role fix owned by uac-r2. notes/048-batch-create.md |
| 049 | Secure the import batch's status and approval columns | 2 | 🔄 [wip] | 011, 021, 036, 048 | Group O | opus / high | FULL | code and tests done 2026-12-25 (ba08adff0c; uac-r2 AGREE); live step after 042 and 031 are on DEV, with the owner's go |
| 050 | Crosswalk model and coverage | 3 | 🔲 [open] | 032 | Group E | opus / high | FULL | startable after 032 |
| 051 | Crosswalk profiling | 3 | 🔲 [open] | 031, 050 | Group F | sonnet / high | FULL | startable after deps |
| 052 | Crosswalk deterministic suggestions | 3 | 🔲 [open] | 051 | Group G | opus / high | FULL | startable after 051 |
| 053 | Crosswalk AI suggestions (opt-in) | 3 | 🔲 [open] | 052 | Group H | opus / high | FULL | startable after 052 |
| 054 | Crosswalk sign-off endpoint and coverage gate | 3 | 🔲 [open] | 034, 036, 050 | Group G | opus / high | FULL | startable after deps |
| 055 | Legacy label on migrated events (form and grid) | 3 | 🔲 [open] | 012, 050 | Group G | sonnet / high | STANDARD | startable after deps |
| 056 | Crosswalk templates, corrections and rules-engine handover | 3 | 🔲 [open] | 038, 052, 054 | Group I | sonnet / xhigh | FULL | startable after deps |
| 057 | Crosswalk known-answer test | 3 | 🔲 [open] | 002, 052, 054, 055, 056 | Group J | sonnet / high | STANDARD | startable after deps |
| 060 | Batch kinds and delta by etag | 4 | 🔲 [open] | 038 | Group I | sonnet / xhigh | FULL | startable after 038; re-scope at Step 0: kind now set at batch create (048), not `--kind` (D-ON-23 note in the POML) |
| 061 | Verify stage with check-only reconcile | 4 | 🔲 [open] | 016, 037 | Group H | opus / high | FULL | startable after deps |
| 062 | Release and rollback | 4 | 🔲 [open] | 036, 038, 041, 042, 044, 045 | Group I | opus / high | FULL | startable after deps; D-ON-23: release via Baselining + confirm, server-side rollback with four-eyes, window-only rollback role (operator-assigned, never an agent), foreign children reported never deleted; uac-r2 gate; split at Step 0.5 (about 3 parts) |
| 063 | Batch signals and contract test | 4 | ✅ [done] | 036 | Group F | sonnet / high | FULL | Done 2026-12-21: code and tests (merged ce159bc7db); Bicep 780f96b12d (queue + two queue-scope Data Senders; flag false unchanged; Opus review clean, K-limits in notes/063-batch-signals.md). What-if on the first opting-in stamp. |
| 064 | Retention lifecycle and SQL repository access | 4 | 🔲 [open] | 018, 020 | Group J | sonnet / high | STANDARD | startable after deps |
| 065 | Deploy Phase 4 to DEV | 4 | 🔲 [open] | 039, 054, 060, 061, 062, 063, 064 | serial | sonnet / high | STANDARD | owner OK per live change; BFF via uac-r2 gate |
| 066 | Measured rehearsal cutover (M-ON-1 to M-ON-12) | 4 | 🔲 [open] | 057, 065 | serial | opus / high | STANDARD | owner OK: customer-sized env |
| 070 | IP table descriptors and invariants | 5 | 🔲 [open] | 015, 030, 040 | Group K | sonnet / high | FULL | **blocked**: ip-module schema stable; ip-module DEF-24 (#4043) write path for the migration load (numbering, historic closes, migration identity); D-ON-23: `sprk_ipright` declares the IP trigger-policy facts |
| 071 | IP docket and docket-build contract test | 5 | 🔲 [open] | 056, 063, 070 | serial | sonnet / high | STANDARD | **blocked**: rules engine consumer exists |
| 072 | Mid synthetic IP portfolio load | 5 | 🔲 [open] | 066, 071 | serial | sonnet / high | STANDARD | owner OK per live load |
| 080 | Operator runbook, scripts and batch views | 6 | 🔲 [open] | 042, 046, 048, 065 | Group K | sonnet / high | STANDARD | startable after deps; D-ON-23: stages start only via 042's route; presets, Baselining confirm and four-eyes in the runbook |
| 081 | Second-person runbook rehearsal | 6 | 🔲 [open] | 066, 080 | serial | sonnet / medium | MINIMAL | needs a second person (owner) |
| 082 | Source and crosswalk templates for named systems | 6 | 🔲 [open] | 031, 056 | serial | sonnet / high | FULL | **blocked**: D-ON-04 source systems named |
| 083 | Onboarding architecture and data-model docs | 6 | 🔲 [open] | 066 | Group L | sonnet / high | MINIMAL | startable after 066 |
| 090 | Project wrap-up | wrap-up | 🔲 [open] | all | serial | opus / high | STANDARD | all tasks done |

**Total**: 59 tasks (Phase 0: 4 · Phase 1: 13 · Phase 2: 15 · Phase 3: 8 · Phase 4: 11 · Phase 5: 3 · Phase 6: 4 · wrap-up: 1). Tasks 040–048 were added 2026-12-08 for owner decision D-ON-23; what changed in each task and why: `../notes/d-on-23-task-changes.md`.

## Critical path

011 → 012 → 021 → 022 · 013 → 014 → 015 → 034 → 037 → 038 → 056 → 057 → 065 → 066 → 090.
The crosswalk (050 → 051 → 052 → 054 → 056 → 057) runs in parallel with the load path and joins it at 065.

## High-risk items

- **015** (T1 extraction): was sequenced after `field-mapping-server-write-path-r1`'s `RecordCreationService` work; that landed (8489a2081b, PR #3912) and is merged into this branch (2026-12-08). Field-mapping's remaining work is close-out only. Reconcile-only fallback unchanged.
- **013** (interface change): every `IGenericEntityService` fake and implementer must compile; open PRs #3874 and #3873 touch `DataverseServiceClientImpl.cs`, so rebase first.
- **052 / 054 / 057** (crosswalk accuracy): the owner-flagged hardest problem; the known-answer test is the gate.
- **062** (rollback): permanent delete, so synthetic dev batches only.
- **041** (Signals guard terms): changes shared Signals readers and the compiler; golden files and `--filter "FullyQualifiedName~Signals"` in the same PR; the Don't Monitor schema (012 amendment) ships in the same PR as its reader.
- **042 / 046** (person-bearing admin routes): two adversarial passes each (auth); uac-r2 reviews before merge.
- **004 / 066** (throughput): targets are conditional on these measurements.

## Parallel Execution Plan

```
Wave 1 (parallel, 6 agents): 001, 002, 003, 011, 013, 017        — goal-eligible: NO (research + live schema scripts + design judgment)
         + main session in parallel: 010 (touches .claude/ — main-session-only)
Wave 2 (parallel, 4 agents): 012, 014, 018, 019                  — goal-eligible: NO (new abstractions; Bicep deploy surface)
         + serial: 004 once 001–003 are done (live, owner OK)
Wave 3 (parallel, up to 6): 015*, 016, 020*, 021, 030, 036       — goal-eligible: NO (auth/identity, cross-cutting consumers)
         * gated: 015 on 010 + 014 (field-mapping gate cleared 2026-12-08, 8489a2081b); 020 on Azure SQL approval
Wave 4: serial 022 (deploy) · parallel 031, 032                   — goal-eligible: NO (deploy; 2-task wave)
Wave 5 (parallel, 3 agents): 033, 035, 050                       — goal-eligible: NO (050 is design judgment)
Wave 6 (parallel, 3 agents): 034, 051, 063                       — goal-eligible: NO (ADR-004 contract judgment in 063)
Wave 7 (parallel, 4 agents): 037, 052, 054, 055                  — goal-eligible: NO (auth endpoint in 054; Dataverse form change in 055)
Wave 8 (parallel, 3 agents): 038, 053, 061                       — goal-eligible: NO (AI governance in 053; reconcile semantics in 061)
Wave 9: serial 039 (deploy + live integration) · parallel 056, 060, 062   — goal-eligible: NO (deploy; irreversible delete in 062)
Wave 10 (parallel, 2 agents): 057, 064                           — goal-eligible: NO (2-task wave)
Wave 11: serial 065 (deploy) → serial 066 (live measurement)     — goal-eligible: NO (deploy + live)
Wave 12 (parallel, 2 agents): 070*, 080 · then 083 (Group L)      — goal-eligible: NO (2-task wave; 070 externally gated)
Wave 13: serial 071*, 072, 081, 082*                              — goal-eligible: NO (external gates, human rehearsal)
Wave 14: serial 090 (wrap-up)                                    — goal-eligible: NO (project close)
```

Note on Wave 2: 030 waits for Wave 3 because 019 and 030 both register services in the job's DI module (file-overlap demotion).

D-ON-23 additions (2026-12-08), slotted into the waves above:

```
040 (Group M)            — no deps; run now, before 030 and 036c (both read its hash)
036b round 2, then 036c  — 036c needs 040
041 + 012 amendment (N)  — one PR; after 040; serial (shared Signals readers)
048, 043, 047 (Group O)  — parallel once 036 is done (047 needs only 018)
042 (Group O, second)    — after 048 and 043 (shares admin endpoints with 048, `ParentLineage.cs` with 043)
017 amendment            — after 036b round 2 and 042
044 (Group P)            — after 014, 021, 036, 040, 012 amendment; before 037
045 (Group Q)            — after 041
046 (Group R)            — after 041 and 043
062                      — now also after 041, 042, 044, 045
080                      — now also after 042, 046, 048
```

## Parallel Execution Groups

Tasks in the same group can run simultaneously once prerequisites are met.

| Group | Tasks | Prerequisite | Files Touched | Safe to Parallelize |
|-------|-------|--------------|---------------|---------------------|
| A | 001, 002, 003, 011, 013, 017 | none | notes / other repo / spike folder / schema script / `Spaarke.Dataverse` entity service / new job project | ✅ Yes |
| B | 012, 014, 018, 019 | 011 / 013 / 017 | landing schema script / writer folder / Bicep modules / job `Staging/` | ✅ Yes |
| C | 015, 016, 020, 021, 030, 036 | 010+014 / 011 / 018+019 / 012 / 017 / 011 | `Spaarke.Dataverse/Invariants` + write-path owners / `MigrationGuard` + consumers / job `Staging/Sql` + SQL Bicep / identity scripts / job `Registry/` / `Spaarke.Dataverse/Onboarding` batch model + `Api/Admin` onboarding group | ✅ Yes (each registers in its own module extension) |
| D | 031, 032 | 030 | job `Sources/` / job `Mapping/` | ✅ Yes |
| E | 033, 035, 050 | 032 | `Mapping/CodeLists` + `LoadOrder` / `Mapping/Users` / `Mapping/Crosswalk` + crosswalk schema file | ✅ Yes |
| F | 034, 051, 063 | 033+015+019 / 050+031 / 036 | `Stages/Validate` / `Crosswalk/Profiling` / signal contract | ✅ Yes |
| G | 037, 052, 054, 055 | 034+036 / 051 / 034+036+050 / 012+050 | `Stages/Load` / `Crosswalk/Suggestions` / admin crosswalk endpoint + validation gate hook / Dataverse form and view | ✅ Yes |
| H | 038, 053, 061 | 037 / 052 / 016+037 | `Lineage/` / `Crosswalk/Ai` / `Stages/Verify` + reconcile check-only flag | ✅ Yes |
| I | 056, 060, 062 | 038+052+054 / 038 / 036+038 | `Crosswalk/Templates` / `Stages/Extract` batch kinds / rollback + admin endpoints | ✅ Yes |
| J | 057, 064 | 052–056 / 018+020 | crosswalk tests / Bicep lifecycle + SQL access | ✅ Yes |
| K | 070, 080 | 015+030 / 065 | IP descriptors / runbook + scripts + views | ✅ Yes |
| L | 083 | 066 | `docs/architecture`, `docs/data-model` | — |
| M | 040 | none | `Spaarke.Dataverse/Onboarding` trigger-policy contract + domain tests | — |
| N | 041 | 012 amendment + 040 | `Services/Signals/**` (writer, compiler, planner, read filters), Entity.xml, 011 script section, Signals golden files | ❌ No (shared Signals readers; one PR with the 012 amendment) |
| O | 048, 043, 047, then 042 | 036+040 / 012+036 / 018 / 036+048 | admin onboarding endpoints / `ParentLineage` AccessColumns + Monitoring administrators / Bicep role / stage-start route + `ParentLineage` | ⚠️ Partly: 048 ∥ 043 ∥ 047; 042 after 048 and 043 |
| P | 044 | 012+014+021+036+040 | `BulkRecordWriter` Create builder + send guard + 021 user script | ✅ Yes (alone) |
| Q | 045 | 036+040+041 | baseline-pass job handler | ✅ Yes |
| R | 046 | 036+041+043 | Don't Monitor route + DR budget lookups (schema section, DR-only map, `SecureChildLineage`) | ✅ Yes |

**How to execute a group:** confirm all prerequisites are complete → invoke the Agent tool with one task-execute subagent per task in ONE message (model = the task's `<model-tier>`) → wait for all to finish → verify the build (project-pipeline Step 5) before the next group.
