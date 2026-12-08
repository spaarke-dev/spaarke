# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08 (wave 3 complete)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Standing directives and gotchas are in the project `CLAUDE.md`.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 4: 013, 014, 015 (dev schema) and 021 (BFF write-path foundation), running in background agents `ip-task-013/014/015/021` (owner OK "Yes, run wave 4", 2026-12-08) |
| **Step** | Waiting for the four agents' reports |
| **Status** | in progress |
| **Next Action** | As each agent reports: review its diff and dev writes; file GitHub issues for any new defer entries; add data-model INDEX rows; update TASK-INDEX; commit its files only (explicit paths); push. For 021: confirm build, tests, review results and publish-size delta; 021 stays on the branch until task 030 (merge-order rule). Then ask the owner about wave 5 (017, 022, 024, 026, 030, 034). |

### Open owner questions
1. **Office-status research**: 7 decisions, `notes/research-office-status-mapping-2026-12.md` §9.
2. **For later review:**
   - Helios review R-05..R-27 (R-07 is adopted);
   - contract gaps G-1 (unknown vs not applicable), G-5 (expiry for annuity patents) and G-8 (legacy facts);
   - unverified seed content: OA Madrid/Hague, CN/AU Hague, JP/IN one-design; and `XX-TM-REREG` / `XX-DES-REREG` name HK and SG, which are not seeded offices.

### Critical Context
- **Done:**
  - wave 1: 001, 002, 003;
  - wave 2: 010 and 020 (`e402f0ff05`), 011 (`b0cad5350a`); publish delta +0.002 MB;
  - 016 (`ce84261759`);
  - 012: both tables, 6 alternate keys and 2 new global choices in dev. The `sprk_importbatchid` lookup is deferred (DEF-1, #3938) until onboarding creates `sprk_importbatch`.
- **From task 012** (criteria added to the POMLs):
  - 030: field-secure the three access columns on family and right;
  - 021 and 033: key URLs spell the office `_sprk_officeid_value`; a duplicate returns 412 / `0x80060892`.
- **Decisions of 2026-12-08** (all in `notes/decisions.md`):
  - R-07 standing renewal instruction (design v0.4.3 §9.4);
  - OQ-5: the renewal-completion raise (contract §2.4);
  - OQ-2: in-process engine identity;
  - ownership split with the rules engine (`notes/ownership-split-rules-engine-2026-12.md`);
  - uac-r2 conditions (`notes/engine-identity-uac-r2-conditions-2026-12.md`): the secure-root plumbing is in task 030, and the merge-order rule is in the project CLAUDE.md §2.
- **Owner 2026-12-08:** walled records are treated like any other record (engine runs on all, outputs show each person only what they can access, no count); filing-type subtype stays empty for trademarks and designs.
- **Fact contract 1.3.0** is agreed by both sessions (rules engine `8d14e254ad`).
- **Owed to the rules engine:**
  - (sent) the 47 filing-type codes;
  - later, task 017's stage, closed-reason and link-type lists.
- **Owed to uac-r2:**
  - before 030/062/063 merge: the census entries, the 030 plumbing diff and the batch-read filter.
- **Working rules:**
  - New IP tests go under KEEP paths (`tests/unit/domain/Ip/` etc.).
  - Commits need `$env:PATH = "C:\code_files\spaarke\node_modules\.bin;$env:PATH"` for prettier.
  - Never use `python -` heredocs; use scratchpad scripts run with `python -I`.
  - Wave agents never commit and never edit TASK-INDEX or current-task; the main session commits explicit paths.

---

## Uncommitted files

None.

---

## Quick Reference

- **Project**: spaarke-ip-module-r1 (worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`, branch `work/spaarke-ip-module-r1`, Project Issue #3910, Epic #535)
- **Project CLAUDE.md**: `CLAUDE.md` · **Task Index**: `tasks/TASK-INDEX.md` · **Spec**: `spec.md` · **Design**: `design.md` v0.4.3 · **Fact contract**: `notes/ip-fact-contract-v1.md` (v1.3.0, agreed)

---

*This file is the primary source of truth for active work state. Keep it updated.*
