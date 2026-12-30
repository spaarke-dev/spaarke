# Task 301 - sprk_eventtype_ref catalog sync

Status: done, uncommitted (the main session commits). Branch `work/spaarke-rules-engine-r1`. Written 2026-12-09.

## What it adds

| Area | Files |
|---|---|
| Schema script (not applied) | `scripts/rules/Deploy-RulesEventTypeSchema.ps1`, `tests/scripts/Deploy-RulesEventTypeSchema.Tests.ps1` (16 Pester tests). Six columns on `sprk_eventtype_ref`: `sprk_catalogkind` (choice 100000000 Action type, 100000001 Task type), `sprk_catalogclass` (text 50), `sprk_completionoutcomes` (memo 4000), `sprk_cataloglabel` (text 850), `sprk_catalogreleaseid` (text 100), `sprk_catalogremovedin` (text 100). Modes `-PlanOnly`, `-WhatIf`, `-Apply`, `-Verify`; exit 0/1/2; entity-scoped publish only. |
| Sync | `Services/Rules/Catalog/EventTypeCatalogSync.cs` (IO: paged read, 200-request transactions) and `EventTypeSyncPlanner.cs` (pure decisions). |
| Seam | `RulesModule.Catalog.cs`: `AddScoped<IReleaseImportedHandler, EventTypeCatalogSync>()` (task 210's post-import hook). |
| Identity | `ReleaseManifestRow.EventTypeIdFor(kind, code)` (shared file, task 302's; one added method): deterministic v5 row id per (kind, code). |
| Tests | `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Catalog/` (support fake, sync tests, import and committed-release tests). |
| ArchTests ceiling | `tests/Spaarke.ArchTests/ADR010_DITests.cs`: 1:1 interface ceiling 176 to 177 (documented entry). Shared file, one constant. |
| Docs | `docs/data-model/sprk_event-related-tables.md`: banner and six column rows. |

## Behaviour

- Runs after every import (and on a re-post of an already-applied bundle, task 210's retry rule). Reads the whole table in pages (5,000 rows, cookie; throws rather than act on a partial read), plans, writes in all-or-nothing transactions of at most 200 requests. A fault in one batch stops the sync with the fault; earlier batches stay; the next post re-reads and finishes (ids are deterministic, so a retry never duplicates).
- Identity is (kind, code), never the label (design 6.7). Create missing; update class, outcomes and label; the row name follows a changed catalog label only while it still equals `sprk_cataloglabel` (a firm rename is kept). The code and kind of an existing row are never written.
- A code the catalog dropped: the ACTIVE catalog row is deactivated and `sprk_catalogremovedin` set, once; never deleted. A code that returns is reactivated and the mark cleared. A row an administrator deactivated is left alone.
- A hand-maintained row (no catalog kind) whose code is a catalog code is taken over once, keeping its name. The Task row (`124f5fc9-...`), rows with no code, and unlisted hand-maintained rows are never touched.
- Full release: the committed `2027.Q1-full-draft` has 931 Action types and 680 Task types, 246 office values, longest outcomes JSON 175 characters; a test syncs every committed bundle and a 3,000-type synthetic catalog with 100-character codes (read in pages, bounded batches, re-sync writes nothing).
- Counts only in logs (ADR-015). An entry that does not fit the columns, or whose code another row already holds, is Rejected: the rest is written, then the sync throws so the importer counts a handler failure.

## Adversarial review (sonnet, one pass) and fixes

- F1 fixed: `sprk_eventtypecode` is a Dataverse ALTERNATE KEY (`Entity.xml` `sprk_eventtypecode_key`), so one row per code across both kinds, compared without case. The first draft created a second row for a code used in both kinds, for an ambiguous hand row or for the Task row's code, which would fail the key and roll back its batch on every retry. The planner now tracks occupied codes (every existing row, Task row included, case-insensitive), rejects the second claimant, and the fake enforces the key. CM-6 allows one code in both namespaces, but this table cannot hold both: such a release now reports a Rejected entry instead of silently stopping. None of the committed releases has an overlap.
- F4 fixed: this notes file, the conflict check and the BFF hygiene lines below.
- F3 (consumers flooded): see Owner decision 1. Not changed here.
- K: the sync runs at apply, not at effective date (a future `effectiveFrom` release deactivates dropped types while the previous release is in force); an empty catalog deactivates every catalog row; read-then-write has no row-version check; new rows leave `sprk_requiredduedate` and side-pane configuration null.

## BFF hygiene (CLAUDE.md section 10) and component justification (section 11)

- Placement: the BFF; the sync writes Dataverse at import time through `IGenericEntityService`, as the importer's handler. No new endpoint, no new background work, no package change (publish-size delta: none, no package change; no new CVE surface).
- Existing: `IReleaseImportedHandler` (task 210), `IGenericEntityService`, `ReleaseManifestRow` ids. Extension: the seam exists for this; nothing else could host a Dataverse-writing import step. New surface: one handler class, one pure planner, one id method. Cost of doing nothing: imported rules reference Action and Task type codes that no `sprk_eventtype_ref` row holds, so engine-created events could not bind an event type.
- ADR-002: no plugin; the write is the server-side path. ADR-010: one concrete class registered as the seam interface (ceiling entry added). Conflict check: `git diff --name-only` of this task's files against the files other uncommitted work touches (task 305 owns `Api/Events/*`, `Services/Rules/Execution/*`, `RecordTableRules.cs`): no overlap; `ReleaseManifestRow.cs` and `ADR010_DITests.cs` are the only shared files edited.

## Hand-offs

- Task 700 (live DEV): run `scripts/rules/Deploy-RulesEventTypeSchema.ps1 -PlanOnly`, then `-Apply` (owner OK), then `-Verify`, BEFORE the first release import. Without the columns the sync faults on the first read (counted as a handler failure; the release stays applied; re-post after the apply).
- Task 701/702: import the full release; the response `HandlerFailures` must be 0; re-post to confirm it is a no-op.
- Task 403 (evaluation) and the engine event creator read the Task/Action type rows by code through `sprk_eventtypecode`; `sprk_completionoutcomes` is the Task type outcome set JSON array of `{outcome, completionAction?}`.

## Owner decisions needed

1. Picker flood. Every ACTIVE `sprk_eventtype_ref` row is offered by the Create Event wizard search (`contains(sprk_name)`, top 10) and by the external creatable event type list (`ExternalDataService.GetEventTypesAsync`, 200 per page, throws over 5,000 rows; `ExternalProjectDataEndpoints` probes AppendTo once per active type). After the first full import there are about 1,600 more active rows. Options: (a) set `ExternalAccess:EventTypes:Allowed` before the live import; (b) make those readers filter `sprk_catalogkind` is null (a change in other areas; recommended, small); (c) import the catalog rows inactive and let the engine activate nothing. Recommendation: (b), before task 702.
2. A future-dated release deactivates dropped types at import. Accept (default) or defer deactivation to the effective date.

rework: none (new capability; replaces no existing code).
