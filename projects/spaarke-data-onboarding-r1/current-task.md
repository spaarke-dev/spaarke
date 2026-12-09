# Current Task State

> **Last Updated**: 2026-12-09 (task 048: code and tests written, full BFF test run in progress)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 048 BFF batch create + trigger-policy request routes (`tasks/048-batch-create-trigger-policy-request.poml`). FULL, opus/high, directional. Owner: "Start 048". |
| **Rigor** | FULL (tags `bff-api` and `auth`). Conflict check: soft warn only. |
| **Step** | Implementation and tests done, UNCOMMITTED. BFF build clean with `-warnaserror`. Census, route and secure-family ArchTests 221/221. Targeted BFF tests 307/307 after one assertion fix. Full BFF suite running in the background. |
| **Design + decisions** | `notes/048-batch-create.md` (what shipped, codes, canonical request, deviations, uac-r2 answers a–d). |
| **Next Action** | (1) Full BFF + domain test results; fix anything red. (2) Full ArchTests once more. (3) Publish-size delta from fresh worktrees (master vs branch). (4) Two adversarial-reviewer passes (opus; auth task); fix F-class findings. (5) Send the diff to uac-r2 for its gate (it will run one Opus pass). (6) Close: POML status, TASK-INDEX, drift, devops sync, commit, push. |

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
