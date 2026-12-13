# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-12
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | none — `/project-pipeline` Step 5, wave 3 |
| **Step** | Done + pushed: 001-003, 010-012, 020-023, 040, 041. Uncommitted in tree: 013 (record-card widget; 1 adversarial pass RUNNING), 025 (lookup tool; both passes done — fix round NEXT), notes/task-027-notes.md. 027 rescoped (hideNextSteps + fetch fallback only); new task 028 (BFF project-matter link route + move both wizard `` writes; deps 027; 029 now deps 028). |
| **Status** | in progress |
| **Next Action** | (1) 025 fix round (sonnet): share the caller-read + row reader via `internal static` helpers on Services/Signals/DecisionLookupSearch.cs (plan-driven contract + tests unchanged) and fix decisions.md row + file header that say "shared, not copied"; add `emailaddress1` to AssignedTo SearchColumns (RecordFieldSets.cs:131); add idColumn/nameColumn to LookupBody; distinct 403 message (not "try again"); contact too-short flag. Then conformance host (after 013 commits) + publish size. (2) Start 027 (opus) now — its files don't overlap 013/025. (3) On 013 review: fix round if F, commit 013. (4) Commit 025 after fixes. (5) 024 after 025 commits; 028 after 027. |
### Owner decisions 2026-12-13 (all in notes/decisions.md)
- Guard edits for 041/022 approved; 021 option A done (no model output / file names in pre-fill logs); MCP memory = measure at 039 (#4242).
- Owner approves 013/024/025 in mcp-r2's place; 027 wizard `` write -> BFF call (ADR-002 path C).

### Open
- #4249 (UploadSmallAsync logs file names) needs owner decision before 026/043.
- consolidation-r1 PR-time review of pre-fill service changes (021, 023 notes list them). uac-r2 caller-path review at PR.
- gh `project` scope for Board #2 fields; Redis capacity before 019; 20-page pre-fill timing before 039.
## Blockers

**Status**: None for Step 4.2.

---

## Parallel Execution

No agents running. Session cap 4. Commits so far: wave 1 + 012/020 (284ef21b82).

---

## Quick Reference

- **Project**: spaarkeai-mcp-bff-api-r3 · `CLAUDE.md` · `tasks/TASK-INDEX.md`
