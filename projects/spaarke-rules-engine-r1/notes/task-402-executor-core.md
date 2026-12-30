# Task 402: executor core (intent loop, atomic claims, gates, partial state, compensation)

Status: implemented and reviewed (one adversarial pass, Opus). Not committed: the main session commits by path. 2026-12-09.

## What changed

**Before:** `NullPlanExecutor` answered `NotExecuted`, and no plan was ever applied. A generic create (by a caller or the system) could name `sprk_source = 5` (Engine). This is Q-305-1, now refused.

**After:** `PlanExecutor` replaces the null executor (`RulesModule.Executor.cs`, registered last).

- **Declared order, unknown kinds.** It walks `plan.Intents` in declared order. A kind outside the closed set fails the run before anything is applied.
- **Claims.** Each intent that has a handler is claimed with one `sprk_event` create whose `sprk_intentkey` is the intent id (alternate key `sprk_event_intentkey`).
- **Gates:**
  - Auto: Auto-created / Green, and the handler's columns are applied.
  - Draft: Pending / Yellow. The handler drafts it if it can draft; otherwise it is held.
  - Confirm: Pending / Yellow. The row is a confirmation item that the executor builds, not the handler's Task.
  - Manual: Pending / Red, as a review item.
- **Gate strength.** The effective gate is `GatePolicy.Effective`. Settings and callers can only tighten it.
- **Partial state.** Each intent's state goes on the run as `RunExecution.Intents`. Trimming keeps failed and held intents and drops applied ones first.
- **Faults.**
  - A fault compensates only a claim this delivery created, then releases it, and the run is retried.
  - A permanent refusal is recorded and the loop goes on.
  - A refusal the server create could not decide (Unavailable, Undecided or Upstream) is treated as a fault.
- **Tier warning (213).** A draft-tier rule's warning (`AssuranceText.For`) leads the row's description.

## Decisions and deviations

- **D1: writes go through RecordCreationService, not IActionSeam or IEventsCapability.** This deviates from U-01 at the mechanism level (path C, comply in substance).
  - `IEventsCapability.CreateAsync` fails closed without an HTTP caller.
  - `IActionSeam.CreateTaskAsync` cannot carry stamps or a claim, and has no confirm or draft concept. This hits the POML escalation trigger "IActionSeam cannot express a Draft".
  - The engine create therefore goes through the one server create, `RecordCreationService`, as the system principal, with a typed `EngineRunRoute`. uac-r2 accepted this shape under conditions C1 to C5 (below).
  - **Owner question OQ-1:** accept that U-01 is met through RecordCreationService for engine rows.
- **D2: Confirm and Manual rows are held items, not Tasks (ADR-041).**
  - The row is named "Confirm: {type} ({rule})" or "Review: …". It has no event type and no due date.
  - Tasks 408 and 409 turn a confirmed item into its effect, using the plan.
  - **Owner question OQ-2:** is an `sprk_event` row with Pending state the right shape for a confirmation? The alternative is a separate confirmation surface.
- **D3: a kind with no handler yet (403 to 407) is held as `HeldNoHandler`, nothing is written, and the run ends `Executed`.**
  - This deviates from the task 106 note "no handler fails the run". Failing would dead-letter every run until 407 lands.
  - Nothing re-runs held intents later. Hand-off to 415 (recalculation).
  - **Owner question OQ-3.**
- **D4: each delivery of a run has the same run id (401).**
  - A claim held by this run is resumed: the idempotent handler is called again.
  - A resuming delivery never compensates or releases (review F1-1).
  - Handlers must be idempotent on the intent id. This is stated in the `IOutcomeHandler` contract.
- **D5: the files are folded together.** `IntentClaim`, `PartialState` and `Compensation` are folded into `PlanExecutor` and `EngineEventCreator`. Their parts are small, and their state is the executor's own.

## uac-r2 conditions C1 to C5

