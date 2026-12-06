# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-06
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file; never prepend new blocks above old ones. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Wave 1 (001, 002, 003) |
| **Step** | Wave 1 built and reviewed; waiting on coordination replies |
| **Status** | 003 ✅ done; 001 and 002 🔄 wip (acceptance waits on peer agreement) |
| **Next Action** | When replies arrive: record them in `notes/decisions.md`, close 001/002. Then wave 2 (010, 011, 013, 014) once intake-r1 has seen the `IAgreementAi` member list and the engine-op contract |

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

## Open owner questions

1. **FR-15/FR-26, overriding unlocked firm positions.** Today a lower layer can replace an unlocked firm position, and the override is listed in `Overrides`. Option: lock firm positions by default instead.
2. **Read privilege depth on the profile tables (task 040).** Recommended: User/Basic, not Global.

---

## Quick Reference

- **Project**: specialist-legal-agents-contracts-r2 (Issue #3800, Epic #421)
- **Project CLAUDE.md**: `CLAUDE.md`
- **Task Index**: `tasks/TASK-INDEX.md`
- **Umbrella**: `projects/specialist-legal-agents-r1/` on `work/specialist-legal-agents-r1`
