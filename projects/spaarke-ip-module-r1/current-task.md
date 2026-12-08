# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Standing directives and gotchas are in the project `CLAUDE.md`.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Waves 1–2 complete (001, 002, 003, 010, 011, 020 ✅). Next: wave 3 (012 family + right schema, 016 filing-type seed) |
| **Step** | Waiting for owner OK on wave 3 dev writes |
| **Status** | blocked on owner decision 1 below |
| **Next Action** | On OK: dispatch task-execute agents for 012 and 016 (dev schema + seed; quote the OK in the brief; same rules as wave 2: no commits, no TASK-INDEX edits). Main session reviews, commits, BFF build check. |

### Open owner questions
1. **Wave 3 dev writes**: may 012 create sprk_ipfamily / sprk_ipright (keys, hierarchy, R-01/R-04/R-07 and landing columns) and 016 seed the 47 filing types in dev?
2. **Office-status research**: 7 decisions, `notes/research-office-status-mapping-2026-12.md` §9.
3. Later: Helios review R-05..R-27 (R-07 adopted 2026-12-08); fact-contract asks (milestone Actions, legacy R17 facts, "not applicable" vs "unknown").

### Critical Context
- 2026-12-08: wave 2 done (`b0cad5350a` 011, `e402f0ff05` 010+020, publish delta +0.002 MB). Fact contract 1.2.0 agreed by both sessions; OQ-5 settled (renewal-completion raise §2.4). New IP tests go under KEEP paths (tests/unit/domain/Ip/ etc.), never tests/unit/Sprk.Bff.Api.Tests/Services/Ip/.
- Decided 2026-12-08: wave 2 dev writes OK; R-07 adopted (design v0.4.3 §9.4, fact contract 1.2.0, tasks 012/060).
- Decided 2026-12-07: FR-01(c) covered by tasks 015 + 030; Helios R-01..R-04 adopted (design v0.4.2, `7c78ecd0ee`). Recorded in `notes/decisions.md`.
- Rules engine adopted fact contract v1.1.0 and R-24..R-27 (its `a2b8539bf7`); nothing owed by us.
- Onboarding landing columns + source key are in tasks 012/013/014/050/060.
- Commits need `$env:PATH = "C:\code_files\spaarke\node_modules\.bin;$env:PATH"` first (prettier missing in this worktree). Never `python -` heredocs; use scratchpad scripts with `python -I`.

---

## Uncommitted files

None (clean after `fc5c791aef`).

---

## Quick Reference

- **Project**: spaarke-ip-module-r1 (worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`, branch `work/spaarke-ip-module-r1`, Project Issue #3910, Epic #535)
- **Project CLAUDE.md**: `CLAUDE.md` · **Task Index**: `tasks/TASK-INDEX.md` · **Spec**: `spec.md` · **Design**: `design.md` v0.4.3 · **Fact contract**: `notes/ip-fact-contract-v1.md` (v1.2.0)

---

*This file is the primary source of truth for active work state. Keep it updated.*
