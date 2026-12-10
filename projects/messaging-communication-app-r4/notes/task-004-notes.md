# Task 004 — Message send: pre-flight and materialize (#3881)

Rigor FULL. Executed by an implementer sub-agent; `/conflict-check` was run by the main session before the task started.
Nothing is committed: the main session commits, opens the PR and holds the merge until #3880 is on master (POML trigger 3).

## 1. Files

| File | Change |
|---|---|
| `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` | `SendMessageAsync` (about lines 958–1200): body rule, pre-flight, transport and stored body, materialize step, response fields, #3903 detail. Below 5084: `AttachmentSourceCaps.Message`, the K3 check in `CheckAttachmentSourcesAsync`, three new private helpers next to `InferContentType`, and the `.md` mapping (K4) |
| `src/server/api/Sprk.Bff.Api/Services/Communication/Models/SendCommunicationResponse.cs` | Additive `AttachmentsNotAttached` (omitted when null) and the `AttachmentNotAttached` record |
| `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceMessageAttachmentSendTests.cs` | New, 16 tests |
| `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceMessageSendCharacterizationTests.cs` | #3881 test flipped; optional `scopeFactory` on the rig |
| `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/SpeScopeFactoryStub.cs` | Optional 4th parameter: the scope can serve a `MessageAttachmentMaterializer` |
| `tests/integration/contract/Api/Communication/CommunicationRecordAuthorizationContractTests.cs` | One Message-specific 403 test (criterion 128) |

No diff in `MessageAttachmentMaterializer.cs`, `MaterializeAttachmentRequest`, the csproj or `Infrastructure/DI/` (the materializer
is already registered Scoped, `CommunicationModule.cs:252`). Inside PR #3907's range (master 293–4620) the only hunks are inside
`SendMessageAsync`, which the brief allows. Nothing else in that range changed.

## 2. Send flow (as built)

1. Validation: an empty body is refused with 400 `VALIDATION_ERROR` "Message body is required." **only when no attachment is named**
   (FR-08).
2. Sender, `BuildMessageDataverseRecordAsync`, and the one-to-one Direct-team refusal are unchanged.
3. **Pre-flight** (`PreflightMessageAttachmentsAsync`): `CheckAttachmentSourcesAsync(ids, AttachmentSourceCaps.Message)` with no
   `onChecked` callback. It reads no bytes, and any refusal throws, so nothing is sent or written. A comment marks the single
   `SECURE-SOURCE HOOK` where task 005 (FR-09) plugs in.
4. **Bodies**:
   - Transport text: `{body}\n\nAttached: a.pdf, b.md`, or the line alone when the body is empty. The transport request also gets
     `AttachmentDocumentIds = null` (NFR-03). ACS sends `ChatMessageType.Text`, so the line is not HTML-encoded.
   - Stored `sprk_body`: the user's body unchanged. For an empty body it is the line, HTML-encoded when `BodyFormat` is HTML.
5. Send through the dispatcher, unchanged (ADR-045). Then `CreatePreparedRecordAsync` and the echo mark, unchanged.
6. **Materialize** (`MaterializeMessageAttachmentsAsync`), when a record exists:
   - It uses one async scope, resolving `SpeFileStore` and `MessageAttachmentMaterializer`.
   - Per file: a unique stored name (`SpeUploadPath.UniqueFileName`, see §8), then `ReadAttachmentSourceAsync`, then
     `MaterializeAsync(CommunicationId, RequestedBy = caller, FileName, ContentType, Content, CorrelationId)`.
   - It never throws. A failure is logged as a warning (DocumentId, FileName, Reason, CommunicationId, CorrelationId) and
     collected, and the next file continues.
   - With no record, every file is reported as `MESSAGE_NOT_RECORDED` and nothing is read.
7. Thread resolution (Direct join and grant), enrichment, the participant index, `OwnDirectAfterContentAsync` and
   `communication-arrived` are unchanged and all run **after** step 6 (NFR-01: `DirectThreadAccessService` 340–343 covers the rows by
   `sprk_relatedcommunication`).
8. Response: `attachmentCount` = files attached; `attachmentsNotAttached` lists the rest and is omitted when empty.

Order deviation from design.md §4.2: the echo mark stays where it was (before materialize, inside the record-create block); the
design lists it in "the rest". Keeping it there means the ACS echo cannot double-persist the message while materialize runs.

## 3. Outcomes

