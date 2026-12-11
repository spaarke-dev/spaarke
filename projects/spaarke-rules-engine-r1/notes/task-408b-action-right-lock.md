# Task 408b: the Action-to-right lock

Status: built on `work/spaarke-rules-engine-r1-408b`, awaiting the uac-r2 gate. Written 2026-12-11. Binding spec: `ip-contract-alignment.md` §17 and the uac-r2 rulings of 2026-12-11 (below). The "408 commit from the stored right" half of 408b comes after the interactive fix merges; it is not in this diff.

## uac-r2 rulings (2026-12-11, binding)

1. The lock keys on the STORED `sprk_source` ∈ {1 System, 5 Engine} ALONE, with no type test. On those rows `sprk_regardingipright`, `sprk_regardingipfamily`, `sprk_eventtypecode` and `sprk_eventtype_ref` are fixed after create. A fault in the stored-row read, or a missing row, refuses. Code `record_update.regarding_locked`.
2. `sprk_regardingipfamily` stays a filing lookup: not writer-only, frozen only on origin 1/5 rows.
3. A sibling of `PrivateMessageWriteGuard.RefuseUpdateAsync`, asked at the same places, with a must-ask census ArchTest.
4. `WorkProductRecordPersister`: a shape-only refusal of the four columns on every event update, after a grep proof that no producer sets them.

## Mechanism

`src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventRegardingLock.cs`:

