# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB. Standing directives and gotchas go to the project `CLAUDE.md`, decisions to notes, history to commit messages (`.claude/skills/context-handoff/SKILL.md` "State, not history").

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 1 (coordinator) — 001, 002, 005, 011 running as parallel agents, each in its own worktree branch; 020 and 030 queued (4-agent cap) |
| **Step** | Agents running; started 2026-12-08 (3-week timebox starts here) |
| **Status** | in-progress |
| **Next Action** | When an agent finishes: launch 020, then 030 (same parallel-run brief). Then review each agent's branch (adversarial review for 011/020/030), merge the branches into work/bff-performance-r1, build the BFF + run scoped tests, mark tasks done in TASK-INDEX.md, push. 001 holds if candidate 66 is not confirmed live on dev; the with-attachments Finish run needs the owner. |

### Files Modified This Session
*None*

### Critical Context
Rulings R1–R3 and the design-to-spec clarifications are recorded in `design.md` §3 and `notes/decisions.md`. DEV deploys only through the uac-r2 session's gate. P3 and P6 need a uac-r2 review before merge.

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

## Progress

### Completed Steps
*No steps completed yet*

### Files Modified (All Task)
*No files modified yet*

### Decisions Made
*No decisions recorded yet*

---

## Blockers

**Status**: None

---

## Quick Reference

### Project Context
- **Project**: bff-performance-r1
- **Project CLAUDE.md**: `CLAUDE.md` (in the project folder)
- **Task Index**: `tasks/TASK-INDEX.md` (in the project folder)

### Applicable ADRs
- ADR-004, ADR-007, ADR-009, ADR-010, ADR-012, ADR-021, ADR-028, ADR-038, ADR-052

---

## Recovery Instructions

1. Read "Quick Recovery" above.
2. Load the task file `tasks/{NNN}-*.poml` and its `<knowledge>` files.
3. Resume from "Next Action".
