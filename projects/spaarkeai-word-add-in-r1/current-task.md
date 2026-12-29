# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-28 (late evening). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | #4848 (ISS-058): a first Outlook save whose attachments are not all saved is retried for the missing ones and ends Failed with their names. Owner's go 2026-12-28: "1. Yes fix it 2. Yes count them 3. Yes delete it" |
| **Step** | Worktree `C:\wt4848`, branch `work/word-add-in-4848-attachments-not-saved` (from master after #4847). Built, NOT committed or pushed: `Workers/Office/UploadFinalizationWorker.cs`, new `UploadFinalizationAttachmentsNotSavedTests.cs`, a hook `OwnerTeams` in `UploadFinalizationSameNameAttachmentsTests.World`. First related test run was still going at this checkpoint |
| **Next Action** | 1. Read the test result (`/tmp/t48-1.log` to `-3.log`; script `t48.sh "<filter>" ...` in the scratchpad: builds once, runs the filters side by side). 2. Add uac-r2's points below. 3. Remove each rule in turn; one Opus review; `dotnet format whitespace` on changed files; related tests; both BFF halves one after the other; size vs master; ArchTests by the slot rule. 4. PR "Closes #4848"; send uac-r2 the full SHA; merge by the standing rule |

### uac-r2's points for #4848 (each needs a test)
1. A retry uses the owner team, container and Access Permission that hold for the parent document at that moment, not the first try's. Unreadable: nothing is created.
2. No second child for an attachment already stored (test exists).
3. Parent moved, made secure or deleted between the tries: the child follows it as it is now, or isn't created.
3. The person who saved lost access: the same answer as a first save.

Today the worker takes owner team, filing and Access Permission from the queued payload; `WhereTheEmlIsAsync` only re-checks the container when the `.eml`'s item id changed. An attachments add already reads the `.eml` row's own filing, owner and level (`EmailAttachmentAddPlanner.FilingOf` + `EmailFilingAtCreate.CopyOfEmlFiling`, `OfficeService.cs` about 1040) and asks `RecordContainerResolver.MayStillStoreBesideEmlAsync` right before it stores. Plan: a retry of a first save does the same. Watch: `FilingOf` is null for an `.eml` with no filing lookups, but that row can still hold a narrowed level.

### Decided for #4848
- No add-in change, no package: the pane already names missing attachments after a save (about 30 seconds of checks) and when the email is reopened. **Earlier texts saying Outlook doesn't tell the user are wrong**: the owner is told; still to correct: issue #4848, ISS-058, design note 172 section 9.
- File names go only in the job row's `sprk_errormessage`, never in a log, an exception message or the dead letter.
- To file separately: an attachment's document is created but the update after it fails, so a later try counts it as saved and it is never profiled or indexed.

### Done today
- Count on dev (read-only): 0 attachment copies more open than their source; nothing to repair. In git say only "existing attachment copies on dev were checked, nothing to repair". Another environment that sent emails with attachments on an older build needs the same count once, on the owner's go there; keep the query (`dv.py`, `m1.py`, `m2.py` in %TEMP%).
- `C:\wt172d` removed.

### Task 172
All parts merged (#4780, #4790, #4806, #4847); part 3 waits for build 109. `Communication:FiledEmailContainerSince` is unset everywhere. Before it is set anywhere: slice 2 live there, dry-run count, the owner's go for that environment, the owner knows the reach limits; to stop, a future date, never unset. Known limits: design note section 9.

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
