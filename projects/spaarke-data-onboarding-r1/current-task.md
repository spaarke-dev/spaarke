# Current Task State

> **Last Updated**: 2026-12-28
> **Format**: CURRENT state only; rewritten at each checkpoint. Older detail of slice 4d and 4e: this file at commit c171998a27, and notes/015-*.md.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`; last merge to master: PR #4839 (d5c0b7cfd9, slices 1 and 2 of 034) |
| **Active** | Task 034 (validation stage and report), FULL. Task 035 is closed (parts 1 and 2 merged). Design: `notes/034-validation-design.md`, ten slices, each its own PR. uac-r2 ruled on U1 to U6 on 2026-12-28: section 9 of the note, which wins over the sections above it. |
| **Next action** | (a) Slice 3 is built and committed: 3a a544f15a80, 3b 324d35f07a (not pushed as of this checkpoint unless `git status` says so). One Opus review of `d5c0b7cfd9..324d35f07a` is running or done: fix its F findings. (b) Merge master, complete run (`run-034a.ps1` and `size-034a.ps1` in the session scratchpad: change the output folder name and the master commit), pull request. (c) uac-r2 reads the BFF part (OnboardingStagedReportReader, OnboardingApprovalService, OnboardingStagedReportPathTests) at the full SHA; merge only after its AGREE. (d) Then slice 4 (parents and keys) and 5 (dedupe, uac-r2 reads), 6, 7, 8, 9, 10. (e) After 034: 042 with 043. The three fallback-team columns on DEV wait for 042 and go with the live step of 049: a fresh read-only dry run then, sent to uac-r2, which asks the owner. (f) Before the first load: `-Verify` and `-VerifyRoles` in one session. A BFF build with #4695 goes to a stamp only after SpaarkeMaster 1.6.0.0 is imported there. |
| **Owed** | PR #4720 (origin rules in `BulkRecordWriter`): agreed and merged (cb4f72af90). The organization's import policy and registry entry (uac-r2 reviews). A MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled, when 4f starts, before any rename of the batch lookup. |
| **Open owner questions** | Before the first load: the import identity's extra Read, its field security profile, and CREATE only on the communication's access record. None blocks work now. |

## State

- **Last complete run, at 71c1a04c05 (PR #4839):** 0 failed: ArchTests 5031, BFF 88639, job 1163 (67 skipped), Spe 431, BFF integration 428, control plane 5655; package 45.883 MB, master 45.880 MB.
- **Owner decisions of 2026-12-28:** D-ON-28 (an import may update a record matched by name or email; rules in the 034 note, section 9, O2) and D-ON-29 (IP rights carry their renewal values; conditions in POML 070). Both agreed with uac-r2.
- **Release:** build 108 for DEV (7d5e4db55a) was agreed for our part. Once the fallback-team columns are on DEV, build 107 and older are no safe step back: tell the Release coordinator when 049's live step is planned.
- **Slice 3, choices to keep:** creates and updates are null until a `dedupe` check is registered; the first owner call reports under `ownerAnswers`; guests are asked about again in `UnresolvedUsersCheck`; no real batch can become Validated until slices 4 to 8 are built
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
