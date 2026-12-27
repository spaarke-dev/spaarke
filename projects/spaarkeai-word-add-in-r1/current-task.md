# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-27 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 172 - filed emails stored in their record's container (owner "We need to build it", 2026-12-27). Design and uac-r2's conditions: `notes/172-filed-email-container-design.md` sections 6 and 7 |
| **Step** | Slice 0 (every attachments-only add checks its container again right before the write), fixing the independent review's findings |
| **Status** | in progress; `C:\wt172`, branch `work/word-add-in-172-filed-email-container` from 8a1fcac69b; commit ada36aa5be, NOT pushed; 2,249 related tests passed on it |
| **Next Action** | Finish the fix below in `RecordContainerResolver.DocumentPointer.cs` (`MayStillStoreBesideEmlAsync`, `DeriveCoreAsync`), add its tests, rerun the suites, then publish size against fresh master, full ArchTests, PR, uac-r2's read at the exact head, merge (standing rule). Then slices 1 and 2, one PR each, two independent reviews each |

### Slice 0 review findings (one Opus pass, done; re-check only the fix)
1. REAL: the save asks about one record (the pick, or C's governing record); the worker's check derives over all the .eml's links and refuses what the save never sees. Email Resolved only to a service request: C's walk throws `container_ancestor_unverifiable`, so the add is accepted and then always fails. Same for a secure pick when C is under a different secure record (ambiguous).
   Fix chosen, for adds NOT beside an archived .eml: when the full derivation is refused with Unverifiable or Stale, decide from the .eml row's own record links without its communication (each resolved live with its secure walk; none = refuse, never "unfiled"). When it is ambiguous (two secure containers), store only if those own links give exactly one secure container and it is the drive. A fault, a secure record without a container, or any other refusal still stores nothing. Tell uac-r2: it departs from "undecided is refused".
2. Tests missing: no archive configured (unchanged / secure / fault), service-request filing (ordinary; becomes secure), .eml linked only through its communication whose record becomes secure, two secure records refused, secure pick with C under another secure record stored. Rename `T172_AnOrdinaryAdd_InTheRecordsOwnBusinessUnitContainer...`: that matter has no unit container, the file goes to the default one.
3. Known limits for the PR: one check per job; a brief Dataverse fault ends the add as failed (saving again works); contact/organization links are not consulted; a C with contradictory filing is refused by the worker after the save accepted.

### Waiting on others
- Owner: Outlook try of task 171 (live on dev in build 104 since 2026-12-27 06:00Z). Tell the Release coordinator the result.

### Task 171
Found on dev 2026-12-26 04:14Z: a Word document emailed from the Word Email tab; the .eml went to `Communication:ArchiveContainerId`, the matter's container is its business unit's, so the add in Outlook was refused (OFFICE_009, nothing saved). The document the owner saw in the matter was the Word original.
Code: `OfficeService.IsEmlInItsCommunicationsArchiveAsync` (used by `AttachmentAddExpectedContainerAsync`: children go beside the .eml when its own communication derives now to that non-secure container and the children cannot be secure-owned); `DocumentUrlIdentityResolution.FindAttachedDocumentsAsync` + `DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(communicationId)` (an attachment whose source document is already in Spaarke with the same size is listed as saved; Read-checked). No client change.
Added after review: the worker asks again right before it stores (`RecordContainerResolver.MayStillStoreBesideEmlAsync`, uac-r2's condition); a re-save filed like its Resolved communication also adds; an attachment's archived copy and its source count once. Tests before the master merge: 489 + 2,202 passed, 7 skipped. Task files 171 (POML, TASK-INDEX) are on this work branch.
Follow-up (owner 2026-12-26: "Yes we need to make this change"): emails filed to a record are stored in that record's container. uac-r2 agrees; we build, they review, two slices, design draft first. Rulings: `filed-email-container-rulings-2026-12-26.md` in the shared notes folder. Bring the owner the plan before building. NOT part of 171.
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
