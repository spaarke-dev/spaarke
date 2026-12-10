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

## 021c-1 — run changes for several subjects

Scope: `notes/021c-design.md` §3 and the run side of §4, with the owner's change to §3 (`decisions.md`, last row, Q1): a subject the door fixed (ticked by the requester) is always reviewed, and one the classifier does not rate as the request type's document at or above the threshold is recorded as requester-asserted. Paths are under `src/server/api/Sprk.Bff.Api/`.

### What changed

| Change | File:line |
|---|---|
| `IntakeSubjectKeys.Scope(name, k)` / `Split(key)` / `OfSubject(...)`. k = 0 gives `name` and k ≥ 1 gives `name@k`. Only `@` plus a positive number with no leading zero is a subject; any other key is a subject-0 name as written | `Services/Intake/IntakeRunContracts.cs:115` |
| State: `SubjectDocumentIds` (door-fixed before Classify; after Classify, the run's subjects whether fixed or selected), `Classifications` (per document; a null value means no readable text), `AssertedSubjectIds`. `Classification` stays subject 0's, or the first content document's when there is no subject | `IntakeRunContracts.cs:256`, `:262`, `:269` |
| `IntakeRunCodes.TriageTooManySubjects = "intake.triage.too_many_subjects"` | `IntakeRunContracts.cs:80` |
| `IntakePipeline:MaxSubjectsPerRun` (default 3) and `EffectiveMaxSubjectsPerRun()`, which falls back to 3 below 1 | `Configuration/IntakePipelineOptions.cs:74` |
| `IntakeHarnessRequest.Subject` | `Services/Intake/Harnesses/IntakeHarnessContracts.cs:62` |
| `OperationOfStep` and `IsRepairStep` split the key first (`segment@1` → segment; `redline.repair@1` is a repair step; `redline@1` is not) | `Services/Intake/Engine/IntakeEngineContract.cs:38`, `:55` |
| Request type → its document type (`nda` → `nda`); 021c-4 moves this into the subject classifier's map | `Services/Intake/IntakeRunJobHandler.cs:68` |
| Store verifies the fixed subjects, or all content when none are fixed | `IntakeRunJobHandler.cs:255` |
| Classify runs per document through the one call site `ClassifyDocumentAsync` (`:898`, which 021c-4 swaps). Each document gets its own write, and the last document's result goes in the stage-completing write, so a run with N = 1 makes the same number of writes. A document with an entry is never classified again. Fixed subjects are kept and the asserted ones recorded; otherwise the request type's documents at or above the threshold are selected, in filing order | `IntakeRunJobHandler.cs:273` |
| Route once per run. A state stored before subjects existed routes exactly as before (`RouteOnClassificationAsync`, `:623`). No subject → triage with today's code from `ClassificationTriage` (`:601`), else `triage.no_harness`. More subjects than the cap → `intake.triage.too_many_subjects`. Otherwise the harness is resolved from the request type and ITS document type, never from what the classifier said | `IntakeRunJobHandler.cs:571` |
| Step-major harness loop: for each step, for each subject k. The key is `Scope(step, k)`; the call gets `Content = [subject k]`, `Subject = k` and subject k's completed steps with the suffix stripped. There is one Awaiting slot. A stage is complete only when every subject's keys are stored (`UnmarkedCompletedStages`, `:861`). A state stored before subjects existed runs one subject over all its content | `IntakeRunJobHandler.cs:366`, `:388` |
| Persist once per subject, merged by `MergeOutputs` (`:917`). Roles and kinds are `Scope(name, k)`. The output document, standard and return roles come from subject 0 first. Approval is required if any subject needs it. Refused edits are counted exactly and capped at 25 | `IntakeRunJobHandler.cs:473` |
| `HasValidSteps` refuses a step name containing `@`, so one subject's step cannot be another subject's key | `IntakeRunJobHandler.cs:956` |

N = 1: step keys, output role and kind keys, output ids, write order and write count are unchanged, and the whole existing suite passes untouched. The stored state JSON gains `subjectDocumentIds` and `classifications` on a new run. Old stored states, with those fields null, take the paths they took before.

### Tests (KEEP paths)

- `tests/integration/data-mutation/Intake/IntakeRunJobHandlerTests.cs`, section "Task 021c-1":
  - two fixed subjects: step-major order, per-subject content and completed view, keys `@1`, persist per subject merged, one approval trigger;
  - crash after each of five stored results (first document classified, `segment@1`, `edit-plan@1`, `redline`, Persist): the resume repeats no classification and no stored step;
  - a duplicate delivery while awaiting approval adds nothing;
  - engine steps: one wait slot, subject 1's completion refused while subject 0's step is awaited, attempts segment 1 / segment@1 2 / redline 2 / redline@1 3;
  - fixed subjects rated as another type or below the threshold are reviewed and listed as asserted;
  - unfixed: selection in filing order; no subject → triage with today's code; four candidates over the default cap of 3 → `intake.triage.too_many_subjects`.
- `tests/integration/seam/Intake/IntakeEngineStepModelTests.cs`: `Split`/`Scope` table (11 cases), `OperationOfStep` and `IsRepairStep` for `segment@1`, `redline@1`, `redline.repair@1`, `redline.repair@2` and `outputs@1`, attempts and `StepRunsDispatch` for subject keys.
- `IntakeRunTestBed.cs`: `SeedDocument`, `ClassifyAs` (per-document answer), `FixSubjects`. The harness double records per-call subject, content, completed view and attempt, and files `OutputFor(k)` per subject (subject 0 unchanged).

### Results

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Fail before: `IntakeRunJobHandler.cs` and `Engine/IntakeEngineContract.cs` copied back from HEAD, filter `IntakeRunJobHandlerTests\|IntakeEngineStepModelTests` | 15 failed, 51 passed (every new handler test, and the `segment@1`, `redline@1` and attempt cases). `redline.repair@1` already passed: the old prefix rule happens to give `redline` |
| After: the same filter | 66 / 66 pass |
| `Sprk.Bff.Api.Tests --filter "Intake\|Engine"` | 1459 passed, 4 skipped (live-model), 0 failed; it was 1429 before the 30 new cases |
| `dotnet test tests/Spaarke.ArchTests` | 2959 / 2959 pass, with no guard change |
| `dotnet format whitespace --verify-no-changes` on the five changed source files | clean |

Not done: no publish-size measurement (no package or file added), no deploy.

### Left for later pieces; known limits

- **021c-2:** the NDA harness ignores `Subject`, so its deterministic ids and upload paths would collide for subject 1. No door creates a run with more than one subject yet: the Front Door names one document and sets no subjects. 021c-2 also adds `RefusedEdit.Subject` (merged refused edits carry no subject today), the state-size test and the 030b G5 entry.
- **021c-3:** Return still releases only the unscoped roles (subject 0).
- **021c-4:** the threshold is `EffectiveTriageConfidenceThreshold`, not yet the registry row's `sprk_confidencethreshold`. Fixed subjects of a request type with no classifier are still sent to `agreement-classify`. The request-type map lives in the handler.
- **Persist** is not checkpointed per subject. A crash between two subjects' persists re-runs the earlier subject's persist on resume, as a crash inside Persist did before. That is safe because the harness persist is idempotent on deterministic ids.
- **Behaviour change, N = 1, no fixed subjects:** a single document classified confidently as ANOTHER type on an NDA request now goes to `triage.no_harness`. Before, it went to the Binding with that document type, so the result depended on the Binding's match conditions. This is the §4 selection rule.

## 021c-6 (client): picker component, review-path wizard steps, client functions

Commit `44eaa5e579`. Client only; it follows the §8 contract of `021c-design.md`, and nothing on the server was touched or run.

### What was built

- **`DocumentSubjectPicker`** (`@spaarke/ui-components`, main barrel only, not `pcf-safe`): `components/DocumentSubjectPicker/`. Generic over the request type. Props: `rows` `{documentId, fileName, status, typeLabel, confidence, matchesRequestType, suggested, source, message?}`, `selectedIds`, `onSelectionChange`, `reasons`, `onReasonChange`, `requestTypeLabel` (running text, e.g. "non-disclosure agreement"), `maxSelected` (3), `onRetry?`, `disabled?`. A Fluent v9 `Table` with `useTableSelection`; `DataGridExternalHost` was not used (it is for Dataverse-backed rows).
  - A pending row shows a spinner and has no tick; unreadable and unavailable rows show "Couldn't classify" and can be ticked; a `failed` row (never reached the server) shows the reason and a Retry.
  - A ticked row with `source` = classifier and `matchesRequestType` = false shows "Not recognised as a {type} — it will still be reviewed" and an optional "Why is this a {type}?" box (1000 chars). A 4th tick is refused with a message and the selection is unchanged.
  - The selection is controlled. Pre-ticking is the host's job when each classification settles: `applySuggestedSelection` is exported for that (a picker that pre-ticked on mount would undo the requester's choice on Back).
- **`intake-client.ts`**: `uploadRequestDocument` (the existing `POST .../servicerequests/{id}/documents`, returns `sprk_documentid`), `classifyDocument`, `submitForReview`, `isIntakeDoorOff`, `reviewErrorMessage`. Ids are checked as GUIDs before a path is built. `submitForReview` refuses 0, more than 3 or duplicate ids locally, and sends only non-empty reasons of ticked ids.
- **`NdaAssessmentWizard`**: choosing Review adds the steps "Documents" and "Choose what Legal reviews" through the shell's dynamic-step handle (and drops them for Issue). `useNdaReviewFlow` (in the wizard, so Back loses nothing) creates the request once on first entry to the second step, uploads each file once (one after another), and classifies at most 3 at a time. `canAdvance` needs the request, every row settled, and 1–3 ticks. Finish calls `submitForReview`; a 409 `EXT_INTAKE_DOOR_OFF` shows the success screen ("attached to the request, and Legal will pick it up"). The "add the draft under Documents" text is removed from the banner and the success screen. The issue path is byte-for-byte the old behaviour.

### Results

