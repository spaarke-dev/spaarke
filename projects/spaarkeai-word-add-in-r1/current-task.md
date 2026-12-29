# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-29 (evening). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | #4858, then #4868. Owner's go 2026-12-29: "Fix both". Both go into the SAME dev build |
| **Step** | #4858: PR #4924 open at 709e127126 (C:\wt4858, branch work/word-add-in-4858-own-job-key); one Opus review, the full local run (scratchpad bff58.out, arch58.out) and CI running. #4868: code written, NOT built or tested, WIP commit in C:\wt4868 (branch work/word-add-in-4868-redelivery, on top of #4858's branch) |
| **Next Action** | 1) #4858: read review, local run, CI; post results on the PR; full SHA to uac-r2; merge with --merge after its yes. 2) #4868: build, fix worker tests whose world lacks the picked record, add the tests of uac-r2's conditions (private file word-add-in-4858-4868-conditions.md in the shared notes folder), widen the MayStillStoreBesideEmlAsync summary to first saves, operator text (docs/architecture/background-workers-architecture.md: a dead-lettered save is sent again with Attempt 2 or higher, or the person saves again), PR, one Opus pass, SHA to uac-r2, merge. 3) Tell the Release coordinator both belong in one build. After the build: two test users save one marked email (ask the owner first) |

### Decided for #4848
- No add-in change, no package: the pane already names missing attachments after a save and when the email is reopened (issue and notes corrected).
- File names go only in the job row's `sprk_errormessage`, never in a log, an exception message or the dead letter.
- Filed, older: #4857 (ISS-059, stored attachment never completed), #4858 (ISS-060, two people's saves of one email share the message key; suggest it to the owner as the next fix).

### Done today
- Count on dev (read-only): 0 attachment copies more open than their source; nothing to repair. In git say only "existing attachment copies on dev were checked, nothing to repair". Another environment that sent emails with attachments on an older build needs the same count once, on the owner's go there; keep the query (`dv.py`, `m1.py`, `m2.py` in %TEMP%).
- `C:\wt172d` removed.

### Task 172
All parts merged (#4780, #4790, #4806, #4847); part 3 is in build 109 (we agreed 2026-12-28; going back to 108 is safe while the setting is unset). `Communication:FiledEmailContainerSince` is unset everywhere. Before it is set anywhere: slice 2 live there, dry-run count, the owner's go for that environment, the owner knows the reach limits; to stop, a future date, never unset. Known limits: design note section 9.

## Open owner questions
1. Task 171: the owner's Outlook try on build 104 (live since 2026-12-27 06:00Z); report the result to the Release coordinator.
2. Move the dev server closer to Dataverse (dev Dataverse East US, server West US 2)?
3. Write up the multi-record and naming designs? (cloud session "Configurable document naming service" exists)
4. Invoice tab: reuse an already saved email? (ask ebilling first) · #4453 item 2: message + Retry when the first "already saved?" check fails (recommended) · #4626 how an attachment quote is checked · remaining file-name logs (#3465).

## Then
- Turning on `Communication:FiledEmailContainerSince` on dev, and moving existing emails, each need the owner's go (count and dry run first).
- uac-r2 fixes the shared rule (`InheritedAccessPermission.ResolveAsync` ranks only top records) and takes the Compose item, using `SourceDocumentAccessPermission.ReadAsync`. Keep both out of our PRs. Add uac-r2's 2026-12-28 answers to the private rulings note.
- 169 (ACME): provisioning-r1 plans the update without the add-ins, with #4790, and tells us when it has the new API; then time one save and one Change there (owner approved, made-up email through the API, only if our sign-in works), record in `notes/169-change-background-finish-design.md`, ask about option A.
- #2625: field-mapping-r1 may send a design to review.

## Critical context
Local tests on this PC: only one session runs `Spaarke.ArchTests` at a time (after about 30 minutes of waiting go ahead with 12 GB free). Run the BFF test project's two halves one after the other. `Spaarke.Rules.Migration.Tests` fails in a CRLF checkout (stage-backfill.json); it passes with LF and in CI. Scratchpad: `t48.sh`; `run172d.sh`, `re172d.sh`, `size172d.ps1`, `arch-count.ps1` still name `C:\wt172d`: change the path to `C:\wt4848`.

## Housekeeping
- Untracked strays in this worktree must never be committed, delete before merging master: `src/server/api/Sprk.Bff.Api/Api/DocumentPutEmailRefile.cs`, `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs`, `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs`. Leave `.claude/agent-memory/researcher/*` alone. This branch is thousands of commits behind master: build only in fresh worktrees.
- Worktrees to remove with `Remove-WorktreeSafe.ps1` (no time limit): `C:\wt4331` (after uac-r2 confirms), `C:\wt4848` after its PR merges. `C:\wt160e` and `C:\wt196*` are not ours.
- POML 163 and the TASK-INDEX row for #3880 (merged #4320).
- Owner's later picks: D4 (delete `DataverseUpdateHandler`), tasks 125, 126, 128, 135, 090, #3879 follow-up, 162/162b live checks in Word, 164's owner Outlook check, two Email-tab checks (.md attachment; remove a file during upload, then Send), DEV `permanentDelete` check, pending deploys (CommunicationConnections 1.8.0, RegardingResolver 1.6.12, code pages, dev backfill, ACME 1.3.8.0).
- Test leftovers on dev on MAT-000122: communications 78611ab1-e8fe-f111-a2cf-002248359bb2 and 24f3ec6b-41ff-f111-a2cf-002248359bb2, document 2ff3ec6b-41ff-f111-a2cf-002248359bb2, one review event.
- Owner decisions 2026-12-22 to 2026-12-25 (merge rule, 170, "Leave them"): project `CLAUDE.md` and git log of this file.

## Open question to the owner

- #4916 (when queuing the profile and index jobs fails, the retry skips them): fix after these two (recommended), or not now?
