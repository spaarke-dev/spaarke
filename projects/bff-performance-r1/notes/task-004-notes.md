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
| `communication-send` | the send's inline stages, both modes: `attachments-download`, `prepare-record`, `graph-send`, `create-record`, `stamp-message-id`, `thread`, `attachment-rows`, `enqueue-post-send`, and for a send whose tail runs inline (non-interactive, or the queue failed) `archive`, `archive-attachments`, `enrichment`, `participant-index`, `arrived` | `ok` or `failed` (the stage threw) | `CommunicationService.TimeSendStage` around each stage call, in `SendAsync` (shared mailbox) and `SendAsUserAsync` |
| `communication-post-send` | the post-send job's stages: `thread` (only when the row has no thread yet; interactive sends thread in the request), `archive`, `enrichment`, `participant-index`, `arrived` | `ok` or `failed` | `CommunicationPostSendJobHandler.TimeStage` around each stage call |

Time the steps as they now run (task 021 / 010): a deferred interactive send records only what runs in the request (no archive,
enrichment, participant index or arrived stage) plus `enqueue-post-send`; the job records its own stages on its own route, so request
latency and job latency are separate series. The inline-tail stage names equal the job's, so the same step reads on both routes.

How it is recorded: `CommunicationTelemetry.RecordStepDuration` (swallows any exception from the recording) and the static
`TimeStepAsync` helpers (run the work, `throw;` on failure so the exception is the work's own, record in `finally`). No branch, await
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
| Cost of doing nothing | The pipeline's step latency stays a Debug log line read by hand; there is no p95 per step for the follow-up nightly alert to read |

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

RESULTS_PLACEHOLDER
