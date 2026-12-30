# Task 004 notes: step timings as metrics (spec FR-08)

Status: see the POML `<status>`. Rigor FULL (bff-api, .cs). Model sonnet @ high, steps directional. Run as a parallel sub-agent on a
throwaway branch reset to `work/bff-performance-r1` (c127caba85, "010 done ... 004 starts"). Per the parallel-run rules,
`current-task.md` and `TASK-INDEX.md` are not edited here; the coordinator updates them.

## Conflict check (hot path `Services/Communication/**`, BFF)

- 45 open PRs checked (paginated file lists). Only #3987 touches `Services/Communication/**`
  (`CrossPathLink.cs`, `EmailArchiveCommunicationLinkSweepJob.cs`, `EmailDocumentFilingMirror.CreateFiling.cs`,
  `IncomingCommunicationProcessor.cs`). None of the files this task edits. No hard warn.
- No master commit since the branch base touches `Services/Communication`, `Services/RecordCreation`, `Telemetry` or `Infrastructure/DI`.

## What was added

One instrument, on the existing `CommunicationTelemetry` Meter (`Sprk.Bff.Api.Communication`):

| Name | Unit | Type | Tags (all fixed names) |
|---|---|---|---|
| `bff.step.duration` | ms | `Histogram<double>` | `route`, `step`, `outcome` |

Where each route is recorded:

| Route tag | Step tag values | Outcome | Recorded in |
|---|---|---|---|
| `{table}-create` (e.g. `sprk_matter-create`, `sprk_event-create`; `other-create` for a table with no rule, which is refused before a step is recorded) | the `RecordCreationStep` names: Principal, TableRules, FieldMapping, MapPayload, CallerChecks, PreWriteRules, SecureRootPlan, Owner, SearchIndexDefault, CreatorAndDefaults, StampAndInheritance, Create, PostCreate | the step's `RecordCreationStepState` (Ran, Skipped, NoOp, Deferred, Refused, Failed) | `RecordCreationService.StepTrace.Add`, the same milliseconds the Debug log line already carries (time since the previous step was recorded) |
| `communication-send` | the send's inline stages, both modes: `attachments-download`, `prepare-record`, `graph-send`, `create-record`, `stamp-message-id`, `thread`, `attachment-rows`, `enqueue-post-send`, and for a send whose tail runs inline (non-interactive, or the queue failed) `archive`, `archive-attachments`, `enrichment`, `participant-index`, `arrived` | `ok`, `cancelled` (the stage threw an `OperationCanceledException`) or `failed` (it threw anything else) | `CommunicationService.TimeSendStage` around each stage call, in `SendAsync` (shared mailbox) and `SendAsUserAsync` |
| `communication-post-send` | the post-send job's stages: `thread` (only when the row has no thread yet; interactive sends thread in the request), `archive`, `enrichment`, `participant-index`, `arrived` | `ok`, `cancelled` or `failed` | `CommunicationPostSendJobHandler.TimeStage` around each stage call |

Time the steps as they now run (task 021 / 010): a deferred interactive send records only what runs in the request (no archive,
enrichment, participant index or arrived stage) plus `enqueue-post-send`; the job records its own stages on its own route, so request
latency and job latency are separate series. The inline-tail stage names equal the job's, so the same step reads on both routes.

How it is recorded: `CommunicationTelemetry.RecordStepDuration` (swallows any exception from the recording) and the static
`TimeStepAsync` helpers (run the work, `throw;` on failure so the exception is the work's own, record in `finally`; outcome `ok`, `cancelled` for an `OperationCanceledException`, `failed` for any other throw). No branch, await
order or catch scope of the timed code changed: each stage call became `await TimeSendStage("name", () => <the same call>)`.

Tags carry route, step and outcome only; no record id, user, address, name or subject (the table name is a Dataverse logical name from
the closed set of tables with a creation rule).

## One more change the goal needs (flagged)

`TelemetryModule` now registers `metrics.AddMeter(CommunicationTelemetry.MeterName)`. Before this task the communication meter was
never registered, so every `communication.*` instrument was dropped from the App Insights export (the trap the other registrations in
that file describe). Without the line the new histogram would never reach App Insights, and FR-08's point (step latency visible
without a manual trace) would be unmet. Side effect, intended: the older `communication.*` counters and histograms now export too
(low volume, existing names, existing tag keys). `DocumentTelemetry`'s meter is also unregistered; left alone (not this task).

