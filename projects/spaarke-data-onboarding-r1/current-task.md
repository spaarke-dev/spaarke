# Current Task State

> **Last Updated**: 2026-12-09 (task 048: implementing F1(A) after uac-r2 withdrew (B))
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 048 BFF batch create + trigger-policy request routes (`tasks/048-batch-create-trigger-policy-request.poml`). FULL, opus/high, directional. Owner: "Start 048". |
| **Commits** | Local, not pushed: 0393f05620 (pre-gate), 3045c5cb5c (review fixes), 07c32a4f10 (notes), 49b573dba2 (F1(B)), d830227c23 (checkpoint). |
| **Why (B) failed** | uac-r2's gate on 49b573dba2 found that 042's stage start sets `sprk_stagedby` = caller on EVERY start, validate included, so a PUT author recorded only in `sprk_stagedby` is always overwritten (Bob PUTs, Carol starts validate, Bob approves). uac-r2 withdrew (B). Option (A') (fake run rows) is ruled out by K3. |
| **Now doing: F1(A)** | A new field-secured `sprk_triggerpolicyrequestedby` (lookup → systemuser). It is written only at create and at every PUT, never by stage starts; four-eyes bars it, and unknown fails closed. The PUT no longer writes `sprk_stagedby` (042 is its only writer). Draft stays creator-only. **Done, uncommitted:** `ImportBatchStore` (const `TriggerPolicyRequestedByColumn`; the PUT writes request + requestedby, no stagedby; docs). **Left:** <br>1. Create writes requestedby = caller (`OnboardingBatchCreateService` ~l.155) and fix the class doc at l.89-91. <br>2. `OnboardingApprovalService`: read the requestedby column and bar it; unknown means STAGER_UNKNOWN. <br>3. `DecisionRecordWriter`: a `PolicyRequestedBy` fact (additive, outside the key and hash), the K2 backstop (`CreatedBy` known and not the approver when four-eyes is on; same for `PolicyRequestedBy`) at ~l.2582-2590. <br>4. Tests: service create and PUT write requestedby, not stagedby; the approval World row sets requestedby; uac-r2's REQUIRED must-fire through the real store: Alice stages, Bob PUTs, Carol starts validate (`TransitionAsync` Staged→Staged with acting person Carol + `Run(carol)`, which overwrites stagedby), then Validated, and Bob is refused; keep test (ii). <br>5. Schema: add the row to `scripts/dataverse/Setup-OnboardingBatchSchema.ps1` person-lookup list (~l.178-181); add the row to `docs/data-model/sprk_importbatch.md`; the POML criterion, the note, `Set-ChildRecordCreatorPersonSchema` unaffected. <br>6. Build, test (onboarding, approval, writer, ArchTests), commit, then send uac-r2 the commit plus K3. |
| **K3 (report to uac-r2 and owner; NOT ours to fix live)** | "Spaarke Office Add In User" is the only role with Delete, Write and Share on `sprk_processingjob`, all at Basic. Stage-run rows are owned by the APPROVER TEAM (via the resolver). Per MS Learn "How access to a record is determined", a team-owned row counts as the member's own at User/Basic level. So an approver-team member holding the add-in role can delete their run, or rewrite its UNSECURED `sprk_jobtype` or `sprk_importbatch`, and drop out of four-eyes. This affects 036c's existing check too. No client code touches `sprk_processingjob` directly (grep). Fix proposal: drop Write/Delete/Share on processingjob from the add-in role, made live on DEV and exported (owner OK), or secure those columns. |
| **Owner live steps pending** | Run `Setup-OnboardingBatchSchema.ps1` on DEV for the new column (owner OK), then export to SpaarkeMaster. The K3 role change. `Set-ChildRecordCreatorPersonSchema.ps1 -VerifyOnly`. |

## Decisions in force

- uac-r2 accepted: Draft creator-only; no PUT on Validated or later (stale job columns are inert, no clearing); server-only person from `DecisionOf(http)`; the run query; the Decision Record `createdBy` outside the key and hash; census Waived (Permanent); the four known limits.
- K1: task 034 needs a binding test for its Staged→Validated row-version guard (tracked in 034's POML).

## Standing (unchanged)

- Owner gates every live step. DEV BFF deploys go through uac-r2. ACME hold.
- rules-engine-r1 waits for 040 and 012 on master; tell them when they merge.
- The `DataverseEntitySchemaTests` reds clear with the next master merge (#2060).
