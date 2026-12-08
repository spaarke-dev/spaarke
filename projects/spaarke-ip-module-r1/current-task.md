# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08 (wave 4 complete)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Standing directives and gotchas are in the project `CLAUDE.md`.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 4 is complete: 013, 014, 015 (dev schema) and 021 (BFF write-path foundation, on the branch only) |
| **Step** | Waiting for the owner's go on wave 5 |
| **Status** | waiting on owner |
| **Next Action** | Ask the owner to approve wave 5: 017 (seed link types, stages, closed reasons in dev), 022 (classification), 024 (number allocator), 026 (inventor/ownership rules; its column-masking proof needs a non-admin test user added in dev, owner OK at the time), 030 (family as secure root: uac-r2 reviews the diff before merge), 034 (field-mapping purpose key). On a yes, launch the task-execute agents (watch file overlap: 022/024/026/030 all touch RecordCreation and Services/Ip). When 017 lands, send the rules engine its stage, closed-reason and link-type codes. |

### Open owner questions
1. **Office-status research**: 7 decisions, `notes/research-office-status-mapping-2026-12.md` §9.
2. **For later review:**
   - Helios review R-05..R-27 (R-07 is adopted);
   - contract gaps G-1 (unknown vs not applicable), G-5 (expiry for annuity patents) and G-8 (legacy facts);
   - unverified seed content: OA Madrid/Hague, CN/AU Hague, JP/IN one-design; and `XX-TM-REREG` / `XX-DES-REREG` name HK and SG, which are not seeded offices.

### Critical Context
- **Done:**
  - waves 1-3: 001-003, 010, 011, 012, 016, 020;
  - wave 4: 013 (`2bafd190ea`), 015 (`b827f563ac`), 014 (`69eac82765`), 021 (this checkpoint's commit; 84 tests; publish delta -0.094 MB; stays on the branch until 030).
- **Deferred:** DEF-1 #3938 (import-batch lookup, waits for onboarding); DEF-4 #3954 (IP seeds fail ReferenceSeedColumnsExistTests until task 046 ships the IP tables in SpaarkeMaster; must land before the branch merges).
- **Wave 4 decisions (owner, `notes/decisions.md`):** IP key fields locked on generic updates, typed change route `PATCH /api/ip/{table}/{id}/key-fields`; family then right with compensation (atomic in 030); records fileable under IP = events, communications, documents (`sprk_related*`), To Do, memo, analysis; roles 'Spaarke IP User'/'Spaarke IP Administrator', team 'Spaarke IP Users' holds role + inventor-data profile, BFF app users on the profile.
- **Fact contract 1.4.0** (2026-12-08): adds `dates.allowance`, `dates.nationalPhaseEntry` (columns in task 050); task 061 implements the rules engine's `IIpFactSource` port (one adapter).
- **Decisions of 2026-12-08** (all in `notes/decisions.md`):
  - R-07 standing renewal instruction (design v0.4.3 §9.4);
  - OQ-5: the renewal-completion raise (contract §2.4);
  - OQ-2: in-process engine identity;
  - ownership split with the rules engine (`notes/ownership-split-rules-engine-2026-12.md`);
  - uac-r2 conditions (`notes/engine-identity-uac-r2-conditions-2026-12.md`): the secure-root plumbing is in task 030, and the merge-order rule is in the project CLAUDE.md §2.
- **Owner 2026-12-08:** walled records are treated like any other record (engine runs on all, outputs show each person only what they can access, no count); filing-type subtype stays empty for trademarks and designs.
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
