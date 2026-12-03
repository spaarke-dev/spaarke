# 021c — generic upload picker and multi-document run: design

> Draft 2026-12-02 for the owner's OK (architecture agent, opus; main session). Line numbers are at `7f7362b693`. All server paths are under `src/server/api/Sprk.Bff.Api/`. Owner decisions: notes/decisions.md, last rows.

## 0. Shape
- The external SPA creates the request (unchanged) and uploads the files (unchanged route).
- It then calls a new **per-file classify** route for each file and shows a picker table. **Submit** posts the ticked ids.
- The server validates the ticked ids and starts ONE run with them as **subjects**.
- The run classifies each document, unless a server-written cache entry exists.
- It routes **once per run** and runs the harness **once per subject**. Every per-subject key follows one convention: `name` for subject 0, `name@k` for k ≥ 1.
- There is one approval and one return.
- With N = 1, every key, id and stored state is byte-identical to today.

## 1. API (external plane)
**Classify:** `POST /api/v1/external/servicerequests/{id}/documents/{documentId}/classification`. One file, synchronous.
- **Response:** 200 `{documentId, status: classified|unreadable|unavailable, typeKey, typeLabel, confidence, suggested}`. The model's reasoning is never returned (ADR-015).
- **Gates, reused and not weakened (ADR-008):**
  - `CallerPrincipalAuthorizationFilter`;
  - `RequireWorkforceCeiling(WorkforceRoleCeilingGate.UploadServiceRequestDocument)` (`WorkforceRoleCeilingGate.cs:94`);
  - the record gate `RightsForDocumentParentAsync` (`ExternalProjectDataEndpoints.cs:1517`). It goes from private to internal with no behaviour change, and requires **Create**.
- **Document gate:** a new store read, `IntakeRunStore.IsRequesterContentAsync(requestId, documentId, requesterContactId)`. It requires the document to be active, filed on the request, and `sprk_createdbycontact` = the requester, which excludes run outputs. A refusal is 404.
- **Request gate:** the request type must have a classifier (r1: NDA Assessment), else 409 `EXT_INTAKE_NO_CLASSIFIER`. The door must be on, else 409 `EXT_INTAKE_DOOR_OFF`. The request must have no current run, else 409 `EXT_INTAKE_ALREADY_SUBMITTED`.
- **Synchronous, with a 60 s budget.** Past the budget the status is `unavailable`. The SPA runs at most 3 calls at a time. This follows the Console gate's one-file pattern (`useAgreementReviewGate.ts:325-340`).
- **Rate limit:** `RequireRateLimiting("ai-batch")`, 20 per minute per user. Text comes from `IntakeContentTextReader` with its cap.
- **Kill switch:** the existing `IntakePipeline:Doors:FrontDoor`.
- **Classification cache: Redis, not Dataverse.**
  - The key is tenant + document id + SPE eTag + classifier key + registry hash, built by the central key builder (ADR-009/014). TTL 24 h.
  - Not `sprk_document`: it would put a new column on a hot shared table for a short-lived hint.
  - Not the run: the run does not exist before Submit.
  - At Submit, the server copies cache hits into the run state. The client sends ids only, and a cache miss means the run classifies that document itself.

**Submit:** `POST /api/v1/external/servicerequests/{id}/submit`, body `{subjectDocumentIds: Guid[]}`.
- **Response:** 202 `{runId}`.
- **Gates:** the same filter and record gate (Create), `RequireWorkforceCeiling(SubmitServiceRequest)` (`WorkforceRoleCeilingGate.cs:74`), `RequireRateLimiting("dataverse-query")`.
- **Validation:** 1..`MaxSubjectsPerRun` distinct ids, each passing `IsRequesterContentAsync`. The type must have a classifier and the door must be on. Anything else is 400 or 409, and nothing is written.
- **Idempotency:** the run id is `RunIdFor(requestId, "frontdoor")`. A repeat with the same set returns 202 and the same run. A different set returns 409.

**§11:**

| Surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| Classify route | `IAgreementAi.ClassifyAsync`, the run's Classify stage (`IntakeRunJobHandler.cs:263-294`) | No external AI route exists on a request. The service is extended, not copied | The requester cannot see or pick which file is the NDA |
| Submit route | the create route (`ExternalIntakeEndpoints.cs:117`) | The create runs before any upload, so it cannot carry a selection | Nowhere to fix the selection; the run would start on upload (owner rejected) |
| `IntakeSubjectClassifier` (new, `Services/Intake/`) | `IAgreementAi`, `IntakeContentTextReader` | It wraps both and adds the cache, the registry label and a per-request-type map. The run's Classify stage uses it too | Two classify paths (picker and run) that can disagree |

