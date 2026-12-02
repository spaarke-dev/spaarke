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

## 021b — Return

The door's RETURN half (POML criteria 5, 6, 7 and the return parts of 8), built to uac-r2's release shape (`notes/021b-release-shape-uac-r2.md`, points 1–5). Owner 2026-12-02: the requester gets the ReturnRoles outputs (external and clean), never the internal redline; this project builds the release writer and uac-r2 reviews it.

### Release design

| Piece | Where | What |
|---|---|---|
| Marker | `Services/Access/SecureRootInheritance.Cascade.cs`: `AccessInheritance.OwnUntilReturn` (~:346), factory `OwnNarrowingUntilReturn` (~:572) | A new marker on the own narrowing (precedent: round 122). Private init setter; the copy constructor drops it, so every `with` drops it. `Parse` refuses a record carrying both markers, or the until-return marker on anything but an own Restricted (read as unreadable → fail closed). |
| One setter | `NdaIntakeHarness.RestrictUntilReturn` (~:1416) | The factory's only caller. Each NDA output is created Restricted with this record (015a), at its deterministic id; the door accepts only `OutputDocumentIdFor(runId, role)` (~:1429), the same derivation, pinned by the seam test. |
| Reconciler | `ParentLineage.cs` `InheritedAccessPermission.DecideDocument` (~:1684, ~:1713) | Treats the hold as a plain own narrowing (stored = max(own, inherited)). It keeps the marker (`KeepingUntilReturnWith`, ~:587) only while the own value is unchanged and the stored value is still the untouched max(own, record floor). Any other own change writes a record without the marker. Without the keep, the reconciler's first rewrite (filling the record's parents) would make the hold unliftable. |
| Typed plan | `CoreAncestorResolver.PlanReturnReleaseAsync` (~:1510) | Reads each document's value, record and `versionnumber` app-only, then classifies it (below). Fail closed: missing columns, not found, unreadable record, unknown level, no row version, a parent walk that is not `Found`, or an undetermined decision on ANY document holds the whole plan (closed `ReturnReleaseHoldCodes`). |
| Writer | `CoreAncestorResolver.ExecuteReturnReleaseAsync` (~:1615), `BuildReturnReleaseUpdate` (~:1630) | One `ExecuteTransaction`. Each `UpdateRequest` carries the value and the record together, with `IfRowVersionMatches` at the version the plan read. All or nothing: a conflict or failure throws, nothing lands, and the run is held. The re-run plans again; released rows read `AlreadyReleased`. No grant, share or SPE permission. |
| Door | `Services/Intake/FrontDoorReturn.cs` (new); DI `Infrastructure/DI/JobProcessingModule.cs` (~:85, scoped, unconditional like the handler) | Selects the outputs (checks below), then runs the plan, the write and the one message. Every refusal holds the run `intake.return_release_failed` with nothing released. |
| Handler | `IntakeRunJobHandler.cs` Return stage (~:458–500), `IntakeRunContracts.cs` | The door now returns `IntakeDoorReturnOutcome` (Returned, or Held(code, detail)). Held holds the run at Return: no Returned stage, and a re-drive calls the door again. The context carries the approved versions, the run's markers and `WriteMarkerAsync` (the delivery's fenced run write). |

How the plan classifies each document:

| Row state | Kind |
|---|---|
| No marker; own value null, or no record and Standard | `AlreadyReleased` |
| No marker, anything else | `KeptByHand` |
| Marker, but the stored value changed since the record was written | `KeptByHand` |
| Marker, stored value untouched | `Release` |

A `Release` row takes the record with the own narrowing removed (`WithoutOwnNarrowing`, ~:600), decided by `DecideDocument` with stored = that record's floor. The target is therefore the parents' live floor, never lower.

The door's output checks, each with the hold detail it gives:

| Check | Detail when it fails |
|---|---|
| Every role in `ReturnDocumentRoles` is in `NdaIntakeHarness.ReturnRoles` | `role_not_returnable` |
| The document is at the harness's id for the role | `output_id_mismatch` |
| The document is approved | `output_not_approved` |
| Filed on this request and created by the BFF identity | `output_provenance` |
| Still at its approved SPE version | `output_version_changed` / `output_version_unreadable` |

### The message

- **Order:** release first, then ONE post regarding the request (`CommunicationService.PostToRecordThreadAsync`), so the requester's bell fires. The external notification feed lists messages on the requester's own requests and excludes only the requester's own posts.
- **Text:** the fixed `Your request has been reviewed; the documents are on the request.` plus ` Request {sprk_servicerequestnumber}.` No document, clause or title text (ADR-015).
- **Marker:** `intake-return-msg:{runId}` (`FrontDoorReturn.MessageMarker` = `return-msg`), written through the fenced run write BEFORE the post. When it is present the door does nothing, so a redelivery posts nothing.
- **Coded refusal:** an `SdapProblemException` (thread unavailable 503, where the thread step retires its row; 400, 409, 502) wrote nothing visible. The marker is taken back and the run held `intake.return_message_failed` / `message_not_posted`. The re-drive finds the release done and posts once. If the marker cannot be taken back: `marker_not_released`.
- **Any other fault:** the outcome is unknown, so the marker stays and the run is held `message_outcome_unknown`. Known limit: at most one message, possibly none.
- **Author: the approving attorney.** This is the request's claimer contact (017 approves only with a claim by a contact that represents exactly the approver), resolved app-only through `ContactUserRepresentation` to its ONE systemuser. A systemuser author makes the post Outgoing / Send with the attorney as `sprk_sentby`. When there is not exactly one user, the run is held `author_unavailable`; the post is never made as anyone else.
  - Why: the app identity must not show as the sender (owner 2026-10-13), and a contact author would read as Incoming.
  - **Open for the owner:** the project's "never send as the attorney" rule (FR-20) is written for email; this is a thread post in the attorney's name, not an email. If the owner reads FR-20 as covering it, the alternatives are a post with no author named (needs a CommunicationService change) or the shared-mailbox identity.

### Authority and the F3 argument (uac-r2 point 4)

- **Checked as the user.** `IntakeApprovalService.CheckAsync` (~:167) checks:
  - the caller's rights, Read AND Write on the request (`CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateAsync`, ~:245);
  - owning-team membership;
  - exactly one linked contact;
  - that the caller is the claimer (~:306).

  `ApproveAsync` (~:582) re-runs the checks. It records `ApprovedOn` and the approved SPE version of every output (`IntakeRunStore.RecordApprovalAsync`, ~:1152) in one transaction conditional on the run and the request. The door releases only outputs still at those versions.
- **Who approved** is recorded by the Decision Record. Approve runs only as the `approve-intake` executor on the commit route (`Services/Signals/Actions/DecisionActionExecutors.cs` ~:892), whose record names the decider. The run row stores no approver id (`ApprovedOn` and the versions only); the claimer is on the request.
- **Why round 87's F3 rule does not apply.**
  - F3 says lifting a child's extra strictness needs Full Access on the record, or being its creator, because that strictness is a person's choice about who may see the row.
  - The until-return hold is not a person's choice. Only the harness sets it, at create (one setter, guarded), on a row the BFF identity created, and it means "hidden until approval". The approval by an authorised attorney, checked as the user, is the event the hold waits for.
  - The release cannot reach a person's narrowing. A row without the marker, or whose marked value changed since the record was written, is `KeptByHand` and untouched, and any own-value change by a person writes a record without the marker.
  - So the release lifts exactly the system hold and nothing a person set. On the code as written this is clear-cut; uac-r2 reviews it.

### uac-r2's tests (a)–(g) and criteria 5–7

