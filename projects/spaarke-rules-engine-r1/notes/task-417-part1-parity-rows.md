# Task 417 part 1: the engine's rows in the invariant parity corpus

> Date: 2026-12-26. Branch: `work/spaarke-rules-engine-r1-task-417a`. Tests only; no production change.

## Onboarding's statement (2026-12-25)

> "the principal and the parity corpus rows can be built on master now; the corpus shape stays (table, row, principal) -> accept | (code, column)"

This covers part 1 only. The task file's stop for onboarding 015/016 stays in force for everything under "What still waits".

## What is covered

`tests/unit/domain/Dataverse/Invariants/InvariantParityTests.EngineRun.cs`:

- `sprk_event` rows through every registry entry, under each engine run kind, a person and a migration batch.
- An ordinary engine Task (Create and Update) is accepted. Every check registered for `sprk_event` has a refusing row with its existing code and column.
- A guard fails when a check is registered for `sprk_event` without an engine row.
- The engine's stamp columns: the registry refuses each one for every principal. The single path's engine route is the only route that lifts that refusal; the difference has its own test.

Principal handling: `SameBatchRefill` gives its refill to a migration batch only (new case in `FieldMappingFromFilingParentTests.WhenOneConditionFails_...`). `IpStatusDerivation`, the one check that switches on the principal (IP rights, not `sprk_event`), treats an engine run as it treats a person and ends in a refusing arm (new test in `IpStatusCoreTests`).

## What still waits

Requirements for the bulk entry. Each is settled with the onboarding session before engine runs write through it.

| Requirement | Waits for |
|---|---|
| Origin Engine (`sprk_source`) is set by engine runs only, and stays fixed after create (task 305, Q-305-1), on bulk as on the single path | The bulk writer (contract §2.6: the writer sets `sprk_source`) and an agreed owner of the rule on the bulk path; corpus rows follow that owner |
| An engine write carries rule key, rule version, release and content hash (FR-14), and its other stamps | A route on the bulk entry for the engine to write its stamps. The stamp columns stay refused to every row's own values |
| An engine Task needs no legacy record number; the platform numbers it | A rule for engine runs in row 10. Until then a new event carries a record number on bulk, whoever writes it |
| `MigrationGuard` kind for `EngineRun` (contract row 16) | Onboarding 016 |
| Row 6: a secure record refused on bulk is routed to the single path. The refusal itself is covered | `IBulkRecordWriter` (onboarding 014) and the docket build's second pass (416) |
| Writer-level parity: the bulk writer against the single path | `IBulkRecordWriter` (onboarding 014 and 015) |