| Case | Result | Sent | Written |
|---|---|---|---|
| No attachment named | exactly as before | yes | as before |
| Filter denies a named document | 403, the filter's code | no | nothing |
| Pre-flight refusal | the email path's status and code: 404 `ATTACHMENT_NOT_FOUND`, 422 `ATTACHMENT_MISSING_SPE_REF`, 409 `document_storage_unverified`, 415 `ATTACHMENT_TYPE_NOT_ALLOWED`, 413 `ATTACHMENT_TOO_LARGE`, 400 `ATTACHMENT_LIMIT_EXCEEDED` (count, total) | no | nothing |
| Every file stored | success, `attachmentCount` = n, no `attachmentsNotAttached` | yes | message, plus one `sprk_document` and one `sprk_communicationattachment` per file |
| Some files not stored | success, those files listed | yes | the rows of the stored files |
| Record create fails (existing non-fatal path) | success, every file listed as `MESSAGE_NOT_RECORDED` | yes | none; nothing read |
| Unexpected fault (non-`SdapProblemException`) | 500 `CHANNEL_SEND_FAILED`, fixed detail with the correlation id | — | — |

## 4. Response contract for task 010

```json
"attachmentCount": 1,
"attachmentsNotAttached": [
  { "documentId": "<sprk_document id from attachmentDocumentIds>", "fileName": "Notes.md", "reason": "ATTACHMENT_UPLOAD_FAILED" }
]
```

- The field is omitted (not `null`) when every file was attached, for every email send, and for a send with no attachment, so
  existing response bodies are byte-identical.
- Reason codes:
  - `MESSAGE_NOT_RECORDED`: the record was not created.
  - `ATTACHMENT_NOT_STORED`: an unexpected fault; the log has the detail.
  - `ATTACHMENT_DOWNLOAD_FAILED`: the source bytes could not be read.
  - Otherwise, the code the materializer refused with (`errorCode` on its problem), for example `ATTACHMENT_UPLOAD_FAILED`,
    `ATTACHMENT_TOO_LARGE` or an owner refusal code.
- A client treats any unknown reason as "not attached" and keeps that upload.
- Client: an attachment-only send posts `body: ""` (or whitespace) with `attachmentDocumentIds`.

## 5. Decided inputs: how each was resolved

- **Caps** (`AttachmentSourceCaps.Message`):
  - 150 files and 36,700,160 bytes in total, the email limits;
  - plus `MessageAttachmentMaterializer.MaxAttachmentSizeBytes` (25 MB) per file;
  - plus `AllowedContentTypes.Contains`.
  The POML's "a 6th document" case is replaced, per the brief, by 151 documents.
- **K3: fail closed.** With a per-file cap set, a file whose size SPE does not report is refused 413 `ATTACHMENT_TOO_LARGE`, with
  the detail "has no reported size" and `maxFileSizeBytes` (no `fileSizeBytes`). The email path sets no per-file cap, so it still
  counts an unreported size as 0, as before. (Fail closed rather than reading the true size: reading it would mean downloading
  before the send, which FR-05 forbids.)
- **K4:** `InferContentType` maps `.md` to `text/markdown`. Declared email change: an email's `.md` attachment and its `.eml` embed
  now carry `text/markdown` instead of `application/octet-stream`. The email characterization tests are unchanged and green.
- **#3903:** the `SendMessageAsync` catch now returns "An unexpected error occurred while sending the message. Correlation id: {id}."
  The exception is logged only. The wording does not claim the message was not sent, because the catch also covers a fault after
  the transport accepted it. No test pinned the old text. `MessagingChannelSender.cs:105,123` are left for task 023 (D2).

## 6. Characterization flips

- `SendMessage_NamingAttachmentDocumentIds_Issue3881_CurrentBehaviour…` becomes
  `SendMessage_NamingAttachmentDocumentIds_Issue3881_ChecksThemBeforeTheSend_AndAnUnknownOneRefusesTheWholeSend`: 404
  `ATTACHMENT_NOT_FOUND`, one document lookup, no send, nothing created, events `["prepare"]`.
- The empty-body test (`SendMessage_WithAnEmptyBodyAndNoAttachments_Is400…`) needed no edit. Task 001 already scoped it to "no
  attachments", the case that still refuses. The with-attachment half is the new attachment-only test.

## 7. BFF obligations

- **Placement:** in the BFF. The change extends `SendMessageAsync`, the single send path (ADR-045). It is request-bound work with no
  queue, schedule or separate scaling need (no ADR-052 signal), has no AI dependency (the `PublicContracts` facade does not apply),
  reads SPE only through `SpeFileStore` (ADR-007), and resolves Scoped services through the existing scope factory (ADR-010).
