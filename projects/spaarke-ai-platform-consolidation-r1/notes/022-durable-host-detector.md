# Task 022: the durable-host detector (rule, master census, seeding proof)

Guard: `tests/Spaarke.ArchTests/NoThirdDurableHostGuardTests.cs` (blocking tier). Spec FR-09, NFR-05; design §5.6 condition 5. Scanned code: the compiled BFF assembly (`typeof(Program).Assembly`), read through `IlCallScan`. Nothing is loaded or run beyond reflection over the assembly.

## 1. What separates a runner from a retrying handler (step 1)

Compared intake's runner with ordinary handlers (`RagIndexingJobHandler`, `InvoiceIndexingJobHandler`, `RelocationReleaseRetryJobHandler`, `CommunicationPostSendJobHandler`):

| | Intake runner | Ordinary / retrying handler |
|---|---|---|
| State between deliveries | Stage and step results on the `sprk_processingjob` row (`IntakeRunStore`); a stored step never runs again | None of its own; one delivery does the whole unit of work |
| Who enqueues the next delivery | Job-processing code: `IntakeEngineCompletionJobHandler.ContinueAsync` (reached by the completion and timeout handlers) builds a NEW `IntakeRun` job with `IntakeRunJobHandler.CreateJob` | Retry: Service Bus redelivery (return Failure), or the delivered contract re-sent. Follow-ups: a domain service enqueues a different job type |
| Does the enqueuing code touch the continued handler's dependencies? | Yes: the same body writes `IntakeRunStore.MarkContinuationEnqueuedAsync` | No (one exception, the relocation retry, below) |

Note: `IntakeRunJobHandler` never enqueues `IntakeRun` from its own delivery. The loop closes outside the BFF's IL (the engine queue, the approval endpoint), so a "self re-enqueue" or job-graph-cycle detector would miss intake entirely. The detector therefore keys on the continuation, wherever it is enqueued from inside a delivery.

## 2. The detector rule (step 2)

A **continuation** is a method body `B`, reachable from some `IJobHandler.ProcessAsync` (following calls, delegate loads and constructions into concrete methods of the same assembly; async and iterator bodies by their `MoveNext`), such that in `B`'s own IL:

1. `B` sends a job: a `JobSubmissionService` submit or schedule method (`SubmitJobAsync`, `SubmitCommunicationJobAsync`, `SubmitToNamedQueueAsync`, `ScheduleJobAsync`), or a `ServiceBusSender` send or schedule method (a sender from `ServiceBusSenderCache`, past the submitter);
2. `B` builds a new job of a **named** job type `T` served by a handler `H`: a `JobContract.JobType` set from an `ldstr` (a `const` compiles to one) or a static read-only string field, reaching the setter directly, through a local or a state machine's hoisted local, or through either arm of a conditional; in `B` or in a `JobContract` factory of the same assembly `B` calls (up to three levels);
3. `B` calls a member of `H`'s **run store** (declared on the store, a base type or an interface of it, or an extension method taking it): a constructor dependency of `H` declared in `H`'s assembly, other than `JobSubmissionService`. When `B` is the store's own code (its source type, compiler-generated nesting stripped), the delivering handler must hold the store too.

Each continuation names three participants: the continued handler (`H`), the delivering handler, and the type whose body enqueues. All three must be in `Allowed` or `Baseline`; an `Allowed` or `Baseline` entry no continuation names is stale.

Why each condition:
- (2) "named" separates a continuation from a retry: re-sending the delivered contract copies `job.JobType`, which names nothing.
- (3) is the "stores step or run state" fact: the code that re-enqueues `T` writes or reads through the collaborator `T`'s handler keeps its run in. It separates a run from a pipeline follow-up.
- "a store's own code counts only inside its family's delivery" (narrowing, recorded per the POML constraint): `DocumentContainerRelocator.QueueReleaseRetryAsync` enqueues a `DocumentRelocationReleaseRetry` job and calls the relocator's own members, and the relocator is that handler's only dependency; it is reached from OTHER features' deliveries, none of which holds the relocator. A service queuing a later retry of its own write is one unit of work (ADR-004 single-step), not a run. A store that saves a step and enqueues its own handler's next delivery, inside that handler's delivery, still fires (fixture `StoreOwnedRunnerJobHandler`). Without the narrowing the guard fires 7 times (probe below). The first version excluded every store-owned body; review finding 2 showed that let a store-enqueued runner escape, so it was narrowed to this rule.

The job type a handler serves is read from its `JobType` getter's IL, which must be exactly one named load and a return; anything else (a branch, a fallback, an instance field) fails the test loudly rather than being guessed. A static read-only field whose type initializer fails also fails loudly.

## 3. Master census (2026-12-08, branch `work/spaarke-ai-platform-consolidation-r1` at `5ed22631d2`)

24 concrete `IJobHandler` types in `Sprk.Bff.Api`. Every job type resolved from its getter.

**Continuations (all three conditions): 2, both intake's**

| Continued handler | Delivering handler | Enqueued in | Store |
|---|---|---|---|
| `Intake.IntakeRunJobHandler` | `Intake.Engine.IntakeEngineCompletionJobHandler` | `IntakeEngineCompletionJobHandler.ContinueAsync` | `Intake.IntakeRunStore` |
| `Intake.IntakeRunJobHandler` | `Intake.Engine.IntakeEngineTimeoutJobHandler` | `IntakeEngineCompletionJobHandler.ContinueAsync` | `Intake.IntakeRunStore` |

**Enqueues of a named, handled job type from inside a delivery that are NOT continuations** (condition 3 fails; distinct enqueue sites, each reached from several deliveries):

