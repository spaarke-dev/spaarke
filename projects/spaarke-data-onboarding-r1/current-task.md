# Current Task State

> **Last Updated**: 2026-12-08 (checkpoint at 85% context)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 3a running: 036 split into a/b/c (036-BLOCKED.md); 036a (opus, platform) + 036b (sonnet, state model) + 021 re-run (opus) + 014 review fixes `fix014r2` (opus) running. 036c waits on 036a, 036b and Q-O7b. 018 BFF Reader grant committed. |
| **Step** | Wave 2 verified and committed; messages to uac-r2 (014 diff), field-mapping-r1 (061 visibility), ebilling-r1 (InvoiceLifecycleService baseline) |
| **Status** | in-progress |
| **Next Action** | When 036 and 021 report: verify, run two adversarial passes on 036 (auth) and one on 021, measure the BFF publish delta for 036, then commit. Then 016 (after 036: both touch `Spaarke.Dataverse/Onboarding/`; 016 overlaps open PRs #3907, #1507 and #3805 in the communication, notification and ebilling Signals code, so coordinate first). 030 waits on 015 (its descriptors need registry names), 015 on Q-O1, 020 on the SQL approval. Wave 2 verification (2026-12-08): builds clean; job 149/0; Pester 26/4/22; ArchTests 3,100/0; BFF unit 60,786 pass, 10 fail = 2 `DataverseEntitySchemaTests` failing on master too (claimed by quality-alert #2060) + 8 load flakes that pass alone (233/0). 014 publish delta +57 KB. |
### Follow-ups queued from uac-r2 rulings (2026-12-08; coordination-log)
- **036b round 2, after 036a:** route the `ImportBatchStageRuns` create (ForChild, refusal exception, ownerid); census entry Routed. Person: `sprk_createdbyperson` + `sprk_initiatedby` from the server-side caller on the BFF path; none on the job path (census `PersonBearingWriters` / `PersonLessWriters`). Guard: the processing-job writer never assigns or updates ownerid, and touches only type-8 runs of its batch.
- **021 round 2** running (`fix021`): Assign at Deep on `sprk_processingjob`; approver-team Read preflight; reserved units resolved by every match and id (names from BFF config); inherited Delete/Share refused (effective member inheritance).
- **Open design item:** who creates `sprk_importbatch` rows (no task names it). The owner must be the approver team (records are team-owned) and the create must be counted in the census. Decide before 031 or 036c.
- **014 round 2** running (`fix014r2`): deep-copy of SDK values, no Upsert in the writer. Then uac-r2 PASS once CI is green.

### Task 014 unblocked by the owning projects (2026-12-08)
- uac-r2 ruled, and field-mapping-r1 agreed: the existing `Seam` census disposition (no waiver) and Upsert resolved to Create or Update(storedRow) before checks. Contract **rev. 4** is pushed (bd39d8079d), and both projects were sent it.
- **Rework list:** `tasks/014-BLOCKED.md` "RESOLVED" (items 1–7). Fold it into the Wave 2 review-fix agent, then send the code diff to uac-r2 (census and scanner) and tell field-mapping-r1 if the scanner fix exposes the writer to Task 061. When the rework is green, delete `014-BLOCKED.md`.
- Q-B1 and Q-B2 are settled by uac-r2 and field-mapping-r1; the owner still approves the amendment as a whole (Q-O1).
### Wave 1 verification (2026-12-08)
- All review findings fixed (1–4 and 6 by the `wave1fix` agent, rechecked; 5 by the main session).
- BFF unit 60,435 pass. Two timing flakes under load (ProvisionProjectIdempotencyTests container timeout, ChatMessageStreamingContractTests) pass alone; they are not from this wave.
- ArchTests 3,088/0. Job 43/0. Pester: role check 22/0, schema 4/0, ebilling stored-file 76/0. Task-status drift: none.
- Stage registration is now keyed (`AddOnboardingStage<T>(name)`); the constraint is added to POMLs 031, 034, 037, 038, 052, 053, 056.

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
- A workflow-hardening item outside this project was reported privately to its owners and to the owner (the repo is public, so it was not filed as a public issue). intake-pipeline-r1 fixed both workflows in PR #3926 (2026-12-08); its merge waits on the owner.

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
