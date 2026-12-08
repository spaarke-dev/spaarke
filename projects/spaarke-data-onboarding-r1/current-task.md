# Current Task State

> **Last Updated**: 2026-12-08 (checkpoint at 86% context, after D-ON-17..21)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 3a. Running: 036a only (agent `task036a`, opus: DR-only map, AppendTo guard and role XML, the resolver's no-core `sprk_importbatch` rule, `OwnershipParentEntities`, approver-team helper, schema section `-IncludeDecisionRecordLookup`). Committed today: Wave 2 (dbca49b552); 014 rounds 1 and 2 (0af416cda0, c57720a224); 021 rounds 1 and 2; 018 BFF Reader grant; the copy nit (latest commit). |
| **Status** | in-progress |
| **Uncommitted** | 036a's files (in progress); 036b's files: `src/server/shared/Spaarke.Dataverse/Onboarding/*`, `src/server/api/Sprk.Bff.Api/Models/ProcessingJob.cs` (`OnboardingStage = 8`), `tests/unit/domain/Dataverse/ImportBatchStateMachineTests.cs`, `notes/task-036b-state-model.md`, `tasks/036-BLOCKED.md`; `tests/Spaarke.ArchTests/Adr032/AsymmetricRegistrationTests.cs` (my `AddImportBatchState` row); `notes/trigger-policy-and-importer-identity.md` §6 + this file. |
| **Next Action** | 1) When 036a reports: verify (BFF build, ArchTests, Pester), one adversarial pass (two for auth), commit 036a + 036b together. Send uac-r2 (resolver, `OwnershipParentEntities`, census) and ontology-r1 (map, column, guard) the diff. 2) 036b round 2 (sonnet): route the stage-run create through the resolver (census Routed); `sprk_createdbyperson`/`sprk_initiatedby` from stored `sprk_stagedby` (BFF path) / none (job path); writer never assigns; add the `Baselining` state and the person columns once the owner confirms the trigger policy. 3) Ask the owner to confirm the trigger-policy shape (`notes/trigger-policy-and-importer-identity.md` §3, §3.1, §6) and choose ontology gap 2 (recommended: admin "baseline for this policy" action) and gap 3 (recommended: inert history, no Delete). 4) Then amend 011 (batch columns: policy, person columns field-locked, Baselining status) and create the new tasks (baseline pass in `Services/Signals/**`, policy `IsLive` + validator, BFF stage-start route + job-start Azure role). 036c after 036a/036b. |

### State of peer reviews (2026-12-08)
- **uac-r2:** 014 PASS at round 2, pending green CI and the owner's merge go. The 036/036b/021 rulings and the D-ON-18/20 conditions are in `coordination-log.md` and the proposal note §6. 021 round 2 is committed and not yet re-checked by uac-r2: send it the round-2 commit.
- **ontology-r1:** Option B (DR-only map). The trigger-policy shape is right, with four gaps (proposal §6).
- **rules-engine-r1:** agrees; refinements in §3.1. Owed: the final policy contract name and path.
- **ebilling-r1:** #3934 tracks the census baseline entry. Asked two Decision Record checks (Procedure Decision Records and invoice compliance on imported rows); no answer yet.
- **field-mapping-r1:** no action.
- **Master PR:** not opened (owner go). When it opens, send its number to ebilling-r1, provisioning-r1 and uac-r2.

### Owner decisions today: D-ON-17 to D-ON-21 (`notes/decisions.md`)
- D-ON-17/21: per-batch trigger policy (closed predicates per table), Baseline-based. Off is dropped.
- D-ON-18: four-eyes is a switch, default ON.
- D-ON-19: the seeder loads reference data.
- D-ON-20: the importing person is recorded.
### Owner directive for this run (2026-12-07)
- "Proceed and continue to work on any work items that you can that do not require my input or other projects"; coordinate with other sessions by message.
- **No live changes** (DEV schema, Azure, deploys, loads, role assignments), no merge to master, no pushes to other repos. Agents stop at the live step and report "pending owner OK".
- Agents never commit, and never create worktrees in other repos (002 did; told 003 not to). The main session commits after each wave. No `git stash`.

