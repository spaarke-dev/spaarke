# Task 015b-3a: step model for a second step on one engine operation

Part of task 015b (refused-edit repair). Decision it implements: `decisions.md`, last row, item 1: a repair step NAMES its engine operation.

## The rule

- A run step runs an engine operation. `IntakeEngineOperations.OperationOfStep(step)` is the step name when it is an operation (`segment`, `redline`), or the prefix before the first `.` of `operation.suffix` when that prefix is a known operation (`redline.repair` runs `redline`). Anything else, including an empty suffix (`redline.`), is no operation (null).
- Attempts: `IntakeRunState.BeginExternalStep`, on a step's FIRST start, takes `max(current rule, highest attempt of any other step on the same operation + 1)`. Segment 1, redline 1, redline.repair 2: a distinct idempotency key, output path (`out/redline/2/`), staged plan (`in/redline/2/plan.json`), dispatch marker, timeout key and dispatch order. A restart of the same step keeps today's rule (highest + 1; a repeat of an unrecorded send keeps its attempt), so a re-driven repair after a timeout is redline/3.
- One helper decides "does this step run this dispatch?": `IntakeRunState.StepRunsDispatch(step, dispatch)` = the step's operation is the dispatch's AND, for a step named `operation.suffix`, the dispatch attempt equals the attempt recorded for the step. `AwaitedStepFor(dispatch, dispatched)` returns the awaited step name when that holds.
- A step named exactly by its operation keeps the step-only rule (no attempt comparison): the run's recorded execution id already binds the attempt, and existing tests and old stored states (no attempts) rely on it. So a run with no `op.suffix` step behaves as before.

## Where it is used

| File (`src/server/api/Sprk.Bff.Api/Services/Intake/`) | Change |
|---|---|
| `Engine/IntakeEngineContract.cs` | `OperationOfStep` |
| `IntakeRunContracts.cs` | `BeginExternalStep` rule, `StepRunsDispatch`, `AwaitedStepFor` |
| `Engine/IntakeEngineCompletionJobHandler.cs` | finds the awaited STEP with `AwaitedStepFor(dispatch, dispatched: true)`, passes that step name to `RecordExternalStepResultAsync` and `StopAwaitedStepAsync` |
| `Engine/IntakeEngineTimeoutJobHandler.cs` | finds the awaited step with `AwaitedStepFor(dispatch)`; none = the same logged no-op as a store `NotApplicable`; passes the step name to `StopAwaitedStepAsync` |
| `IntakeRunStore.cs` | `AwaitsDispatch` and the `RecordExternalStepResultAsync` check also require, through `ExecutionBelongsToStep`, that an execution id that parses as an engine dispatch key is one the step runs (`StepRunsDispatch`). An id of another shape (the `exec-segment` ids of the store tests) carries no operation and keeps the earlier rule. |

Completions stay untrusted input: nothing else about validation changed (closed operations, closed attempt range, key shape, run id).

## Tests

`tests/integration/seam/Intake/IntakeEngineDispatchSeamTests.cs` (the harness double `NdaLikeHarness` takes `withRepairStep`: segment, redline, redline.repair; the double names its operation as the part before the dot) and the new `IntakeEngineStepModelTests.cs`.

- `RepairStep_IsDispatchedUnderTheNextAttempt_WithADistinctKeyPathAndTimeout`: keys segment:1, redline:1, redline:2; attempts {1,1,2}; plan, marker and timeout key of attempt 2.
- `RepairCompletion_IsRecordedUnderTheRepairStep_AndTheRedlineResultIsKept`: stored under `redline.repair` with `out/redline/2/`; `redline` keeps `out/redline/1/`; continuation marker `engine-continued:redline:2`; the run persists afterwards.
- `RepairStep_AStaleRedlineAttemptOneCompletionOrTimeout_IsANoOp_BeforeAndAfterTheRepairDispatch`: no writes, no continuation, not held; before the repair starts, after its dispatch, and with the execution column still naming redline/1 (including the store's `StopAwaitedStepAsync` and `RecordExternalStepResultAsync` called directly for the repair step with redline/1 ids).
- `RepairTimeout_HoldsTheRunForAnAdministrator_AndKeepsTheStoredSteps`: Held `intake.engine_timeout`, stage Build, status In Progress, steps segment and redline kept.
- `ReDrive_OfAHeldRepair_DispatchesItUnderTheNextAttempt_AndOnlyThatCompletionIsRecorded`: attempt 3; redline/2 completion no-op; redline/3 recorded under the repair.
- `IntakeEngineStepModelTests`: `OperationOfStep` table (12 cases), `BeginExternalStep` numbering and restart rules (and unchanged for a run without a suffixed step), `StepRunsDispatch` table.

## Evidence

- After: `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Intake"`: 919 passed, 0 failed, 4 skipped (live-model tests). `Spaarke.ArchTests --filter "FullyQualifiedName~Intake|FullyQualifiedName~Job"`: 31 passed. `dotnet format whitespace --verify-no-changes` on the seven changed files: clean. BFF build: 0 warnings, 0 errors.
- Before (the five source files copied back from HEAD, the new `IntakeEngineStepModelTests.cs` moved out because it does not compile without the new API, then restored): the five repair seam tests above FAIL (5 failed, 900 passed); every pre-existing test passed. The `IntakeEngineStepModelTests` cases cannot run before the change (they call the new members).
- Not run: the full `Sprk.Bff.Api.Tests` suite beyond the Intake filter; no deploy.

## Notes for the harness part (015b-3b)

- The harness must dispatch a repair step with the operation its name gives (`redline`) and the `DispatchAttempt` the orchestrator put on the request (`IntakeHarnessRequest.DispatchAttempt`); the plan path is per attempt, so the repair's plan is `in/redline/{attempt}/plan.json`.
- Stage mapping (`IntakeEngineOperations.StageOf`) and the completion `Decide` already key on the OPERATION, so a repair's hold or fail shows stage Build like the redline's.
- `IntakeEngineDispatchId.Position` (attempt first, then operation) now orders repair after redline because attempts are numbered across the run.
