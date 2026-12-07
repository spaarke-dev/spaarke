# Messaging Communication App R4 — Message Attachments (design)

> **Status**: design draft, 2026-12-07. The owner's decisions in §9 are pending; next step is `/design-to-spec`.
> **Requested by**: the owner, 2026-12-07 (referred here by unified-access-control-r2 as out of its scope).
> **Predecessors**: `projects/messaging-communication-app-r1`–`r3`. r3 task 042 built email attach-on-compose and the
> attachment chips this project reuses.
> **Issues**: #3881 (Message send silently drops `attachmentDocumentIds`, fixed here), #3880 (message attachments follow
> their message's filing, owner ruling, built by spaarkeai-word-add-in-r1).
> **Binding constraints**: root `CLAUDE.md` §6 (escalation), §10 (BFF hygiene; `.claude/constraints/bff-extensions.md`),
> §11 (reuse); ADR-045 (one send path, channel seams), ADR-046 (ACS messaging channel), ADR-007 (SpeFileStore), ADR-008
> (endpoint-filter authorization), ADR-012 (shared components stay context-agnostic), `docs/standards/CHAT-ATTACHMENT-POLICY.md`.

---

## 1. Problem

A Spaarke Message is an ACS chat message: `sprk_communication` with `sprk_communicationtype` = Message, shown in the
shared `ConversationView`. A user cannot attach a file to one, and a recipient cannot open one:

| Gap | Where (origin/master `7639101098`) |
|---|---|
| The in-conversation composer has no attach control | `ConversationView.tsx` `ConversationComposeBar` (~453-629): text only; sends `{communicationType:'message', threadId, body}` |
| The BFF drops attachments on a Message send (#3881) | `CommunicationService.SendMessageAsync` (952+) never reads `request.AttachmentDocumentIds`, yet the send filter has already authorized them, so the client gets a success for files that went nowhere |
| A message body is mandatory | `SendMessageAsync` 960: an attachment-only message is refused |
| No host can open an attachment in a conversation | `MessageAttachments.tsx` renders an Open button only when the host wires `onOpenAttachment`; none of the three conversation hosts does (workspace widget, PCF modal, conversation code page) |
| The message-attachment materializer has no production caller | `MessageAttachmentMaterializer.cs` (registered `CommunicationModule.cs:252`) |

## 2. What already exists and is reused (§11)

| Piece | Reused as |
|---|---|
| Local file gate: 25 MB per file, MIME allow-list (`validateLocalAttachmentFile`, `EmailComposer.reducer.ts:58,80`) | The same function gates the message composer; no second policy surface |
| Local upload → record-less `sprk_document` (`onUploadLocalAttachment` → `createXrmEmailComposeHandlers.ts:342`: `PUT /api/obo/me/files/{path}`, document create, `attachDocumentFile`) and its `discard` | The same upload contract (`IUploadedLocalAttachment`) is passed to the message composer by each host |
| `SendCommunicationRequest.AttachmentDocumentIds` and the send filter's attachment check (`CommunicationRecordAuthorizationFilter.AuthorizeSendBodyAsync` ~803: each id is read as the caller under the document download route's decision, plus `InternalPlaneDocumentNarrowing`) | Unchanged. It already runs for Message sends; this project makes the service honour what the filter authorized |
| Email's source-document read: pointer check, `RecordContainerResolver.IsDocumentPointerContainerAllowedAsync`, count and total-size caps (`DownloadAndBuildAttachmentsAsync`, `CommunicationService.cs:5095`) | Its check-and-read half is extracted into one method that the email path and the message path both call (extension, not a fork) |
| `MessageAttachmentMaterializer` (policy gate, record-aware container, owner as content of the message, SPE upload, `sprk_document` + `sprk_communicationattachment`) | The message path's only writer of attachment rows. Its filing is changed by word-add-in-r1 (§5) |
| Direct-thread content grants (`DirectThreadAccessService` 340-343 already lists `sprk_communicationattachment` and `sprk_document` by `sprk_relatedcommunication`) | Unchanged; works because attachments are written before `OwnDirectAfterContentAsync` (§4.2) |
| Thread read (`CommunicationThreadReadService.LoadAttachmentsAsync` 1938, impersonated, by communication id with no type filter) and `ThreadAttachmentRef` | Unchanged; already returns attachment rows for Message communications |
| `MessageAttachments.tsx` chips and `onOpenAttachment` | Unchanged |
| `useAttachmentPreview` (`Spaarke.Communication.Components`) → `RichFilePreviewDialog` over `/api/documents/{id}/preview-url` + `/open-links` | Each conversation host wires `onOpenAttachment` to it, as `CommunicationAttachmentsApp` and `EmailReadingAttachments` already do |

