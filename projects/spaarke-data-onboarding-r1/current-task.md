# Current Task State

> **Last Updated**: 2026-12-29
> **Format**: CURRENT state only; rewritten at each checkpoint. Older detail of slice 4d and 4e: this file at commit c171998a27, and notes/015-*.md.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`; last merge to master: PR #4910 (8516679a71, D-ON-30; uac-r2 agreed at b40deea1c0) |
| **Active** | Task 034 (validation stage and report), FULL, slice 9 of 10 (`environment.role`, `environment.automations`): being built. Design: `notes/034-validation-design.md`; section 9 (uac-r2's rulings) wins over the sections above it. uac-r2 agreed the slice 9 design on 2026-12-29; its answers are in the shared notes folder, `onboarding-034-slice9-uac-r2-PRIVATE.md` (never in git). |
| **Next action** | Step 5 below (flow suppression), then step 4, then the expectations of the stage tests that change. |
| **Uncommitted** | Step 3 whole (`Stages/Validate/EnvironmentChecks/` in the job, three privilege reads in `Spaarke.Dataverse`, `RoleWorld.cs`, `RoleCheckTests.cs`; its tests pass). Five `ValidateStageTests` still expect the two sections as not built; they and the golden report change once, after step 4. Commits a55c753eda and cf3af440b7 are local, not pushed; they go into the slice 9 PR. |
| **Owed** | PR #4720 (origin rules in `BulkRecordWriter`): agreed and merged (cb4f72af90). The organization's import policy and registry entry (uac-r2 reviews). A MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled, when 4f starts, before any rename of the batch lookup. |
| **Open owner questions** | Before the first load: the import identity's extra Read, its field security profile (now with the two IP dates, task 070), and CREATE only on the communication's access record. |

## Slice 9, steps in order

1. DONE: answers recorded, code read, DEV looked at (read-only).
2. DONE (cf3af440b7): the role rules are `config/onboarding-migration-role.json`; Pester 244 passed. 71 privileges, 72 with the override.
3. BUILT: `environment.role` (`RoleCheck`, `MigrationRolePlan`, `EnvironmentFindings`). Still to add: tests of `TablePrivilegesOf` and `HeldPrivilegesOf` in `tests/unit/domain/Dataverse/`.
4. TO DO: `environment.automations`: active items only; effective Read Global on `workflow` is proven first (`RoleCheck.SeesAll`); optional mapping section with dispositions by id and fingerprint; steps and classic workflows (and active server-side business rules) only `deferred` or `harmless`, each with a reason; cloud flows may be `suppressed` when every load writer sends the suppression; items not found any more are reported; duplicate rules, audit, rollup and calculated columns are facts without a disposition.
5. IN PROGRESS: `CreateMultipleAsync(targets, bool suppressFlows, ct)` (explicit) and `SuppressCallbackRegistrationExpanderJob` = true on each inner request of the bulk writer; the writer tests' fake refuses a write without it; `BulkRecordWriterSendGuardTests` samples, `BulkMessagePrimitivesTests`, `WriteRefusingEntityService`, `ReadOnlyDataverse` follow the signature. A closed list `LoadWriters` in the job, and an ArchTest that every Dataverse write call of the job and of `Spaarke.Dataverse.Bulk`/`.Onboarding` is on it or is batch bookkeeping (`ImportBatchStore`, `ImportBatchStageRuns`, `ImportBatchSignalClaim`).
6. One Opus review, read-only DEV dry run of the role script, master taken in, complete run, PR, full SHA to uac-r2, merge after its AGREE. No role changes on DEV: that step needs the owner's yes, through uac-r2, per environment.

Platform facts found (2026-12-29): privilege names are case-sensitive and one unknown name fails the whole question, so take names from the table metadata; the answer holds one row per role, so take the deepest. `sdkmessagefilter` uses the privilege of `sdkmessage`. Microsoft's own steps can be unmanaged while the plug-in type is managed: read name, key token and managed state from the plug-in type. There are tens of thousands of enabled steps: filter by message in the query. A step whose table is `none` or empty counts for every table.

After slice 9: slice 10; then 042 with 043, 4f, 037. For 037 (uac-r2): a loader for the intermediate row, the complete level walk, the regarding pair judged against the real record, own entries in OwnerRoute and the owner census, the environment checks asked again directly before the first write, the suppression in its second pass, and an optional lookup left out of an update is never written empty. New job settings for 022: `Onboarding__ReservedUnits__SecureRecord` and `Onboarding__ReservedUnits__DirectMessages`, the same values as the BFF's. Before the job is deployed anywhere, a BFF build with 0a8d645cbe is live there. The three fallback-team columns wait for 042 and go with 049's live step (fresh dry run to uac-r2, which asks the owner). A BFF build with #4695 goes to a stamp only after SpaarkeMaster 1.6.0.0 is imported there.

## State

- **Last complete run, at b40deea1c0 (PR #4910):** ArchTests 5275, BFF 94373, job 2409 (75 skipped), Spe 431, BFF integration 428, control plane 5655, 0 failed. At a55c753eda only the job tests ran: 2412 passed.
- **Owner decisions of 2026-12-28:** D-ON-28 (an import may update a record matched by name or email; rules in the 034 note, section 9, O2) and D-ON-29 (IP rights carry their renewal values; conditions in POML 070). Both agreed with uac-r2.
- **Release:** build 109 for DEV (edbca08cb3) was agreed for our part. Back to 108 is safe while the fallback-team columns are not on DEV and no batch exists; after that the coordinator asks us first. Tell it when 049's live step is planned.
- **Slice 3, choices to keep:** the first owner call reports under `ownerAnswers`; guests are asked about again in `UnresolvedUsersCheck`.
- **Before the first load:** the gates in POML 037 (origin rules, filing under an IP right, Restrict on delete, secured batch lookup). Each live DEV step goes to uac-r2 first with the merged SHA, the dry-run list and the exact members; uac-r2 asks the owner.
- **IP rights (4f, 070), agreed 2026-12-29 with uac-r2 and ip-module-r1:** parents load first, one level per call, the parent set on create; the second pass sets the family's first filing only. The conditions stand in the shared notes folder, file `onboarding-4f-ip-nine-columns-PRIVATE.md`; uac-r2's terms for slice 5 and 10 in `onboarding-034-slice5-uac-r2-PRIVATE.md`. Neither goes into git.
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
