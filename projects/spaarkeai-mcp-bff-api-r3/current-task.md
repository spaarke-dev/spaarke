# Current Task State

> **Last Updated**: 2026-12-22
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target <= 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Deploys 019 / 039 / 049 to DEV (`/project-pipeline` Step 5) |
| **Step** | All build tasks are done and pushed (001-003, 010-013, 020-030, 040-044; 043 = 93c2ca4d95). Nothing is deployed. |
| **Status** | in progress: bringing the branch up to master before any deploy |
| **Next Action** | Merge origin/master (802 commits behind at 481aec134f). Conflicts: `.claude/patterns/CAPABILITY-INDEX.md`, `DataverseUpdateRecordHandler.cs` (master changes must be carried into `RecordUpdateService`), `RouteAuthorizationGuardTests.Mcp.cs`, `McpHostContractTests.cs`. Then the gates: BFF build, Sprk.Bff.Api.Tests `Mcp|Record(|FrozenBytes`, full ArchTests, conformance (Git Bash, MCP_SKIP_WIDGET=1), widget jest/tsc/build. Then a new owner go for the new SHA, and the request to uac-r2. |

### Deploy facts (2026-12-22)
- The 2026-12-14 deploy request never reached uac-r2 (`local_94feedd9-4df1-43b0-b64b-8f530ca3626a`): not in its transcript or notes.
- The owner's go of 2026-12-14 names SHA 412bcb7c7b. DEV is on build 95 (e78fd50b83), so that SHA would regress DEV. Do not deploy it; a new SHA needs a new go.
- uac-r2 builds each candidate from the previous live build plus master, so the branch probably needs a PR merged to master first (uac-r2 to confirm).
- Rules-engine task 414 plans a large DEV data load after the build 95 gate; agree the window through uac-r2.

### After the deploys
- Live checks per POML 019/039/049: tool list, Copilot Chat and Cowork end to end, routing eval by hand, NFR-01 30 s with a 30 MB 5-file commit (039), 20-page pre-fill timing, #4242 memory.
- 080 docs (main session, touches `.claude/`; include 043's reason codes), then 090 wrap-up (fix project CLAUDE.md section 2: the `Mcp.Records.cs` ledger is now split into partials).

### Open
- Filed: #4258, #4270, #4272, #4273, #4274, #4275.
- Reviews owed at PR: uac-r2 caller path (024/026/042/043; OperationAccessPolicy keys; RecordTableRules vs RecordFieldSets on commit; explicit acceptance of record values cached in proposals up to 4 h), mcp-r2 (AppOnlyTools and ledger rows), consolidation-r1 (pre-fill), shared-wizard owners (027/028/030). Cite ADR path A (D-003).
- Redis capacity for drafts (up to ~42 MB each, 4 h) before 019. gh `project` scope for Board #2.
- Gotcha: widgets compiling UIC sources must build in a clean checkout with only the widget's own npm install. Measure publish size in fresh worktrees with no widget pages built on either side.

## Blockers

None for the merge. Deploys wait on the merge, the gates and a new owner go.

---

## Quick Reference

- **Project**: spaarkeai-mcp-bff-api-r3 - `CLAUDE.md` - `tasks/TASK-INDEX.md`