| | How it is met |
|---|---|
| **C1** | ArchTest `tests/Spaarke.ArchTests/EngineEventWriterCallerGuardTests.cs`:<br>• `OnlyTheEngineCallsItsWriteRoutes`: `EngineEventWriter`, `EngineEventCreator` and `IEngineEventCreator` are called only from the `Sprk.Bff.Api.Services.Rules.Execution` namespace or its sub-namespaces.<br>• `OnlyTheEvaluationJobRunsAPlan`: only `EvaluateActionJobHandler` calls `IPlanExecutor.ExecuteAsync`.<br>• `Detector_MustFireAndMustNotFire`: the must-fire and must-not-fire controls.<br>Fixtures are in that file and in `EngineEventWriterCallerGuardControls.cs`. |
| **C2** | `RecordCreationService.EngineRoute.cs` `WriterOnlyColumnsAsked` (around l.63): only `EngineEventColumns.WriterOnly` is lifted. `EngineOriginRefusal` (around l.76) lifts only the origin. They are wired in `RecordCreationService.cs` step 2, around l.456–459. Every later step is unchanged: owner, core-ancestor stamp, filing, Access Permission floor, secure-if-filed-under-secure. |
| **C3** | `RecordCreationRequest.EngineRoute` (`RecordCreationService.cs`, around l.2929).<br>`ValidateEngineRoute` (EngineRoute.cs l.44; called at RecordCreationService.cs l.194): system principal, `sprk_event` only, known kind and run id.<br>Its setter is pinned to `EngineEventCreator.CreateAsync` (ArchTest `OnlyTheEngineCreatorSetsTheEngineRoute`).<br>The origin refusal runs on the caller branch (around l.513) and the system branch (around l.458), and accepts any numeric form of 5. |
| **C4** | `EngineEventCreator.CreateAsync` (around l.184): a system run files the row under its source Action (`sprk_RegardingEvent@odata.bind`). The reason, "the run evaluates that Action", is logged, and Grantor is None. The person path (417) is a hand-off. |
| **C5** | `tests/integration/seam/RecordCreation/RecordCreationServicePipelineSeamTests.EngineCreate.cs`:<br>• secure parent → `Directory.SecureNamedTeam` owner, plus the Secure matter stamp;<br>• Restricted parent → Restricted;<br>• a non-engine create naming `sprk_source=5` is refused (caller and system), and so is one naming a stamp;<br>• must-not-fire cases: origin 1 or 4, and an argument error for a misused route. |

**ebilling-r1 request:** `tests/integration/data-mutation/Rules/EngineTaskCommunicationApplyTests.cs`.

- The communication undo, and the ad-hoc Create Task PATCH, run against an engine Task. The Task is built by `EngineEventCreator.BodyOf`, and the writes go through the real `UpdateRecordActionCore` as a confirmed proposal. Both succeed, and neither names a stamp or `sprk_source`.
- Must-fire: a payload through the same seam that names `sprk_rulekey`, `sprk_intentkey` or `sprk_confirmationstate` is refused.
- The flow names no stamp today. It writes only `sprk_basedate`, `sprk_finalduedate`, `sprk_completeddate`, `statuscode` and `statecode`.

**Error codes:** `ExecutorCodes.All` and the two `record_creation.engine_*` codes are each 50 characters or fewer (`PlanExecutorTests.EveryExecutorCode_FitsTheRunErrorCodeColumn`).

## Seeding proof (2026-12-09)

Three mutations were applied together:

- `WriterOnlyColumnsAsked` returns every column (no exemption);
- `EngineOriginRefusal` returns null;
- the executor applies a claim held by another run again.

Result: 7 failed out of 29 tests.

- `TwoRunsOfOnePlan_Concurrently_…`;
- `AClaimHeldByThisRun_…`;
- both `NonEngineCreate_NamingTheOriginEngine` cases;
- `EngineCreate_WhoseIntentKeyIsTaken`;
- both C5 engine creates.

After restoring the code, all tests pass.

## Review (adversarial-reviewer, Opus, one pass)

