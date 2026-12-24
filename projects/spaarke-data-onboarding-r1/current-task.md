# Current Task State

> **Last Updated**: 2026-12-24 (4d-4 PR 1 built, in review)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`. Master merged 2026-12-23 at 3ed811071d (holds #4507). |
| **Active** | 015 step 4. 4a-4c and 4d-1, 4d-2 are live on DEV (builds 95, 97). **4d-3 MERGED** (#4507, 3ed811071d, 2026-12-23; live with uac-r2's next BFF build; uac-r2 told). The bulk writer now sends the raise (this branch only). Design, reviews and rulings: notes/015-invariant-registry.md "Slice 4d: design". Load-side rulings of 2026-12-22 are bound in tasks 034, 037, 039, 049 and 070; reconcile capacity in notes/import-staging-plan.md. |
| **Next action** | **4e-1 MERGED** (#4577, e40b871bcc; in dev build 99, picked by the release coordinator). **1. 4e-2 MERGED into this branch** (a4ed5e3b2d, uac-r2 AGREE after two passes; complete run clean). On the way to master: uac-r2 compares 232dfd26f4..a4ed5e3b2d again, with a complete run and a package size on that head. Owner's go, in this order: `sprk_loadedby` with field security (049), the BFF's Read on it, the app role `Onboarding.OwnerAnswers` and its assignment to the migration identity only (uac-r2 sees it first), the deploy. **2. NEXT: slice 4d-4** (field mappings, same as Repair, D-ON-26; field-mapping-r1 also reviews): draft design in `notes/015-slice-4d4-design.md`; DECIDED 2026-12-24 (D-ON-27): every mapped field filled, assigned people included, in the load's one write (§0). uac-r2 AGREED U1 to U4 with ten rules (§0a). field-mapping-r1 AGREED F0 to F3 with conditions (§0b). **PR 1 MERGED** (https://github.com/spaarke-dev/spaarke/pull/4614, merge commit f4b7a5aa9a; field-mapping-r1 and ip-module-r1 told). **PR 2 FIXED, FULL TESTS RUNNING** (registry entry): worktree C:\code_files\spaarke-wt-onboarding-015-mapload, branch work/onboarding-015-mapping-load, local head 8eeadec4b8 (features a261c48241, fixes b9c96ef83e, master 03ee285b00 merged), pushed as PR #4630. Size 44.119 to 44.135 MB. field-mapping-r1 AGREES at that head; uac-r2 asked for seven small fixes (design 0f): done, pushed as head 9adeaaf5cc (fix commit 86dacc7e65, master 3a9fd07b69 merged); both AGREE at 9adeaaf5cc (a clean master merge keeps it). uac-r2's conditions: ArchTests full (done: 3,942 passed), BFF unit suite (running, scratchpad t4d4p2\bff.log), the two integration projects Spe.Integration.Tests and Sprk.Bff.Api.IntegrationTests by name (run after it, never against DEV), Router green with a real unit-test verdict in the logs, size (done: 44.125 to 44.146 MB). Then put the numbers in the PR text (scratchpad pr2-body.md), merge, remove the worktree. Codex: no findings. **Then:** when scratchpad t4d4p2\*.log (full suites) and CI are clean and uac-r2 agrees at the head, update the PR text with the results, read the CI unit test logs, merge, remove the worktree with the safe script (owner's rule). #4631 is fixed on master (#4634). PR 3 also has the conditions in design 0e and 0f. Tell uac-r2 about: `RefusalOfProposing`, `non_filing_source` kept, mapped parties left out when they equal the pair's record or on an Update that touches no filing column, Repair already fills assigned columns on documents, pair-only rows map on a load but not in Repair. **PR 3: a column blank in the file must NOT be in `SuppliedColumns`** (a declared column is never mapped, and a blank may be filled). **PR 3 must supply:** `CreatedByBatchId`, `BatchReleased`, `ConditionalRowVersion`, the `MappingPlan` and `MappingParent` loaders (their doc comments list the proofs), and point the judgment's landing names at `LandingColumns.WriterOwned`. Later: the engine's warning text for a caller's never-fill column (0d.3). No owner question is waiting on this slice. Remove worktree 015-mapping with Remove-WorktreeSafe once nothing uses it. uac-r2 settled the conferring list and the Access Permission rule (§0c). PR 1: one uac-r2 pass at the exact head, plus field-mapping-r1. Then the reviewers' questions, brief, build, two passes. Then 4f. **For the writer:** `MappedCreatorId` on Creates AND Updates, `LoadingIdentityId` on the context, same-call parents, no re-create of a deleted row, read a message's stored thread. **For the loaders:** `RowVersion` on both parent facts; write only from an answer given while Loading. Still to send uac-r2: the short shape for email documents (B8), before 4f. ArchTests: take turns on this PC (coordination-log). |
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
