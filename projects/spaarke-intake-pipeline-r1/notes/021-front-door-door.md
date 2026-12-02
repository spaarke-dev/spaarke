# Task 021 - Front Door door (021a: the trigger half)

> 2026-12-02. 021a delivered on `work/spaarke-intake-pipeline-r1`. 021b (Return) is not started; see "Split".

## Trigger decision and amended criterion 2

- **Trigger (owner, 2026-12-02, option A; `decisions.md`):** the run is enqueued on the FIRST document upload to an NDA-type Front Door request, from the existing upload route (`ExternalProjectDataEndpoints.UploadDocumentForParent`, service-request parent only). No SPA change. The create DTO, route, status codes and error codes are unchanged.
- **Amended criterion 2:** a request with no document is NOT enqueued. It stays at intake stage Submitted, with no run and nothing Failed. (The POML said "reaches manual triage"; the owner's trigger decision replaces that.)

## What 021a does

1. **Create columns.** `ExternalIntakeEndpoints.SubmitServiceRequestAsync` asks `FrontDoorIntake.IntakeColumnsFor(requestType, options)`. For an NDA Assessment (100000000) while the door is on, the create also writes `sprk_intakestage` = Submitted (100000000), `sprk_intakechannel` = Front Door (100000000) and `sprk_sendemailupdates` = `IntakeChannels.DefaultSendEmailUpdates(FrontDoor)` (false). These pass through a new optional `intake` parameter on `ExternalDataService.BuildServiceRequestCreatePayload` and `CreateServiceRequestAsync` (record `ExternalDataService.ServiceRequestIntakeColumns`). The column names were checked against notes/010 and `IntakeRunStore`/`IntakeStatusNotifier`. Other request types and door off: the create payload is exactly the six columns it was before.
2. **Trigger.** `Services/Intake/FrontDoorIntake.OnDocumentUploadedAsync(requestId, documentId, correlationId, ct)` never throws. It acts only when the door is on and the request is NDA, channel Front Door, stage Submitted, with no current run. In order: run id = `IntakeRunStore.RunIdFor(requestId, "frontdoor")`; `CreateRunAsync` (pass key `frontdoor`, content = [documentId], correlation = the upload's trace id); `IntakeRunJobHandler.CreateJob` sent through `JobSubmissionService` (ADR-004) with idempotency key `intake-run:{requestId:N}:frontdoor`; then `MarkContinuationEnqueuedAsync(runId, "frontdoor-enqueued", that key)`. The upload route calls it after the document create and the index/profile queueing, with its own 15 s budget (the same `PostUploadQueueBudget` the post-upload queues use), so the 201 never changes.
3. **Once per request.** An existing run is sent only while it still waits for its first send: Pending, no completed stage, not held, not claimed, no `frontdoor-enqueued` marker. A retried or second upload therefore sends nothing new. A crash between the send and the marker costs at most one harmless extra `IntakeRun` job on the next upload, because the run's claim makes it idempotent (task 014's marker-after-send rule).
4. **Failed send → hold (main-session decision).** If the run was created and the send throws, the run is held through the store's own claim and fenced write (`TryClaimAsync` + `WriteRunAsync(release: true)`, the same hold the orchestrator writes). The hold is at stage Receive, with closed code `intake.enqueue_failed` (new, `IntakeRunCodes.EnqueueFailed`) and the standard admin-attention text. Status stays Pending. The task 023 run re-drive (`RecordRedriveAsync(requireHeld: true)`) accepts it; the test proves this. Exceptions: a run a delivery has already claimed is not held (the message did arrive). If the hold write itself fails, the trigger logs ids and the exception type and returns normally; the run is then Pending, unheld and unmarked, so the next upload sends it.
5. **Kill switch.** This is the existing `IntakePipeline:Doors:FrontDoor` through `IntakePipelineOptions.IsDoorEnabled("FrontDoor")`, not a new key. **Deviation from the POML**, which names `Intake:Doors:FrontDoor:Enabled`: task 013 already built the per-door switch under the `IntakePipeline` section (absent = on), and a second key would be a second switch for one door. Off: no intake columns at create and no enqueue, so the create and the upload behave exactly as before 021.
6. **DI:** `services.AddScoped<FrontDoorIntake>()` in `JobProcessingModule` (the intake block), unconditional. No new package.

Out of scope (021b): the Return stage, `FrontDoorReturn`, document release, the return message. Not touched.

## Split: 021a / 021b

021a is the trigger half above. 021b is the Return half: releasing the harness's ReturnRoles outputs on approval and posting the one bell-firing message (`CommunicationService.PostToRecordThreadAsync`, marker `intake-return-msg:{runId}`). It **waits on the owner's decision on the release writer**: a new app-only path that removes a document's own Restricted narrowing. That path is security-sensitive, and the code it touches is owned by uac-r2. Until 021b lands, a Front Door run that reaches Return is held `intake.return_unavailable`: no `IIntakeDoorReturn` is registered for the channel (013's documented behaviour).

