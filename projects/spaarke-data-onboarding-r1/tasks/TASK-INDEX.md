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
| 010 | WP-7 amendment and invariant registry contract | 1 | 🔄 [wip] | none | serial (.claude/) | opus / high | STANDARD | owner + write-path owners agree |
| 011 | Schema: `sprk_importbatch` and `sprk_processingjob` additions | 1 | 🔄 [wip] | none | Group A | sonnet / high | STANDARD | script + docs + stored-file BFF change done; DEV live apply pending owner OK |
| 012 | Schema: landing columns, alternate keys, choice values, labels | 1 | 🔄 [wip] | 011 | Group B | sonnet / high | STANDARD | script, Pester and docs done; live apply after 011 and owner Q-O5 |
| 013 | Bulk-message primitives on `IGenericEntityService` | 1 | ✅ [done] | none | Group A | opus / high | FULL | startable |
| 014 | `IBulkRecordWriter` with ledger and resume | 1 | ✅ [done] | 013 | Group B | opus / high | FULL | rev. 4 rework done (keyed read, Create/Update builders, owner seam, send guard, census green); publish delta +57 KB |
| 015 | Invariant registry and extraction with parity tests | 1 | 🔲 [open] | 010, 014 | Group C | opus / high | FULL | unblocked by field-mapping: `RecordCreationService` landed (8489a2081b, merged here 2026-12-08); 014 done; waits on 010 (owner) |
| 016 | `MigrationGuard`, consumer checks and ArchTest | 1 | 🔲 [open] | 011 | Group C | opus / high | FULL | startable after 011 |
| 017 | `Sprk.Onboarding.Job` skeleton and CI workflow | 1 | 🔄 [wip] | none | Group A | sonnet / high | FULL | code, tests, ArchTest, Dockerfile, workflow done; image build, in-image noop run and Trivy not run (no Docker here) - first CI run covers them |
| 018 | Bicep: onboarding job, identity and staging modules | 1 | 🔄 [wip] | 017 | Group B | sonnet / high | STANDARD | modules and customer.bicep wiring done offline; what-ifs need owner OK (notes/018) |
| 019 | `IStagingStore` and Blob implementation | 1 | ✅ [done] | 017 | Group B | sonnet / high | FULL | code, 180 tests on Azurite + in-memory, workflow Azurite step; first CI run pending (notes/019) |
| 020 | SQL staging store and Azure SQL Bicep module | 1 | 🔲 [open] | 018, 019 | Group C | sonnet / high | FULL | owner approves Azure SQL resource type (D-ON-06) |
| 021 | Migration identity, application user and role scripts | 1 | 🔄 [wip] | 011, 012 | Group C | opus / high | FULL | Built + tested under uac-r2 rulings; pending owner OK: live role/user apply (task 022), notes/021-migration-identity-notes.md |
| 022 | Deploy Phase 1 to DEV | 1 | 🔲 [open] | 012, 016, 018, 021 | serial | sonnet / high | STANDARD | owner OK per live change; BFF via uac-r2 gate |
| 030 | Registries and table descriptors | 2 | 🔲 [open] | 017 | Group C | opus / high | FULL | startable after 017 |
| 031 | Source adapters and canonical import format | 2 | 🔲 [open] | 030 | Group D | sonnet / high | FULL | startable after 030 |
| 032 | Mapping definition schema, versioning and transforms | 2 | 🔲 [open] | 030 | Group D | opus / high | FULL | startable after 030 |
| 033 | Code-list translation and load order | 2 | 🔲 [open] | 032 | Group E | sonnet / high | FULL | startable after 032 |
| 034 | Validation stage and report | 2 | 🔲 [open] | 015, 019, 033 | Group F | sonnet / xhigh | FULL | startable after deps |
| 035 | Users and owners mapping | 2 | 🔲 [open] | 032 | Group E | sonnet / high | FULL | startable after 032 |
| 036 | Batch state machine and approval endpoint | 2 | 🔲 [open] | 011 | Group C | opus / high | FULL | BLOCKED (escalation, tasks/036-BLOCKED.md): no `sprk_importbatch` Decision Record subject; BFF has no read on `onboarding-staging` |
| 037 | Load stage | 2 | 🔲 [open] | 014, 034, 036 | Group G | sonnet / xhigh | FULL | startable after deps |
| 038 | Lineage store and Correction batches | 2 | 🔲 [open] | 037 | Group H | opus / high | FULL | startable after 037 |
| 039 | Deploy Phase 2 to DEV and integration tests | 2 | 🔲 [open] | 002, 022, 031, 035, 038 | serial | sonnet / high | STANDARD | owner OK per live change |
| 050 | Crosswalk model and coverage | 3 | 🔲 [open] | 032 | Group E | opus / high | FULL | startable after 032 |
| 051 | Crosswalk profiling | 3 | 🔲 [open] | 031, 050 | Group F | sonnet / high | FULL | startable after deps |
| 052 | Crosswalk deterministic suggestions | 3 | 🔲 [open] | 051 | Group G | opus / high | FULL | startable after 051 |
| 053 | Crosswalk AI suggestions (opt-in) | 3 | 🔲 [open] | 052 | Group H | opus / high | FULL | startable after 052 |
| 054 | Crosswalk sign-off endpoint and coverage gate | 3 | 🔲 [open] | 034, 036, 050 | Group G | opus / high | FULL | startable after deps |
| 055 | Legacy label on migrated events (form and grid) | 3 | 🔲 [open] | 012, 050 | Group G | sonnet / high | STANDARD | startable after deps |
| 056 | Crosswalk templates, corrections and rules-engine handover | 3 | 🔲 [open] | 038, 052, 054 | Group I | sonnet / xhigh | FULL | startable after deps |
| 057 | Crosswalk known-answer test | 3 | 🔲 [open] | 002, 052, 054, 055, 056 | Group J | sonnet / high | STANDARD | startable after deps |
| 060 | Batch kinds and delta by etag | 4 | 🔲 [open] | 038 | Group I | sonnet / xhigh | FULL | startable after 038 |
| 061 | Verify stage with check-only reconcile | 4 | 🔲 [open] | 016, 037 | Group H | opus / high | FULL | startable after deps |
| 062 | Release and rollback | 4 | 🔲 [open] | 036, 038 | Group I | opus / high | FULL | startable after deps |
| 063 | Batch signals and contract test | 4 | 🔲 [open] | 036 | Group F | sonnet / high | FULL | startable after 036 |
| 064 | Retention lifecycle and SQL repository access | 4 | 🔲 [open] | 018, 020 | Group J | sonnet / high | STANDARD | startable after deps |
| 065 | Deploy Phase 4 to DEV | 4 | 🔲 [open] | 039, 054, 060, 061, 062, 063, 064 | serial | sonnet / high | STANDARD | owner OK per live change; BFF via uac-r2 gate |
| 066 | Measured rehearsal cutover (M-ON-1 to M-ON-12) | 4 | 🔲 [open] | 057, 065 | serial | opus / high | STANDARD | owner OK: customer-sized env |
| 070 | IP table descriptors and invariants | 5 | 🔲 [open] | 015, 030 | Group K | sonnet / high | FULL | **blocked**: ip-module schema stable |
| 071 | IP docket and docket-build contract test | 5 | 🔲 [open] | 056, 063, 070 | serial | sonnet / high | STANDARD | **blocked**: rules engine consumer exists |
| 072 | Mid synthetic IP portfolio load | 5 | 🔲 [open] | 066, 071 | serial | sonnet / high | STANDARD | owner OK per live load |
| 080 | Operator runbook, scripts and batch views | 6 | 🔲 [open] | 065 | Group K | sonnet / high | STANDARD | startable after 065 |
| 081 | Second-person runbook rehearsal | 6 | 🔲 [open] | 066, 080 | serial | sonnet / medium | MINIMAL | needs a second person (owner) |
| 082 | Source and crosswalk templates for named systems | 6 | 🔲 [open] | 031, 056 | serial | sonnet / high | FULL | **blocked**: D-ON-04 source systems named |
| 083 | Onboarding architecture and data-model docs | 6 | 🔲 [open] | 066 | Group L | sonnet / high | MINIMAL | startable after 066 |
| 090 | Project wrap-up | wrap-up | 🔲 [open] | all | serial | opus / high | STANDARD | all tasks done |

