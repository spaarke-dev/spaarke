# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-28 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 172 - filed emails stored in their record's container (owner "We need to build it", 2026-12-27). Design and uac-r2's conditions: `notes/172-filed-email-container-design.md` sections 6 and 7 |
| **Step** | Part 1 (slice 0) MERGED: #4780, 348757fa17, 2026-12-28 01:44Z; not yet on dev. Part 2 (slice 1, first write): both reviews done, fixes in progress. Part 3 (slice 2, filed later): not started |
| **Status** | Part 2 is in `C:\wt172b`, branch `work/word-add-in-172-first-write` (on top of a78af80732, so merge master before the PR), local WIP commits, NOT pushed |
| **Next Action** | (1) Run `~FiledEmail`, `~OutboundAttachmentArchive`, `~CommunicationServiceArchiveAttachmentItem`, `~OfficeSavePickPathSecureOwnerContainer`. (2) When uac-r2 answers, code the held items below. (3) Format check, commit, merge master, both BFF halves, ArchTests, publish size, scoped re-check of the fixes, push, PR, ask uac-r2 at the full SHA |

### Part 2: fixes done after the reviews
- Attachment copies of a sent email: a narrowed source's copy goes to the archive and carries its level (`CommunicationService.ArchiveOutboundAttachmentsAsync`).
- The level walk: a record above the email whose regarding pair names a record none of its lookups names counts as narrowed.
- The derivations read the communication once (`RowRead` in `RecordContainerResolver.cs`); this answers the one failing test of the full run.
- Adding attachments beside an .eml in its record's container is allowed (`IsWhereSpaarkeStoresTheEmailAsync`: the archive, or the primary container). `archiveOnly` is gone.
- Test worlds answer only the requested columns (`OnlyRequestedColumns`); new cases for threads, events, the start time itself, attachment copies.

### Part 2: held for uac-r2's answer (asked 2026-12-28 in two messages)
1. Narrowed email or file: primary = archive, setting set or unset (their 2a; it changes one existing move, a re-file across units).
2. Email older than the start date: today's order, not the archive. One rule: narrowed = archive; else preferred container; else today's order.
3. Level untellable: the mover moves nothing (undecidable); the first write still uses the archive; downloads unaffected.
4. First write: exactly `container_ancestor_unverifiable` from the governing record = archive; every other refusal and fault throws. Case: a work assignment made from the email itself.
Also required by uac-r2: test Email, Message and empty type; correct the design text in the same PR; files already in the record's container stay readable with the setting unset (test); narrowed + unset, way back and mover run twice, second run moves nothing (part 3 test). Their point (a) on #4780: a record made ordinary between save and store keeps its former container; propose accepting it (the files stay beside their .eml, the stricter side). Point (b): tests for a service request under a secure matter and a stale copy whose live record is secure.
Known limits to list in the PR: no second check before a sent email's rows are created; two extra reads per email document even when unset.

### Check results
Part 2 at e9df86c289 (before the fixes): BFF 87,620 passed, 1 failed (the read count, fixed since), 49 skipped; publish size 45.771 MB against 45.761 MB; ArchTests not run. The last targeted run after the fixes: 209 passed, 1 failed (wrong column in the test, corrected since, not rerun).

### Waiting on others
- uac-r2: the answer above.
- Owner: Outlook try of task 171 (live on dev in build 104 since 2026-12-27 06:00Z). Tell the Release coordinator the result.
- provisioning-r1: ACME update is planned WITHOUT the add-ins (customer directory 240c not built). They tell us when ACME has the new API; then the approved timing (below), straight against the API, only if our sign-in works there.

### Task 171
Found on dev 2026-12-26 04:14Z: a Word document emailed from the Word Email tab; the .eml went to `Communication:ArchiveContainerId`, the matter's container is its business unit's, so the add in Outlook was refused (OFFICE_009, nothing saved). The document the owner saw in the matter was the Word original.
Code: `OfficeService.IsEmlInItsCommunicationsArchiveAsync` (used by `AttachmentAddExpectedContainerAsync`: children go beside the .eml when its own communication derives now to that non-secure container and the children cannot be secure-owned); `DocumentUrlIdentityResolution.FindAttachedDocumentsAsync` + `DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(communicationId)` (an attachment whose source document is already in Spaarke with the same size is listed as saved; Read-checked). No client change.
Added after review: the worker asks again right before it stores (`RecordContainerResolver.MayStillStoreBesideEmlAsync`, uac-r2's condition); a re-save filed like its Resolved communication also adds; an attachment's archived copy and its source count once. Tests before the master merge: 489 + 2,202 passed, 7 skipped. Task files 171 (POML, TASK-INDEX) are on this work branch.
169 (Acme): when the Release coordinator reports an Acme update containing #4462, #4488, #4515, #4569, time one save and one Change there (approved; made-up email through the API), then ask about option A.

PR #4605 (shared UI library in the add-in build paths) is merged, 36e1782103. The dev add-ins are LIVE at master e25dd1a715 (contains #4680) since 2026-12-26 02:51Z (run 51886207716; Release coordinator: all 66 public files match the build). Sign-in after the shared sign-in change (#4118): the owner confirmed on 2026-12-26 that the pane signs in, in both Outlook and Word. Saves and the Email tab not checked there; the owner can check the Email tab after reopening the pane (.md attachment; remove a file during upload, then Send).

### Critical Context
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
1. 169: build option A? (decide after the Acme timing)
2. Look into moving the dev BFF closer to Dataverse? (dev Dataverse is East US, the server West US 2; Acme and Model 1 Prod are both West US)
3. Save attachments that were not stored with a saved email on their own? (recommended yes)
4. Write up the multi-record design (one document, one main record, link table to others) and the naming design (rules-based per customer, AI only suggests, own project)?
6. Invoice tab: reuse an already saved email instead of storing another copy? (check with ebilling first)
7. #4453 item 2: tell the user when the first "already saved?" check fails? (recommended: message + Retry, saving still possible)

## Owner decisions
- 2026-12-25 ("Leave them", 170 follow-up): the older stored emails on dev stay unchanged; closed, do not ask again (private 170 review note).
- 2026-12-25 ("Yes all three", 170): Quick Save uses a suggestion only when the engine would file by itself; every task found in a sent message waits for approval; the demo welcome email is stored without its password and kept out of AI.
- 2026-12-24 ("Yes, sent too", 170): the AI also reads the text of sent HTML emails; undated follow-ups found there become tasks without approval, as for plain-text sent emails.
- 2026-12-23 ("Yes both merges"): merge our own PRs without asking when checks are green, the test logs show no failure, and uac-r2 agrees at the exact head where access, ownership, roles or BFF authorization are touched. Fix a failing test that still matters in the same PR; delete one whose subject is gone, with the reason. Deploys, dev data and test emails still need a separate yes.
- 2026-12-22: fix the slow save and Change here; remove "Save again" for emails (Word keeps its own).

## Filed 2026-12-22
#4448 (ISS-052), #4451 (ISS-053, customer staging slot takes queue jobs; check before a stamp takes 165), #4453 (ISS-054, Outlook re-save gaps).

## Dev state
- Dev BFF build 102 (e25dd1a715) is live since 2026-12-26 02:55Z (Release coordinator read-back; 30-minute watch to 03:25Z, writes again only on failure). Saves not tested by us since build 98. Rollback: build 101 (421a7378f5). Dev has no deployment slots.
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
