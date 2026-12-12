# Task 001 notes — characterization of the Message send and the email attachment read

Tests (both pass on the unmodified production code; nothing under `src/` changed):

- `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceMessageSendCharacterizationTests.cs`
- `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationServiceEmailAttachmentReadCharacterizationTests.cs`

Tasks 002 and 004 reuse sections 1 and 2.

## 1. Throw-site inventory: `DownloadAndBuildAttachmentsAsync` (email send, both callers)

`CommunicationService.DownloadAndBuildAttachmentsAsync` is called from two places: the shared-mailbox send and the send-as-user send. Each
site below is pinned for BOTH `SendMode.SharedMailbox` and `SendMode.User` (status, code, title and the identifying extensions exactly).
Caps: `MaxAttachmentCount = 150`, `MaxTotalAttachmentSizeBytes = 36,700,160` (35 MB). Ten sites, in source order:

| # | Condition | Status | Code | Title | Identifying extensions |
|---|---|---|---|---|---|
| 1 | more than 150 document ids named | 400 | `ATTACHMENT_LIMIT_EXCEEDED` | Too Many Attachments | `maxAttachments`, `requestedAttachments`. Checked before any lookup. Exactly 150 is not refused for count. |
| 2 | the `sprk_document` row read throws | 502 | `ATTACHMENT_LOOKUP_FAILED` | Attachment Lookup Failed | `failedDocumentId` (the sprk_document id), `attachmentIndex`; detail carries the id and the fault text |
| 3 | the `sprk_document` row is missing (null) | 404 | `ATTACHMENT_NOT_FOUND` | Document Not Found | `failedDocumentId`, `attachmentIndex` |
| 4 | the row has no Graph drive id and/or no item id | 422 | `ATTACHMENT_MISSING_SPE_REF` | Document Missing SPE Reference | `failedDocumentId`, `hasGraphDriveId`, `hasGraphItemId` (all four missing/present combinations pinned) |
| 5 | the pointer's container is not one the BFF may use (`RecordContainerResolver`) | 409 | `document_storage_unverified` | Document storage could not be verified | `failedDocumentId`, `attachmentIndex` |
| 6 | the SPE file-metadata read throws | 502 | `ATTACHMENT_DOWNLOAD_FAILED` | Attachment Download Failed | detail starts "Failed to retrieve metadata for document"; `failedDocumentId` is the SPE ITEM id from here on, `attachmentIndex` |
| 7 | the SPE file-metadata read returns nothing | 404 | `ATTACHMENT_NOT_FOUND` | Attachment Not Found | detail contains "was not found in SPE"; `failedDocumentId` = item id |
| 8 | running total of reported sizes passes 36,700,160 bytes | 400 | `ATTACHMENT_LIMIT_EXCEEDED` | Attachments Too Large | `maxTotalSizeBytes`, `currentTotalSizeBytes`, `failedAtIndex` (the file that crossed). A total exactly equal to the cap is not refused. |
| 9 | the content download throws | 502 | `ATTACHMENT_DOWNLOAD_FAILED` | Attachment Download Failed | detail starts "Failed to download document"; `failedDocumentId` = item id, `attachmentIndex` |
| 10 | the download returns no stream | 502 | `ATTACHMENT_DOWNLOAD_FAILED` | Attachment Download Failed | detail starts "Download returned no content for document"; `failedDocumentId` = item id |

Things task 002 must keep (they are the contract the tests pin):

- Sites 3 and 7 share the code `ATTACHMENT_NOT_FOUND`; sites 6, 9 and 10 share `ATTACHMENT_DOWNLOAD_FAILED`. Only the title, detail and
  `failedDocumentId` tell them apart, so an extraction that unifies titles or details breaks callers that read them.
- Which id `failedDocumentId` names changes at site 6: the sprk_document id before it, the SPE item id after it.
- A refusal sends nothing and writes nothing (`AssertNothingSent` in the tests).
- Success shape: one built attachment per document, in request order, with the document's file name, a content type chosen by file extension
  (matched case-insensitively; an unknown extension gives `application/octet-stream`) and the downloaded bytes; `AttachmentCount` equals the count.

Other `SdapProblemException` sites in the method: none found beyond the ten. Sites 1 and 8 are the only ones not tied to one document.

## 2. `SendMessageAsync` — what is pinned

Thread targeting (all through `SendAsync` with `CommunicationType.Message`):

- Explicit `request.ThreadId`: one update files the message into that thread, the grant is for that thread's audience, `IThreadResolver` is
  never called, no thread is created.
- No `ThreadId`, a regarding record, and a transport that returns no thread id: the key strategy skips, so the message joins the record's
  per-record default thread (Tier 2: a thread query on `sprk_isdefaultthread = true` and `sprk_regardingrecordid = <record id>`); the grant is
  `ThreadAssignment.Anchored(thread, "sprk_matter", record)`.
- Outbound Direct (exactly one internal recipient, no thread, no regarding): the pair route files it into the pair's Direct thread in one
  update that also carries `sprk_directrecipient`; the resolver is not reached.
- ACS (tests named `Acs`, removed with task 022): a transport thread id makes the key strategy group on it. A new ACS thread creates a thread
  plus a `sprk_communicationchannelref` row (`sprk_externalref` = the ACS id) and the default-thread query is never made; a known ACS thread joins
  the thread its channel-ref names.

**Correction to the brief.** The POML says a Message with a regarding record "lands in the record's default thread". That holds only when
the transport returns no thread id. With ACS the thread id is always present, so the ACS-keyed thread is used and the default thread is not.
Task 022 (native channel) therefore decides whether a native Message reaches Tier 2 at all; this is pinned by the two `Acs` tests, not by
the non-ACS default-thread test.

