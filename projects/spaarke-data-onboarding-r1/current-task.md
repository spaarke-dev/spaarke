# Current Task State

> **Last Updated**: 2026-12-09 (task 048: code and tests written, full BFF test run in progress)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 048 BFF batch create + trigger-policy request routes (`tasks/048-batch-create-trigger-policy-request.poml`). FULL, opus/high, directional. Owner: "Start 048". |
| **Rigor** | FULL (tags `bff-api` and `auth`). Conflict check: soft warn only. |
| **Step** | Pre-gate COMMITTED 0393f05620 (not pushed). Full BFF suite: 62,297 pass. Of the 7 failures, 3 were starvation (they pass alone); 1 was a 036c K1 defect, now fixed (`RecordProcedureDecisionJob` classifies `decision_import_batch_lookup_failed`); 1 is the `DataverseEntitySchemaTests` ModifiedByPersonId mapping, already fixed on master and arriving with the next master merge. ArchTests census/route 221/221. Publish (fresh worktrees, zip): master c1f4d88b2e 44,280,244 B; branch 0393f05620 44,431,963 B; 186 files each; 048 itself ≈ +19 KB over 040's 44,412,986. Measurement worktrees are being removed by Remove-WorktreeSafe in the background. |
| **Review** | Security pass DONE. **F1**: a policy PUT in Draft or Staged records nobody, so its author can approve (four-eyes gap). Needs a uac-r2 ruling, options below. K: create 409 reveals that a foreign batch name exists (members only); owner TOCTOU between the filter and the write (no role grants Assign; known limit); a create that commits but times out is reported as Created:false (data correct); the future validate job (task 034) must condition Staged→Validated on the row version it read with the request; the batch-row rule ignores parents (nit). Correctness pass STILL RUNNING. |
| **F1 options for uac-r2** | (A) A new field-secured column `sprk_triggerpolicyrequestedby` (the last writer), written by create and every PUT; four-eyes bars it. Needs a DEV schema change (owner OK). (B) No schema: Staged PUT also writes `sprk_stagedby` = caller (re-stage in place; the original stager stays barred through their stage run's person, to verify); Draft PUT is allowed only for the batch creator, others get 409. Recommend (B) now, (A) only if uac-r2 wants the history. |
| **Next Action** | Wait for the correctness pass, then send uac-r2 ONE message: the diff (0393f05620), the Waived census point, the Decision Record creator question, F1 options, the K list. Fix per its answers, re-test, run uac-r2's gate, close the task. Add the K4 requirement to task 034's POML. |

## uac-r2 answers (2026-12-09), all applied

- (a) Resolver table rule agreed (by id only; must-fire test present).
- (b) OperateBatch: the stricter rule is agreed. The 061, 062 and 042 POMLs are re-aligned (no `OperatorTeamName`).
- (c) A policy change re-stages the batch and makes the changer the stager: agreed.
- (d) Fix the code: four-eyes in `OnboardingApprovalService` now also bars the batch's `sprk_createdbyperson`, and an unknown creator is 409 STAGER_UNKNOWN.

## Points to tell uac-r2 with the diff

- The census entry is **Waived (Permanent)**, not Routed, like the Console service request. The b2 guard would otherwise require `sprk_importbatch` in the Secure Record Owner role set (a false statement plus a live role change). The owner write is listed in `OwnerWrites` as Routed.
- The Decision Record still records the stager and the run persons, not the batch creator. Recording the creator would change the record's key/content contract; I'm asking whether that is wanted.

## Uncommitted files

src: `ImportBatchStore.cs`, `RecordOwnershipResolver.cs`, `OnboardingCapabilityAuthority.cs`, `ImportBatchAuthorizationFilter.cs`, `OnboardingAdminEndpoints.cs`, `OnboardingAdminModule.cs`, `RecordCreatorPerson.cs`, `OnboardingApprovalService.cs`, NEW `OnboardingBatchCreateService.cs`.
tests: `RecordOwnerAssignmentCensusTests.cs`, `RouteAuthorizationGuardTests.Ledger.cs`, `ImportBatchDecisionOwnerTests.cs`, `OnboardingApprovalServiceTests.cs`, NEW `OnboardingBatchCreateAuthTests.cs`, `OnboardingBatchCreateContractTests.cs`, `OnboardingBatchCreateServiceTests.cs`.
other: `scripts/Set-ChildRecordCreatorPersonSchema.ps1`, `docs/data-model/sprk_importbatch.md`, POMLs 042/061/062, `notes/task-036a-platform.md`, NEW `notes/048-batch-create.md`.

## Standing (unchanged)

- Owner gates every live step. DEV BFF deploys go through uac-r2. ACME hold.
- rules-engine-r1 waits for 040 and 012 on master; tell them when they merge.
