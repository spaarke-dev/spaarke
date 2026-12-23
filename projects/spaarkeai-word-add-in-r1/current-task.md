# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-22 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Tasks** | 164 (remove email "Save again"), 165 (save enrichment to a background job), 166 (fewer Dataverse calls on Change) |
| **Status** | 164 merged and live on the dev add-in site (#4467). 165 merged (#4462), in dev build 96 candidate `677b7e8079`, LIVE on dev since 2026-12-23 06:20:57 UTC per uac-r2 (no signed-in probe by us; gate PASSED, build 97 with 166 step 1 being prepared). 166 step 1 merged (#4488, 1411adf3a6), not deployed; step 2 with uac-r2 for review (a390ca3ebc, local) |
| **Next Action** | uac-r2's pass 1 on e35269b9a9 asked for changes (a capped shared walk could leave a removal to the two-minute job; test gaps). The fix is committed as a390ca3ebc on `task/wai-166b-change-filing-one-walk` (`C:\wt166b`, not pushed); keep that head still for pass 2. Checks done on it and sent to uac-r2: BFF 68,585 passed, 2 time-outs that pass alone, ArchTests 3,636, size +0.005 MB. Accepted by uac-r2. WAITING for its pass 2; then apply `word-add-in-166b-document-listing-test.patch` (shared notes folder) in `C:\wt166b` with any pass 2 fixes, commit, send the new head, then push and PR (body draft: scratchpad `pr166b.md`, filled in) and the owner's merge go. Build 97 (166 step 1) waits for the owner's go in uac-r2's session. Open owner question: may I save one test email on dev and change its matter three times on builds 96 and 97 to time it. Outlook check of 164 (owner) |

## Lanes
- **165** — merged (4bddecfae8). Owed: time a new email save on build 96 (was 21.8 s), with the owner's go (asked 2026-12-23, with a few Change filings before and after build 97 for uac-r2's comparison).
- **164** — merged (6cca022eba), confirmed live on the dev site 2026-12-22. Owed: the owner's Outlook check.
- **166 step 1** — merged 2026-12-23 (#4488, 1411adf3a6; uac-r2 has the SHA). Goes to dev with the build after 96; uac-r2 compares the route's times there. Five rare hand-ons untested: #4485 (ISS-055). Pinned read counts unchanged after onboarding #4486; if they change after the IP module lands, check the extra reads are the new lookups before updating them. `C:\wt166` can be removed.
  - R3 reader test: edit in step 2 only, under uac-r2's B4 limits.
- **166 step 2** — source done except the parts left out on purpose (S19, the record-type repeat); reads per Change 159→118 (ordinary), 220→204, 226→204, 225→178 in the tests. Own PR; merge needs the owner's go. Rulings, inventory, progress and owed tests: `word-add-in-166-call-inventory.md` in the session group's shared notes folder (kept out of the public repo).
- Expected Change time after both steps: about 18-20 s, from 28 s.

## Open owner questions (none answered yet)
1. Change: finish part of the work after the user sees "done"? (recommended: yes, design it; uac-r2 must agree too)
2. Look into moving the dev BFF closer to Dataverse? (78 ms floor per call; Dataverse region inferred, not confirmed)
3. Save attachments that were not stored with a saved email on their own? (recommended yes)
4. Write up the multi-record design (one document, one main record, link table to others) and the naming design (rules-based per customer, AI only suggests, own project)?
5. Fix #4448 here (HTML email body missing on rebuild: AI suggestions cannot be approved)? (recommended yes)
6. Invoice tab: reuse an already saved email instead of storing another copy? (check with ebilling first)
7. #4453 item 2: tell the user when the first "already saved?" check fails? (recommended: message + Retry, saving still possible)

## Owner decisions
- 2026-12-22: fix the slow save and Change here; remove "Save again" for emails (Word keeps its own).

## Filed 2026-12-22
#4448 (ISS-052), #4451 (ISS-053, customer staging slot takes queue jobs; check before a stamp takes 165), #4453 (ISS-054, Outlook re-save gaps).

## Dev state
- Dev BFF build 95 (e78fd50b83) is live, gate PASS (uac-r2). Signed-in identity probe not run on 95 (owner's go per build). Dev has no deployment slots.
- Add-in site manifest 1.0.22; "Save again" removal live 2026-12-22 19:52 UTC.

## Other state
- Housekeeping owed: POML 163 + TASK-INDEX row for #3880 (merged #4320).
- Worktrees to remove later (Remove-WorktreeSafe.ps1 only): `C:\wt156`, `C:\wt157`, `C:\wt3880`, `C:\wt4331` (after uac-r2 confirms), then 164-166 after their merges. `C:\wt160e` is not ours.
- Uncommitted here, leave alone: `.claude/agent-memory/researcher/*`. Stray copies, never commit, delete before merging master: `src/server/api/Sprk.Bff.Api/Api/DocumentPutEmailRefile.cs`, `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs`, `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs`.
- This branch is about 8,300 commits behind master: build code only in fresh master worktrees.

## Other open items (owner's pick)
- D4: delete `DataverseUpdateHandler`. Tasks 125, 126, 128, 135, 090 (`/test-diet`); #3879 follow-up.
- Live checks: 162/162b in Word; DEV `permanentDelete` check (needs go).
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.