| Case | Test |
|---|---|
| (a) no flip-flop | `ReturnReleaseTests.ReturnRelease_AfterTheRelease_TheReconcilersNextDecisionWritesNothing` (parented and parentless; neither the refresh nor `DecideDocument` writes anything) |
| (b) redline and non-Return outputs untouched | `FrontDoorReturnTests.ReturnAsync_ApprovedRun_ReleasesExternalAndClean_KeepsTheRedlineHeld_ThenPostsOneMessage`, `…_ARoleOutsideTheReturnRoles_HoldsAndReleasesNothing` (redline, other) |
| (c) narrowed by hand stays | `ReturnReleaseTests.ReturnRelease_APersonsNarrowing_IsKeptByHand_AndNothingIsWritten` (no marker; marked value changed; no record) |
| (d) a Restricted parent keeps it Restricted | `ReturnReleaseTests.ReturnRelease_AHeldOutputUnderARestrictedMatter_StaysRestricted` (before and after a reconcile) |
| (e) an undetermined walk holds and writes nothing | `ReturnReleaseTests.ReturnRelease_WhenAParentCannotBeRead_HoldsThePlan_AndNothingIsWrittenForAnyDocument`, `…_WhenOneDocumentCannotBeDecided_HoldsThePlan`; at the door: `FrontDoorReturnTests.ReturnAsync_WhenThePlanHolds_WritesNothing_AndNoMessage` |
| (f) a failure partway writes nothing | `ReturnReleaseTests.ExecuteReturnRelease_WhenARowChangedSinceThePlan_ThrowsAndWritesNothing`, `…_WhenAWriteFailsPartway_ThrowsAndWritesNothing_AndTheReRunReleasesBoth` |
| (g) nothing visible before, exactly ReturnRoles after | `FrontDoorReturnTests.ExternalListing_BeforeTheReturn_HidesEveryOutput_AfterIt_ShowsExactlyExternalAndClean` (the production `ExternalDocumentNarrowing` decision) |
| A re-run counts released rows as done | `ReturnReleaseTests.ReturnRelease_ReRunAfterARelease_CountsTheReleasedRowsAsDone_AndWritesNothing`; the door re-drive in the thread-unavailable test |
| The marker survives the reconciler | `ReturnReleaseTests.ReconcilerRefresh_OfAHeldOutputFiledUnderAMatter_KeepsTheHoldAndItsMarker_ThenTheReleaseLiftsIt` |
| Criterion 5 (the release fails → held, nothing released) | `FrontDoorReturnTests.ReturnAsync_WhenTheReleaseWriteFails_…`, `…_AnOutputThatFailsItsChecks_HoldsAndReleasesNothing` (7 shapes), `ProcessAsync_DoorHolds_HoldsTheRunAtReturn_NotReturned_AndTheReDriveCompletes` |
| Criterion 6 (one message) | `…_RedeliveredWithTheMessageMarkerDown_PostsNothingAndWritesNothing`, `…_ThreadUnavailable_TakesTheMarkerBackAndHolds_ThenTheReDrivePostsOnce_…`, `…_PostWithAnUnknownOutcome_KeepsTheMarkerAndHolds_…`, `…_NoSingleApprovingAttorney_…`, `ProcessAsync_TheDoorsMarker_IsStoredOnTheRun_AndGivenToTheNextDelivery` |
| Criterion 7 (no content) | `FrontDoorReturnTests.ReturnAsync_LogsAndMessage_CarryIdsAndCodesOnly`; the release logs ids and codes only |
| The harness's provenance check needs the marker | the `NdaIntakeHarnessSeamTests` theory case `an-own-restricted-without-the-until-return-marker` |

Files:
- `tests/integration/data-mutation/ChildAccessPermission/ReturnReleaseTests.cs` (15 tests);
- `tests/integration/data-mutation/Intake/FrontDoorReturnTests.cs` (20 tests).

The door tests answer the door's four seams themselves: the SPE version, the BFF-identity provenance, the author lookup and the thread post. The post's own Outgoing / 503 behaviour belongs to `CommunicationService` and is tested there.

### Guards (ArchTests)

