# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-07
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Standing directives and gotchas are in the project `CLAUDE.md`.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 001 - Phase 0 Dataverse spike (FR-01) |
| **Step** | 2 of 11: get the owner's OK for live dev writes |
| **Status** | blocked on owner OK (asked 2026-12-07, not yet answered) |
| **Next Action** | Ask the owner whether task 001 may create throwaway `sprk_ipspikefamily` / `sprk_ipspikeright` tables (plus a temporary lookup on `sprk_event`) in dev and delete them after the report. On yes, run task-execute for `tasks/001-dataverse-spike.poml` (opus, high). |

### Critical Context
- The owner said "Start Phase 0" on 2026-12-07.
- Wave 1 status:
  - **002 is done**: fixtures in `tests/fixtures/ip-module/`; code-review and adr-check pass.
  - **003 is done**: fact contract v1 in `notes/ip-fact-contract-v1.md`. It has 9 open questions; OQ-5 is a disagreement inside the rules engine between §5.3 and §8.8.
  - **001 waits** on the owner's OK for dev writes.
- Wave 2 (010, 011, 020) depends on 001.
- The office-status research (`notes/research-office-status-mapping-2026-12.md`) has 7 owner decisions, not yet answered.

---

## Active Task (Full Details)

| Field | Value |
|-------|-------|
| **Task ID** | 001 |
| **Task File** | `tasks/001-dataverse-spike.poml` |
| **Title** | Phase 0 Dataverse spike: hierarchy, keys, family stamp, sections (FR-01) |
| **Phase** | 0: Prove |
| **Status** | blocked (owner OK for dev writes) |
| **Started** | — |

---

## Blockers

**Status**: Blocked. Task 001 needs the owner's OK for live dev writes, as its own escalation trigger requires. Nothing else in Phase 0 is blocked.

---

## Session Notes

### Handoff Notes
- Fact contract hand-over for the rules engine:
  - in this project: `notes/handoffs/fact-contract-v1-for-rules-engine.md`;
  - pointer in the shared side-session notes folder: `ip-fact-contract-v1-pointer.md`.
- The onboarding project (`spaarke-data-onboarding-r1`, Project #3911) proposes an `IRecordInvariant<T>` registry and `sprk_importbatch` on migrated tables. This is recorded as contract OQ-7 and affects tasks 021 and 061–063.

---

## Quick Reference

- **Project**: spaarke-ip-module-r1 (worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`, branch `work/spaarke-ip-module-r1`, Project Issue #3910, Epic #535)
- **Project CLAUDE.md**: `CLAUDE.md` · **Task Index**: `tasks/TASK-INDEX.md` · **Spec**: `spec.md` · **Design**: `design.md` v0.4.1

---

*This file is the primary source of truth for active work state. Keep it updated.*
