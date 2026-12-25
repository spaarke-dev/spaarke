# Current Task State

> **Last Updated**: 2026-12-24 (4d-4 PR 1 built, in review)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## NOW (2026-12-25)

- **Slice 4d-4 is done on this branch** (PR 3 at 19ac6a2d5e, uac-r2 and field-mapping-r1 AGREE, complete run clean). No agent runs, nothing is uncommitted.
- **Task 030 is STOPPED by its escalation trigger 1** (2026-12-25): the landing columns and source keys of task 012 are in no `Entity.xml`, and not on DEV. **Open owner question:** apply task 012 on DEV (`scripts/dataverse/Setup-OnboardingLandingSchema.ps1`; dry run 2026-12-25: exit 0, 46 to create, 0 changed, no conflicts; 7 tables with columns, lookup and key, `sprk_invoice` lookup only; the script waits until the keys are Active). After the owner's yes: run it, verify, sync the solution source, then 030. Starting the next task needs no approval (root CLAUDE.md section 6); this live step does.
- **Task 047 code done** (09470d4a0c): uac-r2 AGREE, full ArchTests 4,018 passed, 0 failed. What-if and deploy wait for the owner; conditions in 042, 022, 047.
- **Tasks 049 and 021: code done, uac-r2 AGREE 2026-12-25** (049 at ba08adff0c, 021 at 5744308db8). What stays binding is in the last constraints of 049 and 037. Live steps wait: 049 for 042 and 031 on DEV, then the owner. Contact Delete and Share: if the owner says keep, it is TWO entries in `$script:TeamRightExceptions` (default team, up to Basic), with the owner's words from uac-r2.
- **Active: master 421a7378f5 is merged into this branch** (two conflicts: both release-order sections kept in the deployment guide; `customer.json` rebuilt with bicep 0.49.2; the job's identity and role untouched). Complete run on the merge (c6b28ceeab) clean but for the known time-out (#1633, error text added there; class passes alone); package 44.172 MB on master, 44.426 MB here (the whole branch).
- **Task 012 is applied on DEV and verified** (2026-12-25, owner's go; second run changed nothing; evidence in notes/012-landing-schema.md). Its columns, keys, option and relationships are in the SpaarkeMaster source (additive only; release log row 2026-12-25). 012's Don't Monitor section is still to be written (with 043 and 041), so 012 stays open.
- **Task 030 is done** (b1b6b7a8db; ArchTests 4,167 and job tests 307 passed, 0 failed).
- **Active: task 032** (mapping definition, transforms), an implementer works uncommitted in this worktree. Then: read, commit, one adversarial pass, tests; then 031, 033, 035, 034.
- **021:** contact Delete and Share are in the closed list by the owner's decision (4c406b482c); uac-r2 has the SHA, no new review needed.
- **uac-r2's rulings of 2026-12-25 on rollback and the run's person** are in the POMLs of 031, 042, 049, 062, 063, 080.
- **Task 021 rework DONE in code** (role check, mapping tables Read Global, 218 Pester tests). Run Pester suites in pwsh with Pester 3.4.0, not in Windows PowerShell. Tell uac-r2: `MaxDepth` Basic on each closed-list entry (one addition to their ruling). **Open with the owner, asked by uac-r2:** Delete and Share on contact for the basic role on the default team; until then the check refuses. If the owner accepts: one line in `$script:TeamRightExceptions` and the test that pins the list.
- **Deferred to the IP merge:** Restrict on delete (eight lookups, and the person lookups `sprk_releasedby` and `sprk_rolledbackby`).
- **uac-r2's rulings of 2026-12-25** are in the POMLs of 016, 021, 022, 031, 034, 037, 042, 047, 049, 054, 062.
- **Free after 049 (code only):** check TASK-INDEX; 030 waits for 012 on DEV, 043 and 041 for 012's section, 042 for 043 and 049.
- **When the IP merge lands:** design 0i (purpose key, `Reject`, IP links), then 4f. ip-module-r1 was told that its shared files fit.
- Everything below is older detail.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`. Master merged 2026-12-23 at 3ed811071d (holds #4507). |
| **Active** | 015 step 4. 4a-4c and 4d-1, 4d-2 are live on DEV (builds 95, 97). **4d-3 MERGED** (#4507, 3ed811071d, 2026-12-23; live with uac-r2's next BFF build; uac-r2 told). The bulk writer now sends the raise (this branch only). Design, reviews and rulings: notes/015-invariant-registry.md "Slice 4d: design". Load-side rulings of 2026-12-22 are bound in tasks 034, 037, 039, 049 and 070; reconcile capacity in notes/import-staging-plan.md. |
| **Next action** | **4e-1 MERGED** (#4577, e40b871bcc; in dev build 99, picked by the release coordinator). **1. 4e-2 MERGED into this branch** (a4ed5e3b2d, uac-r2 AGREE after two passes; complete run clean). On the way to master: uac-r2 compares 232dfd26f4..a4ed5e3b2d again, with a complete run and a package size on that head. Owner's go, in this order: `sprk_loadedby` with field security (049), the BFF's Read on it, the app role `Onboarding.OwnerAnswers` and its assignment to the migration identity only (uac-r2 sees it first), the deploy. **2. NEXT: slice 4d-4** (field mappings, same as Repair, D-ON-26; field-mapping-r1 also reviews): draft design in `notes/015-slice-4d4-design.md`; DECIDED 2026-12-24 (D-ON-27): every mapped field filled, assigned people included, in the load's one write (§0). uac-r2 AGREED U1 to U4 with ten rules (§0a). field-mapping-r1 AGREED F0 to F3 with conditions (§0b). **PR 1 MERGED** (https://github.com/spaarke-dev/spaarke/pull/4614, merge commit f4b7a5aa9a; field-mapping-r1 and ip-module-r1 told). **PR 2 MERGED** (https://github.com/spaarke-dev/spaarke/pull/4630, merge commit 81fa8927f6, reviewed head 9adeaaf5cc; both projects agreed; all runs clean; worktree removed). **MASTER MERGED** (0a1a13b4f7, holds #4630). The import-batch parent rule (036a) moved into the shared `OwnershipParents` (table, filing lookups, `IsCitation` with the target), read by the BFF's resolver and by `FilingParentMapping.WouldFileTheRow`; uac-r2 looks at that part. `customer.bicep` holds both jobs (61 of 64 outputs). Tests: BFF full 74,696 passed with 4 cases then fixed in the test (no product change after it; 7,450 closest tests rerun clean), ArchTests 3,989, job 196, integration 431 and 424. uac-r2 AGREES on that part and on `FieldSecurityProfiles.xml` at 4959f0c091. provisioning-r1 AGREES on `customer.bicep`/`customer.json` at 4959f0c091 (no outputs beyond our two). For the PR to master: say that `ebilling-file-store.bicep` adds the `onboarding-reports` container and its role assignment to EVERY eBilling environment, also with our job off, which ebilling-r1 itself proposed (`notes/coordination-log.md`, its reply: add it to the `containerNames` default); their branch work/provisioning-direct-message-setup also changes `customer.bicep`: whoever lands second rebuilds `customer.json` and reruns the template guards. For the 4e-2 comparison on the way to master, list EVERY file resolved by hand: `customer.bicep`, `customer.json`, `FieldSecurityProfiles.xml`, `RecordOwnershipResolver.cs`, `RecordCreationService.Repair.cs`, `ServiceBusClientGuardTests.cs` (plus those of earlier merges). **PR 3 IN PROGRESS on this branch, in two parts, one after the other:** **3a BUILT, reviewed and COMMITTED (closest tests 5,660 passed, six ArchTests classes 247; full suite, all ArchTests and package size still to run on the whole of PR 3). **3b BUILT, reviewed and COMMITTED** (design 0h). NOW: full BFF suite, ArchTests, both integration projects and package size on that head; head ed6a353049d775f24fba4155e3a7041508267190: **field-mapping-r1 AGREES**; uac-r2: both questions agreed, **AGREE at 19ac6a2d5e, final: the complete run there is clean** (ArchTests 3,989; BFF 74,922 passed, 49 skipped; job 196, 42 skipped; Spe 431, 23 skipped; BFF integration 424, 9 skipped; package 44.377 to 44.399 MB). **PR 3 and slice 4d-4 are DONE on this branch**; what follows here about a run is history: a refusal that may pass is not recorded in the ledger; an empty catalog or a profile without any rule row is "could not be told". NOW: full run on the fixed head (`run-pr3.ps1`) (8 BFF failures in the stopped run at ed6a353049 are unexplained until then: rerun alone if they return), send uac-r2 the fix diff and all numbers. Their later conditions are bound in 021, 037, 049, 061. Run: scratchpad `run-pr3.ps1`, logs `tpr3\`. After both: 4f waits for the IP merge. Decisions and what 037 owes: design 0g.** 3a (writer states SuppliedColumns, LoadingIdentityId, MappedCreatorId, the rule-9 evidence; conferring list on `OwnerAnswersContract`; brief: scratchpad `brief-4d4-pr3a.md`, one implementer agent, uncommitted until reviewed), then 3b (the fact loaders with their column-read proof, and the load report: `SecuredCopies`, unnamed records by source column, access-model rules). Whole of PR 3: the loaders, the column-read proof, the conferring list on `OwnerAnswersContract`, the rule-9 evidence, `LandingColumns.WriterOwned` in the judgment, the report and the writer tests. Binding: design sections 0f and 0e (conditions of uac-r2 and field-mapping-r1), then 0d to 0. One uac-r2 pass. **PR 3: a column blank in the file must NOT be in `SuppliedColumns`** (a declared column is never mapped, and a blank may be filled). **PR 3 must supply:** `CreatedByBatchId`, `BatchReleased`, `ConditionalRowVersion`, the `MappingPlan` and `MappingParent` loaders (their doc comments list the proofs), and point the judgment's landing names at `LandingColumns.WriterOwned`. Later: the engine's warning text for a caller's never-fill column (0d.3). No owner question is waiting on this slice. Remove worktree 015-mapping with Remove-WorktreeSafe once nothing uses it. uac-r2 settled the conferring list and the Access Permission rule (§0c). PR 1: one uac-r2 pass at the exact head, plus field-mapping-r1. Then the reviewers' questions, brief, build, two passes. Then 4f. **For the writer:** `MappedCreatorId` on Creates AND Updates, `LoadingIdentityId` on the context, same-call parents, no re-create of a deleted row, read a message's stored thread. **For the loaders:** `RowVersion` on both parent facts; write only from an answer given while Loading. Still to send uac-r2: the short shape for email documents (B8), before 4f. ArchTests: take turns on this PC (coordination-log). |
| **Owed** | The organization's import policy and registry entry. A MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled, when 4f starts, and the owner's renewal answer. 4f needs the IP merge; `DocumentLinkFields` must gain the two IP links. |
| **Open owner questions** | (1) Migrated IP rights carry renewal instruction, from-period, scope and service start: yes when the source has them (recommended; uac-r2 must also approve) / no. (2) Before the first load: the import identity's extra Read, its field security profile, and CREATE only on the communication's access record. |

## Tasks

- **063 batch signals**: built and merged (branch work/onboarding-063-batch-signals, head 595523e7c8).
  - Lease-based claim, agreed with rules-engine-r1: Claimed/Done/Held, Complete/Renew → LeaseLost, 30-min lease.
  - uac-r2 conditions: createdby AND modifiedby must be the app user, else ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW. Census waiver accepted.
  - Loaded is sent while Verified or Baselining (owner).
  - Size +24,496 B; no CVEs.
  - TASK-INDEX row 063 is wip ONLY for the deferred queue Bicep. UNBLOCKED 2026-12-16: provisioning-r1 says #3514 and #2638 are long merged; edit customer.bicep and recompile customer.json from current master. Their condition: before a release that sets deployOnboardingJob=true reaches any stamp, tell provisioning-r1, so the queue and role assignments go to the owner in that stamp's H2 run (flag false changes nothing on stamps).
- **016 MigrationGuard**: built, reviewed (opus) and re-checked (sonnet); fix commits 6e4a335ef3, 41d33de462, 52fd7aa552, 80241cf508. Owner decisions 2026-12-14:
  - RolledBack is not suppressed;
  - interactive reads are tolerant (LandingColumnProbe), so the BFF may deploy before 012;
  - E-2: access reconcilers unguarded;
  - E-3: follow-up for 041/045;
  - E-4: sprk_invoice gets a lookup-only landing spec; Rule 4 and EligibleApproverRefresh are guarded;
  - E-5: RecordSyncJob is guarded, and 062 resyncs on release (POML note).
  - Row 016 is wip ONLY for E-1 (the Signals/rules test waits for 041 and PR #4263).
- **015**: step 3b part 1 is merged (PR #4220, 432693bf2f). Steps 2 and 3 are next, each a PR off master.

## Open PRs / owner gates
- **PR #4312** (ADR-002 WP-1/3/7 amendment): merged to master at dbbe6ea0d4 (2026-12-15).
- Owner-gated:
  - the 002 push to SPAARKE-DATA-CLI;
  - the 003/004 DEV runs;
  - PR #3963;
  - the 036 approver role on DEV;
  - field-security profile grants for five sprk_importbatch columns before ship (tasks 022, 036). Source fix MERGED: #4389 via PR #4394 (master d2db8f778d, 2026-12-20): reader 4/0/0 + writer 4/4/4 rows in SpaarkeMaster, guarded by ScriptSecuredColumnsSourceGuardTests. The DEV grant stays an owner gate.

## Follow-ups to report
- #4266 (filed): the duplicate-id create fault is logged as Error.
- scripts/README.md (in PR #3963) still says eight landing tables.
- The 030 POML still names sprk_externalidentifier.
- TASK-INDEX row 012 note is stale (the removal is done).
- The 062 resync must cover the batch's projects, contacts and invoices too.
- The InvoiceAttachmentClassification producer (intake task 042) must not queue batch rows.
- The ADR-002 PR #4312 cites the contract note, which arrives with this branch.

## Standing rules (from the owner)
- Agents never commit, stash, checkout or create worktrees; the main session commits. Every live change needs the owner's OK. **Merges (owner, 2026-12-23, typed here):** this project's PRs are merged without asking each time, once checks and test logs are clean and uac-r2 has agreed any access change at that head. Deploys, DEV changes, roles and settings still need the owner's go.
- Use Remove-WorktreeSafe.ps1 only.
- Agents' break-and-restore test proofs once left a broken edit in THIS worktree (2026-12-15, RagIndexingJobHandlerTests.cs; restored). Check `git status` here before merging.
