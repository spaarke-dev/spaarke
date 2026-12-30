# Current Task State

> **Last Updated**: 2026-12-30
> **Format**: CURRENT state only; rewritten at each checkpoint. Older detail of slice 4d and 4e: this file at commit c171998a27, and notes/015-*.md.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Branch** | `work/spaarke-data-onboarding-r1`; last merge to master: PR #4972 (9480c4d9ca, slice 10a of 034; uac-r2 agreed at 17b9f9f074, has the landed SHA; Release coordinator told) |
| **Active** | Task 034 (validation stage and report), FULL, slice 10 of 10 (a person confirms a match), part 10b (job half). Code written and tested, not reviewed. Design: `notes/034-validation-design.md`, "Slice 10"; the binding text is in the shared notes folder, `uac-r2-onboarding-034-slice10-2026-12-30.md` (never in git). |
| **Next action** | PAUSED for a restart of the PC on 2026-12-30; go on when the System monitor session says it is done. Slice 10b is reviewed (one Opus pass) and its findings are fixed (0b36ab46b0). Then: 1. fix the findings of the re-check (next line) with their tests; 2. merge master in; 3. complete run (no valid result yet: the first run was stopped); the BFF and shared sources do not change, so no size compare; 4. PR; 5. full SHA to uac-r2 with the guard line, `rulesDecidedAtLoad`, and the question about the contact state in the `match` answer (until then `people` blocks a contact tied by a key). |
| **Re-check** | Done: 4 findings, NOT fixed yet. They are in the shared notes folder, `onboarding-034-slice10b-recheck-PRIVATE.md` (not in git). |
| **Scripts** | Copies of the run script (`run-034k.ps1`), `ed.py`, `tj.sh` (build and test the job) and the PR body to copy (`pr034j.md`) are in the shared notes folder, `onboarding-scripts`; they name the old scratchpad paths. |
| **Uncommitted** | Nothing after the commit that holds this checkpoint. Not pushed. |
| **Owed** | PR #4720 (origin rules in `BulkRecordWriter`): agreed and merged (cb4f72af90). The organization's import policy and registry entry (uac-r2 reviews). A MigrationGuard verdict for `EvaluateActionJobHandler` with rules-engine-r1. Tell ip-module-r1 when 070 is about to be scheduled, when 4f starts, before any rename of the batch lookup. |
| **Open owner questions** | Before the first load: the import identity's extra Read, its field security profile (now with the two IP dates, task 070), and CREATE only on the communication's access record. |

## Slice 10b, steps in order

1. DONE: `MatchSides` (facts of both sides, exact or null), `MatchConfirmations` (pairs, question, file), `DedupeCheck` (a pass that finds the pairs, then the report), `TableDescriptor.NameColumns`, `ParentRecords.TargetOf` and `InvariantCheck.RecordsNamed` (shared).
2. DONE: `PutPairsFileAsync`, `ValidationCheckResult.PairsFile`, `ValidateStage` stores the file and notes its hash; a hash that cannot be noted ends the run.
3. DONE: `PersonQuestion.Match`; `ApproverLines` (`forTheApprover`; `rulesDecidedAtLoad` is a ninth line beside the eight of the note: tell uac-r2); golden report rewritten.
4 to 6. DONE: tests, guard line for `MatchConfirmations` (goes to uac-r2 with the PR), guide, design note.
7. Merge master in, one Opus pass, complete run (`run-034i.ps1`, `size-034i.ps1`), PR, full SHA to uac-r2.

After slice 10: 042 with 043, 4f, 037. For 037 (uac-r2): a loader for the intermediate row, the complete level walk, the regarding pair judged against the real record, own entries in OwnerRoute and the owner census, the environment checks asked again directly before the first write, the suppression in its second pass, and an optional lookup left out of an update is never written empty. New job settings for 022: `Onboarding__ReservedUnits__SecureRecord` and `Onboarding__ReservedUnits__DirectMessages`, the same values as the BFF's. Before the job is deployed anywhere, a BFF build with 0a8d645cbe is live there. The three fallback-team columns wait for 042 and go with 049's live step (fresh dry run to uac-r2, which asks the owner). A BFF build with #4695 goes to a stamp only after SpaarkeMaster 1.6.0.0 is imported there.

## State

- **Last complete run, at 162a748d8e (slice 10a):** ArchTests 5334 (one failure, fixed in 17b9f9f074), BFF 95038 (two time-outs or chance failures, pass alone), job 2532 (75 skipped), Spe 431, BFF integration 428, control plane 5656.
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