### Wave 1 status
- **001** ✅. Microsoft request drafted at `notes/drafts/microsoft-entitlement-request.md`; the owner sends it.
- **002** 🔄. Data CLI worktree `C:\code_files\SPAARKE-DATA-CLI-wt-source-gen`, branch `work/source-shaped-generator`, commit fb14508 (local only). Push/PR and `package-lock.json` need owner OK.
- **003** 🔄. Spike harness built; three live DEV steps need owner OK (`notes/003-throughput-spike.md` §4).
- **010** 🔄. Contract rev. 3: `notes/invariant-registry-contract.md`.
  - All projects agree in principle (field-mapping-r1, rules-engine-r1, uac-r2 rows 5/6/12, ebilling).
  - Waiting only on owner Q-O1–Q-O5 and Q-F3.
  - The amendment text is Proposed in the write-path doc §5/§7, both ADR-002 files and technology-checks.md.
  - On approval: date the Amendment History row, remove "Proposed", mark ✅.
- **011** 🔄. Live: `pwsh scripts/dataverse/Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile`, run twice, after owner OK and ebilling's re-check.
  - The `onboarding-reports` container must be on DEV (live Azure, owner OK) before any BFF with this code deploys.
- **013** ✅. Bulk primitives in Spaarke.Dataverse.
- **017** 🔄. Job skeleton; CI push leg needs owner variables, OIDC and AcrPush. No Docker locally.

### New BFF surface found (needs tasks after owner approval)
- (a) An admin batch owner-resolution route over `ResolveOwnerAsync` (uac-r2 gate, 2 adversarial passes).
- (b) A route that enqueues `AssignedAccessCreateGrant` per migrated root.
- (c) A `PlanRepairAsync` route (field-mapping).
- (d) An import-report download route (ebilling; recorded in task 036).

### Wave 1 review (opus, 2026-12-08)
- 2 F1 and 4 F2 findings.
  - Finding 5 (ADR text) and the WP-1 wording: fixed by the main session.
  - Findings 1–4 and 6: fixed by the `wave1fix` agent and rechecked (schema Verify, workflow input handling, JobRunner stage resolution, bulk-builder bypass refusal, Dockerfile header).
- K-class: K1 (row-level throttle in ExecuteMultiple) and K4 (SDK retry re-send) are to confirm in task 004.
- A workflow-hardening item outside this project was reported privately to its owners and to the owner (the repo is public, so it was not filed as a public issue). intake-pipeline-r1 fixed both workflows in PR #3926; merged to master as f0fdc10792 (2026-12-08). Closed.

### Owner questions (consolidated)
- **Q-O1:** approve the WP-7 amendment. It now also covers rules-engine runs.
- **Q-O2:** unfiled legacy communications. Reject (recommended) or use a holding record?
- **Q-O3:** confirm secure records load later via the BFF single path.
- **Q-O4 (superseded by D-ON-17):** the owner wants Signals and Decision Records switchable off for new customer imports so history creates no worklist flood, also after release. Shape to settle with ontology-r1 and rules-engine-r1 (asked 2026-12-08), then confirm with the owner.
- **Q-O5:** drop `sprk_externalidentifier` from R1 (recommended, ebilling agrees)? Decide before the 012 apply: its script currently adds landing columns + a second key to that table.
- **Q-O6:** may the import report and approval Decision Record carry one aggregate count of secure items (uac-r2: never names or values)?
- ~~Q-O7b~~ answered D-ON-18.
- ~~Q-021-3~~ answered D-ON-19: seeder.
- ~~Q-O7~~ answered D-ON-18: four-eyes as a switch (not required); unknown stager refuses while on.
- **Q-F3:** legacy matter/project/event numbers. Keep (needs a non-colliding shape or a moved seed) or platform-assigned?
- Earlier items:
  - 054 is beyond FR-22.
  - 053 AI placement.
  - 062 rollback semantics and Delete-only role.
  - 080 extra columns.
  - 004 needs the customer-sized environment (D-ON-09).
  - 020 Azure SQL type approval.

### Coordination recorded
All replies are in `notes/coordination-log.md`, and POML constraints have been added:
- 012: DateTimeBehavior and the empty-pair key check.
- 036: the report route and acting user.
- 050: the series disposition, with key (asset, Task type code, track = ruleKey or memberKey).
- 071: the diff classes and IP OQ-7.

## Quick Reference
- `CLAUDE.md` · `tasks/TASK-INDEX.md` · `spec.md` · `plan.md` · `notes/coordination-log.md` · `notes/invariant-registry-contract.md`
- Issue #3911, Epic #1300. Waves 1 and 2 are committed and pushed.
- Exec brief for agents: `C:\Users\RALPHS~1\AppData\Local\Temp\claude\s\465336233770\scratchpad\exec-brief.md`
