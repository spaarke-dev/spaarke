# Task 063 design: extract the runner core (design pass, no code)

FR-25, FR-24/24a (runner half), FR-14, FR-15, FR-04, FR-05, FR-09, FR-26; design §5.6; plan R4. This note is the "extraction design" of POML step 2. It is meant to become `notes/runner-extraction.md`, the file intake-r1 reviews before any code (POML constraint), once the owner and intake-r1 have read it.

**Baseline.** `origin/master` at `604e525e59`. Intake's runner is as merged in `7c22e9bd81` (#4085) and `9239acd431` (#4087), live on dev. intake-pipeline-r1 confirms that nothing in it changes before its Phase 1 closes. Every line reference below is at that SHA. Tasks 030, 031, 060, 061 and 062 are on master: the ADR-052 amendment, `DurableWorkflowContract.cs`, `RunInputContext.cs`, `sprk_triggersource` and `sprk_onbehalfofuser`.

**Gate status.**
- #3857 merged (`07807aec50`).
- 060 merged.
- intake-r1 Phase 1 is still open.
- The #3340 fix (a second approval cycle on one request) is not on master.
- contracts-r2's runner pieces (`ContractReviewJobHandler`, `IEngineCompletionHandler`, `ReviewIdentityService`) are only on `work/specialist-legal-agents-contracts-r2` (`6da0df0596`).

## 1. What "the runner core" is

Both runners need the pieces below. "Intake" refers to `Services/Intake/IntakeRunJobHandler.cs` (H), `IntakeRunStore.cs` (S), `IntakeRunStarter.cs` (St) and `IntakeRunContracts.cs` (C). "BFF" refers to `PlaybookRuns/DetachedPlaybookRunner.cs` (D), `PlaybookOrchestrationService.cs` (O) and `PlaybookRuns/PlaybookRunRecordStore.cs` (R).

| Piece | Intake today | BFF playbook runner today | Core (proposed) |
|---|---|---|---|
| Run row and id | `sprk_processingjob`, job type 7 (`Models/ProcessingJob.cs:139`). Id `RunIdFor(request, passKey)` = `NameGuid("intake-run\|{req:N}\|{pass}")` (S:171, :181), created at S:218-286 with `sprk_servicerequest` (S:244) | No durable row. In-memory map plus `sprk_playbookrun` upserts (R:209) | The same row and job type 7. The caller supplies the id; `DurableRunIds.For(key, idempotencyKey)` for generic runs |
| State | `IntakeRunState` JSON in `sprk_stagestatus`, max 20 000 (C:287, S:90) | None between steps (in-process) | `IDurableRunState` (claim, hold, markers, completed, steps, awaiting); intake's JSON is unchanged |
| Stage sequencing | Ten stages (C:18). Each stage is skipped when `IsCompleted` (H:272-692); harness steps run step-major over subjects (H:519-600); stages are reconciled after external results (H:1010-1027) | Node or coded steps in process | Generic step loop over `DurableWorkflowDefinition.Steps` (contract `PublicContracts/DurableWorkflowContract.cs:221`). Intake keeps its own ten-stage loop |
| Resume marker | `Markers` written before every create or send, with the key `intake-{m}:{run:N}` (H:1000; e.g. H:652, :690, :810, :845) | None | `DurableRunMarkers.Key(prefix, name, runId)` plus a fenced marker write; intake keeps its `intake-` prefix |
| Idempotency | Deterministic run id; the job key is `intake-run-{run:N}` (H:107); send-then-mark (St:245-276; `IntakeEngineCompletionJobHandler.cs:224-226`; `IntakeApprovalService.cs:788-791`) | MCP replay keyed `{oid}:{hash}` | `DurableRunContinuations.SubmitThenMarkAsync` (the three copies of send-then-mark become one) |
| Atomic claim | If-Match on `versionnumber` (S:644-684). A claim owner is per delivery (S:123). Takeover after 1 min by the same job or 15 min otherwise (S:93-96, :1500). The #3688 single re-read and retry runs in H:159-203 and again in St:302-346 | None | `DurableRunRowStore<TState>.TryClaimAsync` plus `ClaimWithOneRetryAsync(run, owner, stillEligible)` |
| Fenced write | Re-read, claim check, mutate the stored state, conditional write, 3 tries (S:693-738); heartbeat (H:921-981, S:745); release (S:749) | None | `WriteFencedAsync`, `RefreshClaimAsync`, `ReleaseClaimAsync`, `DurableRunHeartbeat` |
| Terminal first and last | Terminal → no-op Success (H:151). The terminal status sits in the same write that releases the claim (H:853-882) | The run record's final upsert | The same two rules in the core delivery and terminal writers |
| Hold and redrive | Held = In Progress with attention text, Poisoned (H:888-897). Redrive mark (S:351-402), admin route (`Api/Admin/IntakeRunsAdminEndpoints.cs:366,383,634`) | None | `HoldAsync`, `RecordRedriveAsync(requireHeld)` |
| Waits | `Awaiting{step, Dispatched}` (C:192). External result bound to its execution id (S:792-828). Stop and fail fence (S:856-960). Approval wait (H:836) | None | `RecordExternalStepResultAsync(…, executionBelongsToStep)` and `StopAwaitedStepAsync`; the predicate is supplied by the caller (intake passes `IntakeEngineDispatchId`, S:924) |
| Timeout | An engine hard timeout scheduled by `IntakeEngineDispatcher.cs:146,154` (`ScheduleJobAsync`) and handled by `IntakeEngineTimeoutJobHandler` (:113, :129) | 60 min or 24 h staleness on reads (`StoredRunStaleness`, R:1258) | Core stop primitive only; scheduling stays with the external job's dispatcher (§6 Q-O3) |
| Cancel | Rejection → Cancelled (S:1404) | Tenant-cache stop, TTL 60 min (R:828-871), checked between steps (D:675) | `CancelRequestedOn` in the durable state, written fenced. The cache does not fit runs that wait for days |
| Failure categories | `IntakeRunCodes` in `sprk_errorcode` (C:72) | `PlaybookFailureCategories.FromCode` (`PublicContracts/PlaybookFailureCategories.cs:62`) | The core writes a code; the record maps it through `FromCode`. Add an `intake.` prefix map (§3) |
| Staleness | Claim lease and takeover (delivery-level) | Read-time TimedOut after 60 min (Person) or 24 h (others) (R:1258-1283) | Claim rules unchanged, plus a probe so a waiting durable run never reads TimedOut (§3.4) |
| Run record | None (`Intake` trigger source reserved, R:1048) | `PlaybookRunRecordStore.WriteRunAsync` / `TryWriteRunAsync` (R:172, :209), only writer | `DurableRunRecorder` → `TryWriteRunAsync`, for every durable run |
| Kill switch | Per door, per harness (`IntakePipelineOptions.cs:100,103`; H:538, :607) | `ai.*` feature flags | Per workflow key: `DurableRunnerOptions.Workflows[key].Enabled`. Intake's switches stay intake's |