## Coordination with spaarke-SPA-external-access-platform-r4 (soft conflict)

`ExternalIntakeEndpoints.cs` and `ExternalProjectDataEndpoints.cs` are shared with r4. Two stale r4 branches still touch these files: `work/r4-014c-patch-assignee` and `fix/r4-d27-documents-candelete`. Both were merged (#2872 and #3438), and r4 has **no open PR** on these files. So the conflict is soft: nothing is in flight to coordinate, and the edits here are additive (one optional parameter, one call after the existing post-upload queueing). Neither branch is ours to delete; r4 can remove them.

## Placement Justification (`.claude/constraints/bff-extensions.md`)

**In the BFF.** The trigger runs inside an existing BFF request (the external upload route), against BFF-owned state: the intake run row through `IntakeRunStore`, and the ADR-004 job queue the orchestrator consumes. ADR-052 places queue work as an `IJobHandler` in the BFF (task 013's written reason). This task adds no background work. It adds one enqueue on an existing route, so there is no F-signal for Functions or Container Apps. ADRs: 001 (Minimal API, no new route), 004 (ids-only payload, deterministic idempotency key), 008 (the route's filters, CIAM checks and record gates are unchanged), 010 (a concrete registration in the feature module, no interface), 013 (no AI dependency), 015 (logs carry ids, codes and exception type names only), and 032 (the existing door switch; absent = on).

§11 for the new surfaces:

| Surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `FrontDoorIntake` (+ DI line) | `IntakeRunStore` (create, claim, marker); `IntakeApprovalService.EnqueueReturnOnceAsync` (enqueue, then mark) | The store holds no door policy (which request, which channel, when), and the approval service continues a run that already exists. Task 013 left the door's gate and order to each door. | A Front Door NDA submission never becomes a run (FR-13, SC-4). |
| `ExternalDataService.ServiceRequestIntakeColumns` + optional `intake` parameter | `BuildServiceRequestCreatePayload` (the one create payload) | Extended in place: an optional parameter, default null = the unchanged payload. | The request is created with no intake stage, and the run-status routes answer 404 for it (013/024: no stage = not an intake request). |
| `IntakeRunCodes.EnqueueFailed` | the closed `IntakeRunCodes` list | Added to the list. No existing code means "created but never sent". | A failed send would leave a Pending run that neither re-drive (`requireHeld`) nor an administrator can recognise. |

## Tests (KEEP paths, synthetic data only)

| Criterion | Test |
|---|---|
| 1 one run per NDA submission with its document; retry sends no second | `ExternalRecordDocumentRoutesTests.FrontDoor_FirstUploadToAnNdaRequest_Is201_AndEnqueuesOneRunWithThatDocumentAsContent`, `…FrontDoor_ASecondOrRetriedUpload_EnqueuesNoSecondRun`, `FrontDoorIntakeTests.OnDocumentUploaded_ARunWhoseMarkerWasLostAfterTheSend_IsSentOnceMoreAndMarked` |
| 2 (amended) no document → Submitted, no run | `ExternalIntakeEndpointsTests.NdaAssessment_WithNoDocument_IsCreatedSubmitted_AndNoRunIsEnqueued` |
| 3 create DTO, status and error codes unchanged | every existing `ExternalIntakeEndpointsTests` / `ExternalIntakeInvention*` / partner-switch test, unchanged except the NDA column assertion (`…Gets201_AndTheRowCarriesTheSixIntakeColumnsAndThePipelinesThree`); every existing upload route test |
| 4 kill switch off → no enqueue, create and upload as before | `ExternalIntakeEndpointsTests.NdaAssessment_WithTheFrontDoorSwitchedOff_IsTheSixColumnCreateAsBefore`, `ExternalRecordDocumentRoutesTests.FrontDoor_TheDoorSwitchedOff_UploadIs201_AndNothingIsEnqueuedOrCreated` |
| non-NDA / other channel / no stage / stage past Submitted → no enqueue | `ExternalIntakeEndpointsTests.OtherRequestTypes_AreCreatedWithoutTheIntakeColumns` (3 types), `ExternalRecordDocumentRoutesTests.FrontDoor_UploadToARequestTheDoorDoesNotStart_Is201_AndEnqueuesNothing` (4 rows) |
| send failure → held, upload still 201, re-drive accepts it | `ExternalRecordDocumentRoutesTests.FrontDoor_TheJobSendFails_UploadIs201_AndTheRunIsHeldForTheAdminReDrive`; `FrontDoorIntakeTests.OnDocumentUploaded_TheSendFailsAfterADeliveryClaimedTheRun_DoesNotHoldIt`, `…TheSendAndTheHoldBothFail_ReturnsNormally_AndTheNextUploadSendsTheRun` |
| never throws; nothing written on a refusal; logs ids only | `FrontDoorIntakeTests.OnDocumentUploaded_TheRequestCannotBeRead_ReturnsNormally_AndWritesNothing`, `…NoOwnerResolvesForTheRun_CreatesAndSendsNothing`, the log assertion in `…TheSendAndTheHoldBothFail…` |

Beyond the stated contract, `FrontDoorIntakeTests` pins three write-order branches the route cannot reach (lost marker, claimed run, failed hold) and the owner-refusal branch 013 asked each door to handle.

**Seeded proofs** (each weakening applied, tests run, then the file restored and compared byte for byte with `cmp`):

| Weakening | Tests that fail |
|---|---|
| The routes as before 021a (no `FrontDoorIntake` call; create with `intake: null`) | 5: the first-upload, second-upload and send-failure route tests; `NdaAssessment_WithNoDocument…`; `…SixIntakeColumnsAndThePipelinesThree` |
| `FrontDoorIntake` without the door check, the marker check and the hold | 4: `FrontDoor_TheDoorSwitchedOff…`, `FrontDoor_ASecondOrRetriedUpload…`, `FrontDoor_TheJobSendFails…`, `…ARunWhoseMarkerWasLostAfterTheSend…` |

## Results

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | succeeded, 0 warnings |
| New and touched tests (the three files above) | 29 / 29 pass |
| Wide filter (Intake, ExternalAccess, DiGraph, ExternalDataService, JobProcessing, Startup) | 8003 run: 7998 pass, 4 skipped, 1 failed. The failure, `ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut_FailsLoudlyAndLogsTheContainerId`, is timing-sensitive under load and unrelated; its class run alone passes 55 / 55 |
| ArchTests | 2954 pass, 0 failed |
| Publish (`-c Release`, zipped with `Compress-Archive` Optimal) | 41.81 MB, 186 files. Baseline (HEAD `a7c508fd1f`, same method): 41.80 MB, 186 files. Delta +10 KB zipped (+17 KB loose), no new files |
| `dotnet list package --vulnerable` | no vulnerable packages |

The 41.97 MB / 194 files figure recorded earlier came from a different build; both numbers above use the same method on the same machine.

## Noticed, not changed

- `appsettings.template.json` `IntakePipeline._comment` says "a door that is false accepts no new request". For the Front Door that is not what happens: the create still works with the door off. It is created without the intake columns and is never enqueued. The comment should say the door's requests are created without entering the pipeline.