| Check | Result |
|---|---|
| ui-components jest, `DocumentSubjectPicker` | 18 / 18 pass |
| ui-components jest, `src/__tests__` + `FileUpload` + picker | 810 tests pass; 1 suite (`recordHeader.integration`) cannot load: `@spaarke/auth` is not resolvable here (pre-existing, same cause as the 9 `tsc` errors in untouched files) |
| ui-components `eslint` on the picker | clean. `tsc`: no error in the picker (the 9 existing errors are `@spaarke/auth` / `err` unknown in other files) |
| external-spa `vitest run` | 2260 / 2261 pass. The one failure, `teams-home-auth.test.ts` "a theme failure is not a bootstrap failure", fails in isolation too and mocks `App`, so it does not import this change (pre-existing, not fixed) |
| new: `tests/NdaReviewPath.test.tsx` | 26 / 26 (steps, create once, upload once, classify ≤ 3 at a time, Back keeps state, added file only, reason sent, empty reason not sent, 4th tick, unclassifiable, door-off, submit refusal then retry, create failure + Try again, upload failure + Retry, answers-edited warning, client calls) |
| changed: `tests/IntakeWizards.test.tsx` | the NDA tests that finished on the review path now run the issue path; the review-path banner and "Next, not Submit" tests were rewritten |
| external-spa `eslint src tests`, `tsc --noEmit`, `npm run build` | all pass |

### Depends on the server routes (021c-4 and 021c-5, still being built)

- `POST /api/v1/external/servicerequests/{id}/documents/{documentId}/classification` and `POST .../submit`, with the §8 bodies. The tests mock `bffApiCall`; nothing here has run against the real routes.
- The upload route must keep answering 201 with the document row (`sprk_documentid`). The client reads that id.
- The door-off 409 is read from `errorCode` or `reasonCode` of the ProblemDetails; if the server names the field differently, `isIntakeDoorOff` needs the new name.
- A classify call that fails for any reason (including a door-off 409) shows "Couldn't classify" and the row can still be ticked; the server classifies it again at Submit.
- Until 021c-5 deletes the upload trigger, an upload to a Front Door NDA request still starts a run on the first document, before Submit.

### Known limits and out-of-scope findings

- **The request is created when the second review step opens, with the answers as they were then.** There is no update route, so an edit made after Back does not reach the request. The picker step shows a warning when the answers differ from what was sent. Decision for the owner if that is not enough: a server update route, or lock the earlier steps once the request exists.
- An abandoned wizard after that step leaves a request with uploaded files and no run (Q3 accepted this).
- A file that was uploaded cannot be removed in the wizard (the external plane has no delete for a document); it can only be left unticked.
- Invention, Trademark and Policy wizards are untouched: they do not use the picker (design Q4 is a later change).

## 021c-2 — NDA harness scoped per subject

Scope: `notes/021c-design.md` §3 ("NDA harness", "Persist", "State size"). Paths are under `src/server/api/Sprk.Bff.Api/`.

### What changed

| Change | File:line |
|---|---|
| `OutputDocumentIdFor(runId, role, subject = 0)` = `DeterministicId(runId, Scope("document:" + role, subject))`; the harness files every output through it (one derivation shared with the Front Door Return check) | `Services/Intake/Harnesses/Nda/NdaIntakeHarness.cs:1430`, `:1344`, `:1107` |
| `sprk_analysis` and clause-table ids keyed `Scope("analysis", k)` / `Scope("clause-table", k)` at create and in the foreign-row pre-check | `NdaIntakeHarness.cs:1455`, `:1471`, `:1114`, `:1122` |
| SPE upload name `UploadName(runId, role, subject = 0)` = `{run:N}_{Scope(role, k)}.docx`, used at upload and in the provenance check | `NdaIntakeHarness.cs:1547`, `:1362`, `:1727` |
| Plan blobs staged as `Scope("edit-plan"/"repair-plan", k)`; the four plan readers take the subject and check the scoped name, so subject k never reads subject j's plan | `NdaIntakeHarness.cs:487`, `:741`, `:895`, `:930`, `:1094`, `:1584` |
| `IntakeRefusedEdit.Subject` (`int?`, default null = subject 0; omitted from the stored JSON when null) | `Services/Intake/Harnesses/IntakeHarnessContracts.cs:191` |
| `MergeOutputs`: one subject keeps the harness's edits as they are (stored state unchanged); more than one sets `Subject` on every edit (0 included). Count exact, list capped at 25 in subject order (021c-1) | `Services/Intake/IntakeRunJobHandler.cs:941` |
| 030b G5 guard: the harness's id source is `OutputDocumentIdFor(request.RunId, output.Role, request.Subject)`, and `OutputDocumentIdFor`'s body must be the scoped derivation; reason and maintenance procedure in the guard's doc comment; controls added for the unscoped derivation and a subject taken from a body | `tests/Spaarke.ArchTests/OfficeDocumentSaveGuardTests.cs:507-527`, `:681` |

Subject 0: every id, upload path and plan blob name is the value of a run with one subject (literal test below). Return (`FrontDoorReturn.cs:232`) still calls `OutputDocumentIdFor(runId, role)`, i.e. subject 0 only (021c-3).

### Tests (KEEP paths)

- `tests/integration/seam/Intake/NdaIntakeHarnessSubjectTests.cs` (new):
  - subject 0 ids (three outputs, analysis, clause table) equal literals computed with the pre-change formula; subject 0 upload names and plan blob equal today's;
  - subjects 0–2: 15 record ids and 9 upload names all distinct; subject 1's plan blob is refused by subject 0's and subject 2's readers;
  - two fixed subjects through the real orchestrator and harness (`NdaBed`): 6 outputs at their (role, subject) ids and paths, 2 analyses (each of its own draft), 2 clause tables, scoped plan blobs; a redelivery creates and uploads nothing;
  - state size: a real three-subject run (plus three listed-only documents, an SPE-length drive id), then 25 refused edits with subjects, approval with nine versions, five markers and two failed status emails.
- `tests/integration/data-mutation/Intake/IntakeRunJobHandlerTests.cs`, section "Task 021c-2": refused edits of two subjects carry `Subject` and the exact count; 20 + 20 → count 40, first 25 stored in subject order; one subject stores no `subject` property; a state stored before this change reads every edit as subject 0 and writes it back unchanged; four fixed subjects → `intake.triage.too_many_subjects`, no harness call.
- `IntakeRunTestBed.cs`: `RecordingHarness.RefusedEditsOf` (per-subject edits). `NdaIntakeHarnessSeamTests.cs`: `NdaBed.CompleteSegmentAsync(runId, attempt)`.