No interface yet (ADR-010): a request-type → classifier map with one entry (agreement-classify, subDomain `nda`).

**Console (task 022):** `POST /api/intake/requests` takes the same `subjectDocumentIds` and uses the same submit service (pass key `console`). The Console table reuses `useAgreementReviewGate.ts` `runClassify`, which does not fill the cache, so the run classifies again.

## 2. Submit, server side
- `FrontDoorIntake.OnDocumentUploadedAsync` (`FrontDoorIntake.cs:92`) becomes `SubmitAsync(requestId, caller, subjectIds, correlationId, ct)`. It reuses `StartRunOnceAsync` (:106-182): create, send, marker, hold on a failed send.
- **Delete the upload trigger** (`ExternalProjectDataEndpoints.cs:2260-2271`). The upload route returns to its pre-021 behaviour, which removes 021a findings 1, 2 and 5 at the source.
- **Inside `SubmitAsync`, still fix 021a findings 1 and 2:** a failed hold write releases the claim, and once the run id is known the outer catch holds the run.
- **Create columns move from the create to Submit** (Q3). The create returns to its pre-021a payload, and `IntakeColumnsFor` is removed (`ExternalIntakeEndpoints.cs:300`), which removes finding 4. Submit writes stage Submitted, channel FrontDoor and send-email-updates, then creates the run. This is retry-safe.
- **Finding 3:** `appsettings.json` sets `IntakePipeline:Doors:FrontDoor=false`. Dev turns it on with an App Service setting.
- **Run create:** `ContentDocumentIds` = the ticked ids plus the requester's other documents (listed only). New `SubjectDocumentIds` = the ticked ids. New `Classifications` = the cache hits.
- **A failed send** holds the run with `intake.enqueue_failed`. The route still returns 202, and admin re-drive (023) recovers it.

## 3. Run changes (N = 1 unchanged)
- **State** (`IntakeRunContracts.cs:174-216`): add `SubjectDocumentIds: List<Guid>?` and `Classifications: Dictionary<Guid, IntakeClassification>?`. `Classification` stays as subject 0's value. Old stored states, with null fields, behave exactly as today.
- **`IntakeSubjectKeys.Scope(name, k)` / `Split(key)`.** `OperationOfStep` and `IsRepairStep` (`Engine/IntakeEngineContract.cs:29`, :50) call `Split` first. The run-wide attempt numbering (015b-3a) keeps keys unique.
- **Store** (:245-260): verifies the subjects, or all content when there are no subjects.
- **Classify** (:263-294) works per document. It skips any document already in `Classifications` and writes one result per document. When there are no fixed subjects, it selects them (§4). A fixed subject below the threshold is **listed instead** (Q1).
- **Route** (:509-537) runs per run. No subject at all → triage with today's codes.
- **Harness loop** (:338-406) is step-major: for each step, for each subject k. The key is `Scope(step, k)`. The harness gets `Content = [subject k]`, `IntakeHarnessRequest.Subject = k`, and the completed steps of subject k with the suffix stripped. Completing a stage requires every subject's keys. There is one Awaiting slot, so subjects run one after another.
- **NDA harness:** every `DeterministicId(request.RunId, X)` (:1107, :1114, :1122, :1344, :1453, :1469) and the upload path use `Scope(X, request.Subject)`. `OutputDocumentIdFor(runId, role, subject = 0)` (:1429). Each subject gets its own `sprk_analysis` and clause table. Update the 030b G5 ArchTest entry.
- **Persist** (:408-440) runs per subject and merges. Keys become `Scope(role, k)`. `RefusedEdits` entries gain an optional `Subject`, with a cap of 25 per run and the exact count kept.
- **Approval:** still one Signal. `IntakeRefusedEditsView` passes the subject, and `FoundStep.tsx` labels "Document k+1" only when a subject is present.
- **Return** (`FrontDoorReturn.cs:223-232`) iterates the keys, splits them, filters by `ReturnRoles`, and checks each id against `OutputDocumentIdFor(runId, role, k)`. It writes one transaction of 2N rows and one message. The **author is the shared legal mailbox**.
- **Status emails:** unchanged; they are per request.
- **State size:** `MaxStateLength` is 10 000 (`IntakeRunStore.cs:84`), and each subject adds about 1.5 KB. `IntakePipeline:MaxSubjectsPerRun` defaults to 3 (Q2). A test checks that 3 subjects with 25 refused edits fit. *Superseded by the task 021 review F1 fix (owner 2026-12-03):* the column is 20 000, and the stored form (step references relative to the run's staging root, refused edits grouped by subject and source, empty collections not written) keeps the realistic three-subject worst case under 9 500 characters (measured 9 460, 9 480 before the relaxed encoder; the worst-case seam test pins it under 9 600, the legacy 10 000 less a 400 margin), so an environment whose column is still 10 000 works; `NdaIntakeHarnessSubjectTests` pins both.

## 4. Email and Copilot (later phases): server selection, no picker
- Runs are created with `SubjectDocumentIds = null`, and Classify classifies every content document.
- **Subjects:** documents where the request type's subDomain is at or above the threshold (the registry row's `sprk_confidencethreshold`, else `EffectiveTriageConfidenceThreshold`), in filing order, up to `MaxSubjectsPerRun`.
- **The other documents** are listed only.
- **No subject** → triage. **Over the cap** → triage `intake.triage.too_many_subjects` (Q2).

