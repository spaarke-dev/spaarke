# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 010 🔄: code complete and pushed (`3c73a097f3`). Waiting only on intake-r1's review of the facade diff (`notes/shared-change-notice-010-facade-2026-12-08.md`); 010 closes on their approval. No PR: merge gate |
| **Step** | Verified 2026-12-08: focused tests 1093 passed, 0 failed; ArchTests 3092 passed + #1576 fix (guard 39/39); opus adversarial review fixed in scope; publish size +0.01 MB (42.17 MB); no vulnerable packages; restricted scan clean |
| **Status** | 002, 003, 011 ✅; 010 🔄 (intake diff review); 012 🔄 (step 5 now unblocked by 010); 001 🔄 (schema location agreement with acclerator-r1); 013 🔄 (steps 3–5); 014 unblocked |
| **Next Action** | Task 012 step 5: the review id on the MCP contract-review tool result through `ReviewRunStart.WithProfile` (ReviewId lives on the MCP tool result, never on the facade). Then task 013 steps 3–5 |

### Critical Context
- **Merge gate.** No BFF code merges to master before umbrella task 031 is done.
- **Owner gates.** Every DEV write or deploy needs the owner's go; dev BFF deploys go only through uac-r2.
- **Pre-commit scan.** Run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1` before every commit.
- **Full-suite noise.** About 30 web-host test failures in the full unit run on 2026-12-08 look like machine starvation; rerun those classes on a quieter machine before calling 012 done.
- **Side enum.** When acclerator-r1's PR (B) merges, widen `AgreementEditPlanAssembler.ReviewBasisSides` to every position side and update the seam test that asserts `side` is omitted for `customer`.
- **#1576 guard.** Keep `"isdisabled"` a string literal in `PlaybookRunRecordStore.ReviewRunQuery`: the guard does not recognise a const alias.

---

## Waiting on

| From | What | Sent |
|---|---|---|
| intake-r1 (`local_9e0e5cb3-a0cf-483b-a2be-4dc192253bb1`) | Review of the task 010 facade diff (`3c73a097f3`); notice owed before any PR goes up. They may relay an owner amendment | 2026-12-08 |
| Owner | Key Vault secret `Agent-Run-Header-Hash-Key` and app setting `AgentRuns__HeaderHashKey` (Key Vault reference); go for task 040 (DEV columns incl. `sprk_profilehash`, plus the `agreement-position-plan` Action and Binding rows) | 2026-12-08 |
| acclerator-r1 (`local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) | Agree schema location `src/accelerators/core/schemas/agent-positions.schema.json` (closes 001); fix 66 joined seed positions (FR-12); doc-check engines (024); renderer placement (014) | 2026-12-06 |
| acclerator-r1 | PR (B) widening `review_basis.side` in both `edit-plan.schema.json` copies (intake reviews); they notify on open and merge | 2026-12-08 |

mcp-r2 approved the #1576 run-store condition (2026-12-08).

## Open owner questions

None. Decided 2026-12-07/08: Read privilege User (Basic); role layer by lookup on the person row; one firm row for Phase 1; run row stores `sprk_profilehash` (FR-15). See `notes/decisions.md`.

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
