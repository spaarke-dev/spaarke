# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-16 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log and `notes/handoff-history/2026-12.md` (do not load on recovery).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none active. Task 157 DONE (merged #4356 → 9bed9eab37, 2026-12-16T01:50Z; marked done eb6e56d4a4) |
| **Status** | idle, waiting for the owner's next pick |
| **Next Action** | Confirm the add-in deploy run for 9bed9eab37 succeeded, then ask the owner for the next item (see "Open items") |

## After task 157
- The add-in site deploys from master automatically: the run for 9bed9eab37 was in progress at 01:50Z — confirm with `gh run list --workflow=deploy-office-addins.yml`.
- The BFF part (identity fields, planner rule 5) reaches dev only through uac-r2's deploy, on the owner's go in their session. Then the owner's live checks in new and classic Outlook (Change same/cross type, Clear, C-only notice, filed-to notice, attachment skip, File to record).
- Worktree `C:\wt157` can be removed (Remove-WorktreeSafe.ps1 only) once the deploy is confirmed.

## Other state
- Task 156 live on dev build 89: signed-in no-write probe passed 2026-12-15 (identity-link refusal 400, row unchanged). The delegate-to-communication path was not exercised live (it writes data).
- #3880 merged (#4320); housekeeping owed: POML 163 + TASK-INDEX row.
- uac-r2's #4311 merged (#4347, 483778fe92).
- Worktrees to remove later (Remove-WorktreeSafe.ps1 only): `C:\wt156`, `C:\wt3880`, `C:\wt4331` (after uac-r2 confirms the patch), `C:\wt157`.
- In this main worktree leave `.claude/agent-memory/researcher/*` alone; the untracked `src/.../DocumentPutEmailRefile.cs`, `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs` and `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs` are stray copies (real ones on master): never commit, delete before merging master into this branch.

## Open items (owner's pick)
- Task 144 umbrella (parts 154–157 done): close it or name what's left.
- D4: delete `DataverseUpdateHandler` as its own task. Tasks 125, 126, 128, 135, 090 wrap-up (`/test-diet`); #3879 follow-up.
- Live checks: 162/162b in Word on dev; DEV `permanentDelete` check (needs go).
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.
