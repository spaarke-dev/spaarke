# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-24 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 168 (no file names in Office save logs) and 169 (DESIGN ONLY: finish part of a Change in the background). Owner 2026-12-24: "1. Yes design it 2. Yes remove them" |
| **Step** | 168: committed as dfc913ba79 on `task/wai-168-office-log-file-names`; new tests pass, and fail on the old code. Full suites and one review running. 169: design written; uac-r2 ruled (C first, B out, A with extra conditions, all in the note) |
| **Status** | in progress |
| **Next Action** | 168: the review found four real gaps; fixes are written but UNCOMMITTED in `C:\wt168` (worker's selected-names line, numbered stored name, email subject, indexing enqueuer, To Do and quick-create names, wider guard, two test cases). When the first full run (task `b7coor79w`) ends, run scratchpad `fix168.ps1`, then commit, `size168.ps1`, PR, merge under the merge rule. 169: wait for the owner's choice |

Also open: PR #4605 from `task/wai-addin-build-paths` (`C:\wt170`): Spaarke.UI.Components/src added to the push paths of deploy-office-addins.yml; merge under the merge rule. The dev add-ins are LIVE at master 95ed14b0dc since 2026-12-24 13:45Z (run 51597106896; Release coordinator: all 65 files match the build; rollback 6cca022eba). Not checked in Outlook or Word; the owner can check the Email tab after reopening the pane (.md attachment; remove a file during upload, then Send).

### Files modified (168, committed, all in `C:\wt168`)
- `src/server/api/Sprk.Bff.Api/`: `Services/Office/{OfficeStorageUploader,OfficeEmailEnricher,OfficeDocumentPersistence,OfficeService}.cs`, `Api/Office/OfficeEndpoints.cs`, `Workers/Office/UploadFinalizationWorker.cs`, `Services/Documents/ContentDedupDetector.cs`, `Services/Email/AttachmentFilterService.cs`: ids + extension instead of names.
- Tests: new `tests/integration/regression/OfficeSaveLogsCarryNoFileNameTests.cs`, new `tests/Spaarke.ArchTests/OfficeLogFileNameGuardTests.cs`; `UploadFinalizationSameNameAttachmentsTests.World` gained a logger constructor.

### Critical Context
168 scope: the Office save, its worker, the duplicate check and the attachment filter. The shared indexing and text-extraction steps after a save (`PostUploadIndexingEnqueuer`, `RagIndexingJobHandler`, `FileIndexingService`, `DocumentIntelligenceService`, `DocumentParserRouter`, ...) STILL log file names: tell the owner plainly and offer it as a follow-up.
169: uac-r2's stated line: filing, owners, Access Permission and every removal stay before the answer; the rest in a durable ADR-004 job. Existing safety nets: share job and email-alignment job every 2 min, stamp job every 5 min; the thread filing sweep is registered DISABLED and dry-run, so the thread step has no automatic repair today.
Local tests on this PC: check that no other session runs `Spaarke.ArchTests` before starting it (system monitor's request, owner OK; after about 30 minutes go ahead with 12 GB free). Run the BFF test project's two halves one after the other; hosts time out when the PC is busy. `Spaarke.Rules.Migration.Tests` fails in a CRLF checkout (stage-backfill.json); it passes with LF and in CI.

## Lanes
- **Build 98 timing leftovers on MAT-000122**: two TEST emails (communications 78611ab1-…, 24f3ec6b-…).
- **167** — merged (#4569, d963bf9500), live on dev in build 98, timed; labels arrive and filing is unchanged.
- **Build 98 timings** — in `notes/164-166-slow-save-and-change.md`.
- **165** — merged, live on dev, timed (16.5 s, was 21.8 s).
- **164** — merged (6cca022eba), confirmed live on the dev site 2026-12-22. Owed: the owner's Outlook check.
- **166 step 1** — merged (#4488), live on dev in build 97. Five rare hand-ons untested: #4485 (ISS-055). Pinned read counts: if they change after the IP module lands, check the extra reads are the new lookups before updating them.
- **166 step 2** — merged (#4515, 27419ebfea) for build 98. Trial merge with master df2e6583fb: 4,301 closest BFF tests and 3,638 ArchTests passed. Rulings, inventory, results: `word-add-in-166-call-inventory.md` in the session group's shared notes folder (kept out of the public repo).
- Expected Change (estimates): build 97 about 244 calls; build 98 about 195-205 calls, 18-20 s, from 264 calls / 28.2 s.

## Open owner questions (none answered yet)
1. 169: check the Dataverse region and moving the server first, or build option A? (recommended: region first)
2. Look into moving the dev BFF closer to Dataverse? (78 ms floor per call; Dataverse region inferred, not confirmed)
3. Save attachments that were not stored with a saved email on their own? (recommended yes)
4. Write up the multi-record design (one document, one main record, link table to others) and the naming design (rules-based per customer, AI only suggests, own project)?
5. Fix #4448 here (HTML email body missing on rebuild: AI suggestions cannot be approved)? (recommended yes)
6. Invoice tab: reuse an already saved email instead of storing another copy? (check with ebilling first)
7. #4453 item 2: tell the user when the first "already saved?" check fails? (recommended: message + Retry, saving still possible)

## Owner decisions
- 2026-12-23 ("Yes both merges"): merge our own PRs without asking when checks are green, the test logs show no failure, and uac-r2 agrees at the exact head where access, ownership, roles or BFF authorization are touched. Fix a failing test that still matters in the same PR; delete one whose subject is gone, with the reason. Deploys, dev data and test emails still need a separate yes.
- 2026-12-22: fix the slow save and Change here; remove "Save again" for emails (Word keeps its own).

## Filed 2026-12-22
#4448 (ISS-052), #4451 (ISS-053, customer staging slot takes queue jobs; check before a stamp takes 165), #4453 (ISS-054, Outlook re-save gaps).

## Dev state
- Dev BFF build 100 (437893234b) is live since 2026-12-24 05:28Z; saves not tested by us on 99 or 100. Dev has no deployment slots.
- Add-in site manifest 1.0.22; "Save again" removal live 2026-12-22 19:52 UTC.

## Other state
- Housekeeping owed: POML 163 + TASK-INDEX row for #3880 (merged #4320).
- Worktrees to remove later (Remove-WorktreeSafe.ps1 only): `C:\wt156`, `C:\wt157`, `C:\wt3880`, `C:\wt4331` (after uac-r2 confirms), then `C:\wt164`, `C:\wt165`, `C:\wt166`, `C:\wt166b`, `C:\wt167` (all merged). `C:\wt160e` is not ours.
- Uncommitted here, leave alone: `.claude/agent-memory/researcher/*`. Stray copies, never commit, delete before merging master: `src/server/api/Sprk.Bff.Api/Api/DocumentPutEmailRefile.cs`, `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs`, `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs`.
- This branch is about 8,300 commits behind master: build code only in fresh master worktrees.

## Other open items (owner's pick)
- D4: delete `DataverseUpdateHandler`. Tasks 125, 126, 128, 135, 090 (`/test-diet`); #3879 follow-up.
- Live checks: 162/162b in Word; DEV `permanentDelete` check (needs go).
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.
