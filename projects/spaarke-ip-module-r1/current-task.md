# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08 (checkpoint at 85% context, wave 5 running)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Standing directives and gotchas are in the project `CLAUDE.md`.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 5 (owner OK "Yes, run wave 5", 2026-12-08). 017 ✅ (`6d782a301d`). Done on branches, NOT merged: 022 (`ip-r1/task-022` d6a70624aa, incl. generic-shadow refusal `ip_filingtype_generic_shadowed`, decision 3fc7e92c50), 026 (`ip-r1/task-026` 59f02854c3; masking proof passed in dev, Test User 1 cleaned up), 034 (`ip-r1/task-034` a0357297f2; `sprk_purposekey` live in dev). 030 PAUSED for an owner computer restart (2026-12-08): WIP-committed on `ip-r1/task-030` in `C:\wt\ip030`, state in its `notes/task-030-notes.md`; agent id `af1bd989436eb9ead` (resume with SendMessage; if resume fails, launch a fresh implementer on that worktree from the notes). 024 waits for 030 |
| **Step** | Paused for restart. After restart: resume 030 (finish full suite, publish size, uac-r2 packet), then merge 030 → 022 → 026 → 034 |
| **Status** | paused |
| **Next Action** | When 030 reports: review; merge `ip-r1/task-030` first, then 022, 026, 034 into work/spaarke-ip-module-r1 (conflicts: ArchTest lists, RecordTableRules, negative-cases.json, defer-issues.md). **DEF renumbering at merge** (branches clash): main DEF-5 = 017 hyphen fixture codes (fix now: README 1, negative-cases 3, patent-family 1, trademark-madrid 2, single-class-office `FILED-TOGETHER` → contract style; mark "none: fixed same day"; tell the rules engine); 022's DEF-5 → **DEF-8** (#3961, planned in 023/025/037, committed 19e987f77d); 026's DEF-6 (planned in 035) and DEF-7 (#3960, owner decides share-sum period semantics) keep their ids; 034's DEF-7 → **DEF-9** (#3964, task 046 criterion added), 034's DEF-8 and 022's second DEF-6 (same finding) → **DEF-10** (two `RecordTableRulesTests` pinned lists lack the IP tables from 021: update after merging, checking each entry against its task's intent; mark fixed same day). Then BFF build + ArchTests + IP tests + RecordTableRulesTests; push. Send uac-r2 the 030 packet (`notes/task-030-uac-review-packet.md`) before anything merges to master. Remove each `C:\wt\ip0NN` with `scripts/worktree/Remove-WorktreeSafe.ps1`, delete its branch. Tell the rules engine the 022 merge commit (it has d6a70624aa). Tell data-onboarding: imports write the right's OWN filing date to `sprk_filingdate` (contract clarification cd4db7928c). Then run 024 (own worktree from the new tip). **Never use the Agent tool's `isolation: worktree`**. |

### Open owner questions
1. **Office-status research**: 7 decisions, `notes/research-office-status-mapping-2026-12.md` §9.
2. **For later review:**
   - Helios review R-05..R-27 (R-07 is adopted);
   - contract gaps G-1 (unknown vs not applicable), G-5 (expiry for annuity patents) and G-8 (legacy facts);
   - stage list for utility models and SPCs = patent list without NATIONAL_PHASE (task 017 choice, owner to confirm);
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

- `notes/defer-issues.md`: DEF-5 entry from task 017 (commit with the DEF-5 fixture fix at the wave-5 merge).
- Agent branches `ip-r1/task-022/026/030/034` hold their own commits (not merged).

---

## Quick Reference

- **Project**: spaarke-ip-module-r1 (worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`, branch `work/spaarke-ip-module-r1`, Project Issue #3910, Epic #535)
- **Project CLAUDE.md**: `CLAUDE.md` · **Task Index**: `tasks/TASK-INDEX.md` · **Spec**: `spec.md` · **Design**: `design.md` v0.4.3 · **Fact contract**: `notes/ip-fact-contract-v1.md` (v1.3.0, agreed)

---

*This file is the primary source of truth for active work state. Keep it updated.*