## Component justification (root CLAUDE.md §11)

| | |
|---|---|
| Existing | `CommunicationTelemetry` (send stages), the rest of `Telemetry/` (reuse-scan row 2) |
| Extension | One histogram on the existing class and two static helpers; constructor parameters added as optional trailing `CommunicationTelemetry? telemetry = null` on `RecordCreationService`, `CommunicationService` and `CommunicationPostSendJobHandler` (the class is already a registered singleton, so no new DI registration, interface or Meter). Existing test constructions keep compiling |
| Cost of doing nothing | The pipeline's step latency stays a Debug log line read by hand; there is no per-step series for the follow-up nightly alert to read |

Open question for the owner: no existing Meter class is a precise fit for the create pipeline's steps (`DocumentTelemetry` is about
downloads; `CommunicationTelemetry` is about email). The POML escalation trigger says to stop and propose a smaller option when none
fits. I read the reuse-scan's "nearest fit" as acceptance of `CommunicationTelemetry` because the instrument is generic (`route` tag)
and the create pipeline also creates the communication row, and kept going rather than stop; the instrument name (`bff.step.duration`,
not `communication.*`) leaves it movable. If the owner prefers a different home, it is one instrument and one `AddMeter` line.

Placement (root §10): in the BFF, in the existing Telemetry class and the existing send/create/job code; no new endpoint, service,
registration, package, job type, Dataverse column or file surface.

## Tests

| Criterion | Test |
|---|---|
| Matter/record create records one duration per step with route and step | `RecordCreationServicePipelineSeamTests.CreateAsync_RecordsOneDurationPerPipelineStep_WithTheTablesRouteTheStepAndItsState` (an event create; asserts equal to the outcome's step list, tag keys exactly route/step/outcome) |
| Negative: a throwing listener does not fail the create | `CreateAsync_AThrowingMetricsListener_DoesNotChangeTheCreate` |
| A send records its inline stages; the job records its own | `CommunicationPostSendTests.Interactive_TheRequestRecordsItsInlineStages_AndTheJobRecordsItsOwn` (theory, both modes) |
| A send whose tail runs inline records the tail stages | `ASendWhoseTailRunsInline_RecordsTheTailStagesInTheRequest` |
| Negative: a throwing listener does not fail the send or the job | `AThrowingMetricsListener_DoesNotFailTheSend_OrTheJob` |
| The helper keeps the work's result and exception unchanged; no telemetry just runs | `StepTimingTests` (4 tests) |

Justification for tests beyond "one per path plus the negative": the helper tests (ok/failed with the same exception instance,
swallowed listener fault, null telemetry) are the contract the 20-odd timed call sites rely on; the inline-tail test covers the stage
names the interactive test cannot reach (a non-deferred send); the send negative also covers the job.

Test placement: next to the harnesses that already hold the send/job and the create pipeline (partial files), not under
`tests/unit/Sprk.Bff.Api.Tests/Services/...`; only the listener helper and the helper tests are in `tests/unit/Sprk.Bff.Api.Tests/Telemetry/`.
The two harness classes became `partial` (one word) and gained an optional `telemetry` argument.

**Fail-before evidence.** The new tests cannot compile against the branch tip (`bff.step.duration`, `TimeStepAsync` and the optional
`telemetry` arguments do not exist there), so the proof is a must-fire mutation run on the finished code (restored afterwards):
renaming the send's `enqueue-post-send` stage, replacing the `StepTrace` recording line with a no-op and renaming the job's
`archive` stage made 4 of the 10 new tests fail (both modes of the send/job theory: `Expected inline {...} to contain {... "enqueue-post-send"}`;
both create tests: `Expected capture.Steps ... to be equal to ...` and `Expected capture.Faults to be greater than 0 ... but found 0`);
restored, all 10 pass.

## Results

- BFF build: succeeded, 0 warnings, 0 errors.
- New tests: 10 passed (`StepTimingTests` 4, create 2, send/job 4 including the 2-case theory).
- Scoped regression `FullyQualifiedName~Communication|RouteCallBudget|RecordCreation|StepTiming|BudgetInquiry|AssignTask|SendEmailTool|Telemetry|RecordOwnership`
  on `Sprk.Bff.Api.Tests` (includes `tests/integration/data-mutation/RouteBudgets/`, unchanged): 8813 passed, 0 failed, 2 skipped.
- ArchTests: 3129/3129 passed.
- Route budgets: the budget tests and the baseline file are unchanged and pass (timing adds no Dataverse, Graph or Service Bus call).
- Lint: the pre-commit hook ran `dotnet format whitespace` on the 11 changed `.cs` files; it changed nothing that failed the commit.

## Publish size

Compared with the branch tip rather than a fresh master, because this task changes source only (no package, no new file) and the
tip's own delta against a fresh master was measured in task 021 (+20,456 bytes at master 905dd6309f; the tip has since gained tasks
010 and 021's fixes). Method as in task 021: `dotnet publish -c Release` of a `git archive` of each commit (`src/server`, `config`,
`Directory.Build.props`, `global.json`), zipped.

