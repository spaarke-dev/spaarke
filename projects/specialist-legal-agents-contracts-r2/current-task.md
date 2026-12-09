# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-09
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 020 ✅ (2026-12-09; closes 012 and 013, whose gate-floor step moved to 023). No PR: merge gate (umbrella 031). Before any PR: full ArchTests + full Sprk.Bff.Api.Tests, publish size, and tell intake-r1 first |
| **Step** | Verified 2026-12-09: BFF build 0 warnings; task 020 tests and the full ArchTests run after the F1–F4 fixes (counts in the commit message); Fable adversarial review F1–F4 fixed in scope; restricted scan clean |
| **Status** | 001, 002, 003, 010, 011, 012, 013, 020 ✅; 014 🔄 (A, B ✅; C waits on the renderer move); 021–025 🔲 (021 next: copy the 020 tool shape); 040 🔄 (consumer row after 041; 021–023 Action rows need a new go) |
| **Next Action** | (0) BEFORE any PR: the 020 plan moves into one contract-review follow-up job (owner approved 2026-12-09 in both sessions; consolidation logged it as 2dc48b66d3). An implementer is building it, plus the 200-position cap, the `position:` exclusion and conditional outcome writes. After the rebase onto consolidation's branch: add the Baseline entries in `NoThirdDurableHostGuardTests` (follow-up handler, the sending method, any type the failure message names), with the reason "one-shot terminal follow-up of a fixed two-step general contract review (segment, then plan); not a runner, the guard's documented fail-closed shape; owner decision 2026-12-09; ADR-052; folds into the runner core at task 063". Change the Baseline doc comment to "Grew once by owner decision 2026-12-09 (contracts-r2 task 020); may shrink, never grow without an owner decision." Send consolidation the diff SHA before any PR merges. (1) 020 notices sent 2026-12-09; uac-r2 confirmed 188 r4e; intake facade OK; waiting on mcp-r2 and consolidation: mcp-r2 (rewritten `McpHostContractTests` assertion and store additions, needs their OK), consolidation (store owner review), uac-r2 (188 r4e reason text), intake-r1 (the plan runs inline on their completion processor; lock-window risk). (2) PR #3944 still waits for the owner's go in consolidation's session: when it merges, rebase, fix `projects/INDEX.md`, run `NoThirdDurableHostGuardTests`. (3) Task 021 (redline summary), copying the 020 tool shape. On dev later: check that a no-value touch bumps `modifiedon`, and measure plan latency against the 5-minute lock. |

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
