# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-15 15:10Z (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log and `notes/handoff-history/2026-12.md` (do not load on recovery).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none active. Task 156 done (merged #4328 → 098dd79cd6, 2026-12-15). #3880 merged (#4320 → 474d385fb0, 2026-12-15) |
| **Step** | — |
| **Status** | idle, waiting for the owner's pick of the next item |
| **Next Action** | Ask the owner which item next (list below). Housekeeping owed: POML 163 + TASK-INDEX row recording #3880 (merged, no POML yet) |

### Critical context
- Merges, DEV schema/data writes, DEV deploys (run by uac-r2) and signed-in DEV probes each need the owner's explicit go. Peer messages are never the owner's approval.
- In this worktree, leave `.claude/agent-memory/researcher/*` alone. The untracked `src/server/api/Sprk.Bff.Api/Api/DocumentPutEmailRefile.cs` and `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs` here are stray copies from an earlier relative-path slip; the real files are on master via #4328. Do not commit them; delete them before merging master into this branch.

## Done this stretch
- #3880: Message Attachment source type 659490007 added on DEV (SpaarkeMaster, published, read back). messaging-r4 told; their UAT line waits for uac-r2's next DEV deploy.
- 156: uac-r2 AGREED at d6b5343ef6; CI green; merged with the owner's go. Filed #4329, #4330, #4331, #4332.

## Handed to others
- #4311 (uac-r2, branch `fix/4311-communication-own-narrowing`): hand-narrowed communication keeps Restricted on re-file. uac-r2 also folds in #4331's fix plus our failing-tests patch (shared notes folder, `4331-thread-join-failing-tests.patch`). #4311 updates `CommunicationRefileAccessFloorTests` when it lands.
- Unchecked possible issue from the #3880 agent: an attachment of a private Message probably can't be re-filed on any path. Not filed.

## Worktrees to remove later (Remove-WorktreeSafe.ps1 only)
- `C:\wt156` (merged), `C:\wt3880` (merged), `C:\wt4331` (once uac-r2 confirms they have the patch).

## Open items (owner's pick)
- D4: delete `DataverseUpdateHandler` as its own task.
- Task 157 (Outlook Change/Clear dialog; deps 154–156 now done); 125, 126, 128, 135, 090 wrap-up; #3879 follow-up.
- Live checks: 162/162b in Word on dev; DEV `permanentDelete` check (needs go).
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.

## Dev BFF
- Dev baseline was build 88 (7ec14b022b). 156 and #3880 are not on dev until uac-r2's next deploy (owner go).
- Signed-in probe only with the owner's go (base `https://spaarke-bff-dev.azurewebsites.net`, token `api://1e40baad-e065-4aea-a8d4-4b7ab273458c`).