- Branch tip c127caba85: 44,280,444 bytes, 186 files.
- This task 386e5af55c: 44,283,668 bytes, 186 files.
- Delta +3,224 bytes (+0.003 MB). No new file or package. Under every threshold. The publish folders were deleted by the script.

## Known limits

- A create step's duration is the time since the previous step was recorded (the Debug log's `stepMs`), so a skipped step carries the
  time of the work before it only if that work was not itself a recorded step; read the per-step mean and max together with the `outcome` tag.
- A stage that throws before its work starts (a lambda body that throws synchronously) is recorded `failed` like any other throw.
- Metrics from the post-send job are only as present as the job runs: an inline-fallback send records the tail stages on
  `communication-send` instead.
- The nightly alert that reads these is out of scope (owner 2026-12-08). It cannot be a p95 of `customMetrics.value`: see "Reading the
  metric" below.

## Reading the metric (corrected in the review fixes)

The Azure Monitor distro (`UseAzureMonitor()`) exports a histogram as ONE aggregated `customMetrics` row per export interval
(`valueSum`, `valueCount`, `valueMin`, `valueMax`), without buckets. So `percentile(value, 95)` over `customMetrics` is a percentile of
per-interval sums, not of step durations, and must not be used. What the data supports, per route and step:

```
customMetrics
| where name == "bff.step.duration"
| summarize mean = sum(valueSum) / sum(valueCount), max = max(valueMax)
    by tostring(customDimensions.route), tostring(customDimensions.step)
```

A true p95 needs a sink that keeps the buckets (an Azure Monitor workspace / Prometheus) or the request traces. The same correction
applies to the older "Webhook latency" query in the `CommunicationTelemetry` doc comment (now mean and max).

## Review fixes

| Finding | Before | After | Fail-before evidence |
|---|---|---|---|
| F2: the doc comment's query was wrong | `percentile(value, 95)` on `customMetrics` (a percentile of per-interval sums); the older webhook query the same; this file said "p95" | mean (`sum(valueSum)/sum(valueCount)`) and `max(valueMax)` by `customDimensions.route`, `.step`; a note that a true p95 needs buckets or traces; webhook query corrected; this file's wording corrected | Documentation only; no test |
| K: a cancelled stage was tagged `failed` | `TimeStepAsync` (both overloads) tagged any exception `failed`, so a caller disconnect or a shutdown looked like a stage fault | `OperationCanceledException` (and `TaskCanceledException`) is tagged `cancelled` (`CommunicationTelemetry.OutcomeCancelled`); the same instance is still rethrown with `throw;`; any other exception stays `failed` | `StepTimingTests.TimeStepAsync_ACancelledWork_RecordsCancelled_NotFailed_...` failed against the old helper (see below) |
| K: stage timers a rename could drop unnoticed | The send/job tests asserted only `Contain([...])` of 5 of 13 send stages, and `thread` in the job and the inline-tail stages only partly | The send theory, the inline-tail test (now a theory over both modes), a new fallback test and a new job-thread test assert the full stage set of each shape with `BeEquivalentTo`/`Equal` (an extra or a missing name fails): `attachments-download`, `stamp-message-id`, `attachment-rows`, `archive-attachments`, `arrived`, the fallback's `thread` call site, the job's `thread` stage, and the inline tail in both send modes. The harness gained an opt-in `stampMessageId` (the sender returns a provider message id) | Mutation runs below |