## 5. SPA (external, shared with r4)
- **New shared component** `DocumentSubjectPicker` in `@spaarke/ui-components` (ADR-012). Columns: file, type, confidence, status. Use `DataGrid/DataGridExternalHost.tsx` if it takes in-memory rows, otherwise a Fluent v9 `Table` with `useTableSelection`.
- **Reuse** `FileUpload/FileUploadZone.tsx` and `UploadedFileList.tsx`, as in `InvoiceSubmissionWizard`.
- **`NdaAssessmentWizard.tsx`** (review path) gains two steps: "Documents" and "Choose what Legal reviews".
  - Entering the second step creates the request once, uploads each file once, then classifies them.
  - `canAdvance` (`wizardShellTypes.ts:136`) requires every row to be settled and at least one tick.
  - Finish calls submit.
- **Client:** `classifyDocument` and `submitForReview` in `intake-client.ts`.
- **Door off** (409) shows today's success screen.
- **r4:** no open PR on these files. Tell r4 about the new component and routes. `DocumentUploadPage` is untouched.

## 6. Task split (about 40–60 steps each)

| # | Piece | Depends on | uac-r2 review |
|---|---|---|---|
| 021c-1 | State fields, `IntakeSubjectKeys`, engine `Split`, per-document Classify with selection, Route per run, step-major loop. Tests at N = 1 (unchanged) and N = 2 | — | no |
| 021c-2 | NDA harness subject scoping, merged Persist, refused `Subject` and cap, state-size test, G5 guard | 1 | light |
| 021c-3 | Return over N subjects, refused-edits view and FoundStep label, return author = shared mailbox | 2 | **yes** |
| 021c-4 | `IntakeSubjectClassifier`, Redis cache, classify route, `IsRequesterContentAsync`, gate helper made internal | — (parallel to 1) | **yes** |
| 021c-5 | Submit route, `SubmitAsync`, upload trigger removed, create columns moved to Submit, appsettings door off, 021a findings 1–4 | 1, 4 | **yes** |
| 021c-6 | `DocumentSubjectPicker`, the wizard steps, client functions, component tests | 4, 5 (contract) | no |

## 7. Owner questions and risks
- **Q1.** A ticked file the classifier does not rate as an NDA: list it and do not review it (recommended), or review it anyway?
- **Q2.** Maximum 3 subjects per run (state column size). The picker blocks a 4th. Email over the cap goes to triage (recommended) or reviews the first 3?
- **Q3.** Move the intake columns from the create to Submit (recommended), so an abandoned wizard leaves a plain request?
- **Q4.** Request types without a classifier yet (Invention, Trademark, Policy): hide the picker (recommended), or show the table with the profile's generic type and nothing pre-ticked?
- **Risk:** subjects run one after another, so 3 NDAs take about 3× the engine time.
- **Risk:** it is unverified that `CommunicationService` can post as the shared mailbox; 021c-3 checks this first.