- `RefuseUpdateAsync` (line 116): an update of `sprk_event` naming a locked column (any key form: `col`, `col@odata.bind`, navigation name in any case, `_col_value`) reads the row's `sprk_source` app-only (a `QueryExpression` by `sprk_eventid`, `TopCount` 1). The condition is line 159: origin 1 or 5 (`LockedSources`, line 69) refuses with `record_update.regarding_locked`; any other value, or none, passes. A read fault, a value that is not a choice, or no app-only reader refuses with `record_update.regarding_locked.check_unavailable` (it extends the lock code, so a count of `regarding_locked` includes it). A missing row refuses with `record_update.regarding_locked.not_found` (uac-r2 pass 1, F1-a: not retryable; each writer answers it as its usual not-found, see "uac-r2 pass 1 fixes" below). An update naming no locked column, or another table, reads nothing.
- `RefuseLockedColumns` (line 87): the shape-only refusal for the persister.
- HTTP: `ProblemDetailsHelper.RecordOwnerRefused` maps the lock code to 409 and the unavailable code to 503 (the private-message guard's precedent), with their own titles. A writer on the "throw" contract throws `RecordOwnerUnresolvedException` with the code (`UpdateRefused`).
- Why not the shared shape gate: `RecordTableRules.RefuseFixedAfterCreateColumns` takes only the table and the keys (no record id, no reader), so it cannot express a row-conditional lock. The private-message guard is the existing pattern for a row check asked at the generic writers, and the lock copies it.
- Why two codes: the unavailable answer has to be retryable (503) and the lock answer not (409), as for the private-message guard. Both start with `record_update.regarding_locked`.

## Per-path coverage (call sites)

| Path (051 list) | Where the lock is asked | Evidence |
|---|---|---|
| `OwnedChildWrite.RefileAsync` (the ONE re-file core) | `Services/Dataverse/OwnedChildWrite.cs:2405`, after the private-message guard and before both the ordinary update and the re-file | path tests `RefileCore_*`; census `Guarded` |
| `ChildRecordEndpoints.UpdateAsync` (event filing route and the other child routes) | through `RefileAsync` (`Api/ChildRecordEndpoints.cs:952`); the only earlier write is none (the shape checks, the caller's row read, `KeepRegardingPairWholeAsync` read and the index drop write nothing) | census `Listed` with `CoveredBy RefileAsync` |
| `DataverseUpdateRecordHandler` (chat update tool) | through `RefileIfFiledAsync` → `RefileAsync` (`Services/Ai/Handlers/DataverseUpdateRecordHandler.cs:639`). Every event update reaches it: the only earlier returns are refusals, the index-only no-op (nothing written), and `FileProjectAsync`, which applies only to a table whose pair the BFF manages (`BffManagedPairColumnsOf`: projects), never an event | census `Listed` (`ValidateChat`, `ExecuteChatAsync`) with `CoveredBy RefileAsync` |
| `DataverseUpdateHandler` (playbook output mapping) | `Services/Dataverse/DataverseUpdateHandler.cs:222` | path tests `OutputMapping_*` |
| `UpdateRecordActionCore` (Update Record node, action seam confirmed proposal) | `Services/Ai/Nodes/ActionCore/UpdateRecordActionCore.cs:408` (scope made only when `Triggers`) | path tests `UpdateRecord_*` |
| `FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync` (push, per child) | `Api/FieldMappings/FieldMappingEndpoints.cs:1892`; a refused child is counted failed with the code and the push goes on | path tests `Push_*` |
| `RecordCreationService.Repair` | `Services/RecordCreation/RecordCreationService.Repair.cs:267`; lock → Skipped, unavailable → Failed | `RecordRepairModeTests.EngineEventLock` |
| `WorkProductRecordPersister` | `Services/Ai/WorkProductRecordPersister.cs:190`, shape only (ruling 4) | `WorkProductRecordPersisterTests` |

`EventEndpoints.RefileEventAsync` (`PATCH /api/v1/events/{id}/filing`) passed no app-only reader to the re-file core. It now takes an optional `[FromServices] IGenericEntityService? appOnlyEntities` and passes it on. Without it, every event re-file naming a locked column would fail closed (503), including a person's own re-file to a right. Correction (uac-r2 pass 1, F3): the route's filing-shape check (`ChildRecordEndpoints.FilingShapeProblem`) accepts any `sprk_regarding*` column, so `sprk_RegardingIPRight@odata.bind` and `sprk_regardingipfamily` reach the re-file core on this branch today; the lock on that route is live now, not only after the IP merge. An earlier version of this note said the shape check refused them; it does not. Route tests: `SecureChildOwnershipAiToolTests.EngineEventLock` (origin 0 written, origin 5 409).

## Grep proof for ruling 4 (no work-product producer targets a locked column)

The persister's target is a `sprk_aitopicregistry` row (`sprk_hostentity`, `sprk_targetfield`), configuration data; no C# writes registry rows.

```
git grep -nE "sprk_hostentity['\"]?\s*[:=]\s*['\"]?sprk_event"                        -> no match (exit 1)
python: scripts/seed-data/ai-content/sprk_aitopicregistry.json rows                    -> matter-health sprk_matter sprk_performancesummary
                                                                                          matter-summary sprk_matter sprk_recordsummary
git grep -nE "(sprk_regardingipright|sprk_regardingipfamily|sprk_eventtypecode|sprk_eventtype_ref)" \
    -- scripts/seed-data/ai-content/ src/.../WorkProductRecordPersister.cs src/.../OutputRouter.cs
                                                                                       -> two hits, both in descriptions of the create-task capability
                                                                                          (dataverse.create_record of a NEW event), not the persister
git grep -ln "sprk_aitopicregistry" -- 'src/**/*.cs' 'scripts/**/*.ps1'                -> field-security and export scripts, InsightEndpoints (reads);
                                                                                          Set-MatterSummaryTopicRegistryKey.ps1 targets sprk_matter
```

No producer sets any of the four columns on an event update, so the shape-only refusal loses nothing.

## Tests

- `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Execution/EngineEventRegardingLockTests.cs`: every locked key form refused on origin 1 and 5; origins 0, 2, 3, 4 and none pass; no read for other columns or tables; fail closed (fault, missing row, non-choice value, no reader); cancellation propagates; shape-only refusal; HTTP 409/503 with the code; stable codes.
- `tests/integration/data-mutation/Rules/EngineEventRegardingLockPathTests.cs`: for the output mapping, the Update Record node (and a confirmed proposal AS the person), the push and the re-file core, must fire on re-file (right, family) and re-type (code, lookup) on origin 1 and origin 5, nothing written; must not fire on origin 0 (re-filed and re-typed); fail closed on a read fault (and, for the re-file core, with no reader).
- `tests/integration/data-mutation/RecordOwnership/RecordRepairModeTests.EngineEventLock.cs`: Repair skipped on origin 1 and 5, failed on a read fault, written on origin 0 (one fault hook added to `RepairWorld.Entities()`).
- `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/WorkProductRecordPersisterTests.cs`: each locked column refused before any write; an ordinary event column still written.
- `tests/Spaarke.ArchTests/EngineEventRegardingLockCensusTests.cs`: the census (signals `RefuseAppOnlyWrite` and `RefuseFixedAfterCreateColumns`; 5 guarded, 13 listed, exact-count non-vacuity) and its controls (must fire: an unguarded caller of either rule, an uncovered predicate, a shape-only entry without its call; must not fire: a guarded writer, a shape-only writer with its call, the rule definitions).

## Seeding proofs

1. Guard: the decision at `EngineEventRegardingLock.cs:159` changed to always pass (`|| true`). `EngineEventRegardingLock|RecordRepairModeTests`: 42 failed / 201 passed. Restored: all pass.
2. Census: the lock call removed from `DataverseUpdateHandler.UpdateAsync`. Census: 1 failed ("asks a column rule but not EngineEventRegardingLock.RefuseUpdateAsync(", and "expected to ask ... the lock call was removed"); `EngineEventRegardingLockPathTests`: 13 failed / 33 passed. Restored: all pass.

## Known limits (K) and follow-ups

- K: the lock is BFF-side. A model-driven form or another direct Dataverse client still writes the columns (no plugins, ADR-002). A form lock or field security on the four columns for origin 1/5 rows is the platform-side counterpart; not in this diff.
- K: like the private-message guard, the app-only origin read runs before the caller's own row read on some paths (output mapping, Update Record node, push, the chat tool's re-file core), so a refusal can tell a caller that a row they cannot see is an engine or system event. Same exposure as the accepted private-message guard; the browser child route reads the row as the caller first.
- Fixed (uac-r2 pass 1, F1-b): the chat tool used to word a lock refusal as "the record's owner could not be decided — {reason} ({code})". It now says "The update was NOT written: {reason} ({code})." for every `regarding_locked*` code and for the private-message guard's two codes.
- Merge watch (IP branch): IP adds `sprk_regardingipfamily` as a core-ancestor stamp (`CoreAncestorResolver.CoreAncestorLookups`). A re-stamp written through a generic update path (Repair, or a writer that puts the stamp in its payload) on an origin 1/5 event would now be refused. `CoreAncestorRestamper` writes through its own seam and does not ask the lock; check at the IP merge that no family-move re-stamp of an engine Action goes through a guarded path.
- Owed by the engine (not in this diff): `EngineEventCreator` must set `sprk_regardingipright` in its fixed body on every engine Action about a right, once the column is on master (§17).
- Next (408b part 2): interactive commit and `EvaluateActionJobHandler` derive the right from the Action's stored `sprk_regardingipright`, read as the app after the caller's check.

## BFF hygiene (CLAUDE.md §10) and component justification (§11)

- Placement: in the BFF, beside the engine's other `sprk_event` column rules. No endpoint, DI registration, package or background work added; `EventEndpoints.RefileEventAsync` gains one optional service parameter. Publish-size delta: one source file, no package (negligible; not measured against a master publish in this task).
- §11: Existing: the shared shape gate and the private-message guard. Extension: the shape gate cannot read the row, and the private-message guard is a different table's rule; the lock copies its shape and call sites. Cost of doing nothing: a generic update re-files an engine or system Action onto another right or family, or re-types it, and the engine's commit and evaluation act on a right the Action was never about.

## Gates

- BFF build: succeeded, 0 warnings.
- `dotnet format whitespace --folder --include <15 changed .cs files> --verify-no-changes`: clean.
- Full ArchTests: 3390 passed, 0 failed (the new census included).
- Gate filter `RecordCreation|Rules` plus the touched path classes (EngineEventRegardingLock, RecordRepair, WorkProductRecordPersister, PrivateMessage, DataverseUpdateHandler, UpdateRecordActionCore, FieldMappingEndpoints, ChildRecordEndpoints, DataverseUpdateRecordHandler, EventEndpoints, ProblemDetailsHelper, SecureChildOwnershipAiToolTests): 5129 passed, 16 failed. All 16 are `InteractiveAuthTests` (the 408 fix agent's file) and fail at web-host startup in code this diff does not touch: `RulesProvenanceEndpoints.GetTaskProvenance(Guid id, HttpContext, ProvenanceService provenance, ...)` (task 419) has `provenance` inferred as a request body ("Body was inferred but the method does not allow inferred body parameters") because that host does not register `ProvenanceService` (`RulesModule.Provenance.cs`). Reported, not fixed here.
- Full `Sprk.Bff.Api.Tests` (one run on a loaded machine, 1 h 48 m): 62994 passed, 265 failed, all in web-host contract and seam classes (Office, Documents, Insights, Compose); a rerun of only those 141 classes failed a different set of 98, and a failed class rerun alone passed (`DocumentIdentityByIdContractTests` 11/11). Load-driven, not this diff (none of them updates an event).

## uac-r2 pass 1 fixes (2026-12-11)

Binding findings: `ip-contract-alignment.md`, "uac-r2 pass 1 on the 408b lock". Merged `work/spaarke-rules-engine-r1` first (46f42783d5).

- **F1-a.** A row the lock's read does not find now refuses with `record_update.regarding_locked.not_found` (`EngineEventRegardingLock.NotFound`), not the retryable 503 `check_unavailable`. Read faults, a non-choice value and no reader stay `check_unavailable`. Each writer answers `not_found` as its usual not-found:
  - `DataverseUpdateHandler` and `UpdateRecordActionCore`: `DataverseUpdateHandler.RecordNotFoundRefusal` (`RecordMissing`, the same message their update-only write gives).
  - Field-mapping push: the per-child "Not written: the record was not found ... (RecordMissing)" entry.
  - `RecordCreationService.Repair`: `Skipped` with `row_not_found`.
  - `OwnedChildWrite.RefileAsync` returns the code, and its two callers map it:
    - `ChildRecordEndpoints.UpdateAsync` (and so `PATCH /api/v1/events/{id}/filing`): 404 `child_record.not_found` "The event was not found.".
    - `DataverseUpdateRecordHandler`: reads the row as the caller (the index-only update's precedent) and returns that error. A row the caller can still read keeps the lock's refusal.
- **F1-b.** `DataverseUpdateRecordHandler.RefileRefusal` has a new arm before the generic owner text. For every code starting `record_update.regarding_locked`, and for the private-message guard's `not_fileable` and `check_unavailable`, it says "The update was NOT written: {reason} ({code}).".
- **F3.** Route tests for `EventEndpoints.RefileEventAsync`: origin 0 with `sprk_RegardingIPRight@odata.bind` and `sprk_RegardingIPFamily@odata.bind` is 204 and written; origin 5 is 409 `regarding_locked` and nothing is written. The route now declares `.ProducesProblem(503)`. The note's claim about the filing-shape check is corrected above.
- **Tests:**
  - `SecureChildOwnershipAiToolTests.EngineEventLock` (new; the scripted client gained the event's two IP lookups and their entity sets).
  - `EngineEventRegardingLockPathTests`: `*_AMissingRow_*` for the output mapping, the Update Record node, the push and the re-file core.
  - `RecordRepairModeTests.EngineEventLock`: `AnEventTheLockDoesNotFind_*`.
  - `EngineEventRegardingLockTests`: `AMissingRow_RefusesWithNotFound`; the fail-closed test no longer counts a missing row.
  - Every not-found test compares a missing id naming a locked column with a missing id naming none, on the same writer.
- **Seeding proofs:**
  1. F1-a: the guard's missing-row answer set back to `CheckUnavailable`. Lock, Repair and world-harness tests: 8 failed / 1152 passed. The 8 are the unit test, the four path tests, Repair, the route race and the chat missing id. Restored: all pass.
  2. F1-b: the new arm disabled (`&& false`). `SecureChildOwnershipAiToolTests`: 1 failed / 910 passed (the wording test). Restored: all pass.
- **Gates:**
  - BFF build: succeeded, 0 warnings.
  - Gate filter `Rules|RecordCreation|EngineEventRegardingLock|OwnedChildWrite|DataverseUpdate|UpdateRecordAction|FieldMapping|EventEndpoints`: 4561 passed, 0 failed. The `InteractiveAuthTests` host fault is gone after the merge.
  - Full ArchTests: 3420 passed, 0 failed.
  - `dotnet format whitespace --folder --include <14 changed .cs files> --verify-no-changes`: clean.

## uac-r2 pass 2 (3fc66ddf3b): ACCEPTED, 2026-12-11. Merged into the rules branch.

- **Part B anchors only on `EngineEventColumns.IsEngineStamped` rows, never on origin 1, and derives the family from the right** (uac-r2 ruling; also `ip-contract-alignment.md` §17). A K1 precondition from the 418 review also applies: before commit is enabled, `PlanExecutor` refuses when a settings loader is registered but nothing was loaded.
- **Line numbers.** The file:line references above point at the 89354d0985 layout. The current locations are: the guard in `Services/Rules/Execution/EngineEventRegardingLock.cs` (`NotFound` constant, missing-row branch, decision, `RefuseLockedColumns`) and the call sites in `OwnedChildWrite.RefileAsync`, `DataverseUpdateHandler`, `UpdateRecordActionCore`, `FieldMappingEndpoints` (per child), `RecordCreationService.Repair`, `WorkProductRecordPersister` and `EventEndpoints.RefileEventAsync`. Find them with `git grep EngineEventRegardingLock`. Exact numbers drift with every merge.
- **Known limits:**
  - **K-1.** In `DataverseUpdateHandler`'s Optimistic mode (`:226` vs `:494-501`), a missing row answers `RecordMissing` and an unreadable row answers with InvalidOperation text. No production caller resolves `IDataverseUpdateHandler` (it is registered only at `FinanceModule.cs:391`) or passes Optimistic. This is left with that handler's dead-registration question; it is not fixed here.
  - **K-2.** If the BFF app user ever lacked Read on an event, the lock would answer not-found for a row the caller can see. That fails closed, and the app user is System Administrator.
  - **K5/K6/K7** stay as recorded in `ip-contract-alignment.md` §17.
- **Master.** Merging to master needs the owner's go; the change travels with the rules branch.