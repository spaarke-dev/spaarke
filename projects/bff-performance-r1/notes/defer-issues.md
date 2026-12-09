# Defer / Issue Tracking — bff-performance-r1

> **Source of truth** for deferred work + newly-discovered issues in this project.
> Each entry has a paired GitHub Issue. See `/project-defer-issue-tracking` skill for the protocol.
>
> **Rollup view**: `gh issue list --label bff-performance-r1`

---

## Open (in priority order)

### ISS-001 — Grid overview chat tool skips the table-name check the other chat tool handlers apply

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | someday |
| **Filed** | 2026-12-08 |
| **Source** | Task 011 review (request-scoped chat metadata reads) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3977 |

**Description**

Pre-existing and outside this project's scope. In `GridOverviewHandler.cs` the root entity name is taken from a saved grid's FetchXML and used to build a Dataverse metadata read without the logical-name check and normalisation that the other chat tool handlers apply to table names before they read metadata. The behaviour gap: an unexpected name in a saved grid configuration does not produce the same clear "unknown table" outcome as it does in the other handlers. Severity: low; no user-visible fault known.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/GridOverviewHandler.cs:335` (target entity chosen from the FetchXML root)
- `src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/GridOverviewHandler.cs:347` (metadata read built from that name)

**Suggested fix** (if known)

Route the name through the same validation the other handlers use, and add a test for the unexpected-name case.

**Estimated effort**: 1-2 hours
**Blockers**: none
**Related**: task 011 (`notes/task-011-notes.md`)

---

## In Progress

*None.*

---

## Closed (Done / Won't Fix / Superseded)

*None.*

---

## Notes

- IDs are sequential per kind: DEF-001, ... ISS-001, ...
- ID never gets reused after closure.