| Enqueue site | Job type | Reached from the deliveries of |
|---|---|---|
| `CommunicationService.TryEnqueuePostSendAsync` | `CommunicationPostSend` | AssignTaskEmail, AssignedAccessCreateGrant, EbillingNotification, IntakeRun, IntakeEngineCompleted, IntakeEngineTimeout |
| `CommunicationService.EnqueueDocumentAnalysisAsync` | `AppOnlyDocumentAnalysis` | the six above plus CommunicationPostSend |
| `IncomingCommunicationProcessor.EnqueueDocumentAnalysisAsync` | `AppOnlyDocumentAnalysis` | IncomingCommunication |
| `CoreAncestorRestampQueue.SubmitAsync` | `CoreAncestorRestamp` | 11 handlers |
| `SignalEvaluationTrigger.EnqueueAsync` | `SignalEvaluationTrigger` | IntakeRun, IntakeEngineCompleted, IntakeEngineTimeout |
| `InvoiceIndexingJobHandler.TryEnqueueAsync` | `InvoiceIndexing` | InvoiceSubmissionProcessing |
| `DocumentContainerRelocator.QueueReleaseRetryAsync` | `DocumentRelocationReleaseRetry` | 7 handlers (condition 3 fails only by the "not `B`'s own type" narrowing) |

**Self re-enqueue of a handler's own job type from its own delivery: none.** No type outside `Services/Intake/**` is a durable runner, so the POML's first escalation trigger did not fire. No handler had to be hand-listed, so the second did not fire either. `Baseline` is empty.

Handlers with no enqueue of a handled job type at all: AppOnlyDocumentAnalysis, BulkRagIndexing, InvoiceSubmissionRerun, MembershipReconcile, CoreAncestorRestamp, BillingRuleDraft, IncomingMessaging, InvoiceIndexing, RagIndexing, InsightsUniversalIngest, GateDecisionRecord, RecordProcedureDecision, SignalEvaluationTrigger.

## 4. Controls (11 tests in the file)

- Must fire: `PlantedRunnerJobHandler` (reads and saves its step on `PlantedRunStore`, then submits `new JobContract { JobType = JobTypeName }`) is reported by name; `PlantedCompletionJobHandler` (records a step on the same store, then enqueues `PlantedRunnerJobHandler.CreateJob(...)`, intake's shape) is reported; `StoreOwnedRunnerJobHandler` (its store saves the step and enqueues the next delivery itself) is reported; `IndirectRunnerJobHandler` is reported for each named-type form: a hoisted local, a `ServiceBusSender` send, a conditional, with the store write declared on the store's base type.
- Must not fire: `RetryingJobHandler` (bounded retry: re-schedules the delivered contract with `Attempt + 1`, in the same method that calls its work dependency); `ChainingJobHandler` → `FollowUpJobHandler` (an ordinary follow-up whose handler has a store the enqueuer never touches); `OtherFeatureJobHandler` → `RetryQueuingService` → `QueuedRetryJobHandler` (the relocation-release shape); `DetachedPlaybookRunner`, scanned from every method it declares (nothing found). Only the planted runners appear in the fixture findings.
- Fail loud: a `JobType` getter that branches (`legacy ? "RunV1" : "RunV2"`) throws instead of being mapped to the first string.
- Negative: `FindDrift` reports a new runner (naming its unsanctioned types), a stale allowed entry and a stale baseline entry; a positive control reports nothing for sanctioned continuations. Every allowed and baseline entry must carry a reason and an ADR citation (tests/CLAUDE.md).

## 5. Seeding proof (step 4)

Run against the first version of the guard (conditions 1-3 with the original narrowing); the review fixes kept the master result identical (the guard passed unchanged on master after them).

1. Renamed the `IntakeRunJobHandler` allowed key (`SEED.` prefix) and ran the guard: it **failed**, with `NEW RUNNER: Sprk.Bff.Api.Services.Intake.IntakeRunJobHandler is continued inside ...IntakeEngineCompletionJobHandler's delivery ... Not allowed: Sprk.Bff.Api.Services.Intake.IntakeRunJobHandler` (and the same for the timeout handler's delivery), plus `STALE ALLOWED: SEED.Sprk.Bff.Api.Services.Intake.IntakeRunJobHandler`. Restored; green.
2. Added a baseline entry for `RelocationReleaseRetryJobHandler` and ran the guard: it **failed** with `STALE BASELINE: ...RelocationReleaseRetryJobHandler takes part in no continuation`. Removed; green.
3. Probe of the narrowing: dropped it entirely and ran the guard: it **failed** with 7 `NEW RUNNER` findings, all `RelocationReleaseRetryJobHandler` via `DocumentContainerRelocator.QueueReleaseRetryAsync`, one per delivering handler. Restored; green.

## 6. Known limits

K1 (reachable only by deliberate code in our own repo):
- Calls through an interface or abstract member, a delegate created elsewhere, reflection or another assembly are not followed.
- A job type computed at run time, passed in as an argument or read from data is not named.
- A runner driven by a hosted service or a scheduled job, rather than by a job delivery, is not a continuation here.
- A store reached only through another object is not "touched"; a store that enqueues its own continuation from a delivery that does not hold it is not counted (the narrowing). If task 063's extracted core moves intake's continuation somewhere the rule does not see, intake's allowed entries go stale and the guard fails loudly, so the change cannot pass silently.

Fail closed (reported though not a runner; K2):
- A retry that builds a fresh job of its own named type in the same method that calls one of its handler's dependencies. Remedy: retry by redelivery or re-send the delivered contract.
- A follow-up enqueued from a method that also calls any same-assembly dependency of the follow-up's handler (every such dependency is a store candidate, review finding 6). None on master.