# Task 022 — Console door ("Submit as a request"): design and brief

> Written 2026-12-05 by the main session after the owner answered the ADR-034 escalation ("copy it in", `notes/decisions.md`).
> Supersedes the POML's request body (`documentId`): a Console chat upload is a session file, not a `sprk_document`.
> The POML stays the contract for everything this note does not change; each change is listed under "Deviations from the POML".

## What the code already has (mapping, 2026-12-05; all paths under `src/server/api/Sprk.Bff.Api` unless noted)

- **Chat upload.**
  - Route: `POST /api/ai/chat/sessions/{sessionId}/documents` (`Api/Ai/ChatDocumentEndpoints.cs:142`).
  - A file is identified by `(sessionId, documentId)`, and `documentId` equals `ChatSessionFile.FileId`.
  - The bytes are in `ITenantCache`: resource `doc-upload-binary`, with the metadata in `doc-upload-meta` (`UploadedDocumentMetadata`) and keys from `SessionUploadCacheKeys.CacheId(sessionId, documentId)`. They are kept for 4 h.
  - `GetDocumentContentAsync` (`:871-938`) is the read precedent: bytes, filename, and the content type from the extension.
  - The owner gate is `SessionOwnershipFilter` (`Api/Filters/SessionOwnershipFilter.cs:93`): `session.OwnerOid` against `CallerResolution.ResolveObjectId(User)`, answering 404 otherwise.
- **Front Door filing (copy its order).** `ExternalProjectDataEndpoints.UploadDocumentForParent` (`:2133`):
  1. Owner through `IRecordOwnershipResolver`.
  2. `RecordContainerResolver.ResolveForRecordAsync("sprk_servicerequest", id)`. `Unresolved`, `FailClosed` or an empty container returns 422.
  3. App-only `UploadSmallAsync(containerId, path, stream, ConflictBehavior.Fail)`.
  4. Then the document row, with the lookup `sprk_RelatedServiceRequest@odata.bind`.
  5. Then best-effort index and profile (`QueueIndexingAndProfileAsync`).
- **Internal document create.** `Spaarke.Dataverse.IDocumentDataverseService.CreateDocumentAsync(CreateDocumentRequest)` with `Id`, `Name`, `ContainerId`, `OwningTeamId`, `CreatedByPersonId`, `FilePointer`, `RelatedServiceRequestId`. `NdaIntakeHarness.cs:1470-1480` already uses it.
- **Request create.** `ExternalDataService.CreateServiceRequestAsync` (`:1541`) is contact-only: `BuildServiceRequestCreatePayload` demands `sprk_RequestedBy` (contact). `sprk_servicerequest` has **no systemuser requester column**; its lookups are `sprk_requestedby` (contact) plus the regarding and assigned columns.
- **Opening the request.** Channel, stage Submitted and send-email-updates are written by `IntakeRunStore.OpenRequestAsync(requestId, channel)` (`:546`), which applies `IntakeChannels.DefaultSendEmailUpdates`. That default is OFF for Console.
- **Run start.**
  - `FrontDoorIntake.SubmitAsync` (`Services/Intake/FrontDoorIntake.cs:40`) is Front Door specific (pass key `frontdoor`, channel FrontDoor, `ListRequesterContentAsync`).
  - The run id is deterministic: `IntakeRunStore.RunIdFor(requestId, passKey)`.
  - `TryCreateRunAsync` creates the run with that primary key; a duplicate re-reads the existing run, so the create is an atomic claim.
- **Return.** `IIntakeDoorReturn` is registered only for FrontDoor (`JobProcessingModule.cs:93`), so a Console run is held at Return (`ReturnUnavailable`).
  - `FrontDoorReturn` releases through `CoreAncestorResolver.PlanReturnReleaseAsync` / `ExecuteReturnReleaseAsync` and then posts the external message.
- **Door switch.** `IntakePipelineOptions.DoorsOffUnlessEnabled = { "FrontDoor" }` (`Configuration/IntakePipelineOptions.cs:95`). Console is not in the set, so it is ON by default today.
- **Output container rule.** `NdaIntakeHarness.DecideOutputDriveAsync` (`:296-373`) refuses (`output_container_refused`) in three cases:
  - a secure draft;
  - a draft whose drive is not the request's or the draft's decided drive;
  - a request decision of `FailClosed` or a 4xx.

  A draft filed only on this run's request is excused from `container_ancestor_unverifiable` when the request's own decision is positive.
- **Console UI.**
  - `DocumentPerItemCards.tsx` renders the frozen contract `DOCUMENT_VIEWER_PER_ITEM_CARDS` from `@spaarke/ai-widgets` (`register-document-viewer-widget.ts:76-83`). Adding a card there is a contract change, which is POML escalation trigger 1.
  - The active item is `ActiveItemHandle { id, type, label }`. For a document-viewer tab, `id = widgetData.documentId ?? tab.id` (`WorkspacePane.tsx:337`).
  - `ConversationPane` tracks session uploads with `sessionFileId` (`:407-457`).

## Decisions (main session, within the owner's answer)

1. **Body.** `POST /api/intake/requests` takes `{ "sessionId": guid, "sessionFileId": guid, "requestType"?: int }`.
   - The `Idempotency-Key` header is required.
   - `requestType` is absent or `NdaRequestType` (100000000), the only harness. Any other value → 400 `INTAKE_REQUEST_TYPE_UNSUPPORTED`.
2. **Who may submit.**
   - An endpoint filter (ADR-008) reads the body's `sessionId` and applies the same owner rule as `SessionOwnershipFilter`. Reuse its session lookup; do not write a second one. A missing or not-owned session → 404 `INTAKE_DOCUMENT_NOT_FOUND`.
   - A file not in the session, or whose bytes have expired from the cache, → 404 `INTAKE_DOCUMENT_NOT_FOUND`.
   - Nothing is created before these checks pass.
3. **Idempotency: deterministic ids, not a cache lock.**
   - `requestId = name-based GUID(tenant, caller oid, Idempotency-Key)`. Copy the SHA-256 name-GUID helper behind `IntakeRunStore.RunIdFor`.
   - The document id is a name-based GUID of `(requestId, sessionFileId)`.
   - The run pass key is `console`, so the run id is `RunIdFor(requestId, "console")`.
   - Each create sends its primary key. A duplicate-key answer re-reads the row, which is the same pattern as `TryCreateRunAsync`. A retry therefore resumes from the first missing step, and a repeat returns 200 with the same ids.
   - A repeat whose stored request does not match the body (another session file or request type) → 409 `INTAKE_IDEMPOTENCY_KEY_REUSED`.
4. **Order.**
   1. Door switch.
   2. Owner gates.
   3. Read the file (bytes, name, type).
   4. Resolve the owning team.
   5. Create the request.
   6. Resolve the request's container.
   7. Upload to SPE.
   8. Create the `sprk_document`.
   9. Open the request (`OpenRequestAsync(requestId, IntakeChannels.Console)`).
   10. Create and start the run.

   The upload goes app-only to the request's decided container. `ResolvedSecure`, `FailClosed`, `Unresolved` or an empty container → 422 `INTAKE_CONTAINER_REFUSED`, decided before the upload (the 015a note asks for this up-front refusal). The request row already exists at that point. That is acceptable: it is a draft with no stage, and a retry with the same key resumes. The status routes answer 404 for it.
5. **SPE path.**
   - Use a per-request path, `intake-{requestId:N}/{SanitizeFileName(name)}` or a flat name carrying the request id. Never write a bare shared filename into the container.
   - `ConflictBehavior.Replace` is allowed only because the path is unique to this request and file, which makes a retry replace its own copy.
6. **Owner.** Resolve the owning team as the Front Door create does (`ExternalIntakeEndpoints.cs:227-260`), but for the internal caller. If the resolver has no rule for an internal caller, use the same team rule the Front Door applies to a request (read the resolver; do not invent a new rule).
   - Not owned → 500 `INTAKE_OWNER_UNRESOLVED`, with nothing created.
7. **Requester.** No systemuser requester column exists, and adding one is a schema change (owner approval).
   - Record the requester as the request's creator. Use the existing app-only "created by person" mechanism, if the BFF has one (`CreatedByPersonId` / `StampCreatorOn` / a caller-id header), on both the request and the document.
   - **If recording the internal requester needs a new column, STOP and escalate.**
8. **Run start: reuse, do not copy.** Generalise the run-start part of `FrontDoorIntake.SubmitAsync` so that Console (and later 041/044) reuse it with its own channel and pass key. Steps 7–9 of that method are `TryCreateRunAsync` with seed, then `MakeCurrentAfterCreateAsync`, then send and mark enqueued. A second hand-copied sequence is an F2 finding.
   - Front Door behaviour and its tests must not change.
   - Subjects: the one new document. The type assertion is NDA when `requestType` is 100000000. Otherwise the run classifies as it does for a Front Door subject with no cached classification.
9. **`IntakeRequestSubmitService`.** It is channel-parameterised and caller-attributed, so that 041 (Job B accept) and 044 (MCP) can call it.
10. **Return.** Add `ConsoleReturn : IIntakeDoorReturn` (Channel Console), registered beside `FrontDoorReturn`. It does the same release (plan, execute, hold on a refusal) and sends no external message.
    - Share the release code with `FrontDoorReturn` (extract a helper or a base); do not duplicate it.
    - Without this, every Console run holds at Return, and FR-14 ("the outputs come back on the request") fails.
11. **Door switch.**
    - Add `"Console"` to `DoorsOffUnlessEnabled`, so the door ships off like Front Door.
    - Off → 503 `INTAKE_DISABLED`, with nothing created.
    - Update `IntakePipelineOptionsValidatorTests` if it pins the set.
12. **Console UI.**
    - Do NOT change the frozen contract. Render `SubmitAsRequestAction` beside the contract cards in the `DocumentPerItemCards` card slot. It shows only when the active document tab is a chat upload of the current session, matched by its document id against the session's uploaded files. This is a local action, not a contract card.
    - If the active tab cannot be tied to a session upload, mount the action on the session upload in `ConversationPane` instead (one mount line), and say which in the notes.
    - Dialog, MessageBars, label and icon: as in the POML's ADR-021 constraint.
    - One `crypto.randomUUID()` key per click, reused on retry of that click.
    - Submit is disabled while a request is in flight.
    - On 503 `INTAKE_DISABLED` the action hides itself for the session. There is no new probe endpoint unless one already exists.
13. **Index and profile.** Run them best-effort after the document create, as Front Door does. Reuse its helper; if it is private to the external endpoints, move it to a shared spot rather than copying it.

## Deviations from the POML (record in the PR)

| POML | Now | Why |
|---|---|---|
| Body `documentId` | `sessionId` + `sessionFileId` | A chat upload is a session file; owner decision 2026-12-05 |
| Filter "caller can read the sprk_document" | Filter "caller owns the session" | No document exists until submit |
| `Intake:Doors:Console:Enabled` | `IntakePipeline:Doors:Console` (existing options) | Use the existing door switch |
| UI hides on probe | Hides after the first 503 | No probe endpoint exists; adding one is new surface |
| — | `ConsoleReturn` added | FR-14 needs outputs back on the request |
| Error codes | + `INTAKE_REQUEST_TYPE_UNSUPPORTED`, `INTAKE_IDEMPOTENCY_KEY_REUSED`, `INTAKE_CONTAINER_REFUSED` | Closed set extended for the new failure points |

## UI element choice

A per-item action (ASSISTANT-UI-ELEMENT-CRITERIA §2, Q3), rendered locally beside the contract cards, because the contract is frozen (escalation trigger 1). The action opens a confirm dialog rather than sending a chat turn, so it is not a contract card.

## Outcome (2026-12-05)