- **`AccessInheritanceUntilReturnMarkerGuardTests` (new).**
  - Rule: `OwnUntilReturn` is set to `true` only in the factory, read back only in `Parse` and kept only in `KeepingUntilReturnWith`, never in a `with`. The factory is called only by `NdaIntakeHarness.RestrictUntilReturn` (an entry with its reason).
  - Must-fire controls: a copy-constructor copy, `with { OwnUntilReturn = true }`, initializers with `true` or a variable, `|=`, a factory call elsewhere.
  - Must-not-fire controls: the factory, Parse's read-back, the keep, reads, pattern matches, comments, the declaration.
  - Signal checks fail the guard if the factory or the approved caller loses its one match.
- **`DocumentAccessPermissionWriterGuardTests`:** a new approved writer, `CoreAncestorResolver.BuildReturnReleaseUpdate`, with its reason; the 015 entry now names `OwnNarrowingUntilReturn`.

### Seeded proofs

Each weakening was applied, the tests run, and the file restored and compared byte for byte with `cmp`.

| Weakening | What fails |
|---|---|
| `RestrictUntilReturn` without `AccessPermission = Restricted` (the "no output visible before approval" guard) | (g): every output is visible before the Return |
| `DecideDocument` without the parented marker keep | the reconcile-then-release test and (d) reconciled-first: the hold becomes unliftable |
| The plan's marker gate widened to any own narrowing | (c) "an own Restricted a person set (no marker)": it is released |
| The door's ReturnRoles filter removed | (b), both role cases: the redline is released |

### Results

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | succeeded, 0 warnings, 0 errors |
| New tests | `ReturnReleaseTests` 15 / 15, `FrontDoorReturnTests` 20 / 20, `NdaIntakeHarnessSeamTests` 87 / 87 |
| Wide filter (Intake, ExternalAccess, CoreAncestor, ParentLineage, ChildAccessPermission, Reconcil, ProvisionalOwnNarrowing, InheritedAccessPermission, DocumentAccessPermission, ReturnRelease, DiGraph, Startup, JobProcessing) | 10971 run: 10967 pass, 4 skipped, 0 failed |
| ArchTests | 2959 / 2959 pass (2954 before + the 5 new marker-guard tests) |
| Publish (`-c Release`, zipped with `Compress-Archive` Optimal) | 41.82 MB (43,856,375 bytes), 186 files. 021a: 41.81 MB, 186 files. Delta about +0.01 MB, no new files |
| `dotnet list package --vulnerable --include-transitive` | no vulnerable packages |

Guard updates the first ArchTests run asked for:
- **ADR-010 ceiling 176 → 177:** `IIntakeDoorReturn -> FrontDoorReturn`, entry with its reason. It is the existing per-channel seam, now with its first implementation.
- **DEF-064 `InvoiceFamilyCoreLookupWriterGuardTests`:** `CoreAncestorResolver.ExecuteReturnReleaseAsync` added to the resolver's reviewed (a) entry. It writes only `sprk_document` access columns.
- **Task 146 census:** no change. My first draft declared a local `const string table = "sprk_document"`, and the census resolves string constants by name across the tree, so every `new Entity(table)` read as a document create. The constant was renamed (`releaseTable`).
- **030b G5:** no change. The harness's create keeps its guarded inline `DeterministicId(request.RunId, "document:" + output.Role)`. `NdaIntakeHarness.OutputDocumentIdFor` is the same derivation, and `NdaIntakeHarnessSeamTests.Nda01_…` asserts every created output id equals it.
- **The marker guard itself:** exempts a `bool OwnUntilReturn = false` parameter default (the `Stored` record's). A `= true` default still fires (control).

### Known limits; noticed, not changed

- A post whose outcome is unknown keeps the marker: at most one message, possibly none. The run is held, so an administrator sees it.
- The door's marker write runs inside the handler's heartbeat window. A collision with a heartbeat write is absorbed by `WriteRunAsync`'s concurrency retries (both are fenced on the claim).
- `ReturnDocumentRoles` comes from the harness's persisted outputs, so a ReturnRoles role the harness did not list is not released. The harness lists both.