## 2. The extraction boundary

### 2.1 Where the core lives

The namespace is `Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner`, folder `src/server/api/Sprk.Bff.Api/Services/Ai/DurableWorkflows/Runner/`. The contract stays in `PublicContracts/` (061, ADR-013).

| New type | Role |
|---|---|
| `IDurableRunState` | `Claim` (`DurableRunClaim(Owner, At)`), `Held` (`DurableRunHold(Stage, Code, At)`), `Markers`, `Completed`, `Steps`, `Awaiting`, `DispatchAttempts`. Intake's `IntakeRunState` implements it **explicitly**, so System.Text.Json never serialises the interface members and the stored form is byte-identical |
| `DurableRunState` | The generic run's state (v1 JSON, own codec); adds `CancelRequestedOn` |
| `IDurableRunStateCodec<TState>` | `Parse(json, runId)` and `Serialize(state, runId)` with the size cap; intake passes its existing `IntakeRunState.Parse`/`Serialize` (C:573-600) |
| `DurableRunRow` | The snapshot: id, job type, status, current stage, correlation, harness key, execution id, row version, state. Intake keeps `IntakeRunSnapshot` (C:785) and maps from this |
| `DurableRunRowStore<TState>` | Claim, fenced write, refresh, release, external result, stop, mark continuation, redrive mark, terminal predicates. Constructed with `IGenericEntityService`, `TimeProvider` and a codec; **logs nothing** (callers keep their log lines) |
| `DurableRunDelivery` | The step-0 prologue and epilogue: re-read, terminal first, claim with one retry, Busy/Done, release in `finally`, exception → Failure, or Hold on the final delivery. It takes callbacks for the logs and the row check, so intake's text and scopes stay exactly as they are |
| `DurableRunHeartbeat` | `WhileHeartbeatingAsync` (H:921-981) as a reusable wrapper |
| `DurableRunIds` / `DeterministicIds.NameGuid` | S:181 moved; `IntakeRunStore.NameGuid` and `RunIdFor` delegate (same output) |
| `DurableRunJobHandler` (`IJobHandler`, JobType `"DurableRun"`) | Generic delivery: payload `{runId, harnessKey}`; step loop over `IDurableWorkflow`; cancel between steps; run record |
| `DurableWorkflowRegistry` | `IDurableWorkflow` by `Definition.Key`; only `Host == BffRunner` workflows are accepted |
| `DurableRunStarter` | Validates `RunArguments` against `Definition.Arguments` (061 validator), creates the row (gated by `IDurableRunOwnerRule`), writes the Running record, submits the first job |
| `DurableRunContinuations` | `SubmitThenMarkAsync(job, marker, key)` and `ContinueAsync(runId)` for generic waits |
| `DurableRunRecorder` | Builds a `PlaybookRunRecord` (Kind `Coded`, explicit `TriggerSource`, `OnBehalfOf` from the resolver) and calls `TryWriteRunAsync` |
| `RunOnBehalfOfResolver` | The uac-r2 binding (§3.2); shared with 064 |
| `IDurableRunOwnerRule` | The owner team of a generic row. Default `RefuseAllDurableRunOwnerRule`, so no generic run can be created until uac-r2's rule is registered |

### 2.2 What stays intake's (`Services/Intake/**`)

These stay in intake:
- the request: `sprk_servicerequest`, its stage writes (S:1094), current run (S:603) and inferred type (S:1152);
- the ten stages and their order;
- classification and routing (H:306-490, `IntakeSubjectClassifier`);
- triage and the Work Item trigger (H:805, S:984);
- the approval wait, the decision transaction and the Work Item (H:836; S:1382-1465; `IntakeApprovalService`);
- door returns (H:644-686);
- status emails (`IntakeStatusNotifier`);
- the engine contract, dispatcher, staging, completion and timeout (`Services/Intake/Engine/**`);
- intake's codes, its admin and status routes (#3519 `outputsMayBeIncomplete`, `IntakeRunStatusService`), the per-door and per-harness kill switches, and `IntakeRunPass` with its markers.