- **§11, new surface: `SendCommunicationResponse.AttachmentsNotAttached` and `AttachmentNotAttached`:**
  1. *Existing:* `AttachmentRecordWarning` (one email-only string) and `AttachmentCount`.
  2. *Extension:* the field extends the existing response. A single string cannot say which file failed and why, so it cannot
     drive the composer's per-file state.
  3. *Cost of doing nothing:* a file that fails after the send disappears with no signal (#3881, FR-07), and task 010 cannot keep
     that upload.
  The three private helpers and `AttachmentSourceCaps.Message` are modifications inside existing classes, with no new service,
  interface, registration or endpoint.
- **Publish size** (method of task 002: fresh detached worktrees at short paths, `dotnet publish -c Release … -o <wt>\deploy\api-publish`,
  `Compress-Archive -CompressionLevel Optimal`, PDBs included; both worktrees removed with `Remove-WorktreeSafe.ps1`):

  | Side | Files | Zip |
  |---|---|---|
  | origin/master `07807aec50` | 186 | 42.11 MB (44,157,664 bytes) |
  | branch `9d85964bf4` + task 004 | 186 | 42.09 MB (44,138,581 bytes) |

  The delta is −19,083 bytes (−0.02 MB) and the file counts match. The branch is behind master, so the negative figure is drift; the
  change itself adds about 0 MB. That is well under +5 MB and the 55 MB and 60 MB thresholds.
- **Packages:** no package added (csproj diff empty). `dotnet list … package --vulnerable --include-transitive`: "no vulnerable packages".

## 8. Tests

| Run | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api/` | 0 warnings, 0 errors |
| `FullyQualifiedName~Services.Communication` | 2296 of 2296 pass (2280 before plus 16 new) |
| Filter contract (`CommunicationRecordAuthorizationContractTests`, incl. the new Message 403), `CommunicationSendContractBaselineTests`, `CommunicationServiceEmailAttachmentReadCharacterizationTests` (unedited) | 229 of 229 pass |
| `tests/Spaarke.ArchTests` | 3088 of 3088 pass |

**Fails before, passes after.** With HEAD's `CommunicationService.cs` copied back, 17 of the 26 new and characterization tests failed
(all 16 new tests and the flipped #3881 test); the 9 unchanged 001 tests passed. The current file was then restored.

**Seeding proofs.** Each mutation was built and run against a copy, then restored and checked byte-identical:

| Mutation | Test that fails |
|---|---|
| Materialize moved after `OwnDirectAfterContentAsync` | `…WritesItsRowsAfterTheRecordAndBeforeTheJoinAndTheDirectOwnerStep` (criterion 130) |
| `.md` mapping removed | `…WithTwoValidAttachments_MaterializesBoth…` |
| K3 check disabled | `…NamingAFileWithNoReportedSize_Is413…` |

**Tests beyond the POML's list** (criterion 138):
- No reported size: proves K3.
- Same-name files: proves the collision fix below.
- #3903: proves the fixed detail.

**Same-name collision:** the materializer's upload path is `{communicationId:N}_{name}`, and the upload is a path-keyed PUT that
replaces silently. Without unique names, the second "Contract.pdf" would overwrite the first one's bytes under both rows. The stored
names are therefore "Contract.pdf" and "Contract (2).pdf".

## 9. Review (code-review and adr-check on the changed files)

**F-class, fixed:**
- F3: the first #3903 wording ("could not be sent") was false when the fault came after the transport accepted the message. It is
  now neutral (§5).

**K-class:**
- K1: the new test file lives in the grandfathered `tests/unit/.../Services/Communication/` folder, because the POML's
  `<outputs>` fixes the path. The KEEP-path coverage added here is the contract 403 test. `/test-diet` at 090 decides whether an
  `Issue3881_*` regression file under `tests/integration/regression/` replaces it (ADR-038).
- K2: the Message record does not set `sprk_hasattachments` or `sprk_attachmentcount`, which email and inbound ACS do. Nothing on
  the read side gates on them. If a list view wants a paperclip, that belongs to task 010 or 011.
- K3: a cancellation during materialize reports the remaining files as `ATTACHMENT_NOT_STORED`. The message is already sent, and the
  enrichment step uses the same broad catch.
- K4: the materialize step reads each file into memory (at most 25 MB per file, and 35 MB in total per send), the same as the email
  path's attachment read.

**adr-check:** ADR-045 (one send path, no new endpoint), ADR-002 (the materializer is the only writer), ADR-007, ADR-008 (the
filter authorizes ids; contract test added), ADR-010 (no new interface or registration) and ADR-019 (ProblemDetails, fixed
detail) all comply. ADR-038 is K1 above.

**Out-of-scope defects (same class as #3903; reported, not fixed here):**

| Site | Reached by | Failure scenario | Why not here |
|---|---|---|---|
| `CommunicationService.cs` 5311 (`ATTACHMENT_LOOKUP_FAILED`) and 5391 (`ATTACHMENT_DOWNLOAD_FAILED` metadata) | the email send **and now the Message pre-flight** | A Dataverse or Graph fault while checking a named document puts its raw `ex.Message` (for example an upstream 401 or throttling text) into the 502 detail | The email characterization tests pin that the detail contains the exception text (`Contain("graph down")`), so fixing it is a deliberate email-contract change |
| `CommunicationService.cs` 3051, 3442 (email send catch, OBO) | email send | The same as #3903, on the email path | Inside PR #3907's range |
| `MessagingChannelSender.cs` 105, 123 | Message send | The provider's message reaches the client | Task 023 (D2) |

Site 5538 (download) is caught by the materialize step and becomes a reason code, so on the Message path it does not reach the
client. The main session should file the 5311/5391 and 3051/3442 sites (extend #3903 or open a new issue, and add a row in
`defer-issues.md`).

## 10. Review fix round 1

Five review findings fixed. Code: `CommunicationService.cs` only inside `SendMessageAsync` and the attachment helpers (line 5103 and later). Not touched: lines ~290-4620 outside `SendMessageAsync`, `MessageAttachmentMaterializer.cs`.

| # | Finding | Fix |
|---|---|---|
| 1 | Raw `ex.Message` in the 502 detail (#3903, ADR-019) | `CheckAttachmentSourcesAsync` lookup (`ATTACHMENT_LOOKUP_FAILED`) and metadata (`ATTACHMENT_DOWNLOAD_FAILED`), and `ReadAttachmentSourceAsync` download (`ATTACHMENT_DOWNLOAD_FAILED`), now return fixed text ("Failed to ... document '{id}'."); code, status, id and extensions are unchanged; `ex` stays in the log. One shared helper, so it applies to both email and Message. No other `ex.Message` is inside the helper range. |
| 2 | Cancellation after a successful send | `SendMessageAsync` uses `afterSendCt = CancellationToken.None` (the email send's idiom) for the record create, the echo-dedup mark and the materialize step (the mark is included: with a cancelled token it would fail, and the echo would then persist a second record). |
| 3 | `failedDocumentId` inconsistency | The new 413 (no reported size, over per-file cap) and 415 refusals put the `sprk_document` id under `failedDocumentId`. The pre-existing metadata-fault and not-in-SPE refusals still name the SPE item id (email contract, pinned by the email characterization tests); not changed. |
| 4 | Duplicate ids | `PreflightMessageAttachmentsAsync` de-duplicates `AttachmentDocumentIds` (OrdinalIgnoreCase, first occurrence and order kept) before the check. The authorization filter still sees the request's original list. |
| 5 | Long fallback line | `AttachedFallbackLine` lists at most 10 names, then ", and N more" (`MaxNamesInFallbackLine`). Files are still all attached; the stored empty-body line is bounded too. |

**Existing tests changed, and why**
- `CommunicationServiceEmailAttachmentReadCharacterizationTests`: three tests (lookup fault, metadata fault, download fault; each in both send modes) asserted `Contain("dataverse down" / "graph down" / "spe down")`. They now assert the prefix, status, code and `failedDocumentId` as before and that the exception text is ABSENT. This is the deliberate email-contract change the #3903 fix needs.
- `CommunicationServiceAttachmentCheckTests`: the 413 and 415 tests asserted `failedDocumentId == ItemId`; they now assert the `sprk_document` id (fix 3).
- `CommunicationServiceMessageAttachmentSendTests` rig: the Dataverse create and SPE download doubles now throw on a cancelled token, as the real calls do; `RecordingSender.AfterAccepted` hook added.

**New tests** (all in `CommunicationServiceMessageAttachmentSendTests`): cancelled-after-send still produces the record and the attachment rows; 413/415/no-size name the document id; the same document named three times (one upper-cased) is stored once; 13 files give a line of 10 names and "and 3 more"; a Message pre-flight lookup fault returns a fixed detail.

**Seeding proof.** All five fixes were reverted in a copy of `CommunicationService.cs` (afterSendCt back to `ct`, `{ex.Message}` back, the three `failedDocumentId` back to `itemId`, `Distinct` removed, line unbounded), built, and the three test classes run: 13 failed (the 5 new fix tests, the new Message lookup-fault test, the 2 updated check tests and the 6 updated email characterization cases), then the good file was restored (byte-identical copy) and the suite is green.

**Results.** Build 0 warnings, 0 errors. `FullyQualifiedName~Services.Communication`: 2301 of 2301 pass (2296 before plus 5 new). `CommunicationRecordAuthorizationContract`: 193 of 193 pass.

**Not fixed, still open:** `CommunicationService.cs` 3051 and 3442 (email send catch, `Unexpected error: {ex.Message}`; inside PR #3907's range) and `MessagingChannelSender.cs` 105 and 123 (task 023). The notes' §9 row for 5311/5391 is now closed by fix 1.
