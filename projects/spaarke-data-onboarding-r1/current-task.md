# Current Task State

> **Last Updated**: 2026-12-08 evening (checkpoint at 86% context)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | **036c**: approve endpoint (POML `tasks/036-batch-state-approval-endpoint.poml`; must items a–l in `tasks/036-BLOCKED.md`). Owner: "Yes 036c". |
| **Status** | in-progress. 036c committed pre-gate (cba70cac21). Adversarial pass 1 DONE: authorization verified sound; 2 F1 (approval key blocks a later approval after a failed or re-staged attempt; a double submit reports CHANGED for a success) and 3 F4 (approver Read prerequisite undocumented; publish-size not measured; wrong-type body 400 without errorCode). Fix agent running. Then: scoped re-check of the fixes, pass 2, uac-r2. |
| **Agent results** | Build clean; filtered suites 7499/0 (6 skipped); ArchTests 3148 with two count pins updated (`RouteAuthorizationGuardTests` admin mechanisms 6→7; `DecisionRecordContextImmutabilityTests`); seeding proofs groups A–F (38 failures as expected); no vulnerable packages; publish size NOT measured (no script). Write-up: `notes/task-036c-approve.md`. Deploy-guide §7.6. |
| **Decisions by the agent (for review)** | The DR is written BEFORE the Approved transition (the store reads it for item (l)); the Approved repeat only for the same approver; the report is read at `{batchId}/reports/validation.json` (StagingPaths, task 019), not summary.json (034 POML amended); task 040 must reuse `PolicyHashOf`. |
| **Owner questions (pending)** | (f) who creates batches / owns the batch row: A = approver team (recommended, built in 048) or B = migration identity. (j) no role grants Read on `sprk_storedfile`, so approvers can't open the report: role change on DEV + export. (b) no approver role is designated yet; only "Spaarke Office Add In User" writes processingjob and must not become it. ONE role decision covers b+j+pass-1 finding 3: an approver role with Read on sprk_importbatch, sprk_storedfile and sprk_processingjob, and NO Create/Write/Delete/Assign on processingjob; then DEV + export (owner OK). |
| **Next Action** | Step 9.5: (1) adversarial-reviewer pass 1 (opus) on the 036c diff with the POML + spec paths; fix F-class; (2) pass 2 (auth = two passes); (3) adr-check; (4) send uac-r2 the commit (seventh admin mechanism `AddImportBatchAuthorizationFilter`, DR-before-transition order, four-eyes) and ebilling-r1 (stored file copy); (5) ask the owner (f), (j), (b). Then Step 10: POML/TASK-INDEX (036 row), delete 036-BLOCKED.md after review, Step 11. Doc drift: `RouteAuthorizationGuardTests.cs:29` says "four admin mechanisms" (pre-existing). |
### Verification after the merge (5c25417088)
- ArchTests 3147/3147.
- Affected unit tests 6440/6442. The 2 failures, in DataverseEntitySchemaTests (ModifiedByPersonId), are on master too; PR #3962 (quality-alert triage) fixes them.
- Pester (Setup-OnboardingBatchSchema) 73/73 after the audit change.
### Open with the owner
- **Merge PR #3963** (the edge-column probe): uac-r2 APPROVED at 4e8ca365e5; waits on the owner's OK.
- **Q-O8:** the duplicate check on a resubmitted historical invoice (ebilling's change).
- **Q-O9:** rollback of rows the batch only updated (recommended: list only).
- Earlier: Q-O1, Q-O2, Q-O3, Q-O5, Q-O6, Q-F3; items 054, 053, 080, 004, 020; and the live steps for 012, 018, 021, 003, 002, 001 and 017.

### Peer state
- **uac-r2:** second pass on 86fc0cf58e..5df5be8f72 confirms fixes 1/4/5/6 and finds A–E (writer-only rule, approval tied to its batch, actingPersonId required, 3-argument IsCitation at 3 call sites, a weak test). A scoped re-check follows the A–E commit. It holds any onboarding BFF build carrying the edge until: the export, the role privilege and the gate fixes. **ACME hold:** no such build to ACME until SpaarkeMaster with the batch columns is imported there AND `Setup-OnboardingBatchSchema.ps1 -VerifyOnly` passes against ACME.
- **provisioning-r1:** #3965 accepted as ISS-080 (probe in H9 and deploy-bff-api.yml). SpaarkeMaster 1.3.8.0 (PR #3966) lacks our columns.
- **ebilling-r1:** acknowledged 011 live. Their Deploy-EbillingStoredFileSchema label change (5 purposes) must stay in our master PR.
- **Master PR:** not opened (owner go). When it is, send the number to ebilling-r1, provisioning-r1 and uac-r2.

### DEV state (live, verified 2026-12-08)
`sprk_importbatch` with entity set sprk_importbatches and every column including D-ON-23; the person lookups field-secured (writers 4/4/4, readers 4/0/0); processingjob option 8 and its lookup; storedfile purpose 100000004 and its lookup (secured); `sprk_decisionrecord.sprk_regardingimportbatch`. The third run reported "Nothing to create or change". The probe's read-only check found 162/162 edge columns.

### Standing rules
Agents never git stash, commit or checkout. The owner OKs every live change. No merge to master without the owner. DEV BFF deploys go through uac-r2. No hand-written solution XML reaches master (the placeholder guard enforces it). Pester 3.4 for our tests; Deploy-Release tests need Pester 5.7.1 (6.2 loads by default and breaks them).
