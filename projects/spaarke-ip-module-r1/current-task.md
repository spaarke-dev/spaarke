# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08 (checkpoint at 85% context, wave 5 running)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Standing directives and gotchas are in the project `CLAUDE.md`.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 5 MERGED (2026-12-09): 030 (011afe45a5), 022 (0560915b12, conflicts resolved by hand), 026, 034, follow-ups 5fb16b8309 (DEF-6..16 renumbered, DEF-5 fixture codes fixed, DEF-10 fixed by 030, design 10.2 uac-r2 storage line, task 032 criterion, TASK-INDEX). Build OK; IP-area tests 5451/5451 after the fix; ArchTests 3088/3091 (only DEF-4/DEF-13, task 046). Merges pushed to origin up to 39343b2a96; 5fb16b8309 NOT yet pushed. |
| **Step** | uac-r2 review of 030 = FIX FIRST (F1 external visibility via family lookup, F2 unprobed CoreAncestorLookups ColumnSets, F3 explicit 409 for NonGrantRoot storage walk, K1 right access columns caller-writable). Agent `ip-030-fix` (implementer, opus) works in `C:\wt\ip030f` on `ip-r1/task-030-fix` (from 9e3955e9f4 + merge of master f1c93b7fb8 with #3995); writes `notes/task-030-fix-notes.md`. On report: review, merge into work branch, push, send uac-r2 the fix-diff range; uac-r2 checks it, then a second Opus pass gates master. uac-r2 APPROVED 030 + fix 2026-12-09 (two Opus passes) WITH CONDITIONS: C1 documents ignore sprk_relatedipfamily/sprk_relatedipright -> FIXED a9e19e7341..625d8f9d35, ACCEPTED by uac-r2 (approval in RecordFamilyEdgesGuardTests 01e0cafcf3); search question answered (b) 01e0cafcf3..f27ca301f8, merged, sent to uac-r2; open search paths = DEF-17 / #4016, task 031 entry condition; Office refusal-map row for task 034 code fixed 35a197f048; C2 done a9e19e7341; C3 DEF-10 release gate stays until task 046. 030 FULLY ACCEPTED by uac-r2 2026-12-09. PR line EXACTLY: `UAC-r2 review: uac-r2, 2026-12-09 (030 + fix: two Opus passes; C1 accepted; 030 search fix 01e0cafcf3..f27ca301f8 reviewed directly by uac-r2)`. Branch still waits on task 046 for master. The PR to master must say ArchTest failures DEF-4/DEF-13 (#3954) block the merge until task 046 (master passes 3126/3126). Owner DECIDED 2026-12-09: keep family-first with undo (DEF-11 option c, closed). Fixes merged into work branch acda56e243 (fix range 59969ed87a..e6a7b1dcc3 on ip-r1/task-030-fix). DEV filing-type notes reworded (owner OK, 9e3955e9f4). Earlier: (1) push 5fb16b8309 [done]; (2) Helios cleanup CANCELLED by owner 2026-12-09 (no content repo, no history rewrite; the seed-note rewording stays); (3) owner question DEF-11 |
| **Wave 6** | 2026-12-10. DONE + uac-r2 accepted + merged/pushed: 024, 025, 030, 032 (incl. 032c storage like matters, F1/gate fixes). Wave-6 worktrees removed. 023: merged except criterion 4, which lives on ip-r1/task-023b (C:\wt\ip023b): slices A 582c1d6060, B ..70e7f32cea, C ..5cac58521b, combined uac-r2 fix round 5cac58521b..29757160ec. WAITING: uac-r2 two Opus re-checks (fix round + slice C incl. StatusIsStored key-field fix and readers audit). DO NOT MERGE 023b until both return; then merge into work branch, build + targeted tests + ArchTests (only 3 known: ISS-039, Core User ratchet, 022b = #3954), push, remove C:\wt\ip023b via Remove-WorktreeSafe, mark 023 done in TASK-INDEX. DEV live state: IP lookups on sprk_decisionrecord + sprk_signal (Signal ones unused, owner keep); writer role IP close grant (6 privs) applied, VERIFY PASS. K4 at deploy: one real non-routine close in DEV proves no Read needed. #4043 (DEF-24) onboarding job import: design note notes/design-4043-onboarding-import.md; uac-r2 ACCEPTED option A (shared IP rule cores + numbering in Spaarke.Dataverse) with conditions (sec 7); owner: no historical Decision Records, no signals on inactive (rules engine Q-IP-4043 refining: revival rules still run). WAITING onboarding (local_84944a6a...) confirm option A fits 037/070 -> then /task-create the extraction task. Then task 027 (needs 024). |
| **Status** | in progress |
| **Next Action** | 1. `git push origin work/spaarke-ip-module-r1` (commits need `$env:PATH = "C:\code_files\spaarke\node_modules\.bin;" + $env:PATH` first: this worktree has no prettier). 2. Tell rules-engine-r1 the 022 shadow rule is on the work branch (merge 0560915b12). 3. Helios cleanup: CANCELLED (owner 2026-12-09), nothing to do. 4. Ask owner DEF-11 (atomic family+right: a planned-parent overlay with uac-r2 [recommended] / split decide-write / keep compensation). 5. uac-r2 has the 030 packet; its Opus review gates master. 6. Remove `C:\wt\ip022/026/030/034` with Remove-WorktreeSafe.ps1, delete branches `ip-r1/task-0NN` (after cleanup). 7. Then wave 6: 024 etc. |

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
