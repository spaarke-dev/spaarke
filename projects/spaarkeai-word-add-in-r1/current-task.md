# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-22 (by context-handoff, before an owner-approved Claude Desktop/PC restart). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log and `notes/handoff-history/2026-12.md` (do not load on recovery).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none active. Task 144 (email filing umbrella) CLOSED 2026-12-22 on the owner's UAT pass (5df72f7657, pushed). Task 157 done earlier (#4356). |
| **Status** | idle, waiting for the owner's answers to four decisions (below). Resume only when the owner says so after the restart. |
| **Next Action** | Ask the owner the four open decisions again (below). If "fix the slow save/Change": start with the App Insights breakdown below, find which code makes the per-document Dataverse calls, and propose a task. |

## Owner feedback at 144 close (2026-12-22) — decisions open
1. **Slow save / Change (F3, confirmed server-side, build 94):** Change PATCH `/api/communications/{id}/filing` 28.2 s = 214 Dataverse SDK (Organization.svc) calls, 22.3 s; Office save 21.8 s = 107 SDK calls (12.5 s) + 3 gpt-4o-mini calls (3.7 s) inline. Query: App Insights appId `6a76b012-46d9-412f-b4ab-4905658a9559`, join requests (duration > 10 s) to dependencies by operation_Id. Asked: fix here now or later?
2. **"Save again as a new document" for an email:** the pick is ignored when C is Resolved (task 155 D3, `OfficeDocumentPersistence` EmailFilingAtCreate copies C's filing); either a dedup to the first copy or a second .eml on MAT-000120 (not confirmed which). Link came from task 120, never revisited after 155. Recommended: remove it for emails, keep Change; Word's save-as-new stays. Asked.
3. **Multi-record filing (new ask):** today one record per save (`SaveRequest.TargetEntity` single); only C's filing holds several (primary direct + `sprk_related*`, mirrored by 154). Recommended: one document linked to several records (an "Add another record" list in the Change dialog/save form, one primary deciding owner/access/container), not copies; needs uac-r2 review. Asked.
4. **Document naming convention service (new ask):** none exists; at least six server writers set `sprk_documentname` (Office save, CommunicationService, IncomingCommunicationProcessor, MessageAttachmentMaterializer, Compose, Finance). Recommended: one server naming service, per-customer policy, pane previews. Conflicts with the 2026-09-15 rule "a typed name is never changed automatically" — override or constrain? Likely its own project. Asked.

## Dev state
- Dev BFF build 95 (e78fd50b83) LIVE 2026-12-22T15:40:53Z; uac-r2's 30-minute gate result not yet received. Builds 90–94 gated PASS; signed-in no-write identity probe passed on 90, 91, 92, 93, 94 (not yet run on 95; needs the owner's go per build).
- Add-in site: manifest 1.0.22, `outlook/refile-dialog.html` live; no package reinstall needed for 157.

## Other state
- #3880 merged (#4320); housekeeping owed: POML 163 + TASK-INDEX row.
- Worktrees to remove later (Remove-WorktreeSafe.ps1 only): `C:\wt156`, `C:\wt3880`, `C:\wt4331` (after uac-r2 confirms the patch), `C:\wt157`.
- In this main worktree leave `.claude/agent-memory/researcher/*` alone; the untracked `src/.../DocumentPutEmailRefile.cs`, `tests/Spaarke.ArchTests/EmailDocumentLookupWriteGuardTests.cs` and `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs` are stray copies (real ones on master): never commit, delete before merging master into this branch.
- This branch is ~8,300 commits behind origin/master (project files only change here); merge master before any code work in this worktree.

## Other open items (owner's pick)
- D4: delete `DataverseUpdateHandler` as its own task. Tasks 125, 126, 128, 135, 090 wrap-up (`/test-diet`); #3879 follow-up.
- Live checks: 162/162b in Word on dev; DEV `permanentDelete` check (needs go).
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.
- Open quality alert #2866 (weekly duplication sweep), not ours, untouched.