### Results

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Fail before (harness): `IntakeSubjectKeys.Scope` made a no-op in the harness | 3 of 5 new seam tests fail (distinct ids; the two- and three-subject runs fail at delivery: subject 1 finds subject 0's records); the two subject-0 literal tests pass, as they must |
| Fail before (merge): `IntakeRunJobHandler.cs` from HEAD | the two refused-edit `Subject` tests fail; the one-subject, old-state and four-subject tests pass (unchanged behaviour; the old-state test reads the new `Subject` member, so it cannot run against the pre-change contract) |
| Fail before (guard): `NdaIntakeHarness.cs` from HEAD | G5 "only the Office save gives a create its id" fails |
| State size, three subjects | 9 055 characters of 10 000 (about 9% headroom) |
| `Sprk.Bff.Api.Tests --filter "Intake\|Engine"` | 1469 passed, 4 skipped (live-model), 0 failed; 1459 before the 10 new cases |
| `dotnet test tests/Spaarke.ArchTests` | 2959 / 2959 pass (G5 updated in place; its controls grew from 3 to 7 assertions) |
| `dotnet format whitespace --verify-no-changes` on the changed files | clean |

Not done: no publish-size measurement (no package or file added to the BFF), no deploy.

### Found, not fixed (outside 021c-2)

- **The engine reads one source per run.** `IntakeEngineDispatchId.Source` is `{runId}/in/source.docx` (`Services/Intake/Engine/IntakeEngineContract.cs:183`), staged create-if-absent by the dispatcher (`Services/Intake/Engine/IntakeEngineDispatcher.cs:123`), and the request payload carries only operation, run and attempt. With two subjects, subject 1's segment and redline run on subject 0's draft. The harness passes subject k's draft (`OpenSource`), but it is never read because the blob exists. Fixing it needs the engine contract (a per-subject or per-dispatch source name) and engine Python, so a door must not create a run with more than one subject until it is fixed. The two-subject seam test cannot see this: the bed plays the engine from fixtures.
- The stored refused-edit list is the first 25 in subject order, so when subject 0 alone has 25 or more, later subjects' edits are counted but none is listed.

### Left for 021c-3

Return over N subjects (`FrontDoorReturn.cs:223-232`: split keys, `OutputDocumentIdFor(runId, role, k)`); `IntakeRefusedEditsView` passing `Subject`; the FoundStep "Document k+1" label (only when `Subject` is present).

## 021c-2b — the engine reads each subject's own draft

Fixes the first "Found, not fixed" item of 021c-2 (the engine read `{runId}/in/source.docx` for every subject). Paths are under `src/server/api/Sprk.Bff.Api/` unless noted.

### What changed

| Change | File:line |
|---|---|
| `IntakeEngineDispatchId` gains `int Subject = 0` (the 3-argument construction still works). `Source` = `{runId}/in/source.docx` for subject 0 and `{runId}/in/source@{k}.docx` for k ≥ 1, through `IntakeSubjectKeys.Scope`. `IsValid` also needs 0 ≤ `Subject` ≤ `MaxSubject` (2, the engine's bound). `Key`, `TimeoutKey`, `ContinuationMarker`, `Plan`, `DispatchMarker`, `OutPrefix` are unchanged | `Services/Intake/Engine/IntakeEngineContract.cs:173`, `:187`, `:200` |
| `IntakeEngineRequestPayload` gains `int? Subject`, omitted from the JSON when null; `For(id)` sets it only when the subject is 1 or more, so a subject-0 message is byte-identical to today's | `IntakeEngineContract.cs:259`, `:266` |
| `IntakeEngineDispatchRequest.Subject`; the dispatcher builds the id with it, stages `id.Source`, and sends the payload from `For(id)` | `Services/Intake/Engine/IntakeEngineDispatcher.cs:34`, `:94`, `:168` |
| The NDA harness passes `request.Subject` in all three dispatches (segment, redline, and the refused-edit rewrite `redline.repair`). `OpenSource` already opened subject k's document: its target is read from the first item of the subject's own `Content` | `Services/Intake/Harnesses/Nda/NdaIntakeHarness.cs:402`, `:634`, `:886` |
| Engine job envelope: optional integer payload `subject` (0 to `MAX_SUBJECTS` - 1 = 2); a bool, a non-int or a missing-type value is `wrong_type:payload.subject`, a value out of range is `bad_subject`; `StagingPaths.source` and `EngineRequest.subject` carry it; docstring layout updated | `src/server/services/Sprk.Intake.EngineJob/entrypoint/envelope.py` |

**Completion contract: unchanged.** A completion names its dispatch by operation, run and attempt, and the BFF derives the output prefix from those. The subject is never needed to read a completion, so `IntakeEngineCompletion`, `TryParseKey`, the completion payload and `completion_body` are untouched. `Subject` is deliberately not part of `Key`.

**Why the other names stay unscoped (verified, not assumed).** The orchestrator numbers dispatch attempts run-wide, so each subject's segment and redline run under attempts of their own (segment 1 / segment@1 2 / redline 2 / redline@1 3, from 021c-1). `Key`, `OutPrefix`, `Plan` and the marker therefore differ between subjects already. The two-subject NDA seam test asserts every key and output prefix of a two-subject run is distinct.

**Wire format.** One-subject runs send exactly `{"operation":..,"runId":..,"dispatchAttempt":..}`, so an engine image built before this change still accepts every subject-0 message. A message with `subject` is refused by that old image as `payload_unknown_field`.

### Tests (KEEP paths, synthetic data only)

- `tests/integration/seam/Intake/IntakeEngineDispatchSeamTests.cs` (3 new): subject 0 names, keys, paths and the exact payload JSON as literals; subjects 1 and 2 stage `source@1.docx` / `source@2.docx` from their own `OpenSource`, each read once, and send `"subject":k`; two subjects never share a staged blob, a subject of 3 or -1 is invalid and a dispatch with it throws before anything is staged.
- `tests/integration/seam/Intake/NdaIntakeHarnessSubjectTests.cs` (1 new): a two-subject NDA run through the real orchestrator, harness and dispatcher stages two different sources (subject 1's bytes are its own draft's), each subject's segment and redline dispatch carry its own subject, and all four keys and output prefixes differ. `NdaBed.DraftBytesOf` lets a document have its own bytes.
- `src/server/services/Sprk.Intake.EngineJob/tests/test_envelope_and_marker.py` (4 new, plus `test_paths_are_derived_from_ids_only` extended; 44 run, 34 pass, the 10 failures are the pre-existing ones below): no subject gives `source.docx`; subject 0, 1, 2 give `source.docx`, `source@1.docx`, `source@2.docx` with every other path unchanged; -1, 3, 1000, `"1"`, `true`, `false`, `1.0` and `null` are rejected; the job downloads subject 1's own blob and never falls back to subject 0's; `StagingPaths` literals.

### Deploy note (binding)

**The dev engine image must be rebuilt and redeployed before any multi-subject run reaches dev.** Until then an old image refuses a subject-1 message (`payload_unknown_field`, dead-lettered `InvalidFormat`), and the run waits for its hard timeout. One-subject runs stay compatible with the current image. No door creates a multi-subject run yet, so nothing breaks today. No deploy was done here.

### Noticed, not changed

- The BFF's `IntakePipeline:MaxSubjectsPerRun` is configurable. A value above 3 passes the triage cap check, but a dispatch of subject 3 or more now throws `ArgumentException` in the dispatcher (the engine accepts 0..2), so the run would fail at that step. The cap and the engine's `MAX_SUBJECTS` must be raised together.
- The engine-job suite has 10 failures and errors that exist without this change (9 failures in `test_message_flow` and an error in `test_golden_parity`'s `setUpClass`: the engine child processes run `python -I` and cannot import `lxml` on this machine). `python -I -m unittest` cannot import `azure` here either (user site-packages), so the suite was run as `python -m unittest discover -s tests -t .` from the service folder; there is no pytest on this machine.

### Results

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Fail before (BFF): `Source` made unscoped and the harness's three `Subject = request.Subject` lines removed, filter `IntakeEngineDispatchSeamTests\|NdaIntakeHarnessSubjectTests`; both files then restored and compared with `cmp` | 3 failed, 83 passed: `Dispatch_ASubjectOfOneOrMore_…`, `Dispatch_TwoSubjects_NeverShareAStagedSourceBlob`, `ProcessAsync_TwoFixedSubjects_StagesTwoDifferentSources_…`. The subject-0 literal test passes in both states, as it must. (The new tests do not compile against the pre-change contract: there is no `Subject`.) |
| After: the same filter | 86 / 86 pass |
| Fail before (Python): `envelope.py` from HEAD, `python -m unittest tests.test_envelope_and_marker` | 14 failures and errors (every new case); 16 / 16 pass after |
| Engine-job suite, `python -m unittest discover -s tests -t .` | 44 run, 34 pass; the same 10 failures as before the change (9 `test_message_flow` failures and the `test_golden_parity` `setUpClass` error), identical names before and after |
| `Sprk.Bff.Api.Tests --filter "Intake\|Engine"` | 1473 passed, 4 skipped (live-model), 0 failed; 1469 before the 4 new cases |
| `dotnet test tests/Spaarke.ArchTests` | 2959 / 2959 pass, no guard change |

## 021c-4 — classify one uploaded document for the subject picker

Scope: `notes/021c-design.md` §1, §3 "Classify", §4 and §8 (binding; the `EXT_INTAKE_NO_CLASSIFIER` 409 is dropped). Paths are under `src/server/api/Sprk.Bff.Api/` unless noted. Reviewed by uac-r2 (an external-plane AI route).

### What changed

| Change | File:line |
|---|---|
| `IntakeSubjectClassifier` (new, concrete): the ONE classifier of a request's document, used by the classify route and by the run's Classify stage. Request-type map (`nda` → sub-domain `nda`, moved from the run handler); threshold = the registry row's `sprk_confidencethreshold` (within the global bounds), else `EffectiveTriageConfidenceThreshold`; label = the registry row's name. A request type with no classifier answers from the upload profile (`source` = `profile`) and never calls the agreement classifier | `Services/Intake/IntakeSubjectClassifier.cs:36`, `:60`, `:101`, `:112`, `:181` |
| Classification cache: `ITenantCache` (the central key builder); tenant = the stamp tenant; id = document id + eTag hash + classifier key + registry hash; version 1; TTL 24 h. Only a classified verdict (is-agreement, sub-domain, confidence) is stored; unreadable and failed answers never are. A cache read or write that fails, no eTag, or a registry that cannot be read means no cache (logged with ids and the exception type), never an error | `IntakeSubjectClassifier.cs:51`, `:214` |
| Registry read through the AI facade (ADR-013): `IAgreementAi.GetAgreementTypesAsync` → `AgreementTypeInfo`. The Null peer throws `FeatureDisabledException` like every other method | `Services/Ai/PublicContracts/IAgreementAi.cs:38`, `AgreementAi.cs:122`, `NullAgreementAi.cs:37`, `AgreementAiContracts.cs:47` |
| Content reader: `ReadVersionTagAsync` (the file's SPE eTag, the cache key's version) and `ReadProfileTypeLabelAsync` (the `sprk_documenttype` label, the profile answer) | `Services/Intake/IntakeContentTextReader.cs:138`, `:154` |
| `IntakeRunStore.IsRequesterContentAsync(requestId, documentId, requesterContactId)`: true only for an active document filed on the request and created by that contact (`sprk_createdbycontact`); a missing state fails closed | `Services/Intake/IntakeRunStore.cs:452` |
| The run's Classify stage calls the classifier: `ClassifyDocumentAsync` → `IntakeSubjectClassifier.ClassifyAsync`; the selection and route thresholds → `ThresholdAsync` (per row). A no-subject run of a type with no classifier → `intake.triage.no_harness` with no AI call. The handler no longer holds `IAgreementAi` or the content reader | `Services/Intake/IntakeRunJobHandler.cs:77`, `:274`, `:298`, `:564-577`, `:891` |
| The classify route (gates below), in its own file like the run-status route | `Api/ExternalAccess/ExternalIntakeClassificationEndpoints.cs:50`; mapped at `ExternalAccessEndpoints.cs:147` |
| Response DTO (design §8; every field written, nulls included) | `Api/ExternalAccess/Dtos/ExternalIntakeDtos.cs:40` |
| Error codes `EXT_INTAKE_DOOR_OFF`, `EXT_INTAKE_ALREADY_SUBMITTED`, `EXT_INTAKE_SETTINGS_UNREADABLE` (kept with the intake codes for 021c-5's submit route) | `Api/ExternalAccess/ExternalIntakeEndpoints.cs:101`, `:104`, `:110` |
| `RightsForDocumentParentAsync`: `private` → `internal`, nothing else | `Api/ExternalAccess/ExternalProjectDataEndpoints.cs:1518` |
| DI: `AddScoped<IntakeSubjectClassifier>()`, unconditional (its dependencies are) | `Infrastructure/DI/JobProcessingModule.cs:75` |

### The route's gates, in order

`POST /api/v1/external/servicerequests/{id}/documents/{documentId}/classification`, no body.

| # | Gate | Refusal | File:line |
|---|---|---|---|
| 1 | Group: `ExternalCollaboration` policy, `CallerPrincipalAuthorizationFilter`, workforce ceiling filter (inherited, unchanged) | 401 / 403 | `ExternalAccessEndpoints.cs:147` |
| 2 | Workforce ceiling `UploadServiceRequestDocument` (the upload route's own) | 403 | `ExternalIntakeClassificationEndpoints.cs:54` |
| 3 | Rate limit `ai-batch` | 429 | `ExternalIntakeClassificationEndpoints.cs:55` |
| 4 | Record gate `RightsForDocumentParentAsync` (service request); Create required. Its read fault is its own 503 | uniform 404 | `ExternalIntakeClassificationEndpoints.cs:97`, `:105` |
| 5 | Intake settings, read inside a try (this route only) | 503 `EXT_INTAKE_SETTINGS_UNREADABLE` | `ExternalIntakeClassificationEndpoints.cs:116` |
| 6 | Front Door door (`IntakePipeline:Doors:FrontDoor`) | 409 `EXT_INTAKE_DOOR_OFF` | `ExternalIntakeClassificationEndpoints.cs:127` |
| 7 | Document gate `IsRequesterContentAsync` (another requester's file, a run output, an inactive file, a file of another request, an unknown id) | uniform 404, the same body as gate 4 | `ExternalIntakeClassificationEndpoints.cs:137` |
| 8 | The request has a current run | 409 `EXT_INTAKE_ALREADY_SUBMITTED` | `ExternalIntakeClassificationEndpoints.cs:164` |
| 9 | 60 s budget (`TimeProvider`): out of budget, AI off or any classifier fault → 200 `unavailable`; no text → 200 `unreadable` | — | `ExternalIntakeClassificationEndpoints.cs:172`, `:192` |

A Dataverse fault at gates 7–8 is 503 `EXT_INTAKE_DATAVERSE_UNAVAILABLE`. The error-code field is `errorCode` (ADR-019). The response never carries reasoning or document text; logs carry ids, statuses and exception type names only.

**Deliberate difference from the upload route (per the brief):** a caller without Create gets the uniform 404, not the upload route's 403 `sdap.access.deny.insufficient_rights`, so the route never tells whether a request exists.

### Component justification (§11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `IntakeSubjectClassifier` | `IAgreementAi.ClassifyAsync`, `IntakeContentTextReader`, the run's `ClassifyDocumentAsync` | Wraps both; the run's call site now calls it instead of keeping a second copy | The picker and the run would classify through two paths that can disagree |
| `IAgreementAi.GetAgreementTypesAsync` + `AgreementTypeInfo` | `IAgreementTypeRegistryReader` (AI-internal, gated) | The facade exposes the rows it already reads for classify (ADR-013: CRUD code may not take the AI-internal reader) | No per-row threshold or label, and no registry hash for the cache key |
| `ReadVersionTagAsync`, `ReadProfileTypeLabelAsync` | `IntakeContentTextReader.LocateSourceAsync`, `ISpeFileOperations.GetFileMetadataUncachedAsync` | Two methods on the existing reader, over the same source lookup | No cache key that changes with the file; no answer for a type with no classifier (owner Q4) |
| `IntakeRunStore.IsRequesterContentAsync` | `IsRequestContentAsync` (filed on the request, active) | The same read plus the creator column | The route would classify another requester's file or a run output |
| Classify route, DTO, three error codes | The upload route's gates; `ExternalIntakeRunStatusEndpoints` (file pattern) | Calls the existing gates; no new filter | The requester cannot see which uploaded file is the NDA before submitting (design §8) |

### Tests (KEEP paths, synthetic data only)

- `tests/integration/contract/Api/ExternalAccess/ExternalIntakeClassificationEndpointsContractTests.cs` (new, 23 cases). A minimal in-process host with the REAL group filters over a stub principal resolver (the shared factory's callers share one id, and `ai-batch` is per caller):
  - §8 shape: an NDA match (suggested), another agreement type, an NDA under its row threshold, unreadable (not cached), past the 60 s budget (`FakeTimeProvider`), AI off, a type with no classifier (profile; the AI mock is never called and no text is read);
  - cache: the same document and eTag → one AI call; an eTag change → a second call; a throwing cache → still 200;
  - gates: no token 401; no principal 403; a workforce role without document Create 403; a non-requester 404 (uniform body); five document cases 404 with a body identical to the record gate's; door off 409; current run 409; unreadable settings 503 while the run-status route on the same host still answers 200; route metadata (ceiling set, `ai-batch`).
- `tests/integration/data-mutation/Intake/IntakeRunSubjectClassifierTests.cs` (new, 4): the per-row threshold above and below the global one; a ticked document of a type with no classifier never reaches the agreement classifier (null classification, `no_harness`); a document the picker classified is not classified again by the run.
- `tests/integration/seam/Intake/AgreementAiEditPlanSeamTests.cs` (2 new): `GetAgreementTypesAsync` maps every row; a registry fault is `CompletionFailed`. `tests/unit/domain/Ai/PublicContracts/AgreementAiContractTests.cs`: the Null peer case.
- Updated: `IntakeRunTestBed.CreateClassifier()` (plus `Cache`, `Configuration`); the two seam beds that build the handler; three assertions in `IntakeTriageStepTests.cs` that counted an agreement-classifier call for a Policy Question. That count is now 0 by design; the two redelivery tests moved to an NDA "not an agreement" triage, so their "never called again" count keeps its meaning.

### Results

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Fail before (route): the route mapped at another path (the route as it was before: absent) | 23 / 23 contract cases fail |
| Fail before (gates and run): the Create, door, document and current-run checks disabled; the classifier given the old run behaviour (every type classified as NDA, the global threshold only) and no cache; then both files restored and compared with `cmp` | 15 of 27 fail: every gate case, every per-row threshold case (route and run), both no-classifier cases, both cache-hit cases. The 12 that pass are the shape, timeout, AI-off, cache-fault, token, principal and ceiling cases (not touched by these mutations), and the eTag-change case (a must-not-fire control: two calls with or without a cache) |
| After: `ExternalIntakeClassificationEndpointsContractTests\|IntakeRunSubjectClassifierTests` | 27 / 27 pass |
| `Sprk.Bff.Api.Tests --filter "Intake\|Engine"` | 1502 passed, 4 skipped (live-model), 0 failed; 1473 before (the 29 new cases) |
| ExternalAccess contract tests | filter `ExternalAccess\|AccessControl` (the new contract file included): 11 991 / 11 991 pass |
| `dotnet test tests/Spaarke.ArchTests` | 2959 / 2959 pass after the ledger updates: `RouteAuthorizationGuardTests.Ledger.cs` (GovernedFiles entry, HandlerDecision over the upload route's record gate, endpoint-file count 160 -> 161) and `AuthenticationSchemeCensusTests.cs` (the pinned ExternalCollaboration route list). No ADR-010 change: the concrete-registration ceiling did not trip |
| `dotnet format whitespace --verify-no-changes` on the changed files | clean |

Not done: no publish-size measurement (no package added; two source files), no deploy, no live Azure, Dataverse or Redis.

### Left for 021c-5

- **The upload trigger still starts the run on the first upload** (021a). Once that run is current, this route answers 409 `EXT_INTAKE_ALREADY_SUBMITTED` for every later file, so the picker only works once 021c-5 removes the trigger.
- **"Already submitted" means a current run.** A run that exists but has not started yet (between submit and the job's first stage) is not current, so the route still classifies during that window. 021c-5's submit route should make its run current when it creates it, or this check should also look for any run of the request.
- The submit route itself, the asserted-reason sink (design §8), and 021a review findings 1, 2, 4 and 5. The create route still reads `IntakePipelineOptions.CurrentValue` outside a try (`ExternalIntakeEndpoints.cs:315`, 021a finding 4), so a bad setting still fails that route; this route reads it inside a try.

### Found, not changed (needs a decision)

- **A requester with a systemuser cannot classify their own uploads.** The external upload stamps exactly one creator column: `sprk_createdbyperson` when the caller principal has a systemuser, `sprk_createdbycontact` only when it does not (`Infrastructure/ExternalAccess/ExternalDataService.cs:1197`, `:1226`). The document gate as specified checks `sprk_createdbycontact` only, so a requester whose principal carries a systemuser gets 404 for a file they uploaded. Not changed here because the gate is specified exactly; the fix would also accept `sprk_createdbyperson` = the caller's systemuser when the principal has one. For uac-r2 to rule on.

## 021c-3 — return every subject's outputs, refused edits per document

Design 021c §3 ("Approval", "Return") and the release shape in `021b-release-shape-uac-r2.md`, which stays binding for N subjects. With one subject every key, id, stored value and wire shape is what it was.

### What changed

- **Return over N subjects** (`Services/Intake/FrontDoorReturn.cs:217` `SelectOutputsAsync`, new `ReturnSlots` at `:281`; remarks `:27`). The slots are (subject, role) for subject 0 plus every subject a stored output key names (`IntakeSubjectKeys.Split`), times the run's return roles. Each slot is checked as before: the role is in `NdaIntakeHarness.ReturnRoles` (never the internal redline), the stored key `Scope(role, k)` holds exactly `OutputDocumentIdFor(runId, role, k)`, the output is approved at its current version and has the harness's provenance. All 2N ids go to the existing release plan and its one all-or-nothing write, then the one message. Any failed check, a held plan or a failed write holds the run and writes nothing, as for one subject; a re-run counts released rows as done.
  - Stricter than "iterate the keys and keep the return roles": a subject that has any stored output but is missing a returned role's key (or has it at another id) holds the run (`output_id_mismatch`) instead of being skipped, so a partial set is never returned. The mismatch is logged with the subject number and role (codes only).
- **Refused-edit identity across subjects** (`Services/Intake/IntakeRefusedEditsView.cs:49`, `ShapeSubject` `:66`). Each subject numbers its edits from 0, so the view now orders and de-duplicates by (subject or 0, index); before, the same index in two subjects collapsed into one row. The subject is carried into `DecisionPlanRefusedEdit` (`Services/Signals/IWorkItemClaimHandler.cs:93-99`, new optional `int? Subject`, omitted from JSON when null like `TopicId`), only when the run stored one. A negative stored subject (never written) is dropped.
- **Fair cap** (`Services/Intake/IntakeRunJobHandler.cs:904` `MergeOutputs`, new private `FairShare` `:946`). The 25 stored slots are dealt round robin to the subjects that still have an edit, each subject keeping its own order, stored in subject order; the count stays exact. One subject: its first 25, as before. Before, subject 0 could take all 25.
- **Client** (`DecisionWizard/decisionWizardTypes.ts:149` `subject?: number | null`; `steps/FoundStep.tsx:222-223`): a refused edit with a subject reads "Document {subject+1}: topic - reason"; without one the row renders exactly as before.

### Component justification (§11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `FrontDoorReturn.ReturnSlots` (private) | The per-role loop in `SelectOutputsAsync` | Extends that loop to (subject, role); no new type or seam | Subjects 1..N-1 are never returned: the requester gets one document's outputs and a message claiming the review is on the request |
| `DecisionPlanRefusedEdit.Subject` (optional, omitted when null) | `DecisionPlanRefusedEdit` | One optional member on the existing record | Two subjects' edits with the same index collapse into one row, and the attorney cannot tell which document an edit is in |
| `IntakeRunJobHandler.FairShare` (private) | The `Take(25)` in `MergeOutputs` | Replaces that one expression | Subject 0 can fill every stored slot, so the approval list shows nothing for the other documents |
| `DecisionRefusedEdit.subject` (client, optional) | `DecisionRefusedEdit` | One optional field on the existing type | The wizard cannot label the document of an edit |

### Return message author (owner decision: the shared legal mailbox) — escalated, not built

Investigated read-only. The record-thread post (`CommunicationService.PostToRecordThreadAsync`) is authored only by a person record: a systemuser (creator, sender lookup, Outgoing / Send) or a contact (Incoming / Delivered); a principal with neither is refused before any write. The communication account model (`sprk_communicationaccount`, `CommunicationAccount.cs`) holds an address, type and send flags, with no link to a systemuser, queue or contact. The shared-mailbox send mode exists only for Graph email sends, where the sender is just the mailbox address; no thread post is authored by a mailbox. The status notifier picks "the" mailbox as the default approved sender; there is no per-request legal mailbox. So posting as the shared mailbox needs a new author model, a new column or a guess, which is this task's escalation trigger. The author is unchanged (the approving attorney). Options for the owner:

1. **App author, mailbox as the From address:** the post authored by the BFF application user with `From` set to the default approved sender's address. Needs a reviewed change to the thread post's author rule (today: a person only) and a check that the requester's notification feed shows it.
2. **A systemuser for the mailbox:** add a systemuser link to the communication account and author the post as that user. Needs a new Dataverse column and a licensed or application user per mailbox.
3. **Keep the attorney as author** and send the mailbox's email separately (the status email already goes from the shared mailbox on Returned when the requester opted in).

### Tests (KEEP paths, synthetic data only)

- `tests/integration/data-mutation/Intake/FrontDoorReturnTests.cs` (9 new cases; the existing 20 unchanged, the transaction double now rolls back a failed update like Dataverse and records each transaction's rows):
  - N = 2 releases exactly the four external and clean outputs in ONE transaction, never either redline, then one message;
  - a subject-1 output missing, at subject 0's id, at another document, not approved, or at a changed version: held with the code, no transaction, nothing released for either subject;
  - uac-r2 (e) at N = 2: a subject-1 output that cannot be decided holds the plan;
  - uac-r2 (f) at N = 2: the last update refused inside the transaction rolls back the three before it; the re-drive releases all four; a re-run sends no transaction;
  - uac-r2 (g) at N = 2: before the Return the listing shows only the upload; after it, exactly both subjects' external and clean.
- `tests/integration/data-mutation/Intake/IntakeRunJobHandlerTests.cs`: the 021c-2 test that pinned subject-order filling (20 + 5) now pins the fair split (13 + 12, each subject's first edits); new: 3 subjects with 20 each store 25 split 9/8/8 with count 60.
- `tests/unit/domain/Intake/IntakeRefusedEditsViewTests.cs` (1 new): the same index in two subjects shows twice, by subject then index, each naming its subject; the JSON member `subject` appears only then. Placed in the view's existing domain test file (pure logic, KEEP path `unit/domain`).
- `DecisionWizard/__tests__/DecisionWizard.refusedEdits.test.tsx` (3 new): "Document 1/2" labels with the same index in two documents; no subject member and a null subject render exactly as one document (must-not-fire controls).

### Results

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Fail before (server): `FrontDoorReturn.cs` and `IntakeRunJobHandler.cs` set back to the committed file, the view's ordering and de-duplication set back to the index alone; then all three restored and compared with `cmp` | 12 of 12 new or changed server cases fail (9 Return, 2 cap, 1 view) |
| Fail before (client): `FoundStep.tsx` set back to the committed file | the "Document 1/2" case fails; the 2 no-subject cases pass (must-not-fire controls). A mutation that always labels (`Document {(subject ?? 0) + 1}`) fails both of them. Restored, `cmp` identical |
| After: the touched classes plus `NdaIntakeHarnessSubjectTests`, `ReturnReleaseTests`, `SignalRoutesContractBaselineTests`, `IntakeWorkItemRefusedEditsTests` | 181 / 181 pass (the three-subject state-size test still fits the 10 000-character column) |
| `Sprk.Bff.Api.Tests --filter Intake` | 1095 passed, 4 skipped (live-model), 0 failed |
| `--filter Engine` | 560 / 560 pass |
| `--filter "ExternalAccess\|AccessControl\|ChildAccessPermission"` | 14 165 / 14 165 pass |
| `--filter "Signal\|DecisionPlan"` | 6273 passed, 7 skipped, 0 failed |
| `dotnet test tests/Spaarke.ArchTests` | 2959 / 2959 pass |
| DecisionWizard jest suites | 25 suites, 339 / 339 pass (the 3 new cases included) |
| `npx tsc --noEmit` (Spaarke.UI.Components) | no error in DecisionWizard; 9 errors in other files, all `@spaarke/auth` not resolved in this worktree's install and their follow-on `unknown` catch types (untouched files) |
| `dotnet format whitespace --verify-no-changes` on the changed files | clean |

uac-r2's list (021b item 6) at N = 2: (b), (e), (f) and (g) are the new door cases above; (a), (c) and (d) are per-row decisions of the release (`ReturnReleaseTests`), which does not depend on the number of subjects. Not done: no publish-size measurement (no package, no new file), no deploy, no live Dataverse.

### Left open

- The Return message author: owner decision needed (options above). Until then the attorney stays the author.
- uac-r2 to see this access diff: the release now covers 2N documents per run; the writer and its decision are unchanged.


## 021c-5 — start the Front Door run on submit with the chosen documents

Scope: `notes/021c-design.md` §2 and §8 (binding), 021a review findings 1–3, and the uac-r2 ruling on the requester-content gate. Paths are under `src/server/api/Sprk.Bff.Api/` unless noted. An access-gated external route: uac-r2 reviews it.

### Before → after

| Before (021a) | After (021c-5) |
|---|---|
| The create route wrote intake stage, channel and "send email updates" on an NDA request while the Front Door switch was on | The create route is the pre-021a create again (six columns). The three intake columns are written at Submit |
| The first upload to a Front Door NDA request created and sent the run, with that one document as content | Uploads start nothing. `POST /api/v1/external/servicerequests/{id}/submit` starts the run with the ticked documents as its subjects |
| `IntakePipeline:Doors:FrontDoor` absent = on | Absent = off for the Front Door only (021a finding 3); every other door and harness keeps absent = on |
| `MaxSubjectsPerRun` had no upper bound | Startup validation refuses a value outside 1..3 |

### What changed

| Change | File:line |
|---|---|
| Submit route: gates in the classify route's order (shared `RequestGateAsync`), then the selection, then the document gate on every ticked id, then `FrontDoorIntake.SubmitAsync`; 202 `{ runId }`. Rate limit `dataverse-query` (the create route's); body limit 64 KB | `Api/ExternalAccess/ExternalIntakeClassificationEndpoints.cs:82`, `:200`, `:280`, `:340` |
| Request/response DTOs | `Api/ExternalAccess/Dtos/ExternalIntakeDtos.cs:77`, `:89`, `:100` |
| Error code `EXT_INTAKE_SUBJECTS_INVALID` (§8's list) | `Api/ExternalAccess/ExternalIntakeEndpoints.cs:110` |
| `FrontDoorIntake.SubmitAsync` replaces `OnDocumentUploadedAsync`: open the request → create the run (deterministic id; content = ticked ids then up to 3 of the requester's other uploads, listed only; subjects = ticked ids in tick order; the picker's cached classifications; the asserted ids, re-derived from the server's own cache; the bounded notes) → make it current → send → marker. Same set again (order-insensitive) returns the same run and sends only a run still awaiting its first send; a different set is `AlreadySubmitted` | `Services/Intake/FrontDoorIntake.cs:88`, `:206` |
| 021a finding 1: a hold whose fenced write fails after it took the claim releases that claim (best effort, `CancellationToken.None`), and the submit answers 503 so the requester's retry sends the run | `FrontDoorIntake.cs:308`, `:357` |
| 021a finding 2: once the create was attempted, the outer catch holds the run (`intake.enqueue_failed`) and makes it current; the submit is accepted | `FrontDoorIntake.cs:192` |
| Store: `OpenRequestAsync` (stage Submitted, channel, the channel's email default; conditional, idempotent), `MakeCurrentRunAsync` (current-run lookup only, no stage change, no email), `ListRequesterContentAsync`, `CreateRunAsync(…, IntakeRunSeed? seed)` | `Services/Intake/IntakeRunStore.cs:193`, `:493`, `:523`, `:570` |
| Requester-content gate: applies the upload writer's creator rule (uac-r2 ruling), through one helper shared with `StampCreator`; fails closed | `IntakeRunStore.cs:466`; `Infrastructure/ExternalAccess/ExternalDataService.cs:1196`, `:1217`, `:1249` |
| `IntakeSubjectClassifier.CachedAsync`: the cached verdict only (no text read, no AI call) | `Services/Intake/IntakeSubjectClassifier.cs:167` |
| Run state: `AssertionReasons`, `BoundReason` (150 stored JSON characters per note), `IntakeRunSeed`, `IntakeRequestOpenOutcome` | `Services/Intake/IntakeRunContracts.cs:208`, `:215`, `:303`, `:309`, `:315` |
| Upload trigger removed; the upload route is its pre-021 self (only 021c-4's `internal` remains) | `Api/ExternalAccess/ExternalProjectDataEndpoints.cs` |
| Create-time intake columns removed (`IntakeColumnsFor`, `ServiceRequestIntakeColumns`); the create payload is `git show ee736dec89~1`'s | `ExternalIntakeEndpoints.cs`, `ExternalDataService.cs` |
| Front Door off unless enabled; template sets `"Doors": { "FrontDoor": false }` (there is no `appsettings.json` in the repo; the code default is what a stamp gets) | `Configuration/IntakePipelineOptions.cs:94`, `:99`; `appsettings.template.json:190` |
| `IntakePipelineOptionsValidator` (1..3) with `ValidateOnStart` | `Configuration/IntakePipelineOptionsValidator.cs:21`; `Infrastructure/DI/JobProcessingModule.cs:69` |

**Current run (the brief's choice):** the run is made the request's current run right after its create (`MakeCurrentRunAsync`), before the send. The classify route's existing `CurrentRunId` check therefore answers 409 `EXT_INTAKE_ALREADY_SUBMITTED` from the moment the run exists; no change to the classify route was needed. The Receive stage's own write finds it already current.

### Assertion-note sink (§11)

Stored on the run's state (`IntakeRunState.AssertionReasons`), at most 150 characters of stored JSON per ticked document; a blank note, or a note on an unticked document, is not stored. No column was added.
- `IPreferenceMemoryCapture` was rejected: it writes a per-user Preference memory that the "About You" fragment recalls into prompts, and the note must never reach a prompt.
- `IFeedbackService` was rejected: it is AI-internal (`Services/Ai/Feedback`, not a `PublicContracts` facade, so ADR-013 keeps it out of CRUD code), and it stores thumbs-and-comment rows aggregated per playbook or capability, with no field for a document id.
- Known limits: the note is cut at 150 characters; it sits in `sprk_stagestatus`, which internal users can read in Dataverse. No route returns it and no log line carries it (tests assert both).

### Component justification (§11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| Submit route + 2 DTOs + `EXT_INTAKE_SUBJECTS_INVALID` | The classify route's gates and file; the create route | Calls the same gates (one shared private helper); no new filter or policy | The requester cannot choose what Legal reviews (design §8); the run would review whatever was uploaded first |
| `FrontDoorIntake.SubmitAsync` | `OnDocumentUploadedAsync` (021a) | Replaced in place; same create → send → marker → hold order | — |
| `IntakeRunStore.OpenRequestAsync`, `MakeCurrentRunAsync`, `ListRequesterContentAsync`, `IntakeRunSeed` | `WriteRequestStageAsync` (stage + current run, fenced by a run claim), `IsRequesterContentAsync` | `WriteRequestStageAsync` needs a claimed run and writes the stage; these write before any run exists (columns) or right after its create (lookup only) | Columns written at create (Q3 says Submit); "already submitted" false until the job's first stage |
| `IntakeSubjectClassifier.CachedAsync` | `ClassifyAsync` | Same key, threshold and match; cache read only | The server would trust the client's "asserted" flag, or call the AI at submit |
| `IntakePipelineOptionsValidator` | `EffectiveMaxSubjectsPerRun` (floor only) | A read-time clamp would review fewer documents than the setting says | `MaxSubjectsPerRun=4` starts the host and fails the run at its fourth subject's engine dispatch |
| `ExternalDataService.CreatorOf` / `RecordCreator` | `StampCreator`'s own branch | Extracted from it; `StampCreator` now calls it | The gate and the writer could disagree on who created a file (uac-r2 ruling) |
| `IntakeRunState.AssertionReasons` | The two AI feedback sinks (above) | Neither fits without a schema change or a prompt path | The requester's note is lost (design §8 asks for it as a classifier signal) |

### Tests (KEEP paths, synthetic data only)

- `tests/integration/contract/Api/ExternalAccess/ExternalIntakeClassificationEndpointsContractTests.cs`: 30 new cases (23 → 53). Submit: 202 with the run id and the subjects in tick order; same set in another order → same run id, one job; different set → 409; door off → 409, nothing written; seven invalid selections → 400 `EXT_INTAKE_SUBJECTS_INVALID`, nothing written; a 1000-character note accepted; five not-the-requester's-upload cases → 404 with the record gate's body, nothing written; no Create → 404; a note on a document the picker rated another type → asserted, stored, never logged; route metadata. The creator rule (uac-r2 ruling), on BOTH routes: the two must-pass cases are accepted and the three must-fail cases are 404 (five cases per route). The host now turns the Front Door on (the default is off).
- `tests/integration/data-mutation/Intake/FrontDoorIntakeTests.cs` (rewritten, 13): the run, request columns, current run and one send; same and different set; a request already on another channel; the lost marker; a failed send held (and not sent again behind the administrator); a delivery's claim not held; send and every run write failing → 503 and the retry sends (the corrected 021a test); only the hold write failing → claim released, 503, the retry sends (finding 1); create landed then the caller's token ran out → held, current, accepted (finding 2); unreadable request; no owner; the bounded note never logged.
- `tests/integration/contract/Api/ExternalAccess/ExternalIntakeEndpointsTests.cs`: the NDA create with the Front Door ON writes exactly the six columns and sends no job; the 021a create-column tests removed (the behaviour is gone).
- `tests/integration/contract/Api/ExternalAccess/ExternalRecordDocumentRoutesTests.cs`: an upload to an NDA request with the door on is 201 and starts no run; the 021a trigger tests removed (the behaviour is gone).
- `tests/unit/domain/Intake/IntakePipelineOptionsValidatorTests.cs` (new, 13): 0, -1, 4 and int.MaxValue refused; 1..3 and the defaults accepted; the Front Door off with no setting while other doors stay on; the setting honoured in any case; `BoundReason`.
- `tests/integration/seam/Intake/NdaIntakeHarnessSubjectTests.cs`: the three-subject state-size test now adds three asserted subjects with worst-case (all-quote) notes at their bound: 9 792 of 10 000 characters.

### Results

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| Fail before: four mutation batches on the production files, each restored and compared with `cmp` | every new or changed case failed under at least one mutation. Batch A (claim release removed, create-attempted lost, note logged, make-current skipped): 6. Batch B (failed send accepted, same-set check always "already submitted", validator 0..4, door default on, note unbounded, the gate set back to its pre-ruling rule): 17, including the state-size test. Batch C (selection never invalid, door not checked on submit, the gate loosened, upload starts the run, create writes intake columns, a different set accepted): 17. Batch D (route renamed, limiter changed, the 1000-character limit off by one, the gate not failing closed): 26. One test that could not fail before the change was removed |
| After: `FrontDoorIntakeTests` 13, classify/submit contract 53, `ExternalIntakeEndpointsTests` 43, `ExternalRecordDocumentRoutesTests` 174 | 283 / 283 pass |
| After: `IntakePipelineOptionsValidatorTests` 13, `NdaIntakeHarnessSubjectTests` | 20 / 20 pass |
| `Sprk.Bff.Api.Tests --filter "Intake\|Engine"` | 1560 passed, 4 skipped (live-model), 0 failed |
| `--filter "ExternalAccess\|AccessControl\|ChildAccessPermission"` | 14 184 / 14 184 pass |
| `dotnet test tests/Spaarke.ArchTests` | 2959 / 2959 pass |
| `dotnet format whitespace --verify-no-changes` on the changed files | clean |
| Client `intake-client.ts` (`submitForReview`, 021c-6) | matches the route, body and 202 `{ runId }`. It does not drop a second note for the same document; the server answers 400 then |

021a findings: 1 and 2 fixed in `SubmitAsync`; 3 fixed (door off unless enabled); 4 and 5 removed at the source (the create no longer writes intake columns; the upload no longer starts a run). Not done: no publish-size measurement (one new options-validator file, no package), no deploy, no live Dataverse.

### Left open

- uac-r2 to review this access diff (the submit route and the requester-content gate).
- The note is cut at 150 stored characters and sits in `sprk_stagestatus`, which internal users can read in Dataverse.
- Submit accepts any request type the Front Door handles; the run's harness decides what it reviews.
- Two existing error codes outside §8's list can still be answered by submit: 500 `EXT_INTAKE_OWNER_UNRESOLVED` and 503 `EXT_INTAKE_DATAVERSE_UNAVAILABLE` (both pre-date 021c; no new code was added).
- State-size headroom at three subjects with worst-case notes is 208 characters of 10 000.
- The classify route's settings-unreadable 503 now comes from the shared gate helper; its code is unchanged, its detail text is the shared one.
- Workforce ceiling: submit uses `UploadServiceRequestDocument`, as the task brief says; `021c-design.md:34` names `SubmitServiceRequest` (`WorkforceRoleCeilingGate.cs:74`). The owner decides which one; the design text or the route changes to match.

## 021 review-fix round

The adversarial review of task 021 raised eight findings. Seven are fixed here. F1 (state size) stopped at the brief's stop condition and is reported with its numbers; nothing in it changed.

### Fixed

1. **Submit ceiling.** The submit route uses the create-route ceiling (uac-r2 ruling): `ExternalIntakeClassificationEndpoints.cs:88`; the set's summary (`WorkforceRoleCeilingGate.cs:79`) now names the submit route. The ledger text and the two handler-decision entries in `RouteAuthorizationGuardTests.Ledger.cs` cite the new lines. This closes the "Left open" ceiling item of 021c-5.
2. **F2: reviewable.** The classify response carries `reviewable` (`ExternalIntakeDtos.cs`, `ExternalDocumentClassificationDto.Reviewable`): true when the request type's harness can read the file's format. The rule is the harness's own (`NdaIntakeHarness.IsReviewableFileName`, `NdaIntakeHarness.cs:1652`, used by its `.docx` hold), reached through `IntakeSubjectClassifier.RequestTypeReviewableFiles` and `IsReviewableAsync` (`IntakeSubjectClassifier.cs:166`, `:178`); a request type with no rule is reviewable without reading the file. A file that is not reviewable is never suggested. Submit refuses a ticked file that is not reviewable with 400 `EXT_INTAKE_SUBJECTS_INVALID` (`ExternalIntakeClassificationEndpoints.cs:264`), before any write. The picker (`DocumentSubjectPicker.tsx`) takes a required `reviewable` on each row: such a row cannot be ticked, is never pre-ticked (`applySuggestedSelection`) and shows "Only Word (.docx) files can be reviewed" (`DEFAULT_NOT_REVIEWABLE_MESSAGE`, a host can pass its own). The external SPA maps the field (`intake-client.ts`, `useNdaReviewFlow.ts`); a row with no answer counts as reviewable, so the server decides. The harness hold is unchanged.
3. **Concurrent submits with different sets.** `IntakeRunStore.TryCreateRunAsync` (`IntakeRunStore.cs:203`) says whether it created the row. When a concurrent submit created it first (`FrontDoorIntake.cs:180`), the run is re-read and handled as a resubmit: the same set (order-insensitive) is accepted with the one run and sends at most once; a different set is `AlreadySubmitted` (409) and sends nothing.
4. **Stuck claim after a double fault.** `AwaitsItsFirstSend` (`FrontDoorIntake.cs:341`) treats a claim older than `IntakeRunStore.ClaimLease` as absent, as `TryClaimAsync` already does, so the first submit after the lease sends the run. The release comment now says this.
5. **Make-current fault.** After the create, making the run current is best effort (`MakeCurrentAfterCreateAsync`, `FrontDoorIntake.cs:264`): a fault is logged (run id, request id, exception type) and the run is still sent, not held. The Receive stage makes the run current again (`IntakeRunJobHandler.cs`, `WriteRequestStageAsync(..., makeCurrentRun: true)`). Window: between the create and Receive, a request whose make-current failed has no current run, so the classify route still classifies (it writes nothing but its cache); a resubmit of the same set makes the run current; a different set meets the existing run and is `AlreadySubmitted`.
6. **Return subject discovery.** `IntakeReturnContext.SubjectCount` (`IntakeRunContracts.cs:655`) carries the run's subject count from the job (`IntakeRunJobHandler.cs:523`, the existing `SubjectCount(state)`; 1 for a run with no subject list), and `FrontDoorReturn.ReturnSlots` (`FrontDoorReturn.cs:282`) loops over every subject. A subject with no stored output at all now holds as `output_id_mismatch` and writes nothing, where before it was not seen.
7. **Requester-content test gap.** A new test seeds, on the same request, a document by another contact, one with no creator and one stamped with a person for a contact caller; the run's content ids are exactly the ticked ids plus the requester's own upload.

### F1: stopped (no change)

Realistic worst case at three subjects, measured with the real stores and the seam fixture: each subject with a refused first redline and an accepted rewrite (so a repair pass), a claim, 25 refused edits of 60, three notes at the 150-character stored bound (all quotes, escaped), classifications for three subjects and two listed documents, the real markers (`frontdoor-enqueued`, `approve`, `approve-continued`, `return`, `return-msg`, `record`), and the status-email failure markers.

| Write | Characters (limit 10 000) |
|---|---|
| Approval | 10 521 |
| Return marker writes | 10 714 |
| Hold | 10 818 |
| Record (hold kept) | 10 943 |

Breakdown at the hold write: steps 2 964, outputs 3 857 (refused edits most of it), markers 1 016, classifications 574, notes 575, approved versions 443. Storing a plan hash instead of the blob path for the six edit-plan and repair-plan references saves 368 (hold 10 450). With no notes at all the hold is still about 9 855, above the 9 400 target (600 margin), and about 9 698 without the status-email markers. No layout of plan-hash references and note length reaches 150 characters with the margin, so per the brief nothing was changed: no compaction, the note stays at 150 stored characters, the route's input limit stays 1 000, the client `MAX_REASON_LENGTH` and design §8 are unchanged. The worst-case test is not committed (it fails today). What would make it fit is a design choice: a shorter stored form for refused edits (the largest block), shorter step references (about 555 saved by not repeating the run id), fewer stored refused edits, or a larger column.

### Tests

New or changed, all under KEEP paths:

- `ExternalIntakeClassificationEndpointsContractTests.cs`: the route-map test now asserts the create-route ceiling; a caller that ceiling refuses is refused before any record or document read; callers the ceiling does not apply to are unaffected (must-not-fire control); classify of an NDA that is not a `.docx` (`.pdf`, `.doc`, no extension) is not reviewable and not suggested; a request type with no file rule is reviewable without locating the file (control); submit of a ticked file the review cannot read is 400 and writes nothing; the shape test includes `reviewable`.
- `FrontDoorIntakeTests.cs`: interleaved submits with different sets (the later one is `AlreadySubmitted`, one send), with the same set (both accepted, one run, one send), the hold write and its release both failing (blocked until the lease, then sent), make-current faulting (still sent, not held), and the requester-content test above.
- `FrontDoorReturnTests.cs`: a two-subject return where one subject has no stored output holds as `output_id_mismatch`.
- `RecordOwnerAssignmentCensusTests.cs`: the census entry names `TryCreateRunAsync`, where the run's owner write now sits.
- `IntakeRunJobHandlerTests.cs`: the job passes the run's subject count to the door (2, and 1 for a single-subject run).
- `DocumentSubjectPicker.test.tsx`: a classified, unreadable or unavailable row that is not reviewable cannot be ticked and shows the message; a host message replaces it; `applySuggestedSelection` never pre-ticks such a row.
- `NdaReviewPath.test.tsx`: an NDA `.pdf` next to an NDA `.docx` is not ticked, cannot be ticked, says why, and only the `.docx` is submitted.

Fail before (temporary mutations, each restored and checked with `cmp`):

- Server batch 1 (the submit route's previous ceiling; `FrontDoorReturn.cs` and `IntakeRunJobHandler.cs` at HEAD; `IsReviewableAsync` always true): 8 failed (the ceiling refusal test, the route-map test, the three not-a-docx cases, the submit 400, the return hold, the subject-count test); every other test in those classes passed.
- Server batch 2 (no `Created` check, no lease condition, make-current not best effort): 4 failed (both interleaved tests, the stuck-claim test, the make-current test).
- Server batch 3 (the creator condition dropped from `ListRequesterContentAsync`): the new requester-content test and one existing test failed.
- Picker (`reviewable` ignored): 5 failed. SPA (`reviewable` not mapped): the new wizard test failed.
- Not able to fail before: the two must-not-fire ceiling cases and the no-file-rule case are must-not-fire controls.

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| `Sprk.Bff.Api.Tests --filter "Intake\|Engine"` | 1575 passed, 4 skipped (live-model), 0 failed |
| `--filter "ExternalAccess\|AccessControl\|ChildAccessPermission"` (+ `IntakeRunJobHandlerTests`) | 14 233 / 14 233 pass |
| `dotnet test tests/Spaarke.ArchTests` | 2959 / 2959 pass (the owner-write census entry follows the create to `TryCreateRunAsync`) |
| `DocumentSubjectPicker` + `DecisionWizard` jest | 26 suites, 362 / 362 pass |
| External SPA vitest (`NdaReviewPath`, `IntakeWizards`, `IntakeModels`, `ReviewDetail`) | 213 / 213 pass; `tsc --noEmit` clean |
| `npx tsc --noEmit` in `Spaarke.UI.Components` | 9 errors, none in changed files (the known `@spaarke/auth` ones and four `'err' is of type 'unknown'` in `VisualizationApiService.ts` and `useDocumentActions.ts`) |
| `dotnet format whitespace --verify-no-changes` on the changed .cs files | clean |

Not done: F1 (above). No publish-size measurement (no package or new file in the BFF), no deploy, no live Dataverse.

## uac-r2 access review of task 021 (2026-12-03): PASS

- Range 82f6e0d8ec..b65d9e8946. No F-class findings. Cite this PASS and the two rulings (decisions.md 2026-12-02 requester-content gate, 2026-12-03 submit ceiling) in the PR.
- **PR must say:** output rows written before 021b do not carry the new Return marker, so a re-run of a pre-021b Front Door or NDA run holds at that output instead of adopting it (fail closed). An environment with such in-flight runs needs a re-drive plan; dev likely has none.
- Observation: the requester-content gate reads only the current service-request lookup on the document; an upload filed through a legacy lookup would get the uniform 404. Mention in the PR if any client still files that way.
- The run-state size fix is access-neutral unless it changes which ids reach the Return selection or the release plan.

## F1 resolved; quality gates (2026-12-03)

**F1, owner decision 2026-12-03:** compact without losing quality, and enlarge the column only as far as needed.
- Column `sprk_processingjob.sprk_stagestatus` is 20 000 on dev (owner); `IntakeRunStore.MaxStateLength`, the SpaarkeMaster `Entity.xml`, the creation script and the data-model doc match. Stamps get it at the next SpaarkeMaster release (provisioning-r1 told).
- Stored form (`f02191ab5f`): step references relative to the run's staging root, empty collections not written, refused edits grouped by subject and source. Old forms read. Markers keep the run id (idempotency keys).
- Notes (`cba00b584c`, `0567e41c41`): the state serializer uses the relaxed encoder; one measure of note length (`IntakeRunState.StoredReasonLength`) on route, picker and SPA (an emoji counts 12 everywhere); the route refuses a note over 150 instead of trimming it.
- Worst case at three subjects and three listed documents (`cb914754f8` made the test list three): 9 460 characters at the heaviest write, pinned under 9 600 (legacy 10 000 − 400).
- The breakdown figures in "F1: stopped" above are the pre-compaction measurement.

**Re-check of the compaction diff** (sonnet, scoped): no F-class. K items: a rollback to a version before this change cannot read runs written in the compact form (drain in-flight runs first); an environment still at 10 000 relies on the margin.

**ADR check** (merge base → `cb914754f8`, 47 source files): no violations. ADR-008 (both new routes in the authorized external group with its filter, each rate-limited), ADR-010 (no new interfaces), ADR-013 (AI only through `IAgreementAi`), ADR-015 (logs carry ids, codes, counts, exception type only), ADR-032 (door off unless enabled), ADR-049 I-5/I-7 Path C confirmed (no fuzzy or closest-match placement; outputs not authored through Compose), ADR-002/007/009/052 (no plugins, no Graph outside infrastructure, no `IMemoryCache`, no new hosted work).

**Publish size** (fresh master `93d1ebec1d` vs branch after master merge `433e9caa3a`; `C:\wt021m` / `C:\wt021b`, `dotnet publish -c Release`, `Compress-Archive`): 43 879 700 → 43 937 291 bytes, +57 591 (+0.05 MB); 186 files each. **CVE:** no vulnerable packages.

## PR #3610 review round (2026-12-03)

**CI (head `aaea1bbc80`):** two faults, both fixed.
- The external-SPA grid guard (`ExternalSpaGridViewSelectorGuardTests`) refuses any `\u` escape in `src/client/external-spa`. The note counter's surrogate-pair regex used one. Both copies (`intake-client.ts`, `DocumentSubjectPicker.tsx`) now count characters outside the BMP as `trimmed.length - Array.from(trimmed).length`: the same count, no escape.
- `NdaReviewPath.test.tsx` imported React without using it (TS6133 in the client typecheck). The import is removed.

**Automated review, P1 (accepted as F-class; uac-r2 ruling 2026-12-03):** the classify and submit routes used only the requester-content gate, so they did not apply the download route's single-document check. The fix, reused rather than copied:
- `ExternalProjectDataEndpoints.IsDocumentReadableUnderAsync` is now internal and runs after `IsRequesterContentAsync`, with the route parent = the request.
- Classify, and every ticked submit id: not readable → the same uniform 404; an undecided invoice decision → the retryable 503.
- Listed content: a document that fails the check is dropped silently (as the SPA list omits it); undecided → 503 with no run.
- Rulings: (a) the full check, one rule for "may this requester's content be used"; (b) drop listed documents silently, never ticked ones; (c) no re-check at Return time.

**Known limit (K), filed per uac-r2:** a document Restricted between submit and the harness's content read is still read for that run. Suggested follow-up: re-check readability at the content-read step.

**Also:** a comment by the state serializer's relaxed encoder: re-encode with the HTML-safe encoder if the raw column is ever returned to a browser (uac-r2 suggestion).

## Dev engine image redeployed (2026-12-03, owner go)

- CI's `build-intake-engine-image.yml` ran on the merge commit `2e39d49cab` (green, Trivy gate passed) and pushed tags `2e39d49cab…` and `2026.12.03-34`.
- The dev engine job now runs that image, pinned by digest `sha256:28fe8bff…4921`, set with `az containerapp job update --image` (image only; environment, scale rule and identity unchanged). The job validated the pull at update.
- Rollback: the previous digest `sha256:125e735f…eac`.
- No job execution has run since 2026-11-27, so nothing was in flight. The job runs only when a message arrives; no test message was sent.
- Multi-subject runs are now possible on dev once the Front Door door is switched on (the next step, owner go).

## Follow-up fix: a Front Door draft no longer holds every run (2026-12-04, owner go "fix it first")

**Defect (F1 on 021).** A Front Door draft is a `sprk_document` filed on its request through `sprk_relatedservicerequest`. `RecordContainerResolver` holds such a document as unverifiable (task 156: a document filed under a service request carries no copy of the request's root). `NdaIntakeHarness.DecideOutputDriveAsync` tolerated that code only for the request's decision, so the draft's decision refused every Front Door run with `output_container_refused`. The unit tests used seams, so they did not show it. A real-resolver test now pins the premise (`ChildRecordContainerResolutionTests.IntakeDraft.cs`).

**Fix (harness only; resolver unchanged).** The draft's unverifiable refusal is excused only when the draft's STORED row, read at decision time, shows:
1. `sprk_relatedservicerequest` names this run's request;
2. no other link column is set (the union of the resolver's document entry and `DocumentLinkFields`, party links, the pair, and parent and canonical documents included; an unexpected value shape counts as set);
3. the document's own container decision is the plain one (`Unresolved`); a secure or unreadable own flag refuses.

On that path the request's decision is the only authority and must be positive: an unverifiable, refused, fail-closed or unresolved request decision holds. The old tolerance of an unverifiable request decision applies only when the draft's own decision succeeded. The decided container must still be the draft's drive. A row read fault other than not-found throws so the delivery retries.

**Checks made in review.** The Front Door upload (`ExternalDataService.BuildDocumentCreatePayload`) sets only the parent link, the owner and the creator stamp; the creator columns are not link columns, so a real draft passes test 2. The upload decides its container with the same `ResolveForRecordAsync(sprk_servicerequest, id)` as the harness, so the drive check agrees. Strict reading kept: a draft that later gains a party link or a regarding pair holds (fail closed).

**Access review.** uac-r2 set the three conditions above (stored row and every link column; request is the authority on the excused path; must-fire and must-not-fire tests with the real resolver). Re-read requested on the PR.

**uac-r2 re-read (2026-12-04): PASS** on all three conditions; no access rule touched. Confirmed that holding on an `Unresolved` request decision on the excused path is the fail-closed choice. **Dev check owed on the first real Front Door run after the door go:** a plain request on dev must decide `ResolvedFallback` (its business-unit container), not `Unresolved`; otherwise every run holds (safely). The test world shows `ResolvedFallback`; dev data is not yet proven.

**On dev (2026-12-04):** uac-r2 deployed BFF `ace5b6e053` (carries #3640, merge `e1b8d64349`) on the owner's go; GATE PASS 14:08Z–14:44Z (0 exceptions, no intake warnings). FrontDoor still unset. (An earlier BEFORE for the same SHA came from uac-r2's Remote Control route without a go and was withdrawn; nothing deployed then.)

## Front Door switched ON on dev (2026-12-04, owner go "Yes, turn it on")
- uac-r2 BEFORE from its local address, then this session added `IntakePipeline__Doors__FrontDoor = true` on `spaarke-bff-dev` at **2026-12-04T15:46:04Z** (read-back: true). Nothing else changed. Live code `ace5b6e053`.
- Rollback: delete the setting (the door is off by default).
- Owed on the first real run: confirm a plain request decides `ResolvedFallback` (else every run holds, safely).
- **uac-r2 GATE PASS** for the door switch (15:46:04Z–16:17Z, code `ace5b6e053`): no intake or FrontDoor warnings. The window's 12 exceptions were inbound-email processing errors that predate the write (also at 04:53–05:08Z); uac-r2 is handling them. The setting stays on.

## First real Front Door run on dev (2026-12-04, BFF 2c7a4879e3)

- RQST-0019, synthetic NDA (`nda-01-bluefin-harbor-mutual.docx`), requester Tony Howe (WorkforceHome), owner team Spaarke Business Unit 1. Run 50bbaad2: submitted 20:44:49Z, awaiting approval 20:51:24Z; 16/16 edits applied, redline check passed, 3 outputs + analysis filed.
- Draft container: excused (held only by this run's request); the request's decision (Fallback, not secure) stood. Reported to uac-r2 (first-run ResolvedFallback item closed).
- uac-r2 checks: container PASS (same drive, harness check); owner PASS (team); access as designed (floor Standard + own Restricted until Return); approval item NOT MET: dev has no POL-INTAKE-APPROVAL / POL-INTAKE-TRIAGE (`Apply-IntakeApprovalPolicy.ps1 -Verify` → ABSENT), so the trigger found policies=0 and no Signal exists. Applying the policies needs the owner's go (dev step 3).
- Claim race on every continuation (3 per run, 1-minute retry each): #3688.
- 2026-12-04 ~21:3xZ (owner go "Yes, apply them"): `Apply-IntakeApprovalPolicy.ps1` applied to dev: POL-INTAKE-APPROVAL and POL-INTAKE-TRIAGE created with v1 (read-back and -Verify IN SYNC), then both set `sprk_enabled` = Yes. RQST-0019 is at Awaiting approval; its Signal is raised by the next evaluation (nightly `SignalReevaluationJob` 02:30Z, or an admin trigger of that job).
- Owner go "Trigger it now": `signal-reevaluation` triggered on dev (run ee7cf2c8, via `POST /api/admin/jobs/{id}/trigger`; dev BFF host is `spaarke-bff-dev.azurewebsites.net`). Signal "Intake request awaiting approval" raised for RQST-0019, owner team Spaarke Business Unit 1. RetrievePrincipalAccess: expected approver Read (yes); owning-team members yes; ordinary non-member None; administrator roles reach it (expected, uac-r2 accepted). Parity (uac-r2): a team member reads everything the Signal names exactly as the approver does (0 gaps); check 3 sent for verdict; requester contact has no Dataverse principal and no external route reads intake Signals. Reported to uac-r2 (check 3). Next: Test User 1 claims and approves in the MDA.
- Claim and approve (MDA Record Decisions): the owner's own account could not claim (not in the request's owning team; the FOUND step said so, as designed). Test User 1 claimed and approved at 04:14:56Z (2026-12-05) with a note; approval recorded 3 output versions.
- Return: 04:16:00Z, 2 outputs released (External, Clean), 0 already released, 0 kept narrowed by hand. Run 50bbaad2 **Completed**; RQST-0019 stage **Returned**. Still to check by hand: the requester sees the return message (bell) and the two outputs in the External SPA.
- Owner feedback from this run: after Approve the Decision wizard showed only a secondary Close at the left and Back at the right, so it did not read as done. Fixed in the shared wizard: a recorded item with no other open item now ends in a primary Close (other wizards' finish pattern); Back stays. Needs a web-resource rebuild and deploy to show on dev.
- Post-Return access check (uac-r2, 2026-12-05): floor PASS (External and Clean at Standard = the inherited floor; internal redline stays Restricted by design); internal side PASS (approver and a team member unchanged). An ordinary internal non-member reads all three by role depth (root BU, not flagged external): expected, Restricted bars external principals only. Owner hand checks owed: the requester sees exactly External + Clean (not the redline) in the External SPA, and an unrelated contact sees none.
- Owner hand check as the requester (External SPA): the request lists exactly Clean + External Redline + the original upload (internal redline not listed) and shows the return message. PASS for listing. Opening any request-filed document shows "You don't have access to this record": the document dialog re-reads through the documents fetch module, which only covers project/matter/work-assignment parents. This is an external-portal read-path gap, not intake. Handed to spa-r4 (owner go, 2026-12-05): filed as #3713; SPA-only fix (re-read through the list, no rule change); re-check after its SPA deploy on dev. Unrelated-contact check still owed.

- 2026-12-10 13:51Z (owner go "Yes, B1 now"): B1 done. Binding rows: `Seed-PlaybookConsumers.ps1 -DiffOnly` against master's mirror (dd59a17117) shows every agreement/intake row already live and equal (4 unrelated live-only rows from other projects, untouched; no seed run). Action rows agreement-classify/-review/-edit-plan/-edit-replan and nda-standard-summary active. Engine job `spaarke-intake-job-dev` moved from `2026.12.03-34` (`sha256:28fe8bff…4921`) to master CI image `2026.12.10-68` (commit 8a9ac50dee, Trivy-gated; `sha256:81b77e8e…22f5`) with `az containerapp job update --image` (image only; 9 env vars, user-assigned identity, event trigger on intake-engine-requests unchanged; state Succeeded). Rollback: the 28fe8bff digest.
