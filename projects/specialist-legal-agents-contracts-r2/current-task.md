# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-09
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 010 ✅ (`3c73a097f3`; intake-r1 approved the facade diff 2026-12-08). No PR: merge gate. Before any PR: full ArchTests + full Sprk.Bff.Api.Tests, and tell intake-r1 first |
| **Step** | Verified 2026-12-08: focused tests 1093 passed, 0 failed; ArchTests 3092 passed + #1576 fix (guard 39/39); opus adversarial review fixed in scope; publish size +0.01 MB (42.17 MB); no vulnerable packages; restricted scan clean |
| **Status** | 001, 002, 003, 010, 011 ✅; 012 🔄 (step 5 lands with 020); 013 🔄 (steps 3–5 land with 020); 014 🔄 (A ✅ approved; B ✅ local commit, reviews owed; C waits on the renderer move); 020 🔲 (now depends on 014; start-then-status) |
| **Next Action** | CHECKPOINT 2026-12-09 (owner restarting the PC; tree clean, branch pushed at `8e3317fb3c`, nothing running). On resume: (1) PR #3974 (Mutual v1.2 delete) MERGED 01:28Z 2026-12-09: re-baseline task 001 `tests/joined-baseline.json` once acclerator-r1 confirms (merge origin/master first). (2) PR #3944 waits for the owner's go in consolidation's session; when it merges, rebase onto it, fix the `projects/INDEX.md` conflict, run `NoThirdDurableHostGuardTests`. (3) Then task 020 (start-then-status): ONE dispatch per run, plan built inside the completion, run-row touch per dispatch and completion (update the 188 r4e allow-list reason; uac-r2 re-gates new columns), K2 cancel race, Matter-access check if a matterId is passed, kill switch on only with 020. Header hashes are plain SHA-256, no key (owner 2026-12-08, `8e3317fb3c`); #3945 side widening done (`2e5098fb36`). |

### Critical Context
- **Merge gate.** No BFF code merges to master before umbrella task 031 is done.
- **Owner gates.** Every DEV write or deploy needs the owner's go; dev BFF deploys go only through uac-r2.
- **Pre-commit scan.** Run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1` before every commit.
- **Full-suite noise.** About 30 web-host test failures in the full unit run on 2026-12-08 look like machine starvation; rerun those classes on a quieter machine before calling 012 done.
- **#1576 guard.** Keep `"isdisabled"` a string literal in `PlaybookRunRecordStore.ReviewRunQuery`: the guard does not recognise a const alias.

---

## Waiting on

| From | What | Sent |
|---|---|---|
| intake-r1 (`local_9e0e5cb3-a0cf-483b-a2be-4dc192253bb1`) | Facade diff approved; owner confirmed the shape 2026-12-08 ("Yes, new method"). Owed to them: notice before any PR opens | 2026-12-08 |
| intake-r1 | 014: A, B and queue (1) agreed in principle with ten conditions (decisions.md 2026-12-08). `review-segment` agreed; "B, revised" approved with conditions (decisions.md). Owed to them: the diff before any PR; python-docx answered (lands with export-playbook; the renderer move may land first) | 2026-12-08 |
| consolidation-r1 (`local_eb6b8a72-956c-4807-9ba2-543f707c39e9`) | 014: accepted "B, revised" 2026-12-08. Owed to them: the commit when B becomes code, for review of the map and dispatcher seams | 2026-12-08 |
| Owner | Task 040 go GIVEN 2026-12-08; pass 1 deployed (tables, run columns, msa/dpa, position-plan Action, role Read). Left in 040: the position-plan consumer row after 041's BFF deploy, and 021–023 Action rows (new go) | 2026-12-08 |
| acclerator-r1 (`local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) | Answered 2026-12-08: schema location agreed (001), renderer moves to `core/engines/` with a CLI after their side-list PR (014). Seed fixes (FR-12) and doc-check engines (024) unscheduled; they take them to the owner | 2026-12-06 |
| acclerator-r1 | #3945 merged and picked up (`2e5098fb36`). #3974 (Mutual v1.2 delete) merged 2026-12-09 01:28Z; they will confirm, then we re-baseline the joined ratchet | 2026-12-09 |

mcp-r2 and consolidation-r1 approved the #1576 run-store condition (2026-12-08). consolidation-r1's task 013 (cancel as caller; PR #3944, open 2026-12-08, methods next to `IsSameOid`) also edits `PlaybookRunRecordStore.cs`; our 014-B complete method will too; they check overlap when it lands, and whichever PR merges second rebases.

## Open owner questions

None open. Decided 2026-12-08: the positions schema file is our one-file exception under `src/accelerators/**`.

Earlier: Decided 2026-12-07/08: Read privilege User (Basic); role layer by lookup on the person row; one firm row for Phase 1; run row stores `sprk_profilehash` (FR-15). See `notes/decisions.md`.

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