**Total**: 50 tasks (Phase 0: 4 · Phase 1: 13 · Phase 2: 10 · Phase 3: 8 · Phase 4: 7 · Phase 5: 3 · Phase 6: 4 · wrap-up: 1).

## Critical path

011 → 012 → 021 → 022 · 013 → 014 → 015 → 034 → 037 → 038 → 056 → 057 → 065 → 066 → 090.
The crosswalk (050 → 051 → 052 → 054 → 056 → 057) runs in parallel with the load path and joins it at 065.

## High-risk items

- **015** (T1 extraction): was sequenced after `field-mapping-server-write-path-r1`'s `RecordCreationService` work; that landed (8489a2081b, PR #3912) and is merged into this branch (2026-12-08). Field-mapping's remaining work is close-out only. Reconcile-only fallback unchanged.
- **013** (interface change): every `IGenericEntityService` fake and implementer must compile; open PRs #3874 and #3873 touch `DataverseServiceClientImpl.cs`, so rebase first.
- **052 / 054 / 057** (crosswalk accuracy): the owner-flagged hardest problem; the known-answer test is the gate.
- **062** (rollback): permanent delete, so synthetic dev batches only.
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

**How to execute a group:** confirm all prerequisites are complete → invoke the Agent tool with one task-execute subagent per task in ONE message (model = the task's `<model-tier>`) → wait for all to finish → verify the build (project-pipeline Step 5) before the next group.