## 8. Contract after the owner's answers (2026-12-02; binding for 021c-4, 021c-5, 021c-6)
**Classify:** `POST /api/v1/external/servicerequests/{id}/documents/{documentId}/classification`. The response is 200:
```json
{ "documentId": "guid", "status": "classified|unreadable|unavailable",
  "typeKey": "nda|msa|...|null", "typeLabel": "Non-Disclosure Agreement|Contract|...|null",
  "confidence": 0.0-1.0 | null, "matchesRequestType": true|false, "suggested": true|false,
  "source": "classifier|profile" }
```
- **Request type with a classifier (r1: NDA Assessment):**
  - `source` = `classifier`;
  - `matchesRequestType` = the document is the request type's subDomain at or above the threshold;
  - `suggested` = `matchesRequestType`.
- **Request type with no classifier (Q4):**
  - `source` = `profile`, with `typeLabel` = the generic document type from the upload profile (null while the profile is not ready);
  - `confidence` = null and `matchesRequestType` = false;
  - `suggested` = false (nothing pre-ticked).
- The `EXT_INTAKE_NO_CLASSIFIER` 409 is DROPPED: every type gets the table.

**Submit:** `POST /api/v1/external/servicerequests/{id}/submit`. The body:
```json
{ "subjectDocumentIds": ["guid", ...],
  "assertions": [ { "documentId": "guid", "reason": "string <= 150 chars, optional" } ] }
```
- **Note length (task 021 review F1, owner 2026-12-03; rule revised 2026-12-03):** a note is stored whole or refused, never trimmed on the route's path. The limit is the stored bound, `IntakeRunState.MaxStoredAssertionReasonLength` = 150 (`FrontDoorIntake.MaxAssertionReasonLength`), measured one way everywhere: the length of the trimmed note's JSON string form without the quotes (`IntakeRunState.StoredReasonLength`). The state serializer uses the relaxed JSON encoder (the state is stored in a Dataverse column, never in HTML), so an apostrophe, `&`, `<`, `>`, `+` and a non-ASCII letter count 1 and only a quote, a backslash or a control character counts more (2 or 6). The submit route answers 400 `EXT_INTAKE_SUBJECTS_INVALID` for a note over 150 by that measure, so `BoundReason` never cuts a note the route accepted (it stays as the defensive bound for other callers). The picker (`MAX_REASON_LENGTH`, counter "n / 150") and the SPA (`MAX_ASSERTION_REASON_LENGTH`) count with `JSON.stringify(text.trim()).length - 2`, the same measure; the picker keeps typed input within it and the SPA refuses a longer note before it sends. One divergence stays, and the server is the authority: a character outside the Basic Multilingual Plane (an emoji) is stored as two six-character escapes (12), which the clients count as 2, so such a note can pass the client and be refused by the server with the same 400. Rows stored before the encoder change hold `'`-style escapes and read back unchanged.
- `subjectDocumentIds` holds 1–3 ids (Q2).
- `assertions` is optional, with at most one entry per ticked document whose classification did not match. The reason is free text from the requester explaining why it is the review type (Q1).
- The server re-derives the match itself and never trusts the client's view of the classification.
- The reason is stored as a classifier signal through the existing AI feedback capture (`IFeedbackService` / `IPreferenceMemoryCapture`; 021c-4/5 decide the exact sink). It is data, never shown to another user, and never put in a prompt without review. Log the ids only.
- Response: 202 `{ "runId": "guid" }`.
- Errors (ProblemDetails, ADR-019): 400 `EXT_INTAKE_SUBJECTS_INVALID` (count 0 or above 3, duplicates, or an unknown document); 409 `EXT_INTAKE_DOOR_OFF`; 409 `EXT_INTAKE_ALREADY_SUBMITTED` (a different set after a run exists); 404 (record gate).

**Picker UX (021c-6):**
- One row per file: name, type label, confidence, and status. A spinner shows while the row is pending; "Couldn't classify" shows for unreadable or unavailable.
- Rows with `suggested` = true are pre-ticked.
- Ticking a row with `matchesRequestType` = false on a classifier type shows an inline warning: "Not recognised as a {request type} — it will still be reviewed", and an optional "Why is this a {request type}?" text box.
- Finish needs every row settled, 1–3 ticks, and the warning acknowledged by the tick itself (no extra dialog).

**Coordination (spa-r4, 2026-12-02):** r4 has no open or planned changes to NdaAssessmentWizard.tsx, intake-client.ts, ExternalIntakeEndpoints.cs or ExternalProjectDataEndpoints.cs, and is closing. Constraint for 021c-5: do NOT change the document delete route or its error codes (r4's DetailDocumentsDelete.test.tsx relies on the 409 has_related_records path). A reviewed subject gets related rows, so its delete takes that existing 409. Tell spa-r4 before adding any new error.