`IntakeRunJobHandler`, `IntakeRunStore` and `IntakeRunStarter` remain intake's public types with their **current constructors unchanged**. Three suites construct the handler directly (`IntakeRunTestBed.cs:181`, `IntakeEngineDispatchSeamTests.cs:1686`, `NdaIntakeHarnessSeamTests.cs:2124`), and the bed builds the store at `IntakeRunTestBed.cs:153`. Internally:
- `IntakeRunStore` builds `new DurableRunRowStore<IntakeRunState>(entities, time, IntakeRunStateCodec.Instance)`. It uses the same `IGenericEntityService`, so the tests' `Dataverse.Writes` see the same calls in the same order.
- Every public or virtual member keeps its name, signature and log lines. Tests reference `IntakeRunClaim`, `IntakeRunHold`, `ClaimLease`, `OwnerTakeoverAge`, `TryClaimAsync`, `WriteRunAsync`, `RunIdFor`, `NameGuid`, `MarkerKey` and `RecordRedriveAsync`. `Issue3688_…Tests` asserts the "was not claimed" log.
- The recorder (§3) reaches the two classes through **a second constructor**, which only DI uses. The existing constructor chains to it with `recorder: null`, so the parity suites run exactly today's path.

### 2.3 The signature change: no `sprk_servicerequest`, no derived id in the core

The core create takes the id and the parent columns. It never derives an id or names a request:

```csharp
// DurableRunRowStore<TState>
Task<DurableRunCreation> TryCreateRunAsync(DurableRunCreate create, CancellationToken ct);
public sealed record DurableRunCreate(
    Guid RunId, string HarnessKey, string CorrelationId, TState InitialState, Guid? InitiatedBy,
    IReadOnlyDictionary<string, object> ParentColumns,           // intake: { sprk_servicerequest: EntityReference }
    RecordOwnershipContext Ownership,                             // intake: ForChild(entity), as S:254 today
    Func<DurableRunRow, bool> IsSameRun);                         // duplicate-key re-read test (S:279)
```

Intake's `TryCreateRunAsync(requestId, passKey, content, correlation, initiatedBy, ct, seed)` (S:218) keeps its signature. It computes `RunIdFor` itself, passes `sprk_servicerequest` as a parent column and `IsSameRun = r => r.RequestId == requestId && r.JobType == 7`, and wraps the outcome.

Generic runs go through `DurableRunStarter`, keyed by harness key plus idempotency key:
- `RunId = DurableRunIds.For(workflowKey, idempotencyKey)` = `NameGuid("durable-run|{key}|{idem}")`;
- `sprk_harnesskey = "wf:{key}"`. The `wf:` prefix can never collide with an intake harness key such as `nda`;
- no `ParentColumns`;
- ownership from `IDurableRunOwnerRule`.

The Service Bus contract `"DurableRun"` is a new **job-contract string**. It is not a `ProcessingJobType` value: the row stays job type 7 (ADR-036, FR-25). This leaves `IntakeRunJobHandler`'s payload and poison rules (H:123-148) untouched. A generic row delivered as `IntakeRun` is already poisoned (its `RequestId` is null, H:143). `DurableRunJobHandler` poisons a row whose `sprk_servicerequest` is set, and an unknown or unregistered `harnessKey` (POML negative criterion).

### 2.4 Dependency direction

- `Services.Intake` → `Services.Ai.DurableWorkflows.Runner` → `PublicContracts`, `PlaybookRuns`, `Services.Jobs`, `Models`.
- The core never references `Sprk.Bff.Api.Services.Intake*`. Intake-specific facts come in as predicates: `ExecutionBelongsToStep`, which wraps `Engine.IntakeEngineDispatchId` (S:924-935), and `AwaitsItsFirstSend` (St:285).
- A new ArchTest pins this direction (§5).

## 3. Run records

### 3.1 Every run kind through `PlaybookRunRecordStore`

| Run kind | Writer | `TriggerSource` | `TriggeredBy` | `OnBehalfOf` | Gate |
|---|---|---|---|---|---|
| Person (REST/MCP engine, detached coded) | O `BuildRunRecord` (O:856-880); D `WriteBindingRunRecordAsync` (D:782-809) | `Person` (explicit at D:803; O sets it from `StartedBy`) | caller | caller (forced by `EffectiveOnBehalfOf`, R:196) | always |
| Schedule (064) | O via `ExecuteAppOnlyAsync` today (scheduler :509-511); on the core after 064 | `Schedule` | none | schedule owner read app-only at the tick (064) | `Records(source)` (R:165) |
| Intake (063) | `DurableRunRecorder` through intake's recorder hook | `Intake` | none | the server-stamped requester (§3.2) | `Records(Intake)` |
| AppOnly | `AppOnlyAnalysisService` (030) | `AppOnly` | none | none | `Records` |
| System | O `TriggerSourceOf` (O:895); `InsightsOrchestrator` | `System` | none | none | `Records` |
| Generic durable (063) | `DurableRunRecorder` | the starter's source, always explicit (no default `Person`) | caller only for a person start | resolver or caller | `Records` |