- **Built as designed**, with these further deviations:
  - **UI mount:** decision 12's fallback. The document-viewer tab id cannot be tied to a session upload, so the action mounts in the `ConversationPane` transcript footer. It is offered only for the current session's chat upload (`chatUploadedFile`, set only by `handleSessionFileUploaded`; `selectSubmitTarget`) and keyed on `sessionFileId`. Chat attachments are local files only, so no Spaarke document reaches it.
  - **Upload:** `ConflictBehavior.Replace` on the per-request path `intake-{requestId:N}_{name}`, so a retry completes.
  - **Error codes:** added `INTAKE_UNAVAILABLE` (transient fault, retry with the same key). A malformed id answers 404, not 400.
  - **Retry key:** the UI keeps the key after `INTAKE_CONTAINER_REFUSED` or a post-create `INTAKE_OWNER_UNRESOLVED`, so a retry resumes the same draft request and does not create another. The type dropdown locks while the key is held.
  - **Shared code (one copy for both doors):** `IntakeRunStarter`, `IntakeDoorReturnBase` (`FrontDoorReturn` + `ConsoleReturn`), `PostUploadFollowUp` (Front Door upload + Console) and `SessionOwnershipFilter.FindOwnedSessionAsync`. Front Door behaviour is unchanged.
  - **Owner:** the request is owned by the acting user's business-unit default team (the resolver's `ActingUserTeam` rule, the same platform rule as the Front Door request).
  - **ArchTest census:** `RecordOwnerAssignmentCensusTests` lists `IntakeRequestSubmitService.cs` / `sprk_servicerequest` as Waived/Permanent (a root that names no parent). The requester is recorded on the run (`sprk_initiatedby`) and the document (`sprk_createdbyperson`); no new column. **Owner and uac-r2 to confirm.**
- **Review:**
  - One adversarial pass (Opus) found one F1 security finding: the action was offered for Compose-opened documents too. It also found an F4 (silent 503) and three F1/F2 defects: a stale success bar, a duplicate document create under a concurrent same key, and an orphan request per retry. Two further F2s: an unlogged cache fault, and the ADR-010 ceiling (177 → 176).
  - All of these are fixed, with tests that fail before and pass after (except the two UI-only fixes, 2 and 5).
  - ADRs 002, 004, 008, 012, 015, 019, 021 and 032 were checked clean by the same pass.
- **Known limits (K):**
  - A non-.docx file submitted for NDA review is accepted, then the run holds `source_not_docx` (fails closed). A retry after the document row exists skips index and profile. A repeat more than 4 h later gets 404 (the bytes have expired). A malformed body gets the framework 400 before the door check. The filter's 401 has no `errorCode`.
- **Tests:**
  - ArchTests full: 2998/2998.
  - BFF Intake/FrontDoor/SessionOwnership/ConsoleReturn: 1319 pass, 4 skipped.
  - ADR010 + RouteAuthorizationGuard: 122.
  - jest `src/components/conversation`: 781 (25 new action, 3 new mount).
  - The full BFF suite hit its 50-min timeout and the host crashed under machine load. All 17 tests it reported failing pass on their own (252 + 226). The remainder of the suite runs in CI on the PR.

## uac-r2 ruling (2026-12-05, on 0635145c92)

- **Result:** all four points accepted as built, with no F-class finding.
  - Owner question before create: accepted. A caller flagged external resolves through the resolver to the customer business unit's team, so keep asking the resolver; never read the business unit directly.
  - Census Waived/Permanent: correct, not Routed. Revisit only if a Console request is ever filed under a secure record.
  - ConsoleReturn: the same release as 021b.
  - The FindOwnedSessionAsync and PostUploadFollowUp refactors: accepted.
- **Conditions:**
  - The upload stays allow-listed to ResolvedFallback with a non-empty container.
  - The Console door stays off. Turning it on is an owner decision, and the dev deploy goes through uac-r2 for an exact SHA.
- **Next pass:** no further uac-r2 pass unless the owner, container or release code changes.
