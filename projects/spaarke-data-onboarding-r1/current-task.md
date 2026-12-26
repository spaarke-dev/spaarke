# Current Task State

> **Last Updated**: 2026-12-26
> **Format**: CURRENT state only; rewritten at each checkpoint. Older detail of slice 4d and 4e: this file at commit c171998a27, and notes/015-*.md.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`, fast-forwarded to master 9aad3e9ac4 |
| **Active** | Task 031, FULL, in three parts. (1) File adapters and canonical format: committed. (2) Extract and profile stages: built to `notes/031-stages-design.md`; main session read the shared code only, the review of all of 031 comes after part 3. (3) SQL adapter: not started. PR #4695 is merged (9aad3e9ac4a8b4cdbea204cfa4d0b697842d1318). |
| **Next action** | (a) Part 3: Microsoft.Data.SqlClient does not support invariant globalization, so set `InvariantGlobalization` false first (the base image has ICU), re-check the 032 tests that pin it (`JobSettingTests`; note 032 section 5), server name from the job's configuration only (never from the mapping definition: the token goes there), database and table from the options, Entra token only. (b) ONE Opus `adversarial-reviewer` pass over all of 031, fixes, complete run (`run-049.ps1` in the scratchpad; also every `tests/scripts` file that names a changed script, with the Pester version its header states), PR. The Blob store's new members ran nowhere yet: CI must show them green. uac-r2 reads the code and must AGREE before the merge; tell it the job must also read `sprk_batchstatus` and `sprk_statuschangedon`. (c) SpaarkeMaster 1.6.0.0 (PR #4723): row agreed; provisioning-r1 says when it is published and when imported. |
| **Owed** | PR #4720 (origin rules in `BulkRecordWriter`): agreed as the writer's owner at ce1dfa416a4d2ea0d1c6e1cce935d41a35ec6129; leave its stamping and row intake alone until it is merged. The organization's import policy and registry entry (uac-r2 reviews). A MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled, when 4f starts, before any rename of the batch lookup, and the owner's renewal answer. |
| **Open owner questions** | (1) Migrated IP rights carry renewal instruction, from-period, scope and service start: yes when the source has them (recommended; uac-r2 must also approve) / no. (2) Before the first load: the import identity's extra Read, its field security profile, and CREATE only on the communication's access record. None blocks work now. |

## State

- **Complete run at 6692b9cbc1 (PR head):** 0 failed; ArchTests 4920, BFF 85196, job 581, Spe 431, BFF integration 428, control plane 5655; package 45.182 MB on master f23bfd2983, 45.443 MB there.
- **Before the first load:** the gates in POML 037 (origin rules, filing under an IP right, Restrict on delete, secured batch lookup). Each live DEV step goes to uac-r2 first with the merged SHA, the dry-run list and the exact members; uac-r2 asks the owner.
- **Slice 4f:** send uac-r2 the email-document shape first; `DocumentLinkFields` must gain the two IP links; the IP tables' batch lookup is `sprk_importbatchid`, elsewhere `sprk_importbatch`. Judge every `not-a-consumer` line that names slice 4f again (`IpWizardRunCompletionJobHandler`, `OdpPollerJob`: it watches rights by office and type, so migrated ones too).
- **Schema in an environment:** nothing may rely on the new columns until SpaarkeMaster 1.6.0.0 is imported there (release owner: provisioning-r1).
- **SpaarkeMaster after 1.6.0.0:** 049's export (`sprk_loadedby` and the rest are not in the source yet) and Restrict on delete go into ONE later version, so a stamp needs one import (provisioning-r1, 2026-12-26). No customer batch is loaded before that version is imported.
- **Still to write:** 012's Don't Monitor section (with 043 and 041).
- **Owner's go still needed for:** 049's live step (after 042 and 031 on DEV), 047 what-if and deploy, the roles of 021, the app role `Onboarding.OwnerAnswers`, every further DEV change.
- Pester runs in pwsh with 3.4.0. ArchTests take turns on this PC.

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
- The 062 resync must cover the batch's projects, contacts and invoices too.
- The InvoiceAttachmentClassification producer (intake task 042) must not queue batch rows.
- The ADR-002 PR #4312 cites the contract note, which arrives with this branch.

## Standing rules (from the owner)
- Agents never commit, stash, checkout or create worktrees; the main session commits. Every live change needs the owner's OK. **Merges (owner, 2026-12-23, typed here):** this project's PRs are merged without asking each time, once checks and test logs are clean and uac-r2 has agreed any access change at that head. Deploys, DEV changes, roles and settings still need the owner's go.
- Use Remove-WorktreeSafe.ps1 only.
- Agents' break-and-restore test proofs once left a broken edit in THIS worktree (2026-12-15, RagIndexingJobHandlerTests.cs; restored). Check `git status` here before merging.
