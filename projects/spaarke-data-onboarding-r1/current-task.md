# Current Task State

> **Last Updated**: 2026-12-27
> **Format**: CURRENT state only; rewritten at each checkpoint. Older detail of slice 4d and 4e: this file at commit c171998a27, and notes/015-*.md.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`, on master 8417d3d3d7 plus the commits of 035 part 2 |
| **Active** | Task 035 (users and owners), FULL. Part 1 (PR #4750) and the migration role change (PR #4766) are merged. The migration role was created on DEV by uac-r2 on 2026-12-27 (owner's yes, from 8417d3d3d7); giving it to the migration identity is a separate yes from the owner, asked by uac-r2. **Part 2 (fallback team), one PR in three slices**, design notes/035-users-owners.md sections 9 and 10 (10 wins): slice 1 (columns, store, approval) is commit 9feeb0627e; slice 2 (answer contract `owned_by_fallback`, `OwnerJudgment`/`OwnerCheck`, job client, `BulkRecordWriter.RequireOwner` to a team only; 408b confirmed no caller passes a user) is being built by an agent, uncommitted in the working tree; slice 3 is next. |
| **Next action** | (a) Check and commit slice 2. (b) Slice 3 in the BFF: the mark on the resolver's one answer "no parent and no acting user" (send uac-r2 the change with its callers), the team check with the shared ontology-writer constant, `PUT .../fallback-team`, the fallback in the owner route with the read of empty columns proven, the people count, 503 without the columns; and `DecisionRecordWriter`'s own four-eyes check gets the person who chose the team. (c) Two Opus passes, complete run (set the size side m in the scratchpad's size-049.ps1 to the merged master first), PR (it says approvals on DEV wait for the columns), uac-r2's read at the full SHA, merge under the standing go, dry-run list of the three columns to uac-r2. (d) Before the first load: `-Verify` and `-VerifyRoles` in one session. (e) Then 034 (read its constraints first): it builds the report, which must state `fallbackTeam` and `fallbackTeamPeople`; until then no approval can succeed. A BFF build with #4695 goes to a stamp only after SpaarkeMaster 1.6.0.0 is imported there. |
| **Owed** | PR #4720 (origin rules in `BulkRecordWriter`): agreed and merged (cb4f72af90). The organization's import policy and registry entry (uac-r2 reviews). A MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled, when 4f starts, before any rename of the batch lookup, and the owner's renewal answer. |
| **Open owner questions** | (1) Migrated IP rights carry renewal instruction, from-period, scope and service start: yes when the source has them (recommended; uac-r2 must also approve) / no. (2) Before the first load: the import identity's extra Read, its field security profile, and CREATE only on the communication's access record. None blocks work now. |

## State

- **035 part 1, complete run at 908f7a9777, ArchTests at 4164c52e51:** 0 failed: ArchTests 4923, BFF 86371, job 1073 (67 skipped: Blob and SQL, run by the image build), Spe 431, BFF integration 428, control plane 5655; package 45.602 MB, master 2445a05ac5 45.572 MB.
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