| Finding | Fix |
|---|---|
| **F1-1** | A resuming delivery compensated or released another delivery's claim. Fixed: a resuming delivery never compensates or releases. New tests: `DuplicateDeliveriesOfOneRun_Concurrently_…` (same run id ×8 → 3 rows, no compensation) and `AResumingDeliveryWhoseHandlerFaults_…`. |
| **F1-2** | A transient create refusal was recorded as permanent. Fixed: it is now `EngineEventCreateOutcome.Unavailable`, which becomes a ClaimFault and a retry. The real refusal code is carried. Test: `AClaimTheServerCreateCouldNotDecide_IsAFault_NeverARefusal`. |
| **F1-3** | `FindClaimAsync` ran outside the fault guard. Fixed: it is now inside it. |
| **F4-1** | A Confirm or Manual row carried the handler's Task columns. Fixed: the row is now a held item (D2), and the gate test asserts it. |
| **F4-2** | These notes were missing. They are now written. |
| **F2-1** | `IPlanExecutor` had no caller guard, and the namespace check had no boundary. Fixed: the guard is added, and the check now uses `ns == E \|\| ns.StartsWith(E + ".")`. |
| **K1** | `5.0` and `5e0` were not caught. Fixed with a double compare; test `TheOriginCheck_ReadsEveryNumericFormOfEngine`. |
| **K3** | A failed release was ignored. Fixed: it now counts as a compensation fault. |
| **K5** | Three items, all fixed: an unknown kind is now checked before anything is applied; `NotReached` uses the effective gate; trimming keeps the failed intent first. |
| **K2** | Open. A row created directly in Dataverse could hold an intent key; field security is deferred to 700. |
| **K4** | Open. Held intents are never re-run (hand-off to 415). |

## BFF hygiene (CLAUDE.md §10, `.claude/constraints/bff-extensions.md`)

**Placement:** the BFF (design §16.3). Execution needs the Dataverse write path (`RecordCreationService`), the app identity, and the ADR-004 job (`rules.evaluate`), and all of those live in the BFF. Pure logic, such as plans and intent ids, stays in `Spaarke.Rules`.

**§11 justifications.** Each file carries its own three answers. In short:

| New surface | Answer |
|---|---|
| `EngineEventCreator` / `IEngineEventCreator` | The only create route that can stamp and claim. The interface is a testing seam (ADR-010 exception; Moq at the boundary). |
| Engine-route partial | One optional request field instead of a second create path. |
| `PlanExecutor`, `GatePolicy`, `OutcomeHandlerRegistry`, `IOutcomeHandler` | The implementation of 401's seam. The handler interface is a multi-implementation seam for 403 to 407. |

No package changed, so there is no publish-size delta to measure and no CVE scan applies.

**PR #3999 overlap:** this task touches `RecordCreationService.cs` minimally.

- Five one- or two-line hooks: l.194; the step-11 catch around l.241; l.456–459; l.513; the request property around l.2922.
- Everything else is in the new partial.
- PR #3999's hunks are at 94–110, 174–190, 2726 and 2750. None of them overlap.

## Shared files touched (minimal)

- `RulesModule.Executor.cs`: this task's own area.
- `EvaluateActionJobHandler.cs`: one line, passing `result.Intents`.
- `IPlanExecutor.cs`: `IntentOutcome` and the result's `Intents`.
- `RulesRunState.cs`: `RunExecution.Intents` and `IntentsTruncated`, plus the trim. Another session edits this file too.
- `RecordCreationService.cs`: as above.
- `tests/Spaarke.ArchTests/RecordOwnerAssignmentCensusTests.cs`: `RecordCreationService.EngineRoute.cs` added to the service's partial-file list (it creates nothing itself).
- `tests/Spaarke.ArchTests/WriterOnlyTablesDeleteGuardTests.cs`: `EngineEventCreator.ReleaseClaimAsync` listed as a fixed-table delete (the `sprk_event` claim row this run just created, re-read first).

## Hand-offs

| Task | Hand-off |
|---|---|
| 403 | Register the CreateTask `IOutcomeHandler`: `ClaimColumns` (name, type, due dates; never stamps), a no-op `ApplyAsync` (the claim row is the Task), and idempotency. K2: a claimed intent whose payload differs is reported, not applied. Carry the tier warning (done here, in the description). Set `sprk_sourceaction` (writer-only; the creator would need the nav property). |
| 404–407 | Handlers must be idempotent on the intent id (D4). Draft-capable kinds set `CanDraft`. |
| 408/409 | Confirm or review turns a Pending held item into its effect from the plan; Pending becomes Confirmed. |
| 415 | Re-run `HeldNoHandler` intents once their handler exists (K4). |
| 417 | Person runs (C4): check the person's create right under the parent, as that person, before the app write. |
| 418 | Build the `GateSettings` snapshot (registered as `GateSettings.None` today). |
| 700 | Live checks: the alternate key `sprk_event_intentkey` is atomic; the nav property `sprk_RegardingEvent` binds; field security on the stamp columns (K2). |
