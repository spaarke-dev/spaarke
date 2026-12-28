# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-28 02:35 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 172 - filed emails stored in their record's container (owner "We need to build it", 2026-12-27). Design: `notes/172-filed-email-container-design.md`; section 8 = slice 1 as built, agreed with uac-r2. Private rulings: notes folder `filed-email-container-rulings-2026-12-26.md` |
| **Step** | Part 1 merged (#4780, 348757fa17). Small fix merged (#4790, 6899aa1dbb; uac-r2, provisioning-r1 and the Release coordinator told). NOW: part 2 (slice 1), fix the second review's findings A, B, C. Then part 3 (slice 2, filed later) |
| **Status** | Part 2: `C:\wt172b`, branch `work/word-add-in-172-first-write`, bb78fddfd8, master 6899aa1dbb merged in, clean, NOT pushed. At that SHA: full BFF suites 87,822 passed, 0 failed, 49 skipped; size 45.797 vs 45.787 MB. Complete ArchTests running (task `bmi1v1doy`, log scratchpad `b/full-arch.log`): do not edit `C:\wt172b` before it ends, it scans the sources |
| **Next Action** | Fix A, B, C and the format error below in `C:\wt172b`; targeted tests; commit; affected suites plus ArchTests again; one scoped re-check of the fix diff (both full review passes are used); push, PR with known limits and component justification, uac-r2 at the full SHA; merge by the standing rule |

### Findings of the second review (confirmed in the code, NOT fixed yet)
- **A (F1).** `IncomingCommunicationProcessor.IsPermanentContainerRefusal` (~2476) and the 409 filter in `CommunicationPostSendJobHandler` (~432) read only the code `container_ancestor_unverifiable`. With an InnerException it is a failed read, so the file is dropped (capture) or the job poisoned (post-send) instead of retried. Fix: permanent only when `InnerException is null`; the handler excludes the same case so its general catch retries. One helper on `RecordContainerResolver` for both. Tests: processor-level (fault on the second service-request read: retried, file not refused) and handler-level (`CommunicationPostSendTests`, `h.UploadFault`). Also judge `NdaIntakeHarness` 321/376 and `RecordContainerResolver.DocumentPointer.cs` ~875, which read only the code.
- **B (F1).** `DocumentContainerRelocator.RecheckBeforeRepointAsync` (~1100) only asks `Allows(target)`; a narrowing while the bytes are copied is not seen, because the record's container stays allowed. Fix: when the target came from the derivation's own primary (call ~994, no `expectedTargetContainer`), also require `now.PrimaryContainer` = target; null stops the move. The move-along call (~3370) has an explicit target. Test: narrowed between the two derivations.
- **C (F2/F4).** `LevelFiling` (`RecordContainerResolver.FiledEmail.cs` ~338) lacks `sprk_regardingservicerequest`, so an event, thread, to-do or memo under a service request counts as narrowed although all is Standard, and a Restricted matter above a request named only in the lookup is not asked. Fix: add `sprk_regardingservicerequest -> sprk_servicerequest` to every table of `LevelFiling` (the walk selects only columns that exist). Tests: `AddThread` in `FiledEmailContainerTests` with the real shape (pair id as the writer stamps it); event and thread under a service request, Standard and with a Restricted matter above. State in design section 8: a per-user master thread's pair (a systemuser id) counts as narrowed, fail-safe.
- **Format:** `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/OutboundAttachmentArchiveTests.FiledEmailContainer.cs` lines 64-66, 4 spaces too many.

## Open owner questions
1. Go for a signed-in, READ-ONLY count on dev of attachment copies that are more open than their source document (uac-r2 asked for it). Asked 2026-12-28, no answer. Repairing them is a separate question.
2. Task 171: the owner's Outlook try on build 104 (live since 2026-12-27 06:00Z); report the result to the Release coordinator.
3. Move the dev server closer to Dataverse (dev Dataverse East US, server West US 2)?
4. Write up the multi-record and naming designs? (cloud session "Configurable document naming service" exists)
5. Invoice tab: reuse an already saved email? (ask ebilling first) · #4453 item 2: message + Retry when the first "already saved?" check fails (recommended) · #4626 how an attachment quote is checked · remaining file-name logs (#3465).

## Then
- **Slice 2 (part 3):** `SecureChildReconciliationJob` re-file pass and `DocumentContainerRelocator`, purpose Refile, source types 659490003/659490004; uac-r2's conditions A to E (design section 7); two independent reviews; not live before slice 1.
- Turning on `Communication:FiledEmailContainerSince` on dev, and moving existing emails, each need the owner's go (count and dry run first).
- uac-r2 fixes the shared rule (`InheritedAccessPermission.ResolveAsync` ranks only top records) and takes the Compose item, using `SourceDocumentAccessPermission.ReadAsync`. Keep both out of our PRs. Add uac-r2's 2026-12-28 answers to the private rulings note.
- 169 (ACME): provisioning-r1 plans the update without the add-ins, with #4790, and tells us when it has the new API; then time one save and one Change there (owner approved, made-up email through the API, only if our sign-in works), record in `notes/169-change-background-finish-design.md`, ask about option A.
- #2625: field-mapping-r1 may send a design to review.

## Critical context
Local tests on this PC: only one session runs `Spaarke.ArchTests` at a time (after about 30 minutes of waiting go ahead with 12 GB free). Run the BFF test project's two halves one after the other. `Spaarke.Rules.Migration.Tests` fails in a CRLF checkout (stage-backfill.json); it passes with LF and in CI. Scratchpad scripts: `t.sh "<filter>"` (build + test `C:\wt172b`), `run172b.sh` (full run), `size172b.ps1` (base = 6899aa1dbb).

## Housekeeping
- Untracked strays in this worktree must never be committed, delete before merging master: `src/server/api/Sprk.Bff.Api/Api/DocumentPutEmailRefile.cs`, `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs`, `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs`. Leave `.claude/agent-memory/researcher/*` alone. This branch is thousands of commits behind master: build only in fresh worktrees.
- Merged worktrees to remove with `Remove-WorktreeSafe.ps1`: `C:\wt156`, `C:\wt157`, `C:\wt3880`, `C:\wt4331` (after uac-r2 confirms), own `C:\wt164` to `C:\wt167`, `C:\wt172`, `C:\wt172c`; later `C:\wt172b`. `C:\wt160e` and `C:\wt196*` are not ours.
- POML 163 and the TASK-INDEX row for #3880 (merged #4320).
- Owner's later picks: D4 (delete `DataverseUpdateHandler`), tasks 125, 126, 128, 135, 090, #3879 follow-up, 162/162b live checks in Word, 164's owner Outlook check, two Email-tab checks (.md attachment; remove a file during upload, then Send), DEV `permanentDelete` check, pending deploys (CommunicationConnections 1.8.0, RegardingResolver 1.6.12, code pages, dev backfill, ACME 1.3.8.0).
- Test leftovers on dev on MAT-000122: communications 78611ab1-e8fe-f111-a2cf-002248359bb2 and 24f3ec6b-41ff-f111-a2cf-002248359bb2, document 2ff3ec6b-41ff-f111-a2cf-002248359bb2, one review event.
- Owner decisions 2026-12-22 to 2026-12-25 (merge rule, 170, "Leave them"): project `CLAUDE.md` and git log of this file.
