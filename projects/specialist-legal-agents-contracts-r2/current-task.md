# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-06
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 2a partial: 011 (code complete) and 013 (gate half only), implemented 2026-12-06, reviewed, review findings fixed, committed (no PR: merge gate) |
| **Step** | Verified: BFF build 0 warnings / 0 errors; `Sprk.Bff.Api.Tests` Gate/AgentProfile/Mcp filter 3007 passed, 0 failed; ArchTests 3031 passed |
| **Status** | 003 ✅; 001, 002 🔄 (peer agreement); 011 🔄 (only open criterion: mcp-r2 successor review of the `McpToolCatalog`/`McpModule` change, via the shared-change notice); 013 🔄 (steps 3–5); 010 and 014 waiting |
| **Next Action** | Send the shared-change notice for 011 to consolidation (it names mcp-r2's successor). 011 → ✅ when that review comes back. 013 steps 3–5 edit `AgreementAi.cs`: wait for intake-r1's D7-1 re-pin to merge. 010 waits on that merge too; 014 waits on intake-r1's agreement |

### Critical Context
- **Merge gate.** No BFF code merges to master before umbrella task 031 is done.
- **Owner gates.** Every DEV write or deploy needs the owner's go; dev BFF deploys go only through uac-r2.
- **Pre-commit scan.** Run `pwsh projects/specialist-legal-agents-contracts-r2/tools/Test-RestrictedDiff.ps1` before every commit.

---

## Waiting on

| From | What | Sent |
|---|---|---|
| acclerator-r1 (`local_64a7776f-8f89-4df6-81b8-9bd990288b0d`) | Agree the schema location `src/accelerators/core/schemas/agent-positions.schema.json`; fix 66 joined seed positions (FR-12); confirm side intent; doc-check engines (024); renderer placement (014) | 2026-12-06, delivery unconfirmed |
| Consolidation (`local_eb6b8a72-956c-4807-9ba2-543f707c39e9`) | Relay to mcp-r2's successor: confirm six `sprk_playbookrun` column names and name the successor. Relay to intake-r1: confirm the position shape and the `IAgreementAi` member list | 2026-12-06, delivery unconfirmed |

| Consolidation | Log the 011/013 shared-change notice (`notes/shared-change-notice-011-013-2026-12-06.md`, `adc918b3fd`); forward it to the BFF MCP server owner, whose review closes 011 | 2026-12-06, delivery unconfirmed |
| intake-r1 (`local_9e0e5cb3-a0cf-483b-a2be-4dc192253bb1`) | Reply to the same notice (gate floor, ADR-010 ceiling) | 2026-12-06, delivery unconfirmed |
| mcp-r2 (`local_d05d2f6b-4983-425e-8572-fa4d92b27338`) | Review of the 011 MCP change (closes 011); confirm the six `sprk_playbookrun` column names (closes 002) | 2026-12-07, queued |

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
