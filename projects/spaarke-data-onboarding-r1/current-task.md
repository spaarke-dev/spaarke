# Current Task State

> **Last Updated**: 2026-12-09 (task 036 closed)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Between tasks. 036 DONE 2026-12-09 (036a, 036b + round 2, 036c approve route); split and rulings in `notes/036-split-and-rulings.md`, approve write-up in `notes/task-036c-approve.md`. |
| **Status** | Approver role (owner OK 2026-12-09): LIVE on DEV (id 49a3a33f-a5e3-4a5f-8e00-b8d92e5626fa; Read Local on importbatch/processingjob/storedfile; in SpaarkeMaster; -Verify PASS). UNCOMMITTED: scripts/onboarding/Deploy-OnboardingApproverRole.ps1, OnboardingApproverRole.psm1, tests/scripts/OnboardingApproverRole.Tests.ps1 (69/0), scripts/README.md, SpaarkeMaster Roles/Spaarke Onboarding Approver.xml + Solution.xml RootComponent, guide §7.6, notes, FeatureRolePrivilegeGuardTests RoleClasses entry. BLOCKED on uac-r2: ProcedureRolePrivilegeGuardTests keeps sprk_storedfile dark in source roles until uac-r2 agrees (asked 2026-12-09). AGREED -> allow exactly (this role, prvReadsprk_StoredFile, Local) in the guard citing the reply, commit. NO -> drop storedfile from the plan, remove it from the DEV role (owner OK), re-export. Export note: DEV export rejected by F12 for an unrelated leak (form needs sprk_Spaarke.Records.RecordSection); only our role copied. |
| **036c reviews** | Two adversarial passes (all F fixed: 2c009a64a6, e34615009c); ebilling-r1 OK incl. the eBilling download route refusing ImportReport (048276d7aa); uac-r2 APPROVED, conditions K-a/K-b/K-d done (93c1fe0818, scoped OK), K-c pinned in 042/045 (a4ba42be13). Publish size +0.12 MB. |
| **Owner questions (036c)** | (f) who creates/owns import batches: approver team (recommended, built in 048) or migration identity. Approver role (covers items b, j and the Read prerequisite): Read on sprk_importbatch, sprk_storedfile, sprk_processingjob; NO Write on sprk_importbatch or processingjob, NO Create on sprk_decisionrecord; created on DEV + exported (owner OK). Guide §7.6 lists it. Config: `BatchApproverTeamId` is REQUIRED (by id). |
| **Next Action** | Next startable task: **040** (`ImportTriggerPolicy` contract; must reuse or replace `ImportBatchStateMachine.PolicyHashOf`, never add a second hash). Other open tasks wait on 040, owner answers or live steps. Report file: task 034 writes `{batchId}/reports/validation.json` (034 POML amended). |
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
