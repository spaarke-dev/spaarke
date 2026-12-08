# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 012 🔄: steps 1–4 done and pushed (`f01d13f88e`, review fixes `cd9517ecf8`, profile hash `9b7bae16aa`, `cb0faad044`). Step 5 (review id on AgreementAi results through `ReviewRunStart.WithProfile`) lands with task 010. No PR: merge gate |
| **Step** | Verified 2026-12-08: BFF build 0 errors; focused tests 683 passed, 1 skipped, 0 failed; restricted scan clean |
| **Status** | 002, 003, 011 ✅; 012 🔄 (step 5 with 010); 001 🔄 (schema location agreement with acclerator-r1); 013 🔄 (steps 3–5); 010 and 014 unblocked (intake PR #3857 merged, in our branch via `7ae6c91edd`) |
| **Next Action** | Task 010 coding: intake-r1 approved the amended shape (separate `BuildPositionPlanAsync`, sibling Action `agreement-position-plan`, replan at 020); see decisions.md 2026-12-08. Then facade diff to intake for review |

### Critical Context
- **Merge gate.** No BFF code merges to master before umbrella task 031 is done.
- **Owner gates.** Every DEV write or deploy needs the owner's go; dev BFF deploys go only through uac-r2.
- **Pre-commit scan.** Run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1` before every commit.
- **Full-suite noise.** About 30 web-host test failures in the full unit run on 2026-12-08 look like machine starvation; rerun those classes on a quieter machine before calling 012 done.

---

## Waiting on

| From | What | Sent |
|---|---|---|
| Owner | Key Vault secret `Agent-Run-Header-Hash-Key` and app setting `AgentRuns__HeaderHashKey` (Key Vault reference); go for task 040 (DEV columns incl. `sprk_profilehash`) | 2026-12-08 |
| acclerator-r1 (`local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) | Agree the schema location `src/accelerators/core/schemas/agent-positions.schema.json` (closes 001); fix 66 joined seed positions (FR-12); confirm side intent; doc-check engines (024); renderer placement (014) | 2026-12-06, delivery unconfirmed |
| intake-r1 (`local_9e0e5cb3-a0cf-483b-a2be-4dc192253bb1`) | Task 010 shape approved 2026-12-08 (amended). Owed to them: facade diff review before merge; notice before the PR goes up. They may relay an owner amendment | 2026-12-08 |
| acclerator-r1 | Their PR widening `edit-plan.schema.json` `review_basis.side` to ten sides (answered 2026-12-08: widen; after NDA step-4 PR; owner go). Until it lands we omit `side` for non-NDA sides | 2026-12-08, answered |

## Open owner questions

None. Decided 2026-12-07/08: Read privilege User (Basic); role layer by lookup on the person row; one firm row for Phase 1; run row stores `sprk_profilehash` (FR-15). See `notes/decisions.md`.

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
