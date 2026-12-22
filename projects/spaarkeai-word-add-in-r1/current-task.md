# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-22 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Tasks** | 164 (remove email "Save again"), 165 (save enrichment to a background job), 166 (fewer Dataverse calls on Change) |
| **Status** | 165 merged (#4462, 4bddecfae8), not deployed. 164: PR #4467, owner approved the merge 2026-12-22, one advisory check still running. 166 step 1: with uac-r2 |
| **Next Action** | 164: merge #4467 at 31f5091b85 once its last check passes, confirm the add-in deploy run, then POML + TASK-INDEX. 165: ask for a dev BFF deploy (uac-r2 runs it), then time a save. 166: send uac-r2 the repeat numbers |

## Lanes
- **165** — merged 2026-12-22 (PR #4462, 4bddecfae8). Owed: dev BFF deploy (owner's go), then time a new email save (was 21.8 s).
- **164** — `C:\wt164`, `task/wai-164-remove-email-save-again`, 31f5091b85. Reviewed, 4 findings fixed, fix diff re-checked by the main session. PR #4467. Merge only on the owner's go; merging deploys the add-in site to dev (no manifest change). Then a live Outlook check.
- **166 step 1** — `C:\wt166`, `task/wai-166-change-filing-fewer-reads`: built, not pushed; keep HEAD at df14e6973a until uac-r2's two passes are back. An agent is repeating the fail-before runs, Secure-move read counts and the timed-out test class (no commits). After the passes: add a log line for a fault not raised because the cap came first (type and table only) with tests for both orders, plus their findings, then push + PR. R3 reader test: edit in step 2 only, under uac-r2's B4 limits (one separately named id comparison on a found, cached team; nothing found reads fresh; the reconciler pass is not a caller).
- **166 step 2** — separate PR after step 1 passes: one family walk, approved repeats, S19 parallel reads. Binding rulings and the call inventory: `word-add-in-166-call-inventory.md` in the session group's shared notes folder (kept out of the public repo).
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
- Add-in site manifest 1.0.22.

## Other state
- Housekeeping owed: POML 163 + TASK-INDEX row for #3880 (merged #4320).
- Worktrees to remove later (Remove-WorktreeSafe.ps1 only): `C:\wt156`, `C:\wt157`, `C:\wt3880`, `C:\wt4331` (after uac-r2 confirms), then 164-166 after their merges. `C:\wt160e` is not ours.
- Uncommitted here, leave alone: `.claude/agent-memory/researcher/*`. Stray copies, never commit, delete before merging master: `src/server/api/Sprk.Bff.Api/Api/DocumentPutEmailRefile.cs`, `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs`, `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs`.
- This branch is about 8,300 commits behind master: build code only in fresh master worktrees.

## Other open items (owner's pick)
- D4: delete `DataverseUpdateHandler`. Tasks 125, 126, 128, 135, 090 (`/test-diet`); #3879 follow-up.
- Live checks: 162/162b in Word; DEV `permanentDelete` check (needs go).
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.
