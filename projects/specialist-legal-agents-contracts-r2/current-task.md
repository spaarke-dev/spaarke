# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-06
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none (pipeline just ran) |
| **Step** | — |
| **Status** | not-started |
| **Next Action** | Run wave 1 (tasks 001, 002, 003) through task-execute; then build check; stop before wave 2 |

### Critical Context
Phase 1 of the specialist legal agents program. No BFF code merges to master before umbrella task 031 is done. Every DEV write or deploy needs the owner's go; dev BFF deploys go only through uac-r2. Read `CLAUDE.md` §2 and §5 before any task.

---

## Active Task (Full Details)

| Field | Value |
|-------|-------|
| **Task ID** | none |
| **Task File** | — |
| **Title** | — |
| **Phase** | — |
| **Status** | none |
| **Started** | — |

---

## Blockers

**Status**: None for wave 1. Wave 2 waits on the positions schema being agreed with intake-r1 and acclerator-r1, and intake's view of the `IAgreementAi` shape.

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