## 3. Scope

### In scope

1. **Attach on compose** in `ConversationComposeBar`: an attach button, the shared file gate, chips with remove, upload through a
   host-supplied `onUploadAttachment` (same contract as the email composer's `onUploadLocalAttachment`), send with
   `attachmentDocumentIds`. Up to 5 files per message (CHAT-ATTACHMENT-POLICY). An attachment-only message is allowed.
2. **BFF Message send honours attachments** (#3881), §4.2.
3. **Open on receipt**: each of the three hosts wires `onOpenAttachment` to `useAttachmentPreview`, so an attachment opens in
   the shared preview dialog with open-in-desktop and download.
4. **Tests**: send-path seam tests, access tests (§6), composer and host tests.

### Out of scope

- **Filing of message attachments** (source type, create-time filing, follow on re-file). Owned by word-add-in-r1 (#3880), §5.
- **External SPA** (contacts): the post refusal (`ExternalMessageEndpoints.NamesAttachment` ~360) and the read projection
  (`CommunicationThreadReadService.cs:834` returns no attachments to contacts) stay as they are. Opening attachments to
  contacts is a later owner decision with unified-access-control-r2's review (§10).
- **Inbound chat files**: ACS-only threads carry no files (§4.1), so there is nothing to materialize on the inbound path.
  The ACS Event Grid path is unchanged.
- ACS transport changes beyond the message text (§4.1), the live channel, Teams interop (messages-enhancements-r1 MR-3/MR-4).
- Widening the MIME allow-list, unless the owner chooses it (§9 Q3).

## 4. Design

### 4.1 ACS facts (researcher, 2026-12-07; sources in `.claude/agent-memory/researcher/acs-chat-attachments-metadata-retirement-2026-12-07.md`)

- `Azure.Communication.Chat` 1.4.0 (the BFF's version) has no send-side attachment property. `ChatMessageContent.Attachments`
  is read-only and filled only by Teams interop. Microsoft: ACS provides no file storage.
- Message `metadata` is a string dictionary, returned by GetMessage/ListMessages and in Event Grid `data.metadata`. Every
  participant can read it, including after they leave the thread. Only the sender can change it (UpdateMessage).
- Event Grid chat events carry no attachments field.
- **ACS Chat is retiring on 2028-09-30.** Announced 2026-09-23; Microsoft has limited onboarding since 2026-10-23.
  Replacement offered: Microsoft Graph chat (Teams licence required). Confirmed on Microsoft Learn's retirement guide
  (updated 2026-11-20). Nothing in the repo records this yet. See §9 Q4.

**Decision**: Dataverse is the only record of a message's attachments (`sprk_communicationattachment` → `sprk_document`).
The ACS message carries no file reference: no reader of ACS metadata exists, the send happens before the attachment rows
exist (adding a reference would mean a second ACS write per message), and a transport that is retiring should not hold
data. When the message has attachments, the ACS text gets a fallback line (`Attached: Contract.pdf`) so the transport copy
reads sensibly. If a later live client needs a reference, the researcher's shape is recorded (`sprk.attachments` =
`{"v":1,"items":[{"id":"<sprk_communicationattachment id>"}]}`, ids only, re-authorized on read).

### 4.2 Send path (BFF)

The existing order in `SendMessageAsync` is kept: the record is prepared before the send (task 146), the ACS send runs,
then the record is created. Attachments slot in as follows:

1. **Pre-flight, before anything is sent** (new step after `BuildMessageDataverseRecordAsync`): for each authorized
   document id, run the extracted check-and-read method's check half: the document exists, has an SPE pointer, its container
   is allowed (`IsDocumentPointerContainerAllowedAsync`), and it meets the materializer's policy gate (size, MIME), plus the count
   and total-size caps. Any failure refuses the whole send with the same ProblemDetails codes the email path uses (422 / 409 / 400).
   Nothing is sent.
2. ACS send (unchanged; text plus the fallback line).
3. `CreatePreparedRecordAsync` (unchanged).
4. **Materialize** (new): for each document, read its bytes through the extracted method (SpeFileStore) and call
   `MessageAttachmentMaterializer.MaterializeAsync` with the new communication id. This runs **before** `ResolveSentMessageThreadAsync`'s
   Direct join and `OwnDirectAfterContentAsync`, so a Direct message's attachment rows are owned and granted with it.
   `CommunicationService` is not Scoped; it resolves the Scoped materializer through a scope, as it already does for the
   container resolver.
5. The rest is unchanged (echo mark, thread, enrichment, participant index, Direct owner, `communication-arrived`).

**Defined outcomes** (every send ends in one of these, reported in the send response):

| Case | Outcome |
|---|---|
| Pre-flight refuses | Nothing sent; the composer keeps the files and shows the error |
| All attachments materialized | Success; the composer discards nothing (§4.3) |
| A materialize fails after the send (SPE upload fault, owner refused) | The message is sent; the response lists the files that were not attached (additive `attachmentsNotAttached` field on the send response). The composer shows them as "not attached" and keeps the uploads so the user can send them again |
| The record create fails (the existing non-fatal path; the echo persists the message later) | The message is sent with no attachments; the response lists all files as not attached, as above |

A materialize failure never fails the already-sent message (NFR-02 of r1) and is logged with the correlation id.

### 4.3 Copy, then discard the temporary upload

The materializer writes a **new** `sprk_document` in the message's record-aware container, owned as content of the message.
The source is the sender's temporary record-less upload. After the send reports a file as attached, the composer calls that
upload's `discard` (the existing `uploadDiscard.ts` path), so no orphan copy stays in the sender's container. A file reported
"not attached" is kept. The email composer keeps its uploads after a send; this project does not change email.

### 4.4 Client

- `ConversationComposeBar`: attach button (Fluent v9), hidden when the host passes no `onUploadAttachment` (ADR-012: the
  component stays host-agnostic; a host without upload support shows no button). Each pick runs `validateLocalAttachmentFile`,
  uploads on pick (as the email composer does), shows a chip with progress and remove. Send is enabled when there is text or
  at least one uploaded file. While any upload is in flight, Send waits.
- Hosts (`CommunicationsWorkspaceWidget`, PCF `CommunicationConversationPanel` `ConversationModal`, `sprk_communicationconversationpage`):
  pass `onUploadAttachment` (the same factory the email composer uses in that host) and `onOpenAttachment` (via
  `useAttachmentPreview`). The PCF deep-imports `RichFilePreviewDialog`, as the email path already does in PCFs.
- External SPA: no change.

## 5. Filing (#3880): agreed split with spaarkeai-word-add-in-r1 (2026-12-07)

The owner ruled that message attachments follow their message's filing like email attachments. word-add-in-r1 builds it.
Agreed by message between the two sessions:

| word-add-in-r1 (#3880, after its task 158) | This project |
|---|---|
| The new "Message Attachment" `sprk_sourcetype` value (solution option, and the live dev add, which needs the owner's go) | The production caller in `SendMessageAsync` (#3881) |
| The classifier counting it as a follower | Reading the source bytes through the pointer and container check |
| `MaterializeAsync`'s document create going through task 158's create-time filing helper on `EmailDocumentFilingMirror` (AtCreate); widening the helper and `TargetsOf` from email to message communications | The ACS text, composer and open UI |
| Re-file follow | |

Rules agreed:
- This project does not edit the materializer's document-create block. Any new input field on `MaterializeAttachmentRequest`
  is agreed with word-add-in-r1 first.
- The helper's signature is not named here; it changes in 158's fix round 5. word-add-in-r1 sends the final signature with 158's
  merge SHA. The helper re-reads the communication, decides filing (Resolved only), owner and access itself, app-only;
  `RequestedBy` is not a filing input.
- **This project's caller PR merges only after word-add-in-r1's #3880 change is on master**, so no message attachment is ever
  created unfiled. Estimated about a day after 158 merges, plus the owner's go for the dev option value. Client tasks can
  merge earlier only if the attach button stays hidden until the BFF caller is live (decided in task planning).

## 6. Access and security (§6 escalation: unified-access-control-r2 reviews the PR)

- **Who can attach a document**: only a document the sender can read, by the download route's decision (existing filter).
  A temporary upload is the sender's own. A source container that is not allowed is refused (pre-flight step 1).
- **Who can open an attachment**: the copy is owned as content of the message (`RecordOwnershipContext.ContentOf`), so
  - record-anchored thread: whoever can read the message through the record team (the Secure team on a secure record);
  - Direct (1:1) thread and private-in-record-context messages: the Direct team owns it, and `DirectThreadAccessService`
    grants the pair on the attachment rows as it does on the message (197b's predicate for flagged participants);
  - every open goes through `/api/documents/{id}/preview-url` and `/open-links`, which authorize the document as the caller.
    An attachment is never readable by someone who cannot read its message: the chips come only from the impersonated thread
    read, and the document itself is owned like the message.
- **Contacts** see no attachments (read projection unchanged) and cannot post them (refusal unchanged).
- **No file data in ACS**: no ids, URLs or SAS links in ACS metadata (§4.1).
- **Secure source**: "a copy is as protected as its source" (2026-10-06) holds because v1 copies only the sender's own
  temporary upload, whose container is the sender's business-unit container. If the owner adds "attach an existing
  Spaarke document" (§9 Q2), copying a document out of a secure record's container into a less protected thread is refused.

Tests (must-fire and must-not-fire): recipient opens; non-participant of a Direct thread is denied; a record-thread reader
who is not a participant can open (record visibility); an unreadable document id refuses the send before ACS; the copy lands in the
secure record's own container for a secure thread; contacts get no attachment chips.

## 7. Placement justification (`.claude/constraints/bff-extensions.md`, binding)

All BFF work extends the existing Message send path in `CommunicationService`; it stays in the BFF:

| Criterion | Answer |
|---|---|
| Latency budget against BFF state | Yes: the user's send request waits for the attach outcome |
| Writes BFF-managed state in the same request lifecycle | Yes: the message row, attachment rows and Direct ownership are written in that one request, in order |
| Retroactive annotation of a streaming response | No (not relevant) |
| ADR-052 signal to move it out | None: no long-running or scheduled work |

- **New surface (§11)**: no new endpoint, no new service, no new DI registration, no new package, no new Dataverse column.
  New in existing files: a pre-flight + materialize step in `SendMessageAsync`; one check-and-read method extracted from
  `DownloadAndBuildAttachmentsAsync` (shared by email and message); an additive `attachmentsNotAttached` field on the send response.
  1. Existing: email's `DownloadAndBuildAttachmentsAsync` and the materializer. 2. Extension: both are extended, not
  forked. 3. Cost of doing nothing: #3881, a success response for files that were silently dropped.
- **Size impact**: about 0 MB (no packages). Measured per task against a fresh master build.
- **Boundaries**: no CRUD→AI dependency; feature-module DI unchanged; endpoint-filter authorization unchanged (ADR-008).

```xml
<hot-path-declaration>
  <bff-api>YES — Services/Communication/CommunicationService.cs (SendMessageAsync; DownloadAndBuildAttachmentsAsync extraction), the send response model. No edits to MessageAttachmentMaterializer's create block (word-add-in-r1 owns it), no new endpoints or registrations.</bff-api>
  <spaarke-ai>NO — the workspace widget lives in src/client/shared/Spaarke.Communication.Components; SpaarkeAi is rebuilt and redeployed to pick it up, but src/solutions/SpaarkeAi/** is not edited.</spaarke-ai>
  <ci-workflows>NO</ci-workflows>
  <skill-directives>NO</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

Shared-file coordination: `CommunicationService.cs` is a hot file (word-add-in-r1 158/#3880, field-mapping-r1, uac-r2 fix
branches). Each BFF task runs `/conflict-check` before its PR.

## 8. ADR tensions

No ADR tensions surfaced at design time. ADR-045 (one send path): attachments ride the existing send request and dispatcher.
ADR-046 (ACS channel): unchanged; the retirement is a separate platform question (§9 Q4), not a conflict with this design.

## 9. Open decisions for the owner (one batched round)

| # | Decision | Options | Recommendation |
|---|---|---|---|
| Q1 | Where this work lives | (a) new project `messaging-communication-app-r4`; (b) follow-up tasks inside `messaging-communication-app-r3` (no live session; its 050 deploy and 090 wrap-up are open); (c) fold into `messages-enhancements-r1` (idea stage, Teams + deferred backlog) | (a): a narrow project that can ship on its own; r3 closes through its own 090; messages-enhancements-r1 gets a cross-reference |
| Q2 | What can be attached in v1 | (a) files from the computer only; (b) also existing Spaarke documents from the record | (a): matches the request and keeps the secure-source copy rule simple; (b) later |
| Q3 | File types | (a) the current policy: txt, md, pdf, docx; (b) widen for messages and email together (images, xlsx, pptx) by amending CHAT-ATTACHMENT-POLICY | (a) for v1: one gate shared with email and the materializer; widening is a separate policy change that also touches email |
| Q4 | ACS Chat retirement (2028-09-30; onboarding limited since 2026-10-23) | (a) build attachments as designed, with Dataverse as the only record, and file an issue for an ADR-046 transport review (new-customer provisioning may be blocked); (b) pause messaging work until the transport is decided | (a): the design keeps nothing in ACS that a transport change would lose |

Decided in this design without an owner question (say if any should change):
- The ACS message carries no file reference; it gets a fallback text line (§4.1).
- Attachment-only messages are allowed.
- The sender's temporary upload is discarded once the file is attached (§4.3).
- External contacts: v1 keeps the post refusal and shows them no attachments (§10).

## 10. Later decisions (not v1)

- **External contacts** and message attachments (posting from the SPA, seeing internal attachments). Contacts get documents
  only through the BFF broker; any change needs unified-access-control-r2's review and an owner decision.
- Attaching existing Spaarke documents (Q2 b).
- A metadata reference in ACS, if a live client ever reads messages from ACS directly.

## 11. Delivery

- **Deploys**: none from this project's sessions. unified-access-control-r2 runs every dev deploy (BFF, SpaarkeAi, conversation
  code page; PCF zip imported by the owner) and reviews the access-related PR. No live Dataverse or Azure change without
  the owner's go in this project's session.
- **Order**: BFF caller after #3880 is on master (§5); client tasks in parallel, button hidden until the BFF is live.
- **Rough tasks**: characterize the Message send and the email attachment read (tests first); extract the shared check-and-read;
  BFF pre-flight + materialize + defined outcomes (#3881); composer attach UI; host wiring (upload + open) × 3; access tests;
  deploy request to uac-r2 + UAT; wrap-up.
