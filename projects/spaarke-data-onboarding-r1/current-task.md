# Current Task State

> **Last Updated**: 2026-12-31
> **Format**: CURRENT state only; rewritten at each checkpoint. Older detail of slice 4d and 4e: this file at commit c171998a27, and notes/015-*.md.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1-baseline` (worktree `C:\code_files\spaarke-wt-onboarding-041-baseline`): part C2, the baseline pass, last part of 041. Docs branch `work/spaarke-data-onboarding-r1`. Merged: PR #5090, #5092, #5110, #5120 (part B, e2a60d2f2c), #5114 (part C1, 8ebd0689bb). |
| **Active** | Task 012 amendment plus 041 (Don't Monitor flag, Baselined). Plan and agreed rules: `notes/041-signals-baseline.md` (it overrules the two POMLs). Private rulings: shared notes `uac-r2-onboarding-041-dontmonitor-2026-12-31-PRIVATE.md`. Three PRs: A scripts plus write refusal, B export after the dev apply, C BFF reader. The PC is under load: few heavy test runs. |
| **Next action** | 1. C2: PR open with Auto-fix; complete run on the merged head (`run-c2.ps1`, logs `tc2`); full SHA to ontology-r1 and uac-r2; merge when both agree and every check is green (before it, test with the newest master when guards changed there; tell the Release coordinator). 2. After dev build 127 with #5114 (the coordinator tells): worklist configuration row again (owner's go), then the measured times (one trigger, one on-demand run) to ontology-r1, then the live check with our own marked test record (owner's go). No record on dev is flagged before that build. 3. Before 045 (shared note `onboarding-041c-ontology-r1-rulings-2026-12-31.md`, fourth answer): codes compare by the match column's text, match columns in the stored policy, tell rules-engine-r1; catch-up run after a skipped nightly; `SignalBaseline.MaxDuration` of 2 hours against the largest import; register `SignalBaseline`. 4. Remove worktrees `C:\code_files\spaarke-wt-onboarding-041-devstep` (permission denied before; all merged) and, after the merge, the baseline one, with the safe script. Then 043; storage-account rights per environment before the first approval. |
| **Re-check** | Nothing open. |
| **Scripts** | Copies of the run script (`run-034k.ps1`), `ed.py`, `tj.sh` (build and test the job) and the PR body to copy (`pr034j.md`) are in the shared notes folder, `onboarding-scripts`; they name the old scratchpad paths. |
| **Uncommitted** | See `git status` (part C). |
| **Owed** | PR #4720 (origin rules in `BulkRecordWriter`): agreed and merged (cb4f72af90). The organization's import policy and registry entry (uac-r2 reviews). A MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled, when 4f starts, before any rename of the batch lookup. |
| **Open owner questions** | The DEV step of 041 (asked by uac-r2). Before the first load: the import identity's extra Read, its field security profile (now with the two IP dates, task 070), and CREATE only on the communication's access record. |

## For later tasks

- From 034 (uac-r2, 2026-12-30): the contact state in the `match` answer is a slice of its own, shape to uac-r2 before code; until then `people` blocks a contact tied by a key only. The load asks and judges the matches again itself and takes nothing over from the validation. Any other question from `MatchConfirmations` than `PersonQuestion.Match` goes to uac-r2.
- After 042 and 043: 4f, 037. For 037 (uac-r2): a loader for the intermediate row, the complete level walk, the regarding pair judged against the real record, own entries in OwnerRoute and the owner census, the environment checks asked again directly before the first write, the suppression in its second pass, and an optional lookup left out of an update is never written empty. New job settings for 022: `Onboarding__ReservedUnits__SecureRecord` and `Onboarding__ReservedUnits__DirectMessages`, the same values as the BFF's. Before the job is deployed anywhere, a BFF build with 0a8d645cbe is live there. The three fallback-team columns wait for 042 and go with 049's live step (fresh dry run to uac-r2, which asks the owner). A BFF build with #4695 goes to a stamp only after SpaarkeMaster 1.6.0.0 is imported there.

- For 4f and 037 (ip-module-r1, 2026-12-31, PR #5024, bd57b61692): a row of a stamped table that is created directly runs `CoreAncestorAfterWriteRestamp.RestampAfterCreateAsync` after the create (`DirectCreateRestampGuardTests`). Take master in before touching `DecisionRecordWriter.cs`.

## State

- **Last complete run, at 2c309e7ec1 (041 part A):** ArchTests 5579, BFF 97944 (6 load time-outs, pass alone), job 2652 (84 skipped, no Azurite), Spe 431, BFF integration 428, control plane 5665. **DEV:** build 122 (5b3e41f0cd) since 2026-12-31 08:10Z; the Release coordinator knows a build with #5090 is safe without the column. Tell the Release coordinator before the first match confirmation on DEV.
- **Migration role on DEV:** the plan has one privilege more than the role (dry run 2026-12-29). The step needs the owner's yes through uac-r2, asked when needed, with a fresh dry run and the hash of `config/onboarding-migration-role.json`.
- **For 037 (uac-r2, 2026-12-30):** both environment checks again just before the first write, refused on anything but "passed"; the limits of the automations' fingerprint go back to uac-r2 with the slice that does the first write; each later pass (037, 061, 062) is a line in `LoadWriters` with a proof of its sends.
- **Owner decisions of 2026-12-28:** D-ON-28 (an import may update a record matched by name or email; rules in the 034 note, section 9, O2) and D-ON-29 (IP rights carry their renewal values; conditions in POML 070). Both agreed with uac-r2.
- **Release:** build 109 for DEV (edbca08cb3) was agreed for our part. Back to 108 is safe while the fallback-team columns are not on DEV and no batch exists; after that the coordinator asks us first. Tell it when 049's live step is planned.
- **Slice 3, choices to keep:** the first owner call reports under `ownerAnswers`; guests are asked about again in `UnresolvedUsersCheck`.
- **Before the first load:** the gates in POML 037 (origin rules, filing under an IP right, Restrict on delete, secured batch lookup). Each live DEV step goes to uac-r2 first with the merged SHA, the dry-run list and the exact members; uac-r2 asks the owner.
- **IP rights (4f, 070), agreed 2026-12-29 with uac-r2 and ip-module-r1:** parents load first, one level per call, the parent set on create; the second pass sets the family's first filing only. The conditions stand in the shared notes folder, file `onboarding-4f-ip-nine-columns-PRIVATE.md`; uac-r2's terms for slice 5 and 10 in `onboarding-034-slice5-uac-r2-PRIVATE.md`. Neither goes into git.
- **Slice 4f:** send uac-r2 the email-document shape first; `DocumentLinkFields` must gain the two IP links; the IP tables' batch lookup is `sprk_importbatchid`, elsewhere `sprk_importbatch`. Judge every `not-a-consumer` line that names slice 4f again (`IpWizardRunCompletionJobHandler`, `OdpPollerJob`: it watches rights by office and type, so migrated ones too).
- **Schema in an environment:** nothing may rely on the new columns until SpaarkeMaster 1.6.0.0 is imported there (release owner: provisioning-r1).
- **SpaarkeMaster after 1.6.0.0:** 049's export (`sprk_loadedby` and the rest are not in the source yet) and Restrict on delete go into ONE later version, so a stamp needs one import (provisioning-r1, 2026-12-26). No customer batch is loaded before that version is imported.
- **Script issue #5087:** two older points in the same schema scripts.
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
- The 062 resync must cover the batch's projects, contacts and invoices too.
- The InvoiceAttachmentClassification producer (intake task 042) must not queue batch rows.
- The ADR-002 PR #4312 cites the contract note, which arrives with this branch.

## Standing rules (from the owner)
- Agents never commit, stash, checkout or create worktrees; the main session commits. Every live change needs the owner's OK. **Merges (owner, 2026-12-23, typed here):** this project's PRs are merged without asking each time, once checks and test logs are clean and uac-r2 has agreed any access change at that head. Deploys, DEV changes, roles and settings still need the owner's go.
- Use Remove-WorktreeSafe.ps1 only.
- Agents' break-and-restore test proofs once left a broken edit in THIS worktree (2026-12-15, RagIndexingJobHandlerTests.cs; restored). Check `git status` here before merging.
