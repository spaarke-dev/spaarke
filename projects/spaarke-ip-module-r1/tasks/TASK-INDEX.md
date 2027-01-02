# Task Index — spaarke-ip-module-r1

> **Execution is on hold.** The owner asked to stop after task creation (2026-12-07). No task runs until the owner has reviewed this index and says go. Then run `task-execute` on the first 🔲 task (001).

- Spec: `../spec.md` · Design: `../design.md` (v0.4.1) · Plan: `../plan.md` · Project rules: `../CLAUDE.md`
- Lint: `pwsh -NoProfile scripts/Validate-TaskPoml.ps1 projects/spaarke-ip-module-r1/tasks` (51 POMLs, 0 errors, 0 warnings)
- Status tokens: `🔲 [open]` · `🔄 [in-progress]` · `✅ [done]` · `⛔ [blocked]`

## Task table

| ID | Title | Phase | Status | Dependencies | Parallel |
|---|---|---|---|---|---|
| 001 | Phase 0 Dataverse spike: hierarchy, keys, family stamp, sections (FR-01) | 0 | ✅ [done] | none | W1 |
| 002 | Worked-example fixtures for patents, trademarks and designs | 0 | ✅ [done] | none | W1 |
| 003 | Draft IP fact contract v1 for the rules engine (FR-23) | 0 | ✅ [done] | none | W1 |
| 010 | Schema: filing type, stage and closed-reason reference tables | 1 | ✅ [done] | 001 | W2 |
| 011 | Extend sprk_CountryRegion_Ref as offices and seed office rows (FR-03) | 1 | ✅ [done] | 001 | W2 |
| 012 | Schema: sprk_ipfamily and sprk_ipright with keys and hierarchy (FR-02, FR-10) | 1 | ✅ [done] | 010, 011 | W3 |
| 013 | Schema: sprk_iprightlink and sprk_iplinktype_ref (FR-05, FR-11) | 1 | ✅ [done] | 012 | W4 |
| 014 | Schema: inventors, inventor links, ownership, IP roles, column security (FR-13, NFR-04) | 1 | ✅ [done] | 012 | W4 |
| 015 | Schema: typed regarding lookups for family and right (FR-17) | 1 | ✅ [done] | 012 | W4 |
| 016 | Seed the 47 filing types as reference data (FR-04, NFR-08) | 1 | ✅ [done] | 010, 011 | W3 |
| 017 | Seed link types, stages and closed reasons (FR-05, FR-06, NFR-08) | 1 | ✅ [done] | 010, 013 | W5 |
| 020 | One shared office-number normaliser with unit tests (FR-10) | 1 | ✅ [done] | 001 | W2 |
| 021 | IP write-path foundation: table rules, family invariant, identity, error codes (FR-07, FR-09, FR-10) | 1 | ✅ [done] (on branch; merges after 030) | 012, 020 | W4 |
| 022 | Classification validation on create and update (FR-08) | 1 | ✅ [done] | 021, 016, 002 | W5 |
| 023 | Status: lifecycle from stage, closed reason, non-routine close as Decision (FR-06, FR-14) | 1 | ✅ [done] | 021, 017 | W6 |
| 024 | Reference-number allocator for families and rights (FR-15, NFR-01) | 1 | ✅ [merged 2026-12-09; onboarding contract DEF-18] | 021 | W5 |
| 025 | Link rules: one parent, many links, outside targets, type applicability (FR-05, FR-11) | 1 | ✅ [merged 2026-12-09] | 021, 017 | W6 |
| 026 | Inventor and ownership write rules with inheritance flags (FR-13) | 1 | ✅ [done] | 021, 014 | W5 |
| 027 | IP admin endpoints: filing-type rename/hide/suffix, numbering pattern, audited renumber (FR-04, FR-15, FR-27) | 1 | ✅ [done] | 024, 016 | W6 |
| 028 | IP lookup endpoints: valid offices, filing types, allowed parents, inventor matches (FR-13, FR-25) | 1 | ✅ [done] | 022, 026 | W7 |
| 029 | Move IP rule cores and numbering plan into Spaarke.Dataverse for onboarding import (DEF-24, #4043) | 1 | ✅ [completed 2026-12-11; slices a-e, uac-r2 accepted; host wiring is onboarding task 015/070] | 023, 024, 025, 026, 035, onboarding types-only PR on master (its task 015) | W8 |
| 029f | Move the IP invariant registration and fact loaders (029e) into Spaarke.Dataverse/Ip so onboarding's import job can register them | 1 | ✅ [merged 411d51a46e, uac-r2 AGREE at c82f5f8a33; reaches master with the IP branch] | 029 | W9 |
| 030 | Family as core record, right as intermediate, restamp on family move (FR-09, FR-16) | 1 | ✅ [accepted by uac-r2 2026-12-09; access-column FLS on 046 (DEF-12); release gate C3 until 046] | 021, 015 | W5 |
| 031 | Ethical walls on the family, external grants, per-child revocation (FR-16) | 1 | 🔲 [open] | 030 | W7 |
| 032 | Regarding wiring in the BFF: both RegardingLookupMap copies and the resolver (FR-17) | 1 | ✅ [merged + uac-r2 accepted 2026-12-10 incl. 032c storage like matters (owner); communication association vocabulary deferred as 032b, DEF-21 #4023] | 015, 030 | W7 |
| 033 | Inbound office-mail rung: office + normalised number to a right (FR-18) | 1 | ✅ [done] | 032, 020 | W8 |
| 034 | Field Mapping purpose key on profiles, selected by the creating flow (FR-20, D-DK-23) | 1 | ✅ [done] | 021 | W5 |
| 035 | Inherited vs local fields and family propagation with Confirm (FR-13, FR-20) | 1 | ✅ [done 2026-12-10; uac-r2 accepted; sprk_localfields live in DEV; party-row executor #4071, other-path marks #4072, purpose push #4073, chat-confirm #4076] | 034 | W7 |
| 036 | Family wizard preview endpoint (FR-19, NFR-02) | 1 | ✅ [completed 2026-12-11; uac-r2 accepted] | 022, 024, 025, 026, 035 | W8 |
| 037 | Family wizard commit: one idempotent change set with a Decision Record (FR-19, FR-28, NFR-02) | 1 | ✅ [037a, 037b b1-b4 merged; b4 no-Action test, uac-r2 AGREE at 62d275bb1c; creating Action + ipmember trigger moved to 062; DEF-26 #4278 (stalled-run sweep must reuse IpWizardDecisionRecorder)] | 036 | W9 |
| 038 | IP owner team: a memberless owner team owns non-secure IP rows, all IP tables and wizard runs (uac-r2 2026-12-11) | 1 | 🟡 [split 2026-12-12: 038a on ip-r1/task-038 (local, head 0c1c088ad2) ACCEPTED by uac-r2 pass 2 2026-12-12, provisioning-r1 review clean for 038's own changes; merged into the work branch 2026-12-12 (a3900d2a70, owner go); own Pester 892/892 (16 suites, Pester 5.7.1, 3c31b321d7) sent to uac-r2; 038a acceptance closed. 038b below. Blocks 047 and the 037b deploy; live probe needs owner go] | 030, 046 | W9 |
| 038b | IP owner team provisioning: declared role file, control-plane embedded resource, H7c v3, plus the guard that every table in a declared or embedded owner-role file has a SpaarkeMaster Entity.xml (with a must-fire) | 1 | ✅ [done: PR #5018 (d48d37724b), applied on DEV 2026-12-31; before that: branch ip-r1/task-038b (local); merges to master only after a published SpaarkeMaster release carries all 10 IP tables; L2 deploy only after that release is on every H7c stamp; DEV-only run at owner go] | 038, SpaarkeMaster release | W9 |
| 040 | Matter Management: IP areas, patent and family forms, views (FR-24) | 1 | 🟡 [merged; owner: add 11 IP tables to the Matter Management app in the app designer, UI hand check; re-run Deploy-IpMatterManagementUi.ps1 -Apply after 050 for the two date fields] | 012, 013, 014, 016 | W7 |
| 041 | Console IP section with a grid filterable by type (FR-25) | 1 | ✅ [done] | 021 | W7 |
| 042 | IP create wizard: type, office, filing type, parent, family, matter (FR-25, FR-28) | 1 | 🟡 [merged 2026-12-10, uac-r2 accepted; live: wizard code page, sprk_wizard_commands + Console build, IpRibbons import - owner OK; ui-tests in 048] | 041, 028 | W8 |
| 043 | Family wizard code page on SprkModal (FR-19, FR-26, NFR-07) | 1 | 🔲 [open] | 037, 028 | W10 |
| 044 | IP admin UI: filing types, numbering pattern, renumber (FR-27) | 1 | 🟡 [merged 2026-12-10; deploy to DEV needs owner OK (Deploy-IpAdministration.ps1); ui-tests in 048] | 027 | W8 |
| 046 | Phase 1 deploy: sync SpaarkeMaster source from dev, version bump, verify import | 1 | 🟡 [merged 2026-12-11 (squash); ArchTests clean; full SpaarkeMaster DEV import SKIPPED by owner 2026-12-11 (pre-import check: it would revert other sessions' DEV-only forms/site map/ribbon/PCF changes; IP schema already in DEV); IP pieces deploy by their own scripts; -ApplyRoles run on DEV 2026-12-11 with owner go (team in Spaarke Business Unit 1; 8 privileges; verify x3 clean; census clean; evidence to uac-r2; renewal privileges wait for the renewal table); seed/inventory/DEF-12 deferred] | 010-017, 034, 035, 040, 044 | W10 |
| 047 | Phase 1 deploy: BFF to dev through the uac-r2 gate, integration and timing checks | 1 | 🔲 [open] | 046, 023, 027, 028, 031, 033, 037, 038 | W11 |
| 048 | Phase 1 deploy: Console, create wizard, family wizard, admin code pages; UI tests | 1 | 🔲 [open] | 047, 041, 042, 043, 044 | W12 |
| 050 | Schema: sprk_iptrademarkclass and sprk_ipdesignitem (FR-12) | 2 | ✅ [done 2026-12-10; live in DEV; K2 and D3-D5 to 051, K1 = #4060 blocks 031] | 012 | W8 |
| 051 | Class and design item write rules; single-class and single-design refusal (FR-12) | 2 | ✅ [done 2026-12-11; uac-r2 accepted; ISS-042 #4130 known limit] | 050, 022 | W9 |
| 052 | Family wizard: one right per class at single-class offices, member key office + class, filed-together link | 2 | 🔲 [open] | 051, 037 | W10 |
| 053 | Family wizard actions: Madrid and Hague designations, EU multi-design (FR-19, NFR-02) | 2 | 🔲 [open] | 052, 002 | W13 |
| 054 | Matter Management: Trademarks and Designs forms, views, subgrids (FR-24) | 2 | 🟡 [merged 2026-12-11; DEV -Apply + IpRibbons import for class/design need owner OK; ui-tests after apply] | 040, 050 | W9 |
| 055 | Family wizard UI: classes, designs and designations steps (FR-19, FR-26) | 2 | 🔲 [open] | 053, 043 | W14 |
| 056 | Phase 2 deploy: schema sync, BFF through the uac-r2 gate, wizard page, verification | 2 | 🔲 [open] | 050-055, 048 | W15 |
| 060 | Schema: sprk_iprenewal (next period only, no rule columns), form, subgrid, views (FR-21) | 3 | 🟡 [merged 2026-12-11; uac-r2 accepted; live steps (schema, roles, probe, Read grant, UI deploy) need owner go; quote/order/invoice link type open] | 050, 040 | W13 |
| 061 | IP fact read model endpoint (FR-23) | 3 | ✅ [completed 2026-12-13: uac-r2 pass 2 accepted at 8f8e4828b3; merged 4378a9eba9 (owner go); #4259, #4260 filed] | 003, 023, 026, 051 | W13 |
| 062 | Rules engine seam: gateway, creating-Action raise (incl. the wizard-member creating Action, moved from 037 b4, owner 2026-12-15), no-engine default, stub engine (FR-23) | 3 | ✅ [merged d79ca68be3, uac-r2 AGREE at 6dfdafada9] | 061, 037 | W14 |
| 063 | Engine-output renewal endpoint: next-period row, tasks, next renewal date; completion Action (FR-21) | 3 | ✅ [merged a40ef76630, uac-r2 AGREE at d11caede64] | 060, 062 | W16 |
| 064 | Pay/abandon decision closure and provider-managed renewal scope (FR-22) | 3 | 🔲 [open] | 063, 023 | W17 |
| 065 | Stub-engine end-to-end tests and schema review (FR-21, FR-22, FR-23) | 3 | 🔲 [open] | 064 | W18 |
| 067 | Phase 3 deploy: renewal schema sync, BFF through the uac-r2 gate, verification | 3 | 🔲 [open] | 065, 060, 056 | W19 |
| 090 | Project wrap-up: quality gates, /test-diet, IP records architecture doc, cleanup, archive | wrap-up | 🔲 [open] | 067 | W20 |

Counts: Phase 0 = 3 · Phase 1 = 33 · Phase 2 = 7 · Phase 3 = 7 · wrap-up = 1 · **total 51**.

## Critical path

Longest dependency chain:
- 001 → 010 → 012 → 021 → 034 → 035 → 036 → 037 → 052 → 053 → 055 → 056 → 067 → 090.

Second chain, nearly as long:
- 037 → 062 → 063 → 064 → 065 → 067.

The deploy waves W11, W12, W15 and W19 each run alone, so they also serialise the waves around them.

Inputs that feed the chain:
- 022 and 024 feed 036;
- 050 → 051 feeds 052;
- 060 and 061 feed 062 and 063.

## High-risk items

| Risk | Tasks | Mitigation in the task |
|---|---|---|
| Spike fails (hierarchy, keys on normalised numbers, family stamp through an intermediate right) | 001 | Stop and report before any schema task; Phase 1 schema depends on 001 |
| Access wiring conflicts with unified-access-control-r2 | 030, 031 | Tags auth / security / tenant-isolation; coordination trigger with uac-r2; `/conflict-check`; two adversarial passes |
| Purpose key not agreed by the Field Mapping owners and the rules engine (D-DK-23) | 034 | Stops until agreement is recorded |
| BFF hot-file contention (IpModule, IpEndpoints, RecordTableRules.Ip, RecordCreationService) | 021, 024, 027, 028, 035, 036, 051, 061-064 | Editors are spread across different waves; `/conflict-check` before each PR |
| Rules engine not live | 062-065 | Seam + no-engine default + test-only stub engine; the raise mechanism escalates |
| Engine caller identity for renewal writes (security) | 063 | Escalates to the owner before the filter is built |
| Office-status → stage mapping content unresolved | 023 | Out of R1 scope (spec Unresolved Questions); 023 ships manual stage entry, research note pending |
| 100-designation commit timeout | 053 | Escalates to a job-based commit (ADR-004) before building it |

## Parallel Execution Plan (waves)

Rules: at most 6 tasks per wave; tasks in one wave share no modified file; every dependency sits in an earlier wave (all checked 2026-12-07).

- Wave 1 (parallel, 3 agents): 001, 002, 003. Prereq: none. Goal-eligible: NO (001 writes to live dev).
- Wave 2 (parallel, 3 agents): 010, 011, 020. Prereq: W1. Goal-eligible: NO (live dev schema).
- Wave 3 (parallel, 2 agents): 012, 016. Prereq: W2. Goal-eligible: NO (live dev schema and seed).
- Wave 4 (parallel, 4 agents): 013, 014, 015, 021. Prereq: W3. Goal-eligible: NO (live dev schema).
- Wave 5 (parallel, 6 agents): 017, 022, 024, 026, 030, 034. Prereq: W4. Goal-eligible: NO (030 is tagged auth; 017 and 034 write to live dev).
- Wave 6 (parallel, 3 agents): 023, 025, 027. Prereq: W5. Goal-eligible: **YES**.
  - goal-condition: "All of the following hold in this session:
    - (1) Every task in Wave 6 (023, 025, 027) shows its acceptance criteria passing via transcript output: `dotnet build src/server/api/Sprk.Bff.Api/` exits 0 and `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Services.Ip` exits 0;
    - (2) Each task's Step 9.5 gates (code-review + adr-check) have been RUN and their full findings surfaced in the transcript;
    - (3) git status shows only the wave's expected file changes.
    - OR: a BLOCKED.md exists under projects/spaarke-ip-module-r1/ documenting a root-CLAUDE.md §6 escalation, shown in transcript.
    - Stop after 18 turns if neither state is reached."
- Wave 7 (parallel, 6 agents): 028, 031, 032, 035, 040, 041. Prereq: W6. Goal-eligible: NO (031 is tagged auth; 035, 040 and 041 write to live dev).
- Wave 8 (parallel, 5 agents): 033, 036, 042, 044, 050. Prereq: W7. Goal-eligible: NO (live dev writes; UI tests after deploy).
- Wave 9 (parallel, 3 agents): 037, 051, 054. Prereq: W8. Goal-eligible: NO (054 writes to live dev).
- Wave 10 (parallel, 3 agents): 043, 046, 052. Prereq: W9. Goal-eligible: NO (deploy).
- Wave 11 (serial): 047. Prereq: W10. Goal-eligible: NO (deploy).
- Wave 12 (serial): 048. Prereq: W11. Goal-eligible: NO (deploy).
- Wave 13 (parallel, 3 agents): 053, 060, 061. Prereq: W12. Goal-eligible: NO (060 writes to live dev).
- Wave 14 (parallel, 2 agents): 055, 062. Prereq: W13. Goal-eligible: NO (055 UI tests wait for the deploy; 062 has an escalation).
- Wave 15 (serial): 056. Prereq: W14. Goal-eligible: NO (deploy).
- Wave 16 (serial): 063. Prereq: W15. Goal-eligible: NO (auth / security).
- Wave 17 (serial): 064. Prereq: W16. Goal-eligible: NO (single task).
- Wave 18 (serial): 065. Prereq: W17. Goal-eligible: NO (single task).
- Wave 19 (serial): 067. Prereq: W18. Goal-eligible: NO (deploy).
- Wave 20 (serial): 090. Prereq: W19. Goal-eligible: NO (project close).

## Parallel Execution Groups

| Group | Tasks | Prerequisite | Files Touched | Safe to Parallelize |
|---|---|---|---|---|
| W1 | 001, 002, 003 | none | notes/spikes, tests/fixtures/ip-module, notes (contract) | Yes |
| W2 | 010, 011, 020 | W1 | reference schema scripts; office seed + Export-ReferenceData.ps1 (011 only); Services/Ip/IpNumberNormalizer | Yes |
| W3 | 012, 016 | W2 | Set-IpRecordSchema.ps1; filing-type seed + Export-ReferenceData.ps1 (016 only) | Yes |
| W4 | 013, 014, 015, 021 | W3 | link/party/regarding schema scripts; record-type seeder (015); IP write-path foundation (021) | Yes |
| W5 | 017, 022, 024, 026, 030, 034 | W4 | seeds; classification, allocator + RecordCreationService (024), party rules, CoreAncestorResolver (030), field-mapping purpose (034) | Yes |
| W6 | 023, 025, 027 | W5 | IpStatusRules, IpLinkRules, admin endpoints + IpModule/IpEndpoints (027) | Yes |
| W7 | 028, 031, 032, 035, 040, 041 | W6 | lookups + IpModule/IpEndpoints (028), ExternalAccess, RegardingLookupMap copies, field-mapping push + RecordTableRules.Ip (035), MDA, Console | Yes |
| W8 | 033, 036, 042, 044, 050 | W7 | mail rung, wizard preview + IpModule/IpEndpoints (036), create wizard, admin UI, class/design schema | Yes |
| W9 | 037, 051, 054 | W8 | wizard commit, class/design rules + RecordTableRules.Ip, TM/design forms | Yes |
| W10 | 043, 046, 052 | W9 | family wizard page, solution source, wizard single-class | Yes |
| W11 | 047 | W10 | BFF deploy + verification notes | No (deploy) |
| W12 | 048 | W11 | code pages + ribbon/sitemap source | No (deploy) |
| W13 | 053, 060, 061 | W12 | wizard actions, renewal schema, fact endpoint + IpModule/IpEndpoints (061) | Yes |
| W14 | 055, 062 | W13 | wizard UI, engine seam + IpModule (062) | Yes |
| W15 | 056 | W14 | Phase 2 deploy | No (deploy) |
| W16 | 063 | W15 | renewal engine endpoint | Serial |
| W17 | 064 | W16 | renewal decisions | Serial |
| W18 | 065 | W17 | seam end-to-end tests | Serial |
| W19 | 067 | W18 | Phase 3 deploy | No (deploy) |
| W20 | 090 | W19 | wrap-up | No |

## Deployment and live-action tasks

- Deploy tasks: 046, 047 and 048 (Phase 1), 056 (Phase 2), 067 (Phase 3).
- BFF deploys go only through `/bff-deploy`, requested from the unified-access-control-r2 gate session. Never `az webapp deploy`.
- Every live Dataverse write needs the owner's OK at the time. It is written as a constraint or escalation trigger in each task.

## Spec gaps carried as escalation triggers

- Numbering pattern storage is not specified (024).
- The audit mechanism for renumber (027).
- The office-status → stage mapping content: out of R1 scope; 023 works with manual stage entry (not an escalation).
- Whether email has typed lookups (015).
- The mechanism that raises the creating Action and completion Action to the engine (062).
- The engine caller identity (063).
- The meaning of off / monitor-only scope against rules engine §14.1 (064).
- Projected later renewal periods are computed by the engine on read. R1 has no read surface for them.