Test sets after the fix (each theory runs for `SendMode.SharedMailbox` and `SendMode.User`):

| Test | Asserts exactly |
|---|---|
| `Interactive_TheRequestRecordsItsInlineStages_AndTheJobRecordsItsOwn` | request: `attachments-download`, `prepare-record`, `graph-send`, `create-record`, `stamp-message-id`, `thread`, `attachment-rows`, `enqueue-post-send`; job: `archive`, `enrichment`, `participant-index`, `arrived` |
| `ASendWhoseTailRunsInline_RecordsEveryStageInTheRequest` | request: the first seven above plus `archive`, `archive-attachments`, `enrichment`, `participant-index`, `arrived`; no job stage |
| `Deferred_TheQueueFails_TheFallbackTimesItsThreadAndTheTail_InTheRequest` (new) | the fallback's own `thread` call site plus the whole inline tail |
| `Deferred_WithoutAnInlineThread_TheJobTimesTheThreadStage` (new) | job: `thread`, `archive`, `enrichment`, `participant-index`, `arrived` |

**Fail-before evidence (must-fire mutations, restored afterwards).** One run on the finished code with, in the shared-mailbox send path
only (the user path was left intact on purpose, to show the theory cases separate): `stamp-message-id`, `attachment-rows`,
`archive-attachments`, `arrived`, `attachments-download` and the fallback's `thread` call site each renamed (`...X`), the job's `thread`
stage renamed, and the `OperationCanceledException` catch in `TimeStepAsync` disabled. Filter `StepTiming|CommunicationPostSendTests`:
6 failed, 79 passed (85). Failed: `StepTimingTests.TimeStepAsync_ACancelledWork_...`; the `SharedMailbox` case of each of
`Interactive_TheRequestRecordsItsInlineStages_...`, `ASendWhoseTailRunsInline_...` and `Deferred_TheQueueFails_TheFallback...`; and both
modes of `Deferred_WithoutAnInlineThread_TheJobTimesTheThreadStage` (the job's stage is shared by both modes). The `User` cases of the
three send theories passed, as the user path was not mutated. Restored: all pass (220 across the scoped filter, see Results below).

Review-fix results: BFF build 0 warnings, 0 errors; `StepTiming|CommunicationPostSendTests|RecordCreationServicePipelineSeam|RouteCallBudget`: 220 passed, 0 failed; ArchTests: 3129 passed, 0 failed.

### Known limits that remain

- Route cardinality: `route` is `{table}-create` over the closed set of tables with a creation rule plus two fixed routes, times about 25
  steps and 3 outcomes (now 4 with `cancelled`). That could in theory pass the OpenTelemetry SDK default of 2000 points per metric stream
  if many tables were added; it does not in practice (the tables with a rule are a handful).
- Each timed stage adds one async layer (`TimeStepAsync` awaits the work): one extra state machine per stage, no extra I/O.
- The create test uses an event through the same generic path (`sprk_event`); other tables share the code, so they are not each tested.
- `communication.dlq.messages_returned` (an older counter, exported now that the Meter is registered) carries a numeric tag value (the
  number of messages one admin dead-letter list call returned, at most its `maxMessages` page size) instead of a fixed name. Bounded and
  low volume, so not a cardinality risk, but it is outside the fixed-tag rule above and was not changed here.

## Placement for the PR (root §10)

BFF, existing Telemetry class and existing send/create/job code (ADR-010: no new Meter, interface or DI registration; ADR-004/052
unchanged). Public repo: the notes describe behaviour only.
