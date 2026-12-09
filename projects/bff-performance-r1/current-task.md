# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB. Standing directives and gotchas go to the project `CLAUDE.md`, decisions to notes, history to commit messages (`.claude/skills/context-handoff/SKILL.md` "State, not history").

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Waves 1–2 (coordinator). Agents run in their own worktree branches; their commits are cherry-picked onto work/bff-performance-r1 |
| **Step** | Running: fix-020 (pin sent attachment versions, copy step cancellation, old-payload test), fix-030 (parent not cleared, enqueue timeout + bell, deleted-row bell, budget baseline +1 job), 031 (wizards + Document Upload wizard drop index-file). Waiting: uac-r2 review of 011 (requested 2026-12-08). |
| **Status** | in-progress (timebox started 2026-12-08) |
| **Next Action** | On each finish: cherry-pick, mark done in TASK-INDEX. Then 021 (after fix-020 merged), 034 (after 021), 010 (after 021 + 003), 032 (after 031). Still owed: an independent review of 012 and 003/002 (test-only, lower priority); a uac-r2 review of 011; file the grid-overview metadata-name issue via /project-defer-issue-tracking; merge origin/master (≥123 commits, one known conflict at `ArchiveExistingAsync` from PR #3907 — keep master's form, add the two attachment args). 001 waits on the owner's two Create Matter Finish runs (baseline-2026-12.md §5). |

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
