# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Standing directives and gotchas are in the project `CLAUDE.md`.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Phase 0 complete (001, 002, 003 ✅). Next: wave 2 (010, 011, 020) |
| **Step** | Waiting for owner OK on dev writes for wave 2 |
| **Status** | blocked on owner decision 1 below |
| **Next Action** | On "yes": dispatch task-execute agents for 010 and 011 (dev schema + seed writes; quote the owner OK in the brief) and 020 (normaliser, code only). On "only 020": dispatch 020 alone. Main session commits; BFF build check after the wave. |

### Open owner questions
1. **Wave 2 dev writes**: may 010 (filing type, stage, closed-reason schema + seed) and 011 (office columns on `sprk_CountryRegion_Ref` + seed) write to dev, or run only 020 now?
2. **R-07 standing renewal instruction** (rules-engine-r1 asked 2026-12-08 whether we take the fields): proposal in `notes/r07-renewal-instruction-proposal.md`. Affects tasks 012 and 060, not wave 2.
3. **Office-status research**: 7 decisions, `notes/research-office-status-mapping-2026-12.md` §9.
4. Later: Helios review R-05..R-27 (except R-07 above); fact-contract asks (milestone Actions, legacy R17 facts, "not applicable" vs "unknown").

### Critical Context
- Decided 2026-12-07: FR-01(c) covered by tasks 015 + 030; Helios R-01..R-04 adopted (design v0.4.2, `7c78ecd0ee`). Recorded in `notes/decisions.md`.
- Rules engine adopted fact contract v1.1.0 and R-24..R-27 (its `a2b8539bf7`); nothing owed by us.
- Onboarding landing columns + source key are in tasks 012/013/014/050/060.
- Commits need `$env:PATH = "C:\code_files\spaarke\node_modules\.bin;$env:PATH"` first (prettier missing in this worktree). Never `python -` heredocs; use scratchpad scripts with `python -I`.

---

## Uncommitted files

None after the 2026-12-08 commit (R-07 proposal + this file).

---

## Quick Reference

- **Project**: spaarke-ip-module-r1 (worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`, branch `work/spaarke-ip-module-r1`, Project Issue #3910, Epic #535)
- **Project CLAUDE.md**: `CLAUDE.md` · **Task Index**: `tasks/TASK-INDEX.md` · **Spec**: `spec.md` · **Design**: `design.md` v0.4.2 · **Fact contract**: `notes/ip-fact-contract-v1.md` (v1.1.0)

---

*This file is the primary source of truth for active work state. Keep it updated.*
