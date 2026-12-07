# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-06
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 2a partial: 011 ✅ (mcp-r2 reviewed OK 2026-12-07) and 013 (gate half only) committed; 002 ✅ (column names confirmed by mcp-r2, `sprk_reviewid` → `sprk_reviewref`). No PR: merge gate |
| **Step** | Verified 2026-12-07: BFF build 0 warnings / 0 errors; narrowing + resolver tests 53/53; earlier full run Gate/AgentProfile/Mcp 3007 passed, ArchTests 3031 passed |
| **Status** | 002, 003, 011 ✅; 001 🔄 (schema location agreement with acclerator-r1); 013 🔄 (steps 3–5); 010 and 014 waiting |
| **Next Action** | Wait for intake PR #3857 (Mutual v1.3 re-pin; we replied OK) to merge, then 010 and 013 steps 3–5. Before wave 3 marks any tool governed: per-caller profile cache (project CLAUDE.md §2). 012's store change gets a shared-change notice to mcp-r2 |
### Critical Context
- **Merge gate.** No BFF code merges to master before umbrella task 031 is done.
- **Owner gates.** Every DEV write or deploy needs the owner's go; dev BFF deploys go only through uac-r2.
- **Pre-commit scan.** Run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1` before every commit.

---

## Waiting on

| From | What | Sent |
|---|---|---|
| acclerator-r1 (`local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) | Agree the schema location `src/accelerators/core/schemas/agent-positions.schema.json` (closes 001); fix 66 joined seed positions (FR-12); confirm side intent; doc-check engines (024); renderer placement (014) | 2026-12-06, delivery unconfirmed |
| intake-r1 (`local_9e0e5cb3-a0cf-483b-a2be-4dc192253bb1`) | Reply to the 011/013 notice (gate floor, ADR-010 ceiling); tell us when PR #3857 merges; confirm the position shape and the `IAgreementAi` member list | 2026-12-06/07, queued |
| Consolidation (`local_eb6b8a72-956c-4807-9ba2-543f707c39e9`) | Log the 011/013 notice; told 2026-12-07 that mcp-r2 replied directly | 2026-12-07 |
## Open owner questions

1. **Read privilege depth on the profile tables (task 040).** Recommended: User/Basic, not Global.
2. **How a user gets a role layer (FR-15).** Recommended: a lookup on the person-layer row to the role-layer row. Until decided, the role layer is never applied. Amend 002 before 040.
3. **One firm row or one per practice (`sprk_practicekey`).** Today two active firm rows make every profile `PROFILE_INVALID`. Recommended: one firm row for Phase 1, enforced by task 030.

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
