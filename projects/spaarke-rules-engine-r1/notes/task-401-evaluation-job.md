# Task 401 - Evaluation job and run record

Status: built and tested. Not committed (the main session commits by path). The independent adversarial review could not be launched (subagent concurrency limit reached); a self-review was done instead and the review is OWED (see "Review").

## What it does

`rules.evaluate` (ADR-004 `IJobHandler`, `EvaluateActionJobHandler`) evaluates one Action of one right with the applied release and records the run in one `sprk_processingjob` row (job type `RulesEvaluation = 8`, `RunRecorder`). Flow: payload (ids only) -> read the Action row (`sprk_eventtypecode`, `sprk_basedate`) -> `RunRecorder.StartAsync` (deterministic run id, owner from `IRecordOwnershipResolver` over the Action) -> facts (`IFactResolver`, `FactCaller.ForBackgroundRun()`) -> `RuleStore.LoadCurrentAsync("environment", "none")` -> `Evaluator.Evaluate` (all rules of the release, `Catalog` set) -> plan hash + canonical plan + compact diagnostics -> `IPlanExecutor` (null until task 402) -> `FinishAsync` (terminal status last).

## Placement and section 11 (BFF hygiene)

- **Placement:** the BFF (`Sprk.Bff.Api`), a queue consumer on the main job queue under ADR-004/ADR-052. No new background host, no timer, no new queue. DI only in `RulesModule.Evaluation.cs` (ADR-010).
- **Existing:** `IntakeRunStore` (intake runs, job type 7, request lookup and stage machine), `IProcessingJobService` (Office saves), `CommunicationPostSendJobHandler` (the handler idiom).
- **Extension:** none of them can hold a rules run (no request, no stages, one JSON result), and the Office service must not see these rows. The existing `sprk_processingjob` table and columns are reused; no new table or column.
- **Cost of doing nothing:** a retried or duplicated job would have no run to find, so it would evaluate and execute twice with nothing recorded; Actions would never be evaluated (FR-17).
- **Publish-size delta:** no package change, so none. **CVE scan:** not applicable (no package change).

## Decisions

1. **Handler takes only `IServiceProvider`, `TimeProvider`, `ILogger`.** `ServiceBusJobProcessor` builds every registered `IJobHandler` for every message. `FactResolverSelector` throws at construction outside Development/Testing unless `Rules:Facts:IpAdapterEnabled=true`, and `RuleStore` needs `StoredFileService`. Constructor injection would dead-letter every job type of the BFF (`HandlerResolutionFailed`). All other dependencies resolve inside `ProcessAsync`; a resolver that cannot be built fails only the rules run (`rules.facts.not_configured`, Poisoned). Test: `Handler_construction_resolves_nothing_heavy`, `Fact_resolver_that_cannot_be_built_...`.
2. **Deterministic run id** = name-based Guid of `rules-run|{action}|{right}|{passKey}`. A retry, duplicate delivery or dead-letter re-drive finds the same row. A Completed row is left alone (no second evaluation, no second hand-off); an InProgress/Failed row is taken up again with the as-of date and instant its first delivery stored (retries are deterministic). `PassKey` (default `evaluate`) lets a recalculation or docket build make a different run of the same Action.
3. **Run record = `sprk_result` JSON (`rules-run/1`)**, not new columns: status, release id + content hash, settings version, engine version, fact source/contract, unknown fact names, plan hash, canonical plan (dropped, hash kept, when the 50,000-character column would overflow), compact diagnostics (ids/codes/fact names, no messages; capped at 100), execution state, error code. `sprk_status` carries the coarse Completed/Failed; the result's own status distinguishes Completed from CompletedWithDiagnostics.
4. **Diagnostics classification** is an explicit table (`RunDiagnostics.SeverityByKind`) with a test that every `PlanDiagnosticKind` is classified. `NotStarted` is informational (R4c-7): kept, never changes status. Unclassified kinds (task 213 may add one) show as Review, never dropped. Run-level kind `FactsUnavailable` for a right whose facts cannot be read (not found and not readable are one answer).
5. **Outcomes.** Success: finished runs (including CompletedWithDiagnostics) and already-complete runs. Failure (retried 1/2/4/8 min, final delivery writes the run Failed): no release applied/readable, owner refusal, facts source fault, executor failure, write fault. Poisoned: unreadable payload, Action missing/incomplete, evaluator exception, fact contract version, resolver cannot be built. Logs carry ids, codes and exception type names only.
6. **Identity.** Background: facts read as `FactCaller.ForBackgroundRun()`; rows written app-only; no `sprk_initiatedby`, no person stamp. ArchTest `RulesBackgroundFactCallerTests` (R4a-6) lets only `IJobHandler`/`IScheduledJob` types call `ForBackgroundRun`, with must-fire and must-not-fire controls.
7. **Time.** As-of = payload `AsOfDate` or the UTC date of the first delivery; `CalendarKnownAt` = that instant. Both stored in the run. (Office-local date is a known limit.)
8. **Executor seam.** `IPlanExecutor` + `NullPlanExecutor` (registered with `TryAdd`). Task 402 registers its executor after `AddEvaluation`; last registration wins.
9. **Fact source wiring (task 400 hand-off done here).** `FactResolverOptions` bound to `Rules:Facts`; `FixtureFactResolver` (singleton), `IpFactResolver`, `FactResolverSelector` as `IFactResolver`; `UnavailableIpFactSource` (not found) until IP 061.
10. **Full migrated rule set.** The run passes every rule of the applied release to the evaluator and assumes no jurisdiction. Diagnostics and a plan's own warnings are stored verbatim in the plan; nothing is filtered to US content.