`SystemRunRecordsEnabled` is **off by default** (task 030, decision 3). Until the owner turns it on (A11 / #3179, task 034), intake and generic runs write **no** record. The 063 tests run with it on.

**Intake's record writes.** The recorder writes one row with id = the intake run id:
- Running at Receive, after the Receive stage write (H:281);
- terminal after each terminal write: Complete (H:853), Fail (H:871), the rejection transaction (S:1404, Cancelled), and the engine-fail second half (S:1009, Failed).

All four terminal paths already go through `IntakeRunStore`, so the hook is one store-level callback: "status written". It is never part of the `sprk_processingjob` write and never on its retry path, and it is fail-safe (FR-14). The terminal write on `sprk_processingjob` stays the last write **of that row**.

A hold writes no record: the run stays Running for status readers, and attention text is admin-only. Triage ends the run Completed at Route (H:818), as it does today.

The record carries:
- `DocumentIds` = the stored subjects (else the content), for `SubjectOf` (R, FR-15);
- `Arguments` = `requestType` (Integer) only, per intake-r1's mapping (`task-061-notes.md`, "Intake front-door mapping");
- no `Regarding`.

**Failure codes.** Add to `FromCode`:
- `intake.harness_disabled`, `intake.ai_disabled`, `intake.harness_contract` → `configuration`;
- `intake.retries_exhausted`, `intake.processing_failed`, `intake.enqueue_failed`, `*_trigger_not_queued` → `transient`;
- `intake.content_invalid`, `intake.not_an_intake_request` → `input`.

The vocabulary itself is unchanged (FR-05).

### 3.2 Intake's `sprk_onbehalfofuser` under uac-r2's binding

- **Source.** The run row's `sprk_initiatedby` only. The server stamps it at create (S:249-252) from the acting person's ownership resolution: the Console, email-accept and MCP submit doors (`IntakeRequestSubmitService.cs:260`). It is read app-only, by id, at the start record write. The value is never taken from request JSON, run arguments, `sprk_inputcontextjson`, the seed or a `RunIdentity` built from a request. The Front Door passes `initiatedBy: null` (`FrontDoorIntake.cs:192`; its requester is a CIAM contact), so the field is **left empty**.
- **Who.** `RunOnBehalfOfResolver` reads `systemuser(isdisabled, accessmode, applicationid)`. It reuses the one eligibility rule, `InternalShareEndpoints.ClassifyEligibility` (`Api/ExternalAccess/InternalShareEndpoints.cs:1242`), moved to a shared place and asked with `isExternal: null, rootIsRestricted: false`. Only `Eligible` counts. A disabled user, an application user, a non-interactive or unreadable access mode, or any non-`systemuser` lookup (a team) → nothing is written. The check is bounded (3 s) and caught; a fault means nothing is written.
- **Scope.** The scope is checked once, at the start record write: app-only `RetrievePrincipalAccess` for that systemuser on the request and on every subject `sprk_document` (the shape used by `NoAccessEnforcementStore.cs:411`).
  - All Read → `Full`.
  - Anything else, or a fault or timeout → `Status`.
  - The decision is stored as the server-written key `onBehalfOfScope: "status"` in `sprk_inputcontextjson` v1. It is absent for Full, so older rows read Full as today. The column is already writer-only (`RecordTableRules.cs:429-438`), and `onBehalfOf*` is a reserved argument name.
  - `DecideReadAsync` (R:634) returns `OnBehalfOf` only for `Status` reads when the key says status. `DetachedPlaybookRunner` `RunReadMode.StarterOrAdmin` (D:932) then refuses it.
  - Terminal upserts re-read their own row's on-behalf-of and scope; they never re-decide. If the start write failed, the terminal write writes none (less exposure).
- **K-b fix.** Inside the `PersonReaderColumns` loop of `DecideReadAsync` (R:651-664; the lookup at R:660), wrap `ReadTriggeredByOidAsync(reader, …)` in a `ReadAccessCheckBudget` (3 s, R:591) linked token plus `WaitAsync`, and catch. A fault counts as no match for that column and is logged `playbook_run_read_check_failed` with ids only; the decision then falls through to admin and subject.
- **K-a (a disabled user keeps reading).** Not fixed by 063. Ask uac-r2 whether the decision's lookup should also select `isdisabled` (§6).
- **Generic durable runs.** A person start → `OnBehalfOf` = caller (as D:809). A server start → only via the resolver with a server-recorded principal named by the starter's code path (064: the schedule owner). `DurableRunStarter` has no on-behalf-of parameter that a request DTO could fill.

### 3.3 Producer guard (moved to ArchTests)

`tests/Spaarke.ArchTests/OnBehalfOfProducerGuardTests.cs` replaces the source check in `PlaybookRunOnBehalfOfTests.cs:276-286` (that file is not edited until 063j; it keeps passing). It scans `src/server/**/*.cs` for:
- `\bOnBehalfOf\s*=(?!=)`;
- positional `new RunIdentity(` or `RunIdentity(` with a non-null second argument.

The pinned producer list is exact and shrink-only:
- `PlaybookOrchestrationService.cs` (`BuildRunRecord`);
- `DetachedPlaybookRunner.cs` (`WriteBindingRunRecordAsync`);
- `DurableWorkflows/Runner/DurableRunRecorder.cs` (the only new one);
- `RunOnBehalfOfResolver.cs` returns a value and assigns none.

Must-fire controls:
- a planted `OnBehalfOf = request.X` in a fixture text;
- a planted `new RunIdentity(a, b)`.

Must-not-fire controls: `==` comparisons, and doc comments.

### 3.4 Staleness of waiting runs

An intake run can wait days for approval. With the 24 h unattended limit (R:1281), its record would read TimedOut. Proposal: when a Running record is past its limit, the two status reads (O `ReadOwnedStoredRunAsync`, D coded read) ask `IDurableRunLiveness.IsLiveAsync(runId)`. That is one bounded app-only read of the job-type-7 row; a non-terminal row means Running. The probe is only paid on the stale path. No column or new status word is added.

## 4. The POML's scope items

| Item | In 063 or deferred | Notes |
|---|---|---|
| contracts-r2 022 key-term compare | **Deferred** to contracts-r2 on the core | 063 provides the workflow host, run record, and start-time review keys (below). When 063 merges, tell specialist-legal-agents-r1 that 022 can start (owner 2026-12-10). One `RecordKeyTermCellsAsync` per run and batching by `MaxColumnsPerRunFor` are 022's |
| contracts-r2 025 export-playbook (1) start, (2) completion | **Core primitives in 063; the workflow in 025** | (1) `StartPlaybookExportAsCallerAsync` starts a `BffRunner` workflow through `DurableRunStarter` (person start). (2) The completion is an `ExternalJob` wait; the completion records through `RecordExternalStepResultAsync` and `ContinueAsync`, so the run ends Completed, not left Running. Built after contracts-r2 merges |
| 025 (3) run output files | **In 063 (063k)** | `DurableRunStaging`: blob `durable-runs/{runId:N}/out/{name}`. The name comes from the workflow's declared output names, never from a message. Size cap and TTL. Read: `GET /api/ai/playbook-runs/{runId}/outputs/{name}` → `GetOwnedRunAsync(runId, caller, Full)` first (starter, admin, on-behalf-of at Full); otherwise the unknown-run 404. The same staging holds 061's text-argument claim-check refs (`staging/<run>/args/…`) |
| contracts-r2 023 obligations into events | **Deferred** | Runs on the core after contracts-r2's Action and facade method merge |
| contracts-r2's two fixed two-step runs as core run kinds (owner 2026-12-09) | **063l, gated on contracts-r2's merge** | Their state is on `sprk_playbookrun` today (conditional writes in R on their branch), with no job row. Folding them in means a job-type-7 row per review and `ContractEngineCompletionHandler` → `ContinueAsync`. Remove the "Known unseen shape" paragraph (`NoThirdDurableHostGuardTests.cs:59-65`). Keep `ContractReviewJobNeverSendsGuardTests` (re-pointed: the core sends, the continuation does not) |
| Generic step-result rows API | **Deferred** (design only) | The core stores `StepResultReference(Kind:"rows", Reference: runId)` and nothing more. Row families (positions, redline, key-term cells) and their parsing stay in the contracts area until a second family needs the same API |
| `ReviewIdentityService` requirements | **In 063 as a start hook** | `DurableRunStarter.StartAsync(…, StoredReviewKeys? review)` passes the keys to `RunInputContext.Serialize(docs, args, review)` (061 §9). The workflow calls `ReviewIdentityService` (review type, side = caller's for a compare, id, route code) **before** the start, in its own service. The core does not call it |

## 5. Migration and safety

**Rule.** Every intake-touching PR is a pure delegation:
- same writes and order on `IGenericEntityService`;
- same log templates and scopes;
- same JSON;
- same exceptions (`IntakeClaimLostException` stays intake's, thrown by intake when the core returns `ClaimLost`).

No intake test file is edited. If one would need to be, STOP (POML escalation).

**PR sequence.** Small PRs, each green on the full parity set.

1. **063a** guards and baseline, no product code.
2. **063b** core primitives, no intake change.
3. **063c** store delegation.
4. **063d** delivery and heartbeat delegation.
5. **063e** create seam and owner rule.
6. **063f** on-behalf-of resolver and K-b.
7. **063g** intake run record.
8. **063h** generic handler.
9. **063i** start, continue, cancel and redrive.
10. **063j** guards final.
11. **063k** staging.
12. **063m** wrap-up.
13. **063l** after contracts-r2 merges.

**Parity set (unchanged tests).**
- `tests/integration/{data-mutation,seam,auth}/Intake/**`;
- `tests/integration/contract/Api/Intake/**`;
- `tests/unit/domain/Intake/**`;
- `tests/Spaarke.ArchTests/Intake*Tests.cs`;
- **plus**, because they exercise the runner and are outside the POML's list:
  - `tests/integration/regression/Issue3688_IntakeRunClaimAfterSenderMarkerWriteTests.cs`;
  - `Intake10_1_*`;
  - `RouteAuthorization/IntakeClaimRouteRetirementTests.cs`;
  - `contract/Api/Admin/IntakeRuns*`;
  - `contract/Api/ExternalAccess/ExternalIntake*`;
  - `contract/Api/Office/OfficeJobStatusIntakeRunContractTests.cs`;
  - `contract/Catalog/IntakeHarnessBindingContractTests.cs`.

Record the base-SHA run in 063a. Every later PR records the same pass count.

**New tests.**

| Test (project) | Proves |
|---|---|
| `RunnerCoreDependencyDirectionTests` (ArchTests) | No type in `…DurableWorkflows.Runner` or `…PlaybookRuns` references `Sprk.Bff.Api.Services.Intake*` (type refs and IL member refs). Must-fire: a planted core fixture referencing an intake type |
| `RunnerCoreConsumerCensusTests` (ArchTests) | **No third runner.** Pins the exact set of types that construct `DurableRunRowStore<>` or call `UpdateIfRowVersionMatchesAsync` with `"sprk_processingjob"`: core types, `IntakeRunStore`, and the Office and rules writers that write that table today (to be censused in 063a; listed with reasons). Shrink-only. Must-fire: a planted handler with its own If-Match claim on the table |
| `NoThirdDurableHostGuardTests` (edit) | `Allowed` gains `DurableRunJobHandler` and `DurableRunContinuations` (reason: "the runner core"). Intake's three entries stay (they still enqueue `IntakeRun`), with the reason "intake's stage machine on the runner core (063)" and a pin that each holds `IntakeRunStore`. The planted self-runner still fires (POML criterion) |
| `DurableWorkflowRoutingGuardTests` (edit) | Census adds the production `BffRunner` workflows registered in 063 (none, unless intake-r1 wants the adapter, Q-I4). The seam test's workflow is in the tests assembly, so the census is unchanged |
| `OnBehalfOfProducerGuardTests` (ArchTests) | §3.3 |
| `DurableRunRowStoreTests` (unit) | Claim race, takeover ages, fenced retry ×3, release no-op, external result bound to execution id, stop fence, redrive `requireHeld`; byte-equal writes against today's intake store on recorded snapshots |
| `IntakeRunRecordParityTests` (data-mutation) | The handler, with and without the recorder, gives the same `sprk_processingjob` write sequence, with one `sprk_playbookrun` row (Running → terminal, `TriggerSource=Intake`). A failed or hanging record write changes nothing |
| `IntakeOnBehalfOfTests` (auth) | Spoofed input (seed, request JSON, an argument named `onBehalfOf`) is ignored; application user, disabled user and team owner → none; no subject access → status scope (status read yes, results 404, cancel refused); full access → Full; resolver fault → none; K-b lookup fault → `None` |
| `DurableRunnerGenericWorkflowSeamTests` (seam) | Typed args from 061's document start a test workflow → `Waiting(ExternalJob)` → external result → resume → Completed, with one record. A duplicate delivery runs no step twice. Cancel between steps → Cancelled (state and record). An unknown harness key is poisoned. An intake row is poisoned. The default owner rule refuses (no row, no job). A resumed run never re-runs a completed step; terminal is the last write |

**Placement and size.** Each PR states its Placement Justification:
- Existing: `IntakeRunStore`, `IntakeRunJobHandler`, `PlaybookRunRecordStore`.
- Extension: generic primitives under `Services/Ai/DurableWorkflows/Runner`, one `IJobHandler`, one admin route and one output route in 063i/k.
- Cost of doing nothing: 064 and contracts-r2 have no durable runner.

Each PR also reports the publish-size delta (expected about 0, no package).

## 6. Risks and open questions

**Risks**
- R1 Behaviour drift hidden in a "pure" delegation (write order, log text, exception type). *Mitigation:* the full parity set plus byte-equal store tests in each PR; intake-r1 reviews each intake-touching PR.
- R2 contracts-r2's branch edits `Services/Intake/Engine/**` (`IEngineCompletionHandler`, export-playbook operation). *Mitigation:* `/conflict-check` before 063c; agree the merge order with contracts-r2 and intake-r1.
- R3 Intake's admin list reads every job-type-7 row (S:311). Generic rows would appear there. *Fix in 063e (intake edit):* add `sprk_servicerequest` not null to `ListRunsAsync`. No current row changes.
- R4 FR-26 guard limits (K1). The intake engine timeout uses `ScheduleJobAsync` (`IntakeEngineDispatcher.cs:146,154`). A `BffRunner` adapter over intake would be unseen only because the call goes through `IIntakeHarness`.
- R5 System-run records are off by default, so dev shows no intake or generic records until task 034's decision.
- R6 #3340 lands after 063c. *Mitigation:* rebase order agreed; #3340 touches the approval transaction (S:1382-1465), which 063 leaves to intake.

**Owner**
- Q-O1 Separate Service Bus contract `"DurableRun"` (recommended) or reuse `"IntakeRun"` with a payload discriminator (edits intake's poison rules)?
- Q-O2 Who may cancel an unattended durable run (none in 063; admin later)?
- Q-O3 Should an `ExternalJob` wait carry a deadline in the contract (a `PublicContracts` change)? Or does the job's dispatcher keep owning the timeout, as intake's does (recommended for 063)?
- Q-O4 Run output files: retention TTL and size cap; staging container reuse.
- Q-O5 Do contracts-r2's two-step runs move onto job-type-7 rows (063l), or keep their state on `sprk_playbookrun` with the core claim only?

**intake-pipeline-r1**
- Q-I1 Agree §2.2 to §2.3 (constructors kept, DI-only second constructor, explicit `IDurableRunState`, the `NameGuid` move).
- Q-I2 The record's `Arguments`: `requestType` only. Requester notes are **not** copied by ref (deviation from 061's mapping table, privacy).
- Q-I3 The `ListRunsAsync` filter (R3), and the PR order against #3340 and Phase 1's close.
- Q-I4 A production `IDurableWorkflow` adapter for the NDA harness (census only) now, or when intake's harness loop adopts the core loop (later, intake's call)?

**mcp-r2**
- Q-M1 The `onBehalfOfScope` key in `sprk_inputcontextjson` v1, versus a choice column.
- Q-M2 The liveness probe on stale reads (§3.4); "Running" for a waiting run in `spaarke_get_playbook_run`.
- Q-M3 A person-start facade for durable workflows (needed by 025): a new `IPlaybookRunAi` member, or the Binding path handing `BffRunner` workflows to the core?

**uac-r2**
- Q-U1 The ownership rule for generic rows. Proposal: `ForChild` over the run's subject (first document, else regarding record); refuse when there is none.
- Q-U2 Is app-only `RetrievePrincipalAccess` for the requester enough for Full scope, or must the Spaarke No Access wall also be asked?
- Q-U3 FR-15 subject readers of an intake run get its status if they can open a subject document. Is that within #3310 ("never more exposed than its request")?
- Q-U4 K-a: should `DecideReadAsync` refuse a disabled on-behalf-of user?

## 7. Task breakdown

Each task is 2-4 h. "I" = intake-r1 agrees the PR before merge; "U" = uac-r2 reviews before merge; "M" = mcp-r2 notice or agreement.

| Id | Work | Hours | Depends | Review |
|---|---|---|---|---|
| 063a | Base-SHA parity run recorded; `RunnerCoreDependencyDirectionTests`; `OnBehalfOfProducerGuardTests` pinned at today's two producers; `sprk_processingjob` writer census drafted | 3 | gate | U (producer guard) |
| 063b | `DurableRunRowStore<TState>`, `IDurableRunState`, codec, `DurableRunIds`/`NameGuid`, `DurableRunHeartbeat`; unit tests incl. byte-equal writes | 4 | 063a | — |
| 063c | `IntakeRunStore` delegates claim, fenced write, refresh, release, external result, stop, mark and redrive; `IntakeRunState` implements `IDurableRunState` explicitly | 4 | 063b | **I** |
| 063d | `DurableRunDelivery` (re-read, terminal first, #3688 claim and retry, Busy, release, final-delivery hold); `IntakeRunJobHandler.ProcessAsync` and `IntakeRunStarter.HoldUnsentRunAsync` use it | 4 | 063c | **I** |
| 063e | Core `TryCreateRunAsync(DurableRunCreate)`; `IDurableRunOwnerRule` with refusing default; intake create delegates; `ListRunsAsync` filter (R3) | 3 | 063c | **I**, U (owner rule shape) |
| 063f | `RunOnBehalfOfResolver` (eligibility, team, scope check); `onBehalfOfScope`; `DecideReadAsync` scope handling and K-b bound/catch; tests (spoofed, app user, disabled, team) | 4 | 063a | **U**, M |
| 063g | `DurableRunRecorder`; intake recorder hook via DI-only constructors (store and handler); `FromCode` intake map; liveness probe; `IntakeRunRecordParityTests`, `IntakeOnBehalfOfTests` | 4 | 063d, 063f | **I**, **U**, M |
| 063h | `DurableRunJobHandler`, `DurableWorkflowRegistry`, `DurableRunState`; step loop, cancel between steps, kill switch; seam tests part 1 | 4 | 063e, 063g | U (generic owner rule stays refusing) |
| 063i | `DurableRunStarter` (061 validation, review keys), `DurableRunContinuations`, cancel branch in `DetachedPlaybookRunner.CancelAsCallerAsync`, generic admin redrive route; seam tests part 2 | 4 | 063h | U, M |
| 063j | `NoThirdDurableHostGuardTests` Allowed edit; `RunnerCoreConsumerCensusTests` final; routing census; remove the old source check from `PlaybookRunOnBehalfOfTests` | 2 | 063i | U |
| 063k | `DurableRunStaging`: text-argument refs and output files, owner-scoped output read route | 4 | 063i | U, M |
| 063l | contracts-r2 two-step runs as core run kinds; remove "known unseen shape"; re-point `ContractReviewJobNeverSendsGuardTests` | 4 | 063i, contracts-r2 merged | contracts-r2, U |
| 063m | Notes (`runner-extraction.md`, deviations), CAPABILITY-INDEX rows 34/36 text to the main session, TASK-INDEX, publish size, notices (specialist-legal-agents-r1: 022 can start; intake-r1; mcp-r2) | 2 | 063j (063k if kept) | — |

**First generic run on any environment.** It needs 063e's real owner rule, which uac-r2 must approve (Q-U1). Until then the refusing default ships, and the seam tests register a test-only rule.

## 8. uac-r2 answers (2026-12-11), binding on 063

1. **Ownership of generic durable rows** (job type 7, no service request): each row is a child of the run's subject.
   - Ownership goes through `RecordOwnershipResolver` as that subject's child, so a secure subject gives the Secure owner team.
   - If there is no subject, the start is refused BEFORE any run record or row is written, with a visible job failure, never a silent drop. → 063e
2. **Full scope** for the on-behalf-of user: an app-only principal-access check is NOT enough.
   - Ask the BFF's unified evaluator, as that user, over the request and every subject document. Its vetoes count: the No Access list, Restricted for flagged-external users, and secure suppressing derived terms.
   - Full scope needs at least Read on all of them after the vetoes. Anything else, including a fault or timeout, gives status only. → 063f
3. **Status reach for an intake run** is the readers of the REQUEST only; a subject document alone gives nothing.
   - Why: a document can be filed or linked beyond its request (#3310: "never more exposed than its request").
   - Status must not name or reveal the request to someone who can't read it.
   - This narrows 031's subject-reader rule for runs with TriggerSource Intake. `DecideReadAsync` asks the record check on `sprk_servicerequest`, not the document check. → 063g, with a must-fire test that a document-only reader of an intake run gets the unknown-run answer.
4. **K-a is fixed in 063:** `isdisabled` is checked at read time, inside the bounded, caught on-behalf-of lookup (a fault counts as None), so a disabled on-behalf-of user gets no full scope. The runner already refuses to start for a disabled user. → 063f
5. **Reviews:** uac-r2 reviews 063a and 063e–l before each merge, and 063's authorization paths get two passes.
## 9. intake-pipeline-r1 answers (2026-12-11), binding on 063

Intake agrees the §2 boundary and the §5 pure-delegation rule.

1. **Kept constructors, the DI-only second constructor and the `NameGuid` move are agreed.**
   - 063c first adds golden vectors pinning `RunIdFor` and `MarkerKey` outputs for fixed inputs, before and after the move.
   - `IsSameRun` reproduces today's duplicate-key re-read exactly (request id AND job type 7).
2. **The run record carries `requestType` only.** It never copies the requester's notes, which are free text.
3. **063h adds the no-request filter** together with the first generic rows; intake reviews that PR. Every reader of job type 7 rows must ignore rows with no `sprk_servicerequest`, or route them to the core:
   - the admin run list;
   - the DLQ re-drive and the run-admin re-drive;
   - `IntakeRunStatusService` and the Office job-status intake contract;
   - any sweep over waiting or held type-7 rows.
4. **No NDA harness adapter in 063.** It may come in intake r2.
5. **Order:**
   - 063a and 063b may merge when green.
   - 063c onwards wait for intake's "Phase 1 closed", and intake agrees each diff of c, d, e and g.
   - 063d and 063g rebase on intake's approval-evidence and to-decide fix, which may touch `IntakeRunJobHandler.AwaitApprovalAsync` and `SignalReadService`.
   - #3340's slot is ours to choose.
6. **§2.1 notes:**
   - `DurableRunDelivery` keeps intake's exception split exactly: a Hold on the final delivery, a retry otherwise. The existing Issue3688 and delivery tests pin it; no new tests replace them.
   - A claim lost inside the core still surfaces as `IntakeClaimLostException` at the same point.

## 10. mcp-r2 answers (2026-12-11), binding on 063

1. **The `onBehalfOfScope` key** lives in `sprk_inputcontextjson` v1; no column. It fails closed:
   - The key is read only when TriggerSource ≠ Person. Those runs store `"status"` or `"full"` explicitly, and a missing or unreadable key reads as Status.
   - Person runs ignore the key and read Full as today.
   - A test shows a terminal upsert keeps the key byte-for-byte. → 063f/g
2. **The liveness probe** for waiting durable runs:
   - It runs only when a job-type-7 row exists for the run. A detached Person run past 60 min with no job row still reads TimedOut (#3178), with a test pinning it.
   - It uses the 3 s bound. On a fault or timeout it keeps the stale answer, TimedOut, never "Running by default".
   - `spaarke_get_playbook_run` stays counts-only for a waiting run: no approval text, approver or hold reason.
3. **Person starts use the Binding path.** `spaarke_run_playbook` keeps its single `StartAsCallerAsync` entry; the runner sees a `BffRunner` workflow and hands off to `DurableRunStarter`. There is no new tool argument, schema or description change.
   - A facade member `StartPlaybookExportAsCallerAsync` for contracts-r2's own route is allowed.
   - The MCP path must still:
     - answer within 30 s in `{runId, status, consoleLink}`;
     - return runId = the `sprk_playbookrun` id;
     - on an idempotency-key replay, return the same run and start nothing;
     - write `TriggerSource=Person` and `TriggeredBy` = the caller.
   - mcp-r2 is told before any PR changes `RunPlaybookTool`, its tests or the MCP ledger.
## 11. Owner decisions (2026-12-11), binding on 063

1. **Generic runs use their own job string,** `"DurableRun"`, on job type 7. Intake's `"IntakeRun"` payload rules stay untouched.
2. **A durable run that no person started** (Schedule, AppOnly or System) can be cancelled by admins only, through the SystemAdmin policy. Person runs stay starter-only.
3. **The core sets no deadline on waits for external jobs.** Each workflow and its dispatcher own their own deadline, as intake's do today.
4. **Run output files** are kept for 90 days, with a cap of 50 MB per run (063k).
5. **contracts-r2's two-step review runs:** contracts-r2 builds its run steps on the core directly wherever its timing allows. Anything it has already shipped on its own mechanism moves onto the core in 063l. The owner's words: "Yes, build on the core where possible".
## 12. contracts-r2 scope for 063l (2026-12-11)

- **Already built on its own mechanism (sizes 063l).** These are on `work/specialist-legal-agents-contracts-r2`, none merged, and its merge waits for umbrella task 031:
  - 020 `spaarke_review_agreement` and 021 `spaarke_summarize_redline` (operation `markup`), which start, then report status;
  - the code behind them: `Services/Ai/ContractEngine/ContractReviewJob.cs`, `ContractReviewJobHandler.cs`, `ContractEngineCompletionHandler.cs` and `ContractEngineTimeoutJobHandler.cs`;
  - run rows, review id and route code through `PlaybookRunRecordStore` and `ReviewIdentityService`.
  - Task 014's engine-job operations (markup, library grid, export playbook) stay on the engine side; the core calls them.
- **Built on the core from the start:**
  - 022 key-term compare: its run, tool and grid output;
  - 023 obligations: its extract and confirm tools and its run;
  - 025 export: start and completion need 063i; file delivery needs 063k;
  - 024 document checks.
- **Decision (consolidation-r1): 020/021 move AFTER contracts-r2's first master merge,** so that merge stays reviewable.
  - 063l is a separate PR raised straight after that merge, not left for later.
  - Until 063l merges, `ContractReviewJobHandler` is the one allowed exception in the "no third runner" census, pinned with a reason that names 063l.