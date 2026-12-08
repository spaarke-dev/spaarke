# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08 (checkpoint at 85% context)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Standing directives and gotchas are in the project `CLAUDE.md`.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 3: 012 (family and right schema) and 016 (filing-type seed). 016 is ✅ done (`ce84261759`). 012 is still running in a background agent (`ip-task-012`) |
| **Step** | Waiting for the 012 agent's report |
| **Status** | in progress |
| **Next Action** | When 012 reports:<br>1. review its diff and dev writes;<br>2. if `sprk_importbatch` is missing, file the GitHub issue for its defer entry (`/project-defer-issue-tracking`);<br>3. update TASK-INDEX;<br>4. commit its files only (explicit paths);<br>5. BFF build check;<br>6. send the rules engine the filing-type code list (below).<br>Then ask the owner about wave 4 (013, 014, 015, 021: dev schema writes). |

### Open owner questions
1. **§3c, walled items in outputs outside the family**: leave them out, or one aggregate count? (uac-r2 condition; rules engine U-22). Asked 2026-12-08, not answered.
2. **Filing-type subtype** is empty on 20 rows (all 13 trademark rows and 7 design rows): the subtype choice has no trademark or design values (`notes/task-016-notes.md`). Add values, or accept empty?
3. **Office-status research**: 7 decisions, `notes/research-office-status-mapping-2026-12.md` §9.
4. **For later review:**
   - Helios review R-05..R-27 (R-07 is adopted);
   - contract gaps G-1 (unknown vs not applicable), G-5 (expiry for annuity patents) and G-8 (legacy facts);
   - unverified seed content: OA Madrid/Hague, CN/AU Hague, JP/IN one-design; and `XX-TM-REREG` / `XX-DES-REREG` name HK and SG, which are not seeded offices.

### Critical Context
- **Done:**
  - wave 1: 001, 002, 003;
  - wave 2: 010 and 020 (`e402f0ff05`), 011 (`b0cad5350a`); publish delta +0.002 MB;
  - 016 (`ce84261759`).
- **Decisions of 2026-12-08** (all in `notes/decisions.md`):
  - R-07 standing renewal instruction (design v0.4.3 §9.4);
  - OQ-5: the renewal-completion raise (contract §2.4);
  - OQ-2: in-process engine identity;
  - ownership split with the rules engine (`notes/ownership-split-rules-engine-2026-12.md`);
  - uac-r2 conditions (`notes/engine-identity-uac-r2-conditions-2026-12.md`): the secure-root plumbing is in task 030, and the merge-order rule is in the project CLAUDE.md §2.
- **Fact contract 1.3.0** is agreed by both sessions (rules engine `8d14e254ad`).
- **Owed to the rules engine:**
  - the 47 filing-type codes, listed in `notes/task-016-notes.md` (e.g. XX-PAT-NP, US-PAT-NS, EP-PAT-UP);
  - later, task 017's stage, closed-reason and link-type lists.
- **Owed to uac-r2:**
  - the §3c answer;
  - before 030/062/063 merge: the census entries, the 030 plumbing diff and the batch-read filter.
- **Working rules:**
  - New IP tests go under KEEP paths (`tests/unit/domain/Ip/` etc.).
  - Commits need `$env:PATH = "C:\code_files\spaarke\node_modules\.bin;$env:PATH"` for prettier.
  - Never use `python -` heredocs; use scratchpad scripts run with `python -I`.
  - Wave agents never commit and never edit TASK-INDEX or current-task; the main session commits explicit paths.

---

## Uncommitted files

The 012 agent's files are not committed until it reports: `scripts/Set-IpRecordSchema.ps1`, its notes, its POML and possibly `notes/defer-issues.md`.

---

## Quick Reference

- **Project**: spaarke-ip-module-r1 (worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`, branch `work/spaarke-ip-module-r1`, Project Issue #3910, Epic #535)
- **Project CLAUDE.md**: `CLAUDE.md` · **Task Index**: `tasks/TASK-INDEX.md` · **Spec**: `spec.md` · **Design**: `design.md` v0.4.3 · **Fact contract**: `notes/ip-fact-contract-v1.md` (v1.3.0, agreed)

---

*This file is the primary source of truth for active work state. Keep it updated.*
