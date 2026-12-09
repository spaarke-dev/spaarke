# Current Task State

> **Last Updated**: 2026-12-08 evening (checkpoint at 86% context)
> **Format**: CURRENT state only; rewritten at each checkpoint.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Task 011 step 6.5 done (owner OK "Yes, do all three"): role privilege granted on DEV; import-batch components exported into SpaarkeMaster source. uac-r2 A–E fixes committed. Waiting on uac-r2's scoped re-check of cace161fe5. |
| **Status** | in-progress (waiting on peer review) |
| **Branch head** | 5c25417088: merge of origin/master (1.3.8.0, #3966), pushed. Before it: cace161fe5 (A–E), 8ed25693fa (SpaarkeMaster export components), 5df5be8f72 (gate fixes 1–6). |
| **Uncommitted** | none except this file. |
| **Next Action** | 1) When uac-r2 answers on cace161fe5: fix any findings, then send the fix diff. 2) Then 011 completion: TASK-INDEX ✅, POML status, data-model doc Draft→Current. 3) Owner questions below. 4) 036c (items a–k in `tasks/036-BLOCKED.md`), then tasks 040–048. |

### Verification after the merge (5c25417088)
- ArchTests 3147/3147.
- Affected unit tests 6440/6442. The 2 failures, in DataverseEntitySchemaTests (ModifiedByPersonId), are on master too; PR #3962 (quality-alert triage) fixes them.

### Open items from step 6.5
- **Audit:** all 9 new lookups have IsAuditEnabled = 0 on DEV, and source mirrors DEV. Question: should the person lookups and approval lookups be audited? If yes: change the script, apply on DEV (owner OK), re-export (`notes/011-batch-schema.md`).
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
