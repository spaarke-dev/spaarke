# Messaging Communication App R4 — Message Attachments and a Spaarke-Native Message Channel - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-07
> **Source**: design.md (owner decisions Q1–Q5 in its §9)

## Executive Summary

Users can attach files from their computer or existing Spaarke documents to a Message in the shared conversation UI, and
recipients who can read the message can open them. This follows the email attachment pattern and fixes #3881, where a
Message send silently drops `attachmentDocumentIds`. Because Microsoft retires ACS Chat on 2028-09-30 (#3885), the project
also replaces the ACS transport with a Spaarke-native message channel and removes ACS, after an assessment the owner confirms.

## Scope

### In Scope
- **Attach on compose** in the in-conversation composer: files from the computer and/or existing Spaarke documents, through the
  email composer's attachment pieces; attachment-only messages.
- **BFF Message send honours attachments** (#3881): pre-flight before anything is sent, attachment rows written through
  `MessageAttachmentMaterializer` after the message row exists, a defined outcome for every send.
- **Open on receipt** in all three conversation hosts (SpaarkeAI workspace widget, record PCF modal, conversation code page).
- **Wider communication file types**: png, jpeg, gif, xlsx, pptx added for email and message compose and the materializer, via a
  split of `CHAT-ATTACHMENT-POLICY.md` into two named allow-lists.
- **Secure-source copy rule** for attaching existing documents.
- **ACS Chat retirement**: transport assessment (owner confirmation gate), ADR-046 amendment (Path B), a Spaarke-native Message
  sender behind the existing channel seam, and full ACS removal (BFF code and packages, Event Grid ingress and job,
  provisioning Bicep and readiness entry, dev ACS resource with the owner's go).

### Out of Scope
- **Filing of message attachments** (the "Message Attachment" source type, create-time filing through task 158's helper,
  follow on re-file, classifier): spaarkeai-word-add-in-r1 builds it as the #3880 follow-up.
- **External SPA** (contacts): the attachment refusal on external posts and the empty attachment list on external reads stay as
  they are; changing them is a later owner decision with unified-access-control-r2.
- **SprkChat (AI chat) allow-list**: unchanged; it feeds text extraction for the model.
- **Live channel** (typing, read receipts, real-time append), **Teams** integration, **SMS**: messages-enhancements-r1.
- **Data migration** of historical ACS ids: the `sprk_acs*` columns stay as history.
- Any change to the email BFF send path's behaviour beyond the shared check-and-read extraction.

### Affected Areas
- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` — `SendMessageAsync` (pre-flight, materialize, outcomes; later the native send); `DownloadAndBuildAttachmentsAsync` (check-and-read extraction); send response model
- `src/server/api/Sprk.Bff.Api/Services/Communication/MessageAttachmentMaterializer.cs` — `AllowedContentTypes` constant only (create block is word-add-in-r1's)
- `src/server/api/Sprk.Bff.Api/Services/Communication/Acs/**`, `Channels/Messaging*`, `Engine/AcsEventNormalizer.cs`, `Api/AcsEventGridEndpoints.cs`, `Membership/**`, `Threads/MessagingThreadKeyStrategy.cs`, `Services/Jobs/Handlers/IncomingMessagingJobHandler.cs`, `Services/Registration/CommunicationProvisioning/Acs*`, `Configuration/Acs*`, `Infrastructure/DI/CommunicationModule.cs`, `RegistrationModule.cs`, `Sprk.Bff.Api.csproj` — ACS removal (after the assessment)
- `src/client/shared/Spaarke.UI.Components/src/components/ConversationView/ConversationView.tsx` (`ConversationComposeBar`) and `EmailComposer/` (shared attachment pieces, allow-list)
- `src/client/shared/Spaarke.Communication.Components/src/widgets/CommunicationsWorkspaceWidget/`, `src/client/pcf/CommunicationConversationPanel/`, `src/solutions/sprk_communicationconversationpage/` — host wiring
- `docs/standards/CHAT-ATTACHMENT-POLICY.md` — two allow-lists
- `.claude/adr/ADR-046-*.md`, `docs/adr/ADR-046-*.md` — amendment
- `infrastructure/bicep/customer.bicep`, `customer.json`, `modules/acs-communication.bicep`; `SubscriptionReadinessOptions` + H1 tests; `docs/architecture/SPAARKE-ENVIRONMENT-RESOURCE-INVENTORY.md` — provisioning removal
- `tests/unit/Sprk.Bff.Api.Tests/**`, `tests/Spaarke.ArchTests/**`, shared-lib `__tests__` — new and reconciled tests

## Requirements

### Functional Requirements

**Attachments**

1. **FR-01 Attach from the computer**: the conversation composer offers "From this computer"; each pick passes
   `validateLocalAttachmentFile` (25 MB, communication allow-list), uploads through the host's existing upload factory (same
   contract as `onUploadLocalAttachment`), and shows a chip with progress and remove. - Acceptance: a valid file shows a ready chip;
   a 26 MB file and a disallowed type are rejected with a visible `role="alert"` message and never added or sent; a file past the 150-file or 35 MB total cap (FR-05) is refused.
2. **FR-02 Attach existing Spaarke documents**: the composer offers "Spaarke document" through the email composer's document
   sources (the same pickers the host gives the email composer). - Acceptance: a picked document appears as a chip and its id is
   sent in `attachmentDocumentIds`; a host that supplies no document picker shows no such option.
3. **FR-03 Reuse, not fork**: the message composer uses the email composer's attachment pieces (`AttachmentList`, its sources,
   the file gate, `uploadDiscard`). If they are too tied to the email reducer, their state and picker are lifted into one shared
   hook both composers use. - Acceptance: no second copy of the picker, gate or upload logic exists (code-review §11 check);
   email composer tests stay green.
4. **FR-04 Send with attachments and attachment-only messages**: Send is enabled with text or at least one ready attachment and
   waits while an upload is in flight. The BFF accepts a Message with an empty body when it names attachments and stores a
   generated body naming the files (e.g. "Attached: Contract.pdf"). - Acceptance: an attachment-only message sends and renders;
   an empty message with no attachments is still refused (400).
5. **FR-05 BFF pre-flight before anything is sent** (#3881): for each authorized `AttachmentDocumentIds` entry on a Message send,
   before the transport send: the document exists, has an SPE pointer, its container is allowed, it passes the communication
   allow-list and 25 MB cap, the count and total-size caps hold (the email caps, 150 files and 35 MB, decided 2026-12-07; the 5-file cap is SprkChat's only), and the secure-source rule (FR-09) passes. Any failure
   refuses the whole send with the email path's ProblemDetails codes. - Acceptance: each failure case returns its code and creates
   no message, no ACS message and no attachment row (tests assert all three absences).
6. **FR-06 Write attachment rows after the message row**: after the message row is created and before Direct-thread ownership
   (`OwnDirectAfterContentAsync`), each document's bytes are read through the extracted check-and-read method and passed to
   `MessageAttachmentMaterializer.MaterializeAsync` with the new communication id. - Acceptance: one `sprk_document` (in the
   message's record-aware container) and one `sprk_communicationattachment` per file; on a Direct thread the pair is granted on
   both rows; the thread read returns them on the message.
7. **FR-07 Defined outcome for every send**: the send response gains an additive `attachmentsNotAttached` list. Pre-flight refusal →
   nothing sent, composer keeps the files and shows the error. All attached → success. A materialize failure after the send, or the
   existing non-fatal record-create failure → the message is sent, the unattached files are listed, the composer marks them "not
   attached" and keeps their uploads. A materialize failure never fails the sent message. - Acceptance: one test per row; the
   client shows each state.
8. **FR-08 Discard the temporary upload**: after the send reports a local file attached, the composer discards its temporary
   record-less upload through `uploadDiscard`; existing documents are never touched. - Acceptance: after a successful send the
   temporary `sprk_document` is gone; a "not attached" file's upload is kept; the source of an attached existing document is unchanged.
9. **FR-09 Secure-source copy rule**: attaching an existing document is refused, with one neutral message, when (a) the source is in
   a secure record's container and the message's destination container differs, or (b) the source is Restricted or under a
   Restricted parent and any participant is flagged external. A local upload always passes. Wording signed off by
   unified-access-control-r2. - Acceptance: must-fire tests for (a) and (b); must-not-fire tests for same-container secure, non-secure
   source, local upload.
   *Amended 2026-12-08 (owner approved; decided by unified-access-control-r2):* participants for (b) are the sender plus To ∪ Cc ∪ Bcc,
   each address resolved to enabled systemusers; an address with no enabled systemuser is an outside recipient and also refuses.
   (c) Other readers of the message are covered by the copy itself: when the source is Restricted or under a Restricted parent, the
   copy `sprk_document` is created with its own Restricted Access Permission in the same create (one value passed into word-add-in-r1's
   create block, with notice). Refusal: 422 `ATTACHMENT_SOURCE_PROTECTED`, the same text for (a) and (b), `failedDocumentId` allowed.
   Acceptance (c): a Restricted source is copied as own-Restricted; a flagged-external share holder on the matter cannot read the copy;
   a Standard source is copied Standard. Known limit: a local upload is refused when a misprovisioned secure record claims the sender's
   business-unit container (fail closed; the secure-record census detects it).
10. **FR-10 Open on receipt in all three hosts**: `CommunicationsWorkspaceWidget`, the PCF `ConversationModal` and the conversation
    code page wire `onOpenAttachment` to `useAttachmentPreview` (shared `RichFilePreviewDialog`, preview, open in desktop, download).
    - Acceptance: a recipient clicks a chip and the file opens in each host; a chip without a `documentId` has no Open button.
11. **FR-11 Upload and picker wiring in the three hosts**: each host passes the same upload and document-picker factories it gives
    the email composer. The attach control stays hidden in an environment until the BFF caller (FR-05/06) is deployed there.
    - Acceptance: the button appears only when the host supplies upload support and the gate is on; no attachment can be sent to a
    BFF that would drop it.
12. **FR-12 Communication allow-list**: `CHAT-ATTACHMENT-POLICY.md` gets two named allow-lists — SprkChat (unchanged: txt, md, pdf,
    docx) and Communication attachments (txt, md, pdf, docx, png, jpeg, gif, xlsx, pptx), each the single source for its gates. The
    client list (reducer) and server list (`MessageAttachmentMaterializer.AllowedContentTypes`, read by the pre-flight) are pinned
    equal by a test. - Acceptance: email and message compose accept a png/xlsx/pptx; SprkChat still refuses them; the equality test
    fails if either list drifts. word-add-in-r1 is told before this lands.

**Transport (owner Q5)**

13. **FR-13 Transport assessment (gate)**: a written assessment in `notes/` lists every ACS dependency (code, tests, config, DI,
    packages, Event Grid, jobs, Bicep, provisioning readiness, docs, data columns), what each removal breaks, how thread targeting
    works without an ACS thread id, the removal order, and confirms or refutes that Message sends fail where ACS is not deployed
    (ACME configuration). - Acceptance: the owner confirms it in writing before FR-15/16 code starts.
14. **FR-14 ADR-046 amendment**: concise (`.claude/adr/`) and full (`docs/adr/`) amendment: Spaarke-native channel replaces ACS
    transport; Dataverse remains the record; rules on token minting, ACS idempotency and ACS membership retire; the live channel, if
    built, uses Azure Web PubSub/SignalR or the notification spine. - Acceptance: merged before or with FR-15.
15. **FR-15 Native Message sender**: a Message send persists through the existing pipeline (`BuildMessageDataverseRecordAsync` →
    create → thread → enrichment → participant index → Direct owner → `communication-arrived`) with no external transport, behind
    the existing `ICommunicationChannelSender` seam (replacing `MessagingChannelSender`, extending the "same pipeline, no send"
    path `PostToRecordThreadAsync` already uses). The message lands in `request.ThreadId` when given, else the record's default
    thread or the Direct pair thread. - Acceptance: characterization tests from before the change pass unchanged except the ACS
    assertions; a send with no ACS configured succeeds; enrichment still runs (ADR-045).
16. **FR-16 ACS removal**: delete ACS services, the two `Azure.Communication.*` packages, the Event Grid endpoint, the incoming
    messaging job, membership reconcile's ACS projection, ACS config and options, ACS provisioning classes, and their DI
    registrations; reconcile tests under ADR-038; remove `deployAcsMessaging`/`acs*` from `customer.bicep`/`customer.json`, the
    Bicep module, the `Microsoft.Communication` readiness entry and its H1 tests, and inventory rows (provisioning part reviewed by
    customer-provisioning-orchestration-r1). - Acceptance: no `Azure.Communication` reference remains in `src/**` or `infrastructure/**`;
    build, unit and ArchTests green; publish size decreases.
17. **FR-17 Dev ACS resource removal**: after FR-16 is deployed to dev, the dev ACS resource and Event Grid subscription are
    deleted (not archived), with the owner's go given in this project's session. - Acceptance: resources gone; Messages still send on dev.
18. **FR-18 messages-enhancements-r1 cross-reference**: its README notes attachments shipped here, and its MR-4 live-channel row
    notes ACS is gone. - Acceptance: doc updated in the transport phase.

### Non-Functional Requirements
- **NFR-01 No over-disclosure**: an attachment is readable exactly by those who can read its message. Chips come only from the
  impersonated thread read; each open is authorized as the caller by `/api/documents/{id}/preview-url` and `/open-links`; contacts
  see no attachments.
- **NFR-02 Defined outcome**: every send ends in one of FR-07's outcomes; nothing is silently dropped (#3881).
- **NFR-03 No file data in the transport**: no document ids, URLs or SAS links in any transport payload.
- **NFR-04 No new endpoints**: attachments ride `POST /api/communications/send`; open uses existing document routes.
- **NFR-05 Publish size**: about 0 MB for the attachment work; negative for the ACS removal; measured per task against a fresh
  master build (`.claude/rules/bff-hygiene.md` item 4; ceiling 60 MB).
- **NFR-06 Accessibility and theming**: Fluent v9, semantic tokens, dark and high-contrast, keyboard-operable attach menu and chips.
- **NFR-07 PCF compatibility**: shared changes stay React 16/17-compatible for `CommunicationConversationPanel`.
- **NFR-08 No live changes from task sessions without the owner's go**; no deploys from this project's sessions (uac-r2 deploys).

## Technical Constraints

### Applicable ADRs
- **ADR-045**: one send path, channel seams, enrichment on both directions, best-effort non-fatal enrichment.
- **ADR-046**: ACS messaging channel — amended by this project (Path B, FR-14). Until the amendment merges, its rules hold.
- **ADR-002**: no plugins; one server-side owner per invariant (attachment rows: the materializer).
- **ADR-007**: SPE only through `SpeFileStore`.
- **ADR-008**: endpoint-filter authorization; the send filter's attachment check stays the gate.
- **ADR-010**: DI minimalism; removal deletes registrations, adds none.
- **ADR-012**: Fluent v9 shared components, host-agnostic, React 16/17 for PCF consumers.
- **ADR-019**: ProblemDetails errors.
- **ADR-024**: regarding family for thread anchoring.
- **ADR-028**: no credential sites added; ACS token minting removed.
- **ADR-038**: testing strategy; maintain-class tests kept, scaffolding deleted, behaviour tests for shared components.
- **ADR-004 / ADR-036 / ADR-052**: the ACS Event Grid job is removed; no new background work.

### MUST Rules (from ADRs)
- ✅ MUST keep one send path: attachments ride `SendCommunicationRequest.AttachmentDocumentIds` and the existing dispatcher (ADR-045).
- ✅ MUST persist every message as `sprk_communication` (ADR-046 rule kept by the amendment).
- ✅ MUST keep enrichment and thread assignment best-effort and non-fatal (ADR-045/046).
- ✅ MUST read and write SPE only through `SpeFileStore` (ADR-007).
- ✅ MUST authorize with endpoint filters (ADR-008); every document the send names is authorized as the caller.
- ✅ MUST use Fluent v9 and semantic tokens; shared components stay host-agnostic (ADR-012).
- ❌ MUST NOT let any reader see an attachment they could not see through its message (NFR-01).
- ❌ MUST NOT edit `MessageAttachmentMaterializer`'s document-create block (word-add-in-r1 owns filing, #3880).
- ❌ MUST NOT merge the BFF caller (FR-05/06) before word-add-in-r1's #3880 change is on master.
- ❌ MUST NOT remove ACS code before the owner confirms the FR-13 assessment and FR-14 merges.
- ❌ MUST NOT add a credential construction site (ADR-028) or a client-side ACS SDK.
- ❌ MUST NOT capture native Teams chat (ADR-046; unchanged by the amendment).

### Existing Patterns to Follow
- Email attach-on-compose: r3 task 042 (`projects/messaging-communication-app-r3/notes/task-042-notes.md`), `EmailComposer.reducer.ts`, `AttachmentList.tsx`, `createXrmEmailComposeHandlers.ts:342`.
- Attachment open: `CommunicationAttachmentsApp.tsx`, `EmailReadingAttachments.tsx` (`useAttachmentPreview` + `RichFilePreviewDialog`).
- Email send attachment check: `CommunicationService.DownloadAndBuildAttachmentsAsync` (5095), `CreateAttachmentRecordsAsync` (4410).
- Non-ACS message write: `CommunicationService.PostToRecordThreadAsync` (2340).
- Send filter: `CommunicationRecordAuthorizationFilter.AuthorizeSendBodyAsync` (803).
- Endpoint and filter patterns: `.claude/patterns/api/`.

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

Canonical copy in `design.md` §7:

```xml
<hot-path-declaration>
  <bff>Y</bff>
  <spaarkeai>N</spaarkeai>
  <ci-workflows>N</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

- BFF: `CommunicationService.SendMessageAsync` and the check-and-read extraction; the send response model; the materializer's
  allow-list constant; ACS removal (files listed under Affected Areas). SpaarkeAi: the widget lives in
  `Spaarke.Communication.Components`; `src/solutions/SpaarkeAi/**` is rebuilt, not edited.
- **Placement Justification** (`.claude/constraints/bff-extensions.md`): the attachment step stays in the BFF — the user's send
  request waits for its outcome and it writes the message, attachment rows and Direct ownership in one request in order; no ADR-052
  signal (no long-running or scheduled work). The native sender stays in the BFF as the same send pipeline minus a transport.
  The ACS removal deletes one background job (Event Grid → Service Bus) and adds none. Publish-size ceiling 60 MB applies per task.

### New Components (§11 three-question gate)

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| Pre-flight + materialize step in `SendMessageAsync` | Email: `DownloadAndBuildAttachmentsAsync` (5095); materializer `MaterializeAsync` (142) | Yes → the email check-and-read is extracted and shared; the materializer is called, not copied | #3881: a Message send returns success while dropping the files the filter authorized |
| `attachmentsNotAttached` field on the send response | Send response model | Yes → additive field on the existing response | A file that fails after the message is sent disappears with no signal to the sender |
| Attach menu in `ConversationComposeBar` | `AttachmentList` + sources, `validateLocalAttachmentFile` | Yes → reuses them (or lifts them into one shared hook) | Users cannot attach files to messages (the owner's request) |
| `onOpenAttachment` wiring in 3 hosts | `useAttachmentPreview` | Yes → reused | Recipients see chips with no way to open them |
| Communication allow-list in the policy | SprkChat list in `CHAT-ATTACHMENT-POLICY.md` | Partly → same doc and caps, second named list, because SprkChat feeds text extraction and cannot take images | Images, spreadsheets and decks cannot be sent by email or message (owner Q3) |
| Native Message sender | `PostToRecordThreadAsync` ("same pipeline, no send"); `ICommunicationChannelSender` seam | Yes → replaces `MessagingChannelSender` behind the existing seam; no new seam | Messages depend on a service that stops on 2028-09-30, and likely fail where ACS is not deployed |

## ADR Tensions (per CLAUDE.md §6.5)

| ADR | Rule challenged | Conflict | Path | Rationale |
|---|---|---|---|---|
| ADR-046 | "ACS Chat is the transport" (Decision rule 1), the ACS token, idempotency and membership rules, and "the live upgrade uses the headless `@azure/communication-chat` SDK" | Microsoft retires ACS Chat on 2028-09-30 (announced 2026-09-23, onboarding limited since 2026-10-23); the owner chose a Spaarke-native channel (Q5) | B (amendment) | The ADR is no longer right as written; amendment (FR-14, concise + full) merges before or with the native sender (FR-15). Dataverse-as-record, server-side policy and "no native Teams chat" carry over unchanged |

ADR-045 (one send path, channel seams) applies without exception.

## Success Criteria

1. [ ] A user attaches a local file and an existing document to a message in each of the three hosts, and a recipient opens both - Verify by: UAT on dev after uac-r2's deploy
2. [ ] #3881 closed: a Message send never drops a named attachment without saying so - Verify by: FR-05/FR-07 seam tests; issue closed with the PR
3. [ ] A non-participant of a Direct thread and a contact cannot open a message attachment; a record-thread reader can - Verify by: access tests (FR-09, NFR-01) and uac-r2 review
4. [ ] Message attachments are filed like their message (with word-add-in-r1's #3880 change) - Verify by: a Resolved message's attachment appears on its record's document list on dev
5. [ ] png, jpeg, gif, xlsx and pptx attach in email and message compose; SprkChat unchanged - Verify by: gate tests + the list-equality test
6. [ ] Messages send with no ACS configured, and no `Azure.Communication` reference remains - Verify by: FR-15/16 tests, grep, publish-size report
7. [ ] The dev ACS resource is deleted and Messages still work on dev - Verify by: owner-approved removal + smoke send
8. [ ] ADR-046 amended - Verify by: merged amendment in `.claude/adr/` and `docs/adr/`

## Dependencies

### Prerequisites
- **word-add-in-r1 task 158 merged, then its #3880 change on master** — gates the merge of FR-05/06 (not their development).
  word-add-in-r1 sends the final create-time filing helper signature with 158's merge SHA.
- The owner's written confirmation of the FR-13 assessment — gates FR-15/16.

### External Dependencies
- **unified-access-control-r2**: every dev deploy (BFF, SpaarkeAi, conversation code page); review of access-related PRs
  (FR-05/06/09/10, FR-15); sign-off of the FR-09 wording.
- **customer-provisioning-orchestration-r1**: review of the provisioning part of FR-16.
- **word-add-in-r1**: notified before FR-12 lands (it changes the email composer's client gate).
- **The owner**: PCF zip import; the go for FR-17 (live Azure deletion).
- Microsoft: ACS Chat available on existing resources until 2028-09-30.

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| Project placement (Q1) | New project, r3 follow-up, or messages-enhancements-r1? | New project `messaging-communication-app-r4` | This project; r3 closes through its own 090 |
| Attachment sources (Q2) | Local files only, or also existing documents? | "Files and documents; follow the same pattern we have for emails … should already be built and reusable" | FR-02/03, FR-09 |
| File types (Q3) | Keep txt/md/pdf/docx or widen? | Widen now, messages and email together | FR-12 |
| ACS retirement (Q4) | Build as designed, or pause? | "Needs more explanation … did we build to outdated technology? We need to address this as part of this project" | design.md §12; FR-13–FR-17 |
| Transport (Q5) | Native channel, assess only, or Teams/Graph? | Native channel, drop ACS | FR-13–FR-17; ADR-046 Path B |
| Filing split (#3880) | Who changes the materializer and create path? | Agreed with word-add-in-r1 2026-12-07 (owner ruling #3880 assigns filing to it) | MUST NOT rules; merge gate |

## Assumptions

- **Order**: attachments first; the transport assessment runs in parallel; the native sender and ACS removal follow the owner's
  confirmation and the ADR-046 amendment; both edit `SendMessageAsync`, so they are serialized there - affects task dependencies.
- **Thread targeting without ACS**: a native send lands in `request.ThreadId`, else the record's default thread or the Direct pair
  thread; the assessment confirms the replacement for `MessagingThreadKeyStrategy` - affects FR-15.
- **Removal depth**: full deletion (code, packages, Event Grid, job, config, Bicep, readiness entry, dev resource with the owner's
  go); `sprk_acs*` columns stay as history - affects FR-16/17.
- **Attach button gating**: hidden until the BFF caller is live in that environment - affects FR-11 and client merge order.
- **Secure-source rule wording**: drafted here, signed off by unified-access-control-r2 - affects FR-09.
- **Body for attachment-only messages**: generated "Attached: {file names}" - affects FR-04.
- **Attachment caps**: 150 files and 35 MB in total per message, 25 MB per file (decided 2026-12-07; replaces "up to 5") - affects FR-01/05.

## Unresolved Questions

- [ ] Final signature of task 158's create-time filing helper - Blocks: nothing in r4 (the materializer encapsulates it); word-add-in-r1 sends it with 158's merge SHA.
- [ ] Whether Message sends fail today where ACS is not deployed (ACME) - Blocks: nothing; answered by FR-13 and reported to the owner.

---

*AI-optimized specification. Original design: design.md*
