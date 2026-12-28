# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-28 (paused for the PC restart, asked by the System monitor session). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 172 - filed emails stored in their record's container (owner "We need to build it", 2026-12-27). Design: `notes/172-filed-email-container-design.md`; section 8 = slice 1 as built, agreed with uac-r2. Private rulings: notes folder `filed-email-container-rulings-2026-12-26.md` |
| **Step** | Parts 1 (#4780) and 2 (#4806, merge 4b9813e656) and the small fix (#4790) are merged. NOW: part 3 (slice 2, emails filed later) |
| **Status** | PAUSED for the PC restart. Slice 2: `C:\wt172d`, branch `work/word-add-in-172-filed-later`, pushed, no PR. Both Opus reviews done, all findings fixed (design note section 9, "Changes after the two reviews"); uac-r2 agreed all of it. 3,988 related tests passed. Rule-removal checks: 6 of 10 fail as they should; "unconfirmed setting gate" SURVIVES (needs a test or a reason: the primary while the setting is unset); 3 worker rules not checked yet (reads where it is, secure meanwhile, fails the job) |
| **Next Action** | Wait for the System monitor to say continue. Then: rebuild and re-run the related tests (`td.sh`, stops on a failed build); a test for the setting gate; `mut2.py` for the 3 worker rules; one Opus re-check of the fix commit with callers and callees; merge newest master; `run172d.sh` (size base = that master, ArchTests with the slot wait); PR with known limits, justification, size; full SHA to uac-r2 (`local_94feedd9-4df1-43b0-b64b-8f530ca3626a`); merge by the standing rule. `Communication:FiledEmailContainerSince` stays unset. Private rulings note: add uac-r2's 2026-12-28 answers |

### uac-r2's conditions before the setting is set anywhere (2026-12-28)
(1) Slice 2 live there, above all the child document without own links and the re-file pass. (2) MoveAlong asks for the primary, or email files are shown never to share an item. (3) The owner's go for that environment.

### Known, outside slice 1
`MoveAlongCoreAsync` only asks whether its target is allowed (two rows on one drive item; not shown for email files; listed in the PR). `NdaIntakeHarness` 321/376 reads only the code `container_ancestor_unverifiable`, so a failed read counts as the verdict (pre-existing; filed as #4808, ISS-057).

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