## Shared-file edits (minimal; list in the report)

- `src/server/api/Sprk.Bff.Api/Models/ProcessingJob.cs`: `ProcessingJobType.RulesEvaluation = 8`.
- `tests/Spaarke.ArchTests/RecordOwnerAssignmentCensusTests.cs`: entries for `RunRecorder.cs` (census, owner write, person-less writer) - see the report for exact lines.

## Hand-offs

- **Task 700 / main session (schema dependency, blocks the first run):** `sprk_jobtype` has options 0-7 only. Add option value **8 "Rules evaluation"** to `sprk_processingjob.sprk_jobtype` before any run is written (a create with an unknown option value fails). All other columns exist. Also set `Rules:Facts:FixtureDirectory` (Development/Testing) and decide the DEV fact source: a deployed environment is not Development/Testing, so the selector refuses to be built there until `Rules:Facts:IpAdapterEnabled=true` with a real `IIpFactSource` (IP 061) exists; until then runs end Failed `rules.facts.not_configured` (other job types are unaffected). **Owner decision for the DEV vertical slice:** either set the environment name/flag for the slice, or wait for IP 061.
- **Task 402:** register the real `IPlanExecutor` after `AddEvaluation`. The job calls it once per delivery of a non-complete run; it must be idempotent (atomic claims). A run completed while `NotExecuted` is not re-run by this job (decide the re-drive policy: a new `PassKey`, or clear the run).
- **Task 403:** supplies open blocks (`OpenBlocks = []` today, one line in the handler), so remedy/close rules need it.
- **Task 418:** supplies the real settings version in place of `UnversionedSettings` (`SettingsVersionOf`).
- **Task 415:** produces jobs with `EvaluateActionJob.CreateJob(payload, correlationId)`; can pass `AsOfDate` and a `PassKey`.
- **IP 050:** the right should be named as an ownership parent of the run, and the Action's right verified equal to the payload's `RightId` (today the run is owned over the Action only, and the payload's right is trusted as the job producer's).
- **uac-r2:** run rows carry no lookup to their Action, so a later Make Secure cannot re-own existing run rows; a `sprk_sourceaction`-style lookup would fix it (schema change, not made here).
- **Task 213:** adds a plan diagnostic kind -> `RunDiagnosticsTests.EveryPlanDiagnosticKind_IsClassified` fails until it is classified in `RunDiagnostics.SeverityByKind`.
- **Office reads:** `OfficeJobStatusService.IsIntakeRun` excludes only type 7, so rules runs are not excluded; they have no `sprk_initiatedby`, so the Office ownership proof fails closed for them. Not edited here.

## Owner resolution (changed during the build)

First design asked `ForParents([sprk_event])`; ArchTest 194b R3b-2 refuses a hand-built parent list (a child asks through `ForRow`/`ForChild` over a lookup it holds). A run row has **no lookup to its Action** (`sprk_processingjob` lookups: `sprk_servicerequest`, `sprk_document`, `sprk_initiatedby`, `sprk_outputdocument`), and `ForParentsInWriterOrder` is a closed Signal-writer list. So the run is asked as a **content row of its Action**, `ContentOf("sprk_event", actionId)` (the communication-content precedent): the Action's team, the filed-under records' teams, or the creator while the Action is unfiled (`Unchanged`: no `ownerid` written). Owner write is the explicit `ownerid` line the census scanner reads.

## Tests

- 32 new unit tests in `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Evaluation/` (handler flows over the real committed release + golden facts; run diagnostics/state). Seeded-defect proof: with a non-deterministic run id, NotStarted classed Review, and `Catalog` dropped, 16 of 32 failed; restored, all pass. `--filter FullyQualifiedName~Services.Rules`: 90 passed, 1 failed (not mine: task 210's `Import: the stored bundle is the CANONICAL bytes` fails because task 213 rewrote `content/docketing/releases/2027.Q1-draft/bundle.json` in canonical form).
- `tests/Spaarke.ArchTests/RulesBackgroundFactCallerTests.cs`: 3 tests (guard + must-fire + must-not-fire).
- Full ArchTests: 3109 passed, 2 failed, both from other agents' in-progress files: `Task 188 r4e` (`Services/Rules/Execution/EngineEventWriter.UpdateAsync` is a generic update without `RefuseAppOnlyWrite`: task 402) and `165d U3` (`Services/Ai/Nodes/ActionCore/UpdateRecordActionCore.cs` modified by another agent adds a column-refusal caller). Neither touches task 401.

## Review (self-review; independent pass owed)

No F-class defects found on re-read. Checked: duplicate-create race (re-read, resume); Failed revival and InProgress take-over; terminal status written last; non-final retryable failure leaves InProgress, final delivery writes Failed; `sprk_correlationid` truncated to 36, idempotency key 49 of 64, name 49 of 850, error codes under 50; result guard (plan dropped, then diagnostics halved, hash kept); base date read as calendar date (Year/Month/Day of the SDK DateTime; no time-zone shift); logs carry ids, codes and exception types only.

Known limits (K-class, for the independent pass or the owner):
- **K** Two truly concurrent deliveries of the same run both evaluate and both call the executor; safety there is task 402's atomic claims, not this job.
- **K** A run completed as "facts unavailable" is Completed and is not re-run by a redelivery; recalculate with a new `PassKey`. Likewise a run completed `NotExecuted` (null executor).
- **K** The payload's `RightId` is trusted from the producer (the run is owned over the Action, the facts are about the payload's right); IP 050 should verify the Action's right equals it.
- **K** `ProcessAsync` for a run row whose id exists but is not job type 8 throws (reported as Failure each delivery until dead-lettered); cannot occur with a deterministic name-based id except by hand.
