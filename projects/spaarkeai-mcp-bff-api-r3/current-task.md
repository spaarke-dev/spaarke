# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-12
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 029 fix round + 042 + 044 running (`/project-pipeline` Step 5) |
| **Step** | Done + pushed: 001-003, 010-013, 020-028, 030, 040, 041 (024 77f2906eab; 026 8dbf01fb8c; 030 aafd729c64; sizes in decisions.md, project +0.13 MB). 029 (record-create widget) is UNCOMMITTED: built, one opus review found F1 project binds dropped / F1 '&' lookup query lost / F1 commit no-answer shown as failed -> sonnet fix round running (widget files only). Owner accepted locked form during pre-fill (decisions.md). 042 (update tool, opus) and 044 (card confirm mode, sonnet) running in parallel, uncommitted. |
| **Status** | in progress |
| **Next Action** | 029: when fix round reports, run widget jest/tsc/build + BFF filter + full ArchTests + conformance (Git Bash), mark done, commit 029 files (widget folder, RecordCreateWidgetResource.cs, McpModule, McpEndpoints, csproj, CreateRecordTool.cs, Deploy-BffApi.ps1, 3 workflows, run-conformance.sh, pinned tests, notes, defer-issues), measure publish size. 042/044: independent opus review each (042 two passes: caller path), fix, commit. Then 043 (save; deps 022, 041, 042). Deploys 019/039/049 only via uac-r2 with owner go per SHA. |

### Owner decisions 2026-12-13 (all in notes/decisions.md)
- #4249 option A (no file names in UploadSessionManager logs) — done in 026; OBO route paths filed #4270.
- 029 blocker: option A -> task 030 (host-staged files seam) — done.
- 029: form stays locked during the AI pre-fill (as Console); FR-04(b) deviation recorded.
- Earlier: 024 decides on null primary-name column; 027 $ref -> BFF (028); 013/024/025 in mcp-r2's place.

### Open
- Filed: #4258, #4270, #4272 (pre-fill re-run overwrites edits, Console; host mode fixed in 030), #4273, #4274, #4275 (hide Secure Project toggle).
- Reviews owed at PR: uac-r2 caller path (024/026/042, OperationAccessPolicy keys, RecordTableRules vs RecordFieldSets on commit), consolidation-r1 (pre-fill), shared-wizard owners (027/028/030).
- NFR-01 30 s with 30 MB 5-file commit: live run at 039. Redis capacity before 019. gh project scope for Board #2.

## Blockers

**Status**: None for Step 4.2.

---

## Parallel Execution

No agents running. Session cap 4. Commits so far: wave 1 + 012/020 (284ef21b82).

---

## Quick Reference

- **Project**: spaarkeai-mcp-bff-api-r3 · `CLAUDE.md` · `tasks/TASK-INDEX.md`
