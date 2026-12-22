# Current Task State: spaarke-ai-platform-consolidation-r1

> **Last Updated**: 2026-12-22 (saved for owner's restart)
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` (tracks origin) · **Board**: Issue #3667 under Epic #421

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | none active. 055 done: PR #4341 merged as 010ff3754e (#4234, #4235 closed); dev data change run 2026-12-15 (notes/055-dev-data-change.md). Fix is on dev since BFF build 90; dev now runs build 95 (e78fd50b83, live 2026-12-22 15:40:53Z, uac-r2 GATE result pending ~16:11Z; rollback 94). |
| **Status** | waiting on owner |
| **Next action** | Owner sends one chat turn in the Console Assistant on dev; then ask uac-r2 to query logs for no "[FR-10] ... InvalidOperationException" and no GetDocumentAsync FormatException (builds 90-95 gates passed but no chat POST happened). Open owner decisions: #4233 (chat messages over 2,000 characters); should a search tab take focus from Compose. |
| **Also open** | Register C3: v1.3.0 live 2026-12-15 (PR #4348, 884649dfda); owner to upload v1.4.0 (contracts-r2 dist zip, SHA-256 84F84427...2C75E), then record in C3. contracts-r2 master PR #4397 open (census paragraph names 063l, no Allowed/Baseline entry); 063l follows its merge. To file: tab widgetData restored without fresh access check (pre-existing). PromptShield 500 ms fail-open (#4235 C): watch. Other open tasks: 015, 026, 027, 034, 044, 063-068, 070, 090 (gated, see TASK-INDEX). |

## Session notes (2026-12-12)

- Tasks 051 and 052 closed without a change on the owner's decisions (`notes/decisions.md#task-051`, `#task-052`). Of the three #3664 pairs, only document search (050) was a duplicate.
- Dev runs BFF candidate 80 (8599517c8b), GATE PASS; it carries #4145, #4146, #4148 and #4160. bff-performance-r1 checks #4160 (index once) on the owner's go in that session.
- Results produced after 08:52 local before the crash fix do not count.

## Standing directives

See the project `CLAUDE.md` §2–§6 (binding rules, owner directives, coordination, environment, gotchas).
