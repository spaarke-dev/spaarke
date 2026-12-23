# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-13 (all tasks done; close-out PR and archive pending the owner's go)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none — every task is ✅ (090 completed 2026-12-13) |
| **Status** | none |
| **Next Action** | Owner go: merge the close-out PR of `work/bff-performance-r1` to master (docs only), then `/devops-project-archive` (closes Project issue #3918, writes `.archived`; worktree kept). |

## Open issues of this project

#3977, #3986, #3994, #4064, #4065, #4066, #4163, #4164.

## Standing rules (do not re-learn)

- Merge only on the owner's ask; never auto-merge; read Tier 2 annotations before calling green.
- Public repo: describe behaviour, never weaknesses.
- App Insights from this account: `az rest` POST to `https://api.applicationinsights.io/v1/apps/6a76b012-46d9-412f-b4ab-4905658a9559/query` (`--resource https://api.applicationinsights.io`); the CLI app-insights extension is not installed.
