# Task 036b: batch state model (2026-12-08)

Part 036b of task 036 (split table in `notes/036-split-and-rulings.md`). Scope: `Spaarke.Dataverse/Onboarding/` state types, the store, stage runs, `ProcessingJobType` 8, the unit tests, and a DI extension. No BFF registration (036c wires it). Nothing live was touched.

## What was built

| File | Content |
|---|---|
| `src/server/shared/Spaarke.Dataverse/Onboarding/ImportBatchStatus.cs` | `ImportBatchStatus` enum (100000000 Draft to 100000009 RolledBack, the schema script's `$BatchStatusLabels` order) and `ImportBatchStatuses.TryFromOptionValue` (an unknown or empty stored value is not a status, never Draft). |
| `.../ImportBatchStateMachine.cs` | Pure `Check(from, to, approvedFieldsMatch)`, `ApprovedFieldsMatch(...)`, `AllowedMoves`. Refusal code `ONBOARDING_BATCH_WRONG_STATE`. |
| `.../ImportBatchStore.cs` | `ReadAsync`, two `TransitionAsync` overloads (by id; by snapshot, for a decision made on an earlier read). One `UpdateIfRowVersionMatchesAsync` per transition setting status and `sprk_statuschangedon` together. Outcomes Applied, NoOp, NotFound, WrongState, Changed with codes `ONBOARDING_BATCH_NOT_FOUND`, `_WRONG_STATE`, `_CHANGED`. |
| `.../ImportBatchStageRuns.cs` | `StartAsync(batch, stage, attempt, ...)`: one `sprk_processingjob` row, job type 8, deterministic id and idempotency key from batch + stage + attempt. |
| `.../ImportBatchStateModule.cs` | `AddImportBatchState()`: store and stage runs (transient), `TimeProvider.System` if none registered. |
| `src/server/api/Sprk.Bff.Api/Models/ProcessingJob.cs` | `ProcessingJobType.OnboardingStage = 8` (one enum member; see "Out-of-scope touch"). |
| `tests/unit/domain/Dataverse/ImportBatchStateMachineTests.cs` | 254 test cases (generated 10 x 10 matrix, store, stage runs). No DI test: ADR-038 B3 bans "resolves non-null" assertions. |

Task 011's script already creates job type 8 ("Onboarding stage", `Setup-OnboardingBatchSchema.ps1`; `docs/data-model/sprk_importbatch.md` "Added to other tables"). No schema change was needed, and no `tests/scripts` file was touched.

## Transition table (POML step 2)

Allowed without condition (20): Draft>Staged; Staged>Staged, Staged>Validated; Validated>Staged, Validated>Validated, Validated>Approved; Approved>Staged, Approved>Loading; Loading>Loaded; Loaded>Verified; Verified>Released; Staged, Validated, Approved, Loading, Loaded, Verified > Failed; Loaded, Verified, Released > RolledBack. Conditional (1): Failed>Loading, only while `sprk_mappingversion == sprk_approvedmappingversion` and `sprk_reporthash == sprk_approvedreporthash`, all four set. The other 79 of the 100 pairs are refused with `ONBOARDING_BATCH_WRONG_STATE`, including Draft>Loading and Validated>Loading.

## Decisions the brief did not spell out (all in the code and tests; confirm or change)

1. **A repeat is a NoOp only when it carries inputs.** ADR-017: "repeating a completed transition with the same inputs is a no-op success". The store returns NoOp when the batch is already in the target, the target has an allowed incoming move, and the supplied `fields` (or the failure code of Failed) equal what is stored. A repeat with no inputs is WrongState: Loading>Loading with nothing to compare would let two runners both succeed in "claiming" the load. 036c's approve retry passes the approved hash and version, so Approved>Approved with equal inputs is a NoOp (200), with different inputs WrongState (409), as the 036 re-run notes recommend.
2. **Approved>Staged voids the approval**: the same update clears `sprk_approvedmappingversion`, `sprk_approvedreporthash` and `sprk_approval` (POML: "re-map voids approval"). The Decision Record stays (append-only). Supplying those columns on that move throws `ArgumentException`.
3. **Failure code**: a move to Failed requires a code (1 to 100 chars); any other move refuses one; leaving Failed clears it (DBNull).
4. **A lost race is not retried.** `DBConcurrencyException` becomes `Changed` (`ONBOARDING_BATCH_CHANGED`); the caller's decision was made on the version it read. `TransitionAsync(snapshot, ...)` lets 036c condition the Approved write on the version its checks read. A snapshot with no row version throws (never an unconditional write).
5. **Reserved columns**: the status, its time and the failure code cannot be supplied in `fields`.
6. **Stage names** use the job's own `--stage` rule (`^[a-z][a-z0-9-]{0,39}$`); a correlation id is at most 36 characters (column length). The idempotency key is `onboarding-stage-{runId:N}` (49 characters; the column holds 64).

## Out-of-scope touch (flag)

The brief's do-not-touch list names `src/server/api/**`, and its scope names `ProcessingJobType` value 8 "wherever that enum lives". The enum lives in `src/server/api/Sprk.Bff.Api/Models/ProcessingJob.cs`. I made one targeted edit (one enum member and its doc comment) and no other change under `src/server/api/**`. If another agent holds that file, the edit is a single self-contained hunk.

## Stage-run row: census answer for the ArchTests failure (main session request)

`RecordOwnerAssignmentCensusTests` lists `sprk_processingjob` as a child table, so the `CreateAsync` at `ImportBatchStageRuns.cs` (`StartAsync`) needs a census entry. I did not edit the census file.

**(a) Identity and owner.** Stage runs are created by the onboarding job's app identity (the job host, `Sprk.Onboarding.Job`, stage start) and, where a stage is started from the BFF, by the BFF's app identity. Both go through the Spaarke.Dataverse `IGenericEntityService` as an application user. `sprk_processingjob` is user-owned, and `StartAsync` sets no `ownerid`: the row is owned by the creating application user (Dataverse's default). No owner resolution runs today. The row carries `sprk_initiatedby` only when a person started it.

**(b) Core record.** None. The run's only parent is `sprk_importbatch` (lookup `sprk_importbatch`, RemoveLink). A batch is not a core record and names no core or secure parent. The run holds the stage name, an id-built name, the idempotency key, a correlation id and status; no customer content (ADR-015). It is read app-only by the job and the BFF.

**(c) Proposed entry.** Recommended: **Waived, Permanent**, same shape as the Office job-tracking row:

```csharp
new CensusEntry("ImportBatchStageRuns.cs", "sprk_processingjob", 1, Disposition.Waived,
    "spaarke-data-onboarding-r1 task 036b: the stage run of an onboarding batch (job type 8): a run record "
    + "(stage name, status, correlation id; ids only, never customer content) created by the onboarding job or the BFF "
    + "app identity and read app-only; its only parent is the user-owned sprk_importbatch, which names no core record. "
    + "Not a child of any root in live metadata.",
    WaiverKind.Permanent),
```

Alternative: **Routed** like `IntakeRunStore.cs`: inject `IRecordOwnershipResolver` into `ImportBatchStageRuns`, call `ResolveOwnerAsync(RecordOwnershipContext.ForChild(entity), ct)` over the `sprk_importbatch` lookup, refuse with a stable exception, and stamp `ownerid`. That needs the batch as a resolver parent, i.e. 036a's no-core `sprk_importbatch` rule (owner = the configured approver team), and `sprk_processingjob.sprk_importbatch` registered as a lineage lookup. It would put the run in the same audience as the batch and the Decision Record, matching uac-r2's ruling for the stored file. Trade-off: the stage run carries no secure content, so the waiver loses nothing today; Routed is the better fit if uac-r2 wants one owner rule for every row hanging off a batch. My recommendation is the waiver now (nothing to resolve until 036a lands) and a switch to Routed only if uac-r2 asks. Either way the census entry count for `ImportBatchStageRuns.cs` is 1.

## Placement Justification and Component Justification (CLAUDE.md §10, §11)

- **Placement**: the state model lives in `Spaarke.Dataverse` because the onboarding job (task 017/031), the BFF approve endpoint (036c) and the rules engine share it; the BFF does not call `AddImportBatchState()` yet. No new package. The BFF publish size is unchanged by this part (classes in an assembly it already ships); the main session measures the delta.
- **Existing**: `IntakeRunStore` (intake run on `sprk_processingjob`: row-version claim, deterministic run id) and `IGenericEntityService.UpdateIfRowVersionMatchesAsync`. No existing status model carries approval, cutover or release.
- **Extension**: `IntakeRunStore` is BFF-internal and intake-specific (claim, request lookup), so the job could not share it; its pattern (name-based id, conditional write, duplicate-create read-back) is copied, not forked from its code.
- **Cost of doing nothing**: FR-02 fails: nothing refuses Draft>Loading or a load of an unapproved batch, and two writers can both move a batch.

## ADR check (task-execute Step 9.5, manual against `.claude/adr/INDEX.md`)

| ADR | Result |
|---|---|
| ADR-002 | No plugin; invariants in code in one owner (the state machine); the schema enforces none. |
| ADR-010 | One `AddImportBatchState()` extension, concrete registrations, no interface for a single implementation; options none. |
| ADR-015 | Row name, key, stage, failure code hold ids and codes only; logs carry ids, statuses and exception type names, never a message. |
| ADR-017 | Each transition is one conditional update; a lost race is `ONBOARDING_BATCH_CHANGED`; repeats converge (decision 1); stage runs keyed batch + stage + attempt. |
| ADR-019 | Stable codes are constants on the types; the HTTP mapping (ProblemDetails) is 036c's. |
| ADR-028 | No secret, no identity handling in this part. |
| ADR-038 | Tests in `tests/unit/domain/Dataverse/`, no live Dataverse. |

## Code review (task-execute Step 9.5, self-review)

- Read-then-write window: closed by the row version; the by-id overload reads then writes on that read's version.
- `ReadAsync` treats only Dataverse's ObjectDoesNotExist fault as NotFound; a timeout propagates (test).
- `StartAsync`'s catch reads the row after any create failure; if the read itself faults it returns null and the create's own exception is rethrown, so a permission fault is never reported as "already exists".
- Known limit, filed for 036c / the job: stage runs have no completion or status-update method here (the job owns its run status, as intake's job does); add when task 017/031 needs it.
- Observation, not changed (outside scope): Office job reads (`OfficeJobStatusService.IsIntakeRun`) exclude only job type 7. A type-8 row could be returned by an Office read only if the caller's key or id matched; onboarding keys are `onboarding-stage-...` and ids are name-based, so no Office caller can present one in practice. A guard on `JobType == 8` there is a cheap hardening for the BFF owner.

## Evidence

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| `ImportBatchStateMachineTests` | 254 passed, 0 failed |
| All `Sprk.Bff.Api.Tests.Domain.Dataverse` | 2746 passed, 0 failed |
| Seed proof 1 (matrix): add `Draft>Loading` to the production table | 4 failed (`Check_EveryPairOfTheMatrix(Draft, Loading)`, store refusal for the pair, the load-without-approval theory, the 20-move count); restored, all pass |
| Seed proof 2 (conflict): make the store's `DBConcurrencyException` catch never match | `Store_ALostRace_IsMappedToBatchChanged_NotAnOverwrite` failed; restored, all pass |
| `tests/Spaarke.ArchTests` (full run, before the DI test removal) | 3099 passed, 3 failed: (1) census, the stage-run create (entry proposed above); (2) ADR-038 B3 on my DI test, fixed by deleting the test; (3) ADR-032 F.1: `AddImportBatchState` is not reachable from `Program.cs`. (3) needs a reasoned row in `AsymmetricRegistrationTests.UnreachableRegistrars` (file not mine; proposed text below) and disappears when 036c wires the module. |

Proposed `UnreachableRegistrars` row (for whoever owns that file; same shape as the bulk writer's):

```csharp
["ImportBatchStateModule.cs::AddImportBatchState"] =
    "Shared-library registrar for the onboarding batch state store and stage runs (spaarke-data-onboarding-r1 task 036b). Not called by the BFF until task 036c wires it; its other caller is the onboarding job host. It registers unconditionally (no gate), so there is no asymmetry to check.",

## Round 2 (2026-12-08): D-ON-23 state, BFF stage-run create, job adoption

Scope: uac-r2's binding conditions and D-ON-23 (POML 036 constraints "owner D-ON-23 §1" and "uac-r2 2026-12-08 (036b round 2)").

| Change | Where |
|---|---|
| `Baselining = 100000010`; release order `Verified -> Baselining -> Released`; `Verified -> Released` removed; `Baselining -> Failed`, `-> RolledBack`; `Baselining -> Baselining` is a repeat (NoOp for equal inputs, refused without inputs) | `ImportBatchStatus.cs`, `ImportBatchStateMachine.cs` (22 unconditional moves; 2 conditional: `Failed -> Loading`, `Baselining -> Released`) |
| `Baselining -> Released` only when `sprk_baselinepasscompletedon` is set and the N and M the caller supplies in `fields` (`sprk_baselinedcount`, `sprk_willraisecount`) equal the stored counts; missing or non-integer counts do not confirm | `ImportBatchStateMachine.BaselineConfirmed`, `ImportBatchStore` |
| `ApprovedFieldsMatch` also needs the stored `sprk_triggerpolicy` to hash to `sprk_triggerpolicyhash`; `Approved -> Staged` clears `sprk_triggerpolicyhash` with the other approved fields | `ImportBatchStateMachine.ApprovedFieldsMatch`/`PolicyHashOf`, `ImportBatchStore` |
| The shared `ImportBatchStageRuns` loses `StartAsync` and takes no owner. It keeps `FindQueuedAsync`, `AdoptAsync` and `CompleteAsync`. `AdoptAsync(runId, batchId)` is ONE `UpdateIfRowVersionMatches` of Queued -> Running, after a read that matched run id, batch id, job type 8, status Queued and a row version; every other case returns `ONBOARDING_STAGE_RUN_NOT_QUEUED` and writes nothing | `ImportBatchStageRuns.cs` |
| The only stage-run create is the BFF's `OnboardingStageRunCreator.CreateRunAsync(batchId, stage, attempt, callingPerson)`: Queued, owner from `IRecordOwnershipResolver` over `ForChild(run)` (its own `sprk_importbatch` lookup), person stamped in `sprk_createdbyperson` and `sprk_initiatedby`, a refusal throws `OnboardingStageRunOwnerRefusedException` before any write, no parameter takes an owner | `src/server/api/Sprk.Bff.Api/Services/Onboarding/OnboardingStageRunCreator.cs` |
| Census: the create is Routed (`CensusEntry` + `OwnerWriteEntry`), the creator is in `PersonBearingWriters`, `ImportBatchStageRuns.cs` is in `PersonLessWriters`. New ArchTest `OnboardingStageRunCreateBoundaryTests`: no create takes an owner or team, the shared store has no create, the job's code names no run create (with must-fire and must-not-fire controls) | `tests/Spaarke.ArchTests/` |

Decisions to confirm (all pinned by tests):
1. **Queued and Running are `sprk_status` Pending (0) and In progress (1).** The processing-job choice has no Queued or Running label and no new value was created. If uac-r2 or 011 wants distinct values, only the four constants in `ImportBatchStageRuns` change.
2. **The run's correlation id is its own id** (`runId.ToString("D")`, 36 characters, the column limit): it is the `--correlation-id` the job is started with, and it is what `AdoptAsync` matches. The round 1 `correlationId` and `initiatedBy` parameters are gone.
3. **`PolicyHashOf` = lowercase hex SHA-256 of the stored policy text.** The batch stores the canonical expanded policy, so this equals "SHA-256 over canonical JSON". Task 040 owns the contract; when it lands this method delegates to it. A hash 040 would not reproduce fails closed (Failed -> Loading refused).
4. **Release counts travel in `fields`.** 036c/062 pass the confirmed N and M as `sprk_baselinedcount` and `sprk_willraisecount` on the Baselining -> Released call; they are compared with the stored values and then rewritten unchanged.
5. **Four-eyes is left to 036c.** It needs the config switch, the approver identity and the 409/403 mapping, all in the approve service. What 036c reads: `sprk_createdbyperson` of every `sprk_processingjob` row of job type 8 with `sprk_importbatch` = the batch (a plain query; no store method was added here). The creator guarantees every run it makes names a person; a run with none (written outside the creator) must refuse.
6. **No DI registration of the creator.** Nothing calls it yet; tasks 042, 045 and 062 register it with their endpoints.

## Review fixes (2026-12-08, adversarial review of 036a/036b)

| Finding | Fix | Test(s) in `ImportBatchStateMachineTests` |
|---|---|---|
| F1 stale baseline pass | Verified -> Baselining clears `sprk_baselinepasscompletedon`, `sprk_baselinedcount`, `sprk_willraisecount` in the same write; supplying them on that move throws | `Store_AReRunAfterAFailure_StartsANewPass_AReleaseNeverConfirmsAgainstTheOldPass`, `Store_VerifiedToBaselining_CannotAlsoSupplyThePassColumns` |
| F2 reserved columns | `ownerid` and `sprk_triggerpolicyrequest` are never accepted. The validate columns (mapping version, report hash, stored policy) are accepted only on a move into Validated. The approval columns are accepted only on Validated -> Approved and its repeat. `ApprovedFieldsMatch` requires `sprk_approval` | `Store_DraftToStaged_CarryingAnApprovalColumn_IsRefused_*`, `Store_ApprovedToLoading_WithANewTriggerPolicy_IsRefused_*`, `Store_OwnerIdOrThePolicyRequest_InFields_IsRefusedOnEveryMove_BeforeAnyIo` (121 pairs), `ApprovedFieldsMatch_AlsoNeedsTheApprovalLinked`, plus must-not-fire `Store_ValidatedToApproved_*`, `Store_TheValidateColumns_*` |
| F2 forged snapshot | `ImportBatchSnapshot` has an internal constructor and internal setters, so only `ReadAsync` builds one. Chosen over a re-read inside the write: it is the smaller change, it closes the hole at compile time for every caller outside `Spaarke.Dataverse`, and it costs no second Dataverse read per transition | `Snapshot_CannotBeBuiltOrChangedOutsideTheStore` |
| F2 NoOp vs claim | `ImportBatchStateMachine.IsClaim` (Loading). A repeated claim is always refused. Any other repeat with equal inputs, empty included, is a NoOp | `Store_ARepeatedLoadingClaim_IsRefused_EvenWithEqualInputs`, `Store_TwoRunnersClaimingTheLoad_OnlyOneSucceeds`, `Store_ABareRetryOfANonClaimMove_IsANoOp_NotAConflict`, `Store_LoadingToLoaded_RetriedBare_IsANoOp` |
| F2 adoption stage | `FindQueuedAsync` / `AdoptAsync` take the stage and refuse another stage's run | `Adopt_ARunOfAnotherStage_FailsClosed_AndLeavesItQueued` |
| K1 adoption | A run is adopted only while `sprk_starteddate` is empty. The creator reuses an existing row only when the batch, stage, attempt and key match and the row is owned by the team resolved now; otherwise it throws | `Adopt_ARunSetBackToPendingAfterItStarted_IsNeverAdoptedAgain`, `Create_ARowAtTheRunsIdNotOwnedByTheResolvedTeam_IsNeverReused`, `Create_ARowAtTheRunsIdOwnedByTheResolvedTeam_IsReused` |
| K1 counts | The count columns are written as `int`; a value outside 0 to int.MaxValue throws | `Store_ConfirmedCountsSuppliedAsLong_AreWrittenAsWholeNumbers`, `Store_ACountOutsideTheWholeNumberRange_IsRefused_*` |

## Known limits

- **Failed is a dead end except for a load.** Failed -> Loading (while the approval holds) is the only move out of Failed. A batch that failed before approval, or whose approval no longer holds, cannot move again until task 062 adds Failed -> RolledBack.
- **The D-ON-23 columns do not exist yet.** The store and the stage-run creator read and write columns that exist only after the task 011 amendment and its DEV apply: `sprk_triggerpolicy`, `sprk_triggerpolicyhash`, `sprk_triggerpolicyrequest`, `sprk_baselinepasscompletedon`, `sprk_baselinedcount` and `sprk_willraisecount`. Every store read names them, so against today's DEV schema each read fails. The tests use no live Dataverse. **Merge gate (D-242): no master merge until that schema is live on DEV and exported to the solution.**
- **The policy request is never written through the store.** Task 048's route writes `sprk_triggerpolicyrequest` in its own update, with no status move. No POML assigns it to a move.
- **The approval link is written with Approved** (see the 036c must list in `notes/036-split-and-rulings.md`).

## Questions for peers (put to them by the main session)

- uac-r2: census disposition for the stage-run create (Waived vs Routed, above), and who owns a stage-run row once the no-core batch rule exists.
- 036c: the stage-run completion API (if needed by the job), and the `Failed` code vocabulary (codes are free text up to 100 characters here; ADR-019 stable codes are the caller's).
