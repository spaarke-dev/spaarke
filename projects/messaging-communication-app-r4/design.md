# Messaging Communication App R4 — Message Attachments (design)

> **Status**: design decided, 2026-12-07. Owner rounds 1 and 2 answered (§9): new r4 project; files and documents; wider
> file types; the ACS Chat retirement handled here with a Spaarke-native channel (§12, #3885). Next step: `/design-to-spec`.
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

1. **Attach on compose** in `ConversationComposeBar`, following the email pattern (owner Q2): **files from the computer
   and/or existing Spaarke documents**, through the email composer's attachment pieces (`AttachmentList` and its sources:
   local, SPE / related documents, the document wizard), not a second picker. Local files upload through a host-supplied
   `onUploadAttachment` (same contract as the email composer's `onUploadLocalAttachment`); documents are referenced by id.
   Send with `attachmentDocumentIds`. Up to 5 files per message. An attachment-only message is allowed.
2. **BFF Message send honours attachments** (#3881), §4.2.
3. **Open on receipt**: each of the three hosts wires `onOpenAttachment` to `useAttachmentPreview`, so an attachment opens in
   the shared preview dialog with open-in-desktop and download.
4. **Wider file types for communications** (owner Q3), §4.5: images, xlsx and pptx for messages and email together.
5. **ACS Chat retirement** (owner Q4): the transport assessment and the decided transport work, §12.
6. **Tests**: send-path seam tests, access tests (§6), composer and host tests, policy-gate tests.

### Out of scope

- **Filing of message attachments** (source type, create-time filing, follow on re-file). Owned by word-add-in-r1 (#3880), §5.
- **External SPA** (contacts): the post refusal (`ExternalMessageEndpoints.NamesAttachment` ~360) and the read projection
  (`CommunicationThreadReadService.cs:834` returns no attachments to contacts) stay as they are. Opening attachments to
  contacts is a later owner decision with unified-access-control-r2's review (§10).
- **Inbound chat files**: ACS-only threads carry no files (§4.1), so there is nothing to materialize on the inbound path.
  The ACS ingest path retires with ACS (§12.5).
- The live channel (typing, read receipts) and Teams interop (messages-enhancements-r1 MR-3/MR-4).
- Widening the SprkChat (AI chat) allow-list: its gate feeds text extraction for the model and is unchanged (§4.5).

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

The materializer writes a **new** `sprk_document` in the message's record-aware container, owned as content of the message,
for both kinds of source:
- **a local file**: the source is the sender's temporary record-less upload. After the send reports it attached, the composer
  calls that upload's `discard` (the existing `uploadDiscard.ts` path), so no orphan copy stays in the sender's container.
  A file reported "not attached" is kept. (The email composer keeps its uploads after a send; this project does not change email.)
- **an existing Spaarke document**: the source is never touched or moved; the message gets its own copy, as an email's
  archive gets its own copy (`ArchiveOutboundAttachmentsAsync`). The secure-source rule in §6 decides whether the copy is allowed.

### 4.5 File types for communications (owner Q3: widen now)

`docs/standards/CHAT-ATTACHMENT-POLICY.md` was written for SprkChat, where every file is text-extracted for the model; email
compose (r3 task 042) and the materializer borrowed its 4-type list, and task 042 flagged that as too narrow for email. The
amendment gives the policy two named allow-lists, each the single source of truth for its own gates:

| Allow-list | Gates | Types |
|---|---|---|
| SprkChat (unchanged) | `useChatFileAttachment.ts`, `ChatEndpoints.AllowedAttachmentContentTypes` | txt, md, pdf, docx |
| Communication attachments (new, widened) | `validateLocalAttachmentFile` (email and message compose), `MessageAttachmentMaterializer.AllowedContentTypes`, the message pre-flight | txt, md, pdf, docx **+ png, jpeg, gif, xlsx, pptx** |

The 25 MB per-file cap and 5 files per message stay. One shared constant per side (client: the reducer's list; server: the
materializer's list, which the pre-flight reads) so the gates cannot drift; a test pins client and server lists equal. The
materializer's list is the one constant this project changes inside that class (agreed with word-add-in-r1 before the edit,
§5). The SprkChat owners are told before the policy doc changes (shared-file rule), though their list does not move.

### 4.4 Client

- `ConversationComposeBar`: an attach menu (Fluent v9) offering "From this computer" and "Spaarke document", built on the email
  composer's `AttachmentList` and its document sources rather than a copy of them. If `AttachmentList` is too tied to the email
  reducer to host in the compact bar, its state and picker are lifted into a shared hook both composers use (an extension,
  decided in the client task; never a fork). Each local pick runs `validateLocalAttachmentFile`, uploads on pick, and shows a
  chip with progress and remove. Send is enabled when there is text or at least one ready attachment; while an upload is in
  flight, Send waits. A source the host does not supply is not offered (ADR-012: the component stays host-agnostic).
- Hosts (`CommunicationsWorkspaceWidget`, PCF `CommunicationConversationPanel` `ConversationModal`, `sprk_communicationconversationpage`):
  pass the upload and document-picker handlers (the same factories the email composer uses in that host) and
  `onOpenAttachment` (via `useAttachmentPreview`). The PCF deep-imports `RichFilePreviewDialog`, as the email path already
  does in PCFs.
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
- **Secure source** ("a copy is as protected as its source", 2026-10-06): attaching an existing document copies it to every
  reader of the message, so the pre-flight refuses, with one neutral message, when
  - the source is in a secure record's container and the message's destination container (the materializer's record-aware
    decision) is a different one; or
  - the source is Restricted, or sits under a Restricted parent, and any message participant is flagged external.
  A local upload is the sender's own and always passes. This rule is new access logic: unified-access-control-r2 signs off its
  wording in the spec and reviews its tests.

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
- **Size impact**: attachments about 0 MB (no packages); the ACS removal is negative (two `Azure.Communication.*` packages and
  about 38 source files leave). Measured per task against a fresh master build.
- **Native channel (§12.5)**: the native Message sender replaces `MessagingChannelSender` behind the existing
  `ICommunicationChannelSender` seam (a replacement, not a new seam); ACS services, the Event Grid endpoint and job, and their
  DI registrations are removed. Its own §11 answers go in the assessment task's output.
- **Boundaries**: no CRUD→AI dependency; feature-module DI unchanged; endpoint-filter authorization unchanged (ADR-008).

```xml
<hot-path-declaration>
  <bff-api>YES — Services/Communication/CommunicationService.cs (SendMessageAsync; DownloadAndBuildAttachmentsAsync extraction), the send response model, MessageAttachmentMaterializer's allow-list constant only (its create block is word-add-in-r1's). ACS removal: Services/Communication/Acs/**, Channels/Messaging*, Engine/AcsEventNormalizer.cs, Api/AcsEventGridEndpoints.cs, Membership/**, Services/Registration/CommunicationProvisioning/Acs*, Infrastructure/DI/CommunicationModule.cs + RegistrationModule.cs, Sprk.Bff.Api.csproj (two packages removed), IncomingMessagingJobHandler. No new endpoints.</bff-api>
  <spaarke-ai>NO — the workspace widget lives in src/client/shared/Spaarke.Communication.Components; SpaarkeAi is rebuilt and redeployed to pick it up, but src/solutions/SpaarkeAi/** is not edited.</spaarke-ai>
  <ci-workflows>NO</ci-workflows>
  <skill-directives>NO</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

Shared-file coordination: `CommunicationService.cs` is a hot file (word-add-in-r1 158/#3880, field-mapping-r1, uac-r2 fix
branches). Each BFF task runs `/conflict-check` before its PR.

## 8. ADR tensions

| ADR | Tension | Path |
|---|---|---|
| ADR-046 (ACS Chat is the messaging transport) | ACS Chat retires 2028-09-30; the owner chose a Spaarke-native channel (Q5) | **B, amendment**: concise + full ADR-046 amendment written after the assessment task, merged before or with the transport code |

ADR-045 (one send path, channel seams): no tension; attachments ride the existing send request and dispatcher, and the native sender sits behind the existing seam.

## 9. Open decisions for the owner (one batched round)

**Round 1 (owner, 2026-12-07)**

| # | Decision | Owner's answer |
|---|---|---|
| Q1 | Where this work lives | **New project `messaging-communication-app-r4`.** r3 closes through its own 090; messages-enhancements-r1 gets a cross-reference |
| Q2 | What can be attached | **Files and/or existing documents, the same pattern as email**, reusing what email already built (§3 item 1, §4.3, §6 secure source) |
| Q3 | File types | **Widen now**, for messages and email together (§4.5) |
| Q4 | ACS Chat retirement | **Explain it, and address it in this project** ("did we build to outdated technology?"). Answer and workstream: §12 |

**Round 2 (owner, 2026-12-07)**

| # | Decision | Owner's answer |
|---|---|---|
| Q5 | Transport direction after ACS Chat (§12.4) | **(a) Spaarke-native channel, drop ACS**, after the assessment task, which the owner confirms before any ACS code is removed (§12.5) |

Decided in this design without an owner question (say if any should change):
- The ACS message carries no file reference; it gets a fallback text line (§4.1).
- Attachment-only messages are allowed.
- The sender's temporary upload is discarded once the file is attached (§4.3).
- External contacts: v1 keeps the post refusal and shows them no attachments (§10).

## 10. Later decisions (not v1)

- **External contacts** and message attachments (posting from the SPA, seeing internal attachments). Contacts get documents
  only through the BFF broker; any change needs unified-access-control-r2's review and an owner decision.
- A metadata reference in ACS, if a live client ever reads messages from ACS directly.

## 11. Delivery

- **Deploys**: none from this project's sessions. unified-access-control-r2 runs every dev deploy (BFF, SpaarkeAi, conversation
  code page; PCF zip imported by the owner) and reviews the access-related PR. No live Dataverse or Azure change without
  the owner's go in this project's session.
- **Order**: BFF caller after #3880 is on master (§5); client tasks in parallel, button hidden until the BFF is live. The
  transport workstream starts with its assessment task in parallel with the attachment work; code removal waits for the owner's
  confirmation of the assessment and the ADR-046 amendment. Provisioning edits are reviewed by customer-provisioning-orchestration-r1.
- **Rough tasks**: characterize the Message send and the email attachment read (tests first); extract the shared check-and-read;
  BFF pre-flight + materialize + defined outcomes (#3881); composer attach UI; host wiring (upload + open) × 3; access tests;
  file-type policy amendment; transport assessment; ADR-046 amendment; native sender; ACS removal (BFF, provisioning, dev resource with
  the owner's go); deploy request to uac-r2 + UAT; wrap-up.

## 12. ACS Chat retirement and the message transport (owner Q4)

### 12.1 Did we build on outdated technology?

No, not when it was chosen; but nobody noticed the change for ten weeks.

| Date | Event |
|---|---|
| 2026-07-16 | messaging-communication-app-r1 researched ACS and accepted ADR-046 (ACS Chat as transport). ACS Chat was current and had no retirement notice |
| 2026-09-23 | Microsoft announced ACS Chat's retirement (with Teams-interop chat and the UI Library) |
| 2026-10-23 | Microsoft began limiting new ACS onboarding |
| 2026-12-07 | Found by this project's research. Nothing in the repo recorded it before today |
| 2028-09-30 | ACS Chat stops working |

Source: Microsoft Learn, "ACS retirement and breaking changes guide" (updated 2026-11-20), confirmed twice on 2026-12-07.
Microsoft's suggested replacement is the Graph chat API, which needs Teams licences and Entra identities and is "not a
drop-in replacement". The gap to close is monitoring: a platform watch for the Microsoft services ADRs depend on is
recommended as a separate follow-up (not this project).

### 12.2 What ACS does for Spaarke today

ADR-046 made ACS a **transport, not the record**, and R1–R3 never built a live client:
- Dataverse `sprk_communication` is the only record of a message; every surface reads Dataverse through the BFF.
- No browser holds an ACS token or SDK. The BFF creates ACS identities, mints tokens server-side, posts each internal message
  to an ACS thread, and then ingests ACS's echo of its own message (Event Grid → Service Bus job → `MessagingIngestor`) only to
  dedupe it.
- New-message awareness comes from the notification spine (badge and toast), not from ACS.
- External contacts' posts (`ExternalMessageEndpoints`) already write messages without ACS.
- What ACS was chosen for, the **live channel** (real-time append, typing, read receipts), was deferred and never built; its UI
  Library is retiring too.

So no user-visible feature depends on ACS today. Footprint: 38 BFF source files (`Services/Communication/Acs/**`, the
messaging sender and ingestor, Event Grid ingress, membership reconcile, identity mapping, provisioning), 55 test files,
two packages (`Azure.Communication.Identity` 1.3.1, `Azure.Communication.Chat` 1.4.0), and the per-customer Bicep module
`infrastructure/bicep/modules/acs-communication.bicep` (`customer.json`).

### 12.3 Exposure

- **Existing environments with ACS** (dev) keep working until 2028-09-30.
- **Provisioning is not blocked** (corrected by customer-provisioning-orchestration-r1, 2026-12-07, verified):
  `customer.bicep` deploys `acs-communication.bicep` only when `deployAcsMessaging` is true; the default is false and no
  intake key or handler sets it, so new customers (ACME included) get no ACS resource. Microsoft's guide currently limits
  phone-number acquisition, not resource creation. The only ACS step in provisioning is registering the
  `Microsoft.Communication` / `Microsoft.EventGrid` providers (H1).
- **The sharper consequence**: the BFF builds its ACS clients lazily and throws on the first ACS call when
  `Communication:Acs:Endpoint` is empty (`AcsServiceCollectionExtensions.cs` 36-45, 81-93). So in an environment provisioned
  with the default, sending a Message most likely fails today. The assessment task confirms this on ACME's configuration;
  a native channel (option a) removes the dependency.
- Attachments are not exposed: by §4.1 nothing about a file is stored in ACS.
- Provisioning items to remove with ACS (customer-provisioning-orchestration-r1 reviews that part of the PR): the
  `deployAcsMessaging` / `acs*` parameters and module call in `customer.bicep` and `customer.json`; the `Microsoft.Communication`
  entry in `SubscriptionReadinessOptions` and its H1 tests; ACS rows in `docs/architecture/SPAARKE-ENVIRONMENT-RESOURCE-INVENTORY.md`.

### 12.4 Options (owner Q5)

| Option | What it means | For | Against |
|---|---|---|---|
| **(a) Spaarke-native channel** (recommended) | A message is sent by persisting it, behind the existing ADR-045 channel seam; no external transport. Remove ACS: packages, identities, tokens, Event Grid ingress, echo dedupe, membership reconcile, Bicep module. ADR-046 is amended or superseded (Path B) | No licences; contacts included; matches how external posts already work; smaller BFF and provisioning; nothing user-visible is lost | A future live channel (typing, read receipts) would use Azure Web PubSub/SignalR or the spine rather than ACS |
| (b) Assess only | This project writes the assessment and ADR proposal; the transport change is a later project | Smaller r4 | Messages keep depending on a retiring service, and stay broken where ACS is not deployed |
| (c) Graph / Teams chat | Messages become Teams chats | Native Teams presence | Teams licence per user; Entra-only (no contacts); conflicts with ADR-046's "no native Teams chat" and record ownership; Teams belongs to messages-enhancements-r1 MR-3 as a surface |

### 12.5 Workstream in this project (owner Q5 = a)

1. **Assessment task first**: confirm the inventory above, list every ACS dependency (including data columns such as
   `sprk_acsmessageid` / `sprk_acsthreadid` that stay as history), what each removal breaks, and the order. The owner confirms
   before any ACS code is removed.
2. **ADR**: amend ADR-046 (Path B), concise + full, merged before the code.
3. **Native sender**: the Message channel sender persists without ACS; the echo-dedupe and ingest path retire.
4. **Removal**: ACS services, packages, Event Grid endpoint and job, config, tests (moved per the test-diet rules), the Bicep
   module (with customer-provisioning-orchestration-r1), and the dev ACS resource (owner's go; deleted, not archived).
5. Attachments (§3–§6) do not wait for this: they never touch ACS beyond the message text.