Call order (pinned as one exact list on the Direct pair route): `prepare` (owner decided in `BuildMessageDataverseRecordAsync`) →
transport `send` → `create sprk_communication` → thread join (`file:thread`) → join grant → `enrich` → `OwnDirectAfterContentAsync` →
`communication-arrived`.

**Order discrepancy to flag.** The brief listed `OwnDirectAfterContentAsync` BEFORE enrichment. The code (and design.md section 4.2) runs
enrichment, then the participant index, then `OwnDirectAfterContentAsync`, then communication-arrived. The part that matters for tasks 004 and 022
holds either way: the message row exists before `OwnDirectAfterContentAsync`, and attachment rows (task 004) must be written between the record
create and `OwnDirectAfterContentAsync` so they move with the message. No escalation was needed.

Record create fails after a successful send: non-fatal. The send returns `Status = Send`, `CommunicationId = null`, `From` = the sender;
nothing after the create runs (no join, enrichment, owner step or arrival); the echo is deliberately not marked (ACS, so the inbound echo persists it).

Empty body (`""` or whitespace), no attachments: 400, code `VALIDATION_ERROR`, title "Validation Error", detail "Message body is required."; nothing sent or written.

#3881 (`..._Issue3881_CurrentBehaviour_...`): a Message naming `AttachmentDocumentIds` returns success; no `sprk_communicationattachment` row is
written; the documents are never read; the persisted message has no `sprk_attachmentcount`.

## 3. Not characterizable without a production change

- "Never calls `MessageAttachmentMaterializer`": `CommunicationService` has no dependency on it today (it is registered in `CommunicationModule`
  only), so no call can be observed. The test pins the observable consequence (no attachment row, no document read). Task 004 adds the dependency.
- The participant index position in the order: with no `CommunicationParticipantIndexer` composed it does nothing, so its slot between
  enrichment and `OwnDirectAfterContentAsync` is read from the code, not asserted. The existing `DirectMessageRecipientStampTests.OwnerStep`
  tests cover "participant rows move with the message" with a real indexer.
- `OwnDirectAfterContentAsync` and the arrived producer have no seam of their own, so they are observed indirectly: the owner step's own
  "keeps its owner: no Direct message owner team is configured" debug line (written only by that step) and the producer's first re-read of
  `sprk_communication`. If either message text is reworded the order test fails loudly on the missing marker.
- The ACS echo mark (`MarkOutboundEchoProcessedAsync`) needs a scope factory; it is already pinned by the canonical `CommunicationServiceMessageSendTests`,
  so it is not repeated here.

## 4. Defects noticed (not fixed; not in scope)

- Error codes at sites 3/7 and 6/9/10 are shared, which makes them indistinguishable for a client that reads only `code` (see section 1).
  No change proposed here; task 002 must preserve them.

## 5. Review (Step 9.5): adr-check and code-review on the two test files

adr-check: ADR-038 is the governing ADR for a tests-only task. `Adr038TestBanGuardTests` passes (8 of 8). A scan of both files finds no
`Mock<HttpMessageHandler>` (B1), no typed-client wrapper mock (B2), no DI-registration test (B3), no reflection into non-public members (B8),
no `Stopwatch` / `DateTime.UtcNow` / `Task.Delay`; names follow `{Method}_{Scenario}_{Expected}` (B13). ADR-007 (Graph isolation) applies to
production code, not tests; the email file builds a `GraphServiceClient` over a `Mock<IRequestAdapter>` (Kiota's own seam). ADR-045 and ADR-046:
tests pin the one send path and keep every ACS assertion in `Acs`-named tests. Result: no violation.

code-review (scoped to the two files): no fix-now (F) finding. Known-limit (K) items:

- K1: the two files sit in `Services/Communication`, not under a KEEP path (`tests/CLAUDE.md`). The task brief fixes this location; `/test-diet` at task 090 decides
  which are maintain-class (thread targeting and call order should be, because task 022 relies on them).
- K2: the Message rig repeats part of the `DirectMessageRecipientStampTests` harness. The brief forbids editing the canonical files, so the duplication stays; a shared rig is a refactor for a later task.
- K3: the `ownDirect` order marker reads the owner step's debug text ("keeps its owner: no Direct message owner team is configured"). A reword makes the order test fail with a missing marker, which is the intended loud failure.

Test runs: the two new classes 36 of 36 pass (26 email + 10 Message). `FullyQualifiedName~Services.Communication`: 2270 of 2270 pass.

## 6. Unrelated defect found (not caused by this task, not fixed)

`dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Characterization` (the filter the POML names) also matches other projects' tests with
"Characterization" in the name: 288 tests, 4 fail, none of them from this task:
`Sprk.Bff.Api.Tests.Seam.Compose.ComposeReadFidelityHarnessSeamTests.NumberingCharacterization_{LineNumberedPleading_TodayRestartsTheListPerSection,
NdaInterruptedClauses_TodayRestartsTheListAtEachInterruption, Multilevel111_TodayCollapsesAllLevelsIntoOneFlatList,
HeadingStyleNumbering_TodayRendersNoNumericPrefixOnAnyHeading}`. Failure scenario: any run of the project's `Characterization` filter, including the task's
acceptance command, reports 4 failures although the two new files pass. Owner of the cause is the Compose read-fidelity work; not diagnosed here. To scope
a run to this task use `--filter "FullyQualifiedName~CommunicationServiceMessageSendCharacterizationTests|FullyQualifiedName~CommunicationServiceEmailAttachmentReadCharacterizationTests"`.
