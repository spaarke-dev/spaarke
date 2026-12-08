# Task 005 — Secure-source copy rule (FR-09) and NFR-01 access tests

**Status: BLOCKED. Escalated before any code change** (POML constraint "destination container ... if that decision is not
callable ... escalate"; root CLAUDE.md §6). Rigor FULL. Executed by an implementer sub-agent.

Nothing in `src/` or `tests/` was changed. No build, test run or publish-size measurement was needed, because there is no code
delta. The POML status and TASK-INDEX are unchanged.

## 1. Escalation: rule (a) needs a destination decision that does not exist before the send

🔔 **Human Input Required**

**Situation.** Rule (a) compares the source's secure container with the message's destination container, and the destination
must be "the same decision the materializer makes". That decision is
`CommunicationContainerResolver.ResolveContainerAsync(communicationId, fallback)`
(`Services/Communication/Engine/CommunicationContainerResolver.cs:88`, called at `MessageAttachmentMaterializer.cs:214-215`).
It delegates to `RecordContainerResolver.ResolveForRecordWithFixedFallbackAsync("sprk_communication", id, archive)`
(`Infrastructure/Dataverse/RecordContainerResolver.cs:240`), which reads the communication **row by id**
(`ReadRecordAsync`, `RecordContainerResolver.cs:598`; no row → `container_record_not_found`, 404). It then walks that row's
links (`ChildAncestorLinks` entry for `sprk_communication`, `RecordContainerResolver.cs:2139`; the walk is the private
`ResolveSecureAncestorAsync`, `RecordContainerResolver.cs:753`).

The hook runs at `CommunicationService.cs:1008` (`PreflightMessageAttachmentsAsync`). The transport send is at `:1036`, and the
communication row is created only after it, at `:1066` (`CreatePreparedRecordAsync`, `:1759`). **At the hook no communication row
exists**, so the existing decision cannot be called there. Every other entry point is row-keyed too:
`DeriveCommunicationContainersAsync` (`RecordContainerResolver.DocumentPointer.cs:730`) and `ResolveForRecordAsync` (`:205`,
`:219`). No entry point takes the in-memory prepared row (`BuildMessageDataverseRecordAsync`, `CommunicationService.cs:1286`).

Re-deriving the destination from the prepared row's regarding lookups inside `CommunicationService` would be a second copy of
the resolver's walk (24 lookups, the polymorphic pair, intermediates, held and stale paths). The POML forbids that.

**Options**

| # | Option | Who changes what | Effect on FR-09 |
|---|---|---|---|
| A (recommended) | uac-r2 adds an internal entry point to its resolver that decides a PREPARED (unsaved) communication row: the same `ResolveSecureAncestorAsync` walk over the in-memory entity, with the fixed archive fallback. `CommunicationContainerResolver` exposes it beside `ResolveContainerAsync`. The pre-flight passes `preparedRecord`. | uac-r2 (`RecordContainerResolver`, `CommunicationContainerResolver`); this task calls it | As specified. The row the materializer later reads is the prepared row plus the ACS ids (not ancestor links). Materialize runs before thread resolution (task 004), so both decisions see the same links. The remaining gap is a re-file of an ancestor in the seconds between the pre-flight and the materialize step; the materializer still places the copy by its own live decision. |
| B | Evaluate rule (a) after the row is created and before materialize, with the real communication id; a refused file is reported in `attachmentsNotAttached` with reason `ATTACHMENT_SOURCE_PROTECTED` | This project only | **Spec amendment:** the message is sent without the file. This breaks criterion "no message row, no transport send". |
| C | The materializer writes a secure source's copy into the source's own secure container (the email archive's 2026-10-06 rule, `CommunicationService.cs:4541-4546`) | word-add-in-r1 (materializer create block) | Rule (a) becomes unnecessary. This is a different design, and the create block is not ours. |
| D (rejected) | Refuse every secure source at the pre-flight | — | Breaks the must-not-fire case "same secure container → allowed". |

**Recommendation: A.** It is the only option that keeps FR-09 as written and calls one decision rather than a copy of it. It is
uac-r2's component and uac-r2 already reviews this task, so it can be raised with the wording sign-off.

## 2. Second open point (same round): who is a "participant" for rule (b)

The flag predicate exists per systemuser (§3). The set of participants it is asked about at the pre-flight has no single
existing definition:

- **Before the send**, only the sender (`senderParticipant.RecordId`) and the request addresses (To ∪ Cc ∪ Bcc,
  `DistinctRecipientAddresses`, `CommunicationService.cs:1941`) are known. The address → systemuser read is
  `IContactIdentityStore.FindEnabledSystemUsersByEmailAsync` (`Infrastructure/ExternalAccess/ContactIdentityStore.cs:1986`),
  used by `ResolveDirectRecipientAsync` (`CommunicationService.cs:2208`), which today runs only after the send.
- **A record-thread message is read by the record's team**, through the message's owner, plus anyone who holds a share on the
  record. A user flagged external who holds a share on the matter is a reader without being in To/Cc. The copy is a new
  `sprk_document`. Its own Access Permission is unset (Standard), so on the internal plane it is hidden from that user only through
  the communication leg of `ExternalDocumentNarrowing` (an internal-only or non-Open message).

uac-r2 should state whether "participant" means the addressees (To/Cc/Bcc plus the sender), the target thread's members, or
every reader of the message. The answer decides which existing reads rule (b) composes.

## 3. Predicate inventory (POML step 1)

| Rule input | Existing component (file:line) | Callable at the hook? |
|---|---|---|
| (a) Is the source in a secure record's container? | `RecordContainerResolver.DeriveDocumentContainersAsync` (`RecordContainerResolver.DocumentPointer.cs:674`) gives `IsSecure` / `PrimaryContainer`. `RecordContainerResolver.ResolveOwningRecordAsync(driveId)` (`RecordContainerResolver.cs:2685`) gives the secure record claiming the drive, or null. Both are composed for the 2026-10-06 rule ("a copy is as protected as its source") in `CommunicationService.ResolveArchiveCopyPlacementAsync` (`CommunicationService.cs:4727-4809`), which fails closed to Skip. | Yes: it reads the source document by id. `RecordContainerResolver` is Scoped and is already resolved in the check step's scope (`CommunicationService.cs:5293`). |
| (a) The message's destination container | `CommunicationContainerResolver.ResolveContainerAsync` (`Engine/CommunicationContainerResolver.cs:88`), as called by `MessageAttachmentMaterializer.cs:206-215` with fallback `request.DriveId ?? Communication:ArchiveContainerId` | **No.** It is row-keyed and the row is created after the send (§1). |
| (b) Is the source Restricted, or under a Restricted parent? | `ExternalDocumentNarrowing`: own leg and ancestor leg (`Infrastructure/ExternalAccess/ExternalDocumentNarrowing.cs:328-341`; reasons `OwnRestricted`, `OwnUnreadable`, `AncestorRestricted` and `AncestorUnreadable` at `:335-338`; a chain that cannot be known gives `ParentUnreadable`, `ParentNotFound`, `Cycle`, `ChainTooLong` or `LinkUnreadable`, which fail closed). It is reached app-only through the `InternalRouteDocumentNarrowing` / `AppOnlyDocumentNarrowing` delegates (`:717`, `:676`), registered Scoped and unconditionally (`Infrastructure/DI/ExternalAccessModule.cs:128-135`). Read the answer with `DocumentNarrowingResult.ReasonFor(id)` (`:851`). The communication leg (`CommunicationHidden`) is not "Restricted or under a Restricted parent", so rule (b) would not refuse on it. | Yes: it reads the source documents by id. |
| (b) Is a participant flagged external? | The uac-r2 197b read: `RestrictedExternalShareRemover.ReadUsersAsync` (`Infrastructure/ExternalAccess/RestrictedExternalShareRemover.cs:644`) gives `SystemUserRow.IsExternal` (`Api/ExternalAccess/InternalShareEndpoints.cs:1348`), applied at `DirectThreadAccessService.cs:543, 561`; a user who is not returned or not readable is treated as flagged. The same read is behind `RestrictedFilingShareBar.EligibilityForGrantAsync(...).FlaggedExternal` (`Services/Access/RestrictedFilingShareBar.cs:161, 252`), used at `DirectThreadAccessService.cs:395, 420`. Single user: `ISystemUserIdentityResolver.IsExternalAsync` (`Services/Identity/SystemUserIdentityResolver.cs:322`). uac-r2's "Restricted × flagged external" rule for shares: `InternalShareEndpoints.IsBarredOnRestricted` (`:1265`). | The per-user predicate: yes. The participant set: see §2. |
| NFR-01: contacts see no attachments | `CommunicationThreadReadService.cs:834` (`BuildDto(..., EmptyAttachments)`) | Unchanged |
| NFR-01: external post refusal | `ExternalMessageEndpoints.NamesAttachment` (`Api/ExternalAccess/ExternalMessageEndpoints.cs:363`, used at `:235`) | Unchanged |
| NFR-01: Direct grant on attachment rows | `DirectThreadAccessService.DirectContentRows` (`:338-344`: `sprk_communicationattachment` and `sprk_document` by `sprk_relatedcommunication`), granted in `GrantDirectTeamMessageAsync` (`:355-451`) | — |
| Negative: an unreadable document id | `CommunicationRecordAuthorizationFilter.AuthorizeSendAsync` → `AuthorizeSendBodyAsync` (`Api/Filters/CommunicationRecordAuthorizationFilter.cs:775-803`); task 004's Message 403 contract test | — |

## 4. Local-upload check (escalation trigger 3)

- **Rule (b): never refuses a local upload.** The upload's `sprk_document` is created unassociated by the host factory with no
  Access Permission (`Spaarke.UI.Components/src/components/EmailComposer/createXrmEmailComposeHandlers.ts:380-385`). The column
  defaults to Standard (`docs/data-model/child-access-permission.md:41`). The document has no parent document and no communication
  link, so the narrowing decides it Visible. Only a narrowing read fault refuses it (fail closed), and only when a participant is
  flagged external. That is a transient fault, not a configuration.
- **Rule (a), source half, as the email path composes it: refuses a local upload in one data state.** The upload lives in the
  sender's business-unit container (`ResolveForActingUserAsync`, `RecordContainerResolver.cs:2560`).
  - `DeriveDocumentContainersAsync` answers Unfiled and not secure.
  - `ResolveOwningRecordAsync(drive)` is null for a business-unit container. If a SECURE record stamps that same business-unit
    container id as its own (a misprovisioned secure record sharing a business-unit container), the answer is either that
    record (placement `Skip`) or `container_ownership_ambiguous` (throws). Both fail closed, so rule (a) would refuse every
    local upload from users in that business unit.
  - The email archive skips its copy in the same state.
  - Whether such a record exists on DEV was not checked (no live reads). `SecureRecordIsolationCensusJob` is the existing
    detector.

  The owner should decide whether a refusal in this state is acceptable (it is a data defect) before rule (a) ships.

## 5. Wording for uac-r2 sign-off (drafted; not yet sent)

| Field | Value |
|---|---|
| Status | **422** Unprocessable Entity |
| Code | `ATTACHMENT_SOURCE_PROTECTED` |
| Title | `Attachment cannot be shared here` |
| Detail | `The message was not sent: one or more of the attached documents is protected and cannot be shared in this conversation.` |
| Extensions | `correlationId` only. No `failedDocumentId` and no `attachmentIndex`, unlike the other pre-flight refusals, so that the response does not show which document was refused. If uac-r2 accepts naming the caller's own document id for the composer's per-chip state, add `failedDocumentId`. |

The same text is used for (a) and for (b), so the response does not say which rule fired. It names no record, container, document
or participant. "The message was not sent: ..." is the send path's existing phrasing (`CommunicationService.cs:1984-1985`,
`:3598`).

**Why 422, not 403**

- On this route a 403 already means the authorization filter refused a named document the caller cannot read
  (`CommunicationRecordAuthorizationFilter`, `SendDenyReasonCode`). FR-09 runs only on documents the filter has already shown the
  caller can read, so the refusal is not a rights refusal.
- 422 lets the client tell "you cannot use this document" (403) apart from "this document cannot go to this conversation" (422).
- 422 is what uac-r2's own nearest rule uses: sharing a Restricted record with a user flagged external is refused 422
  `ExternalOnRestricted`, "not shared" (`InternalShareEndpoints.cs:1219`).
- Among the attachment refusals, 422 is `ATTACHMENT_MISSING_SPE_REF` (`CommunicationService.cs:5349`): a readable document that
  cannot be used as sent.
- The other statuses do not fit:
  - 409 (`document_storage_unverified`, owner refusals) means the stored state needs an administrator's repair.
  - 400, 413 and 415 are count, size and type limits.

Request to uac-r2: pending. The main session sends it with §1 option A and the §2 question.

## 6. Not done (blocked by §1)

- Not done:
  - the implementation in the hook (`CommunicationService.cs:5596`);
  - `MessageAttachmentSecureSourceRuleTests.cs` and `MessageAttachmentAccessTests.cs`;
  - the seeding proofs;
  - the build and test runs;
  - the uac-r2 suites run;
  - the publish-size measurement;
  - `/conflict-check`.
- Rule (b) and the NFR-01 access tests do not depend on §1. They can go ahead once §2 is answered, if the owner wants (a) split
  out.
- **Placement (for when it is built).** In the BFF: a check inside the existing Message pre-flight. It is request-bound, runs
  before the send, has no queue, schedule or AI dependency, and adds no new endpoint, service, registration or package.
- **§11 (for when it is built).**
  1. Existing: the components in §3.
  2. Extension: a check composed inside task 004's pre-flight.
  3. Cost of doing nothing: a secure or Restricted source is copied to a wider audience (NFR-01).

  Option A adds one internal resolver entry point (uac-r2's component). Its §11 answers belong to uac-r2's change:
  1. Existing: `ResolveForRecordWithFixedFallbackAsync`.
  2. Extension: the same walk over a row that is not yet saved.
  3. Cost of doing nothing: FR-09 (a) cannot be decided before the send.

## 7. NFR-01 access tests (done; independent of the §1 escalation)

File: `tests/unit/Sprk.Bff.Api.Tests/Services/Communication/MessageAttachmentAccessTests.cs` (5 tests). No production change.
Real: `MessageAttachmentMaterializer` (writes the rows), `DirectThreadAccessService` (Direct grant), `CommunicationThreadReadService`
(impersonated thread read; app-only external read). Doubled: Dataverse (`IGenericEntityService` evaluator over the created rows,
`IDataverseRecordShareService`, the query seams), SPE upload. Dataverse row security is modelled as "the rows the query returns to this
caller" (as `CommunicationThreadReadServiceTests` does), so the read tests prove which identity the BFF asks as and that it adds no
participant gate; they do not prove Dataverse hides rows.

Scope note: the tests start at the rows `MessageAttachmentMaterializer` writes, not at `CommunicationService.SendAsync`. That the send
writes them after the message row and before the Direct join / owner step is pinned by task 004's
`CommunicationServiceMessageAttachmentSendTests`; its rig is private, so it was not copied. The Direct test models the end state in
which the owner step has left the content rows owned by the Direct team (the rows carry that owner through the materializer's owner double).

| Test | Production change that makes it fail | Seeded? |
|---|---|---|
| `GrantMessageAccess_DirectMessageWithAttachments_GrantsBothParticipantsReadOnTheDocumentAndTheAttachmentRow` | Drop `("sprk_communicationattachment", "sprk_communication")` or the `sprk_document` entry from `DirectThreadAccessService.DirectContentRows` (`:338-344`); the materializer stops stamping the lookups or the owner the grant lists by | Yes: removed the attachment entry. Test failed (no attachment-row grant). Restored. |
| `GrantMessageAccess_DirectMessageWithAttachments_NeverGrantsANonParticipant_OrARowOfAnotherMessage` | Content-row audience taken from the thread's sharees instead of the stamped pair; or `ReadDirectContentRowsAsync` (`:627-634`) listing without the message lookup | Yes (second half): removed the `messageLookup` condition. Test failed (another message's rows granted). Restored. The first half (thread sharee, outsider never granted) is not seeded: it also trips the `Times.Exactly(10)` closed set in the recipient test. |
| `ReadThread_RecordReaderWhoIsNotAParticipant_ReadsTheAttachmentRows_AsThatCallerAndWithNoParticipantGate` | `LoadAttachmentsAsync` (`:1938`) asking as another identity, a participant read added, or the rows not projected | Yes: asked as a fixed other id. Test failed. Restored. |
| `ReadThread_CallerWhoCannotReadTheMessage_GetsNoMessageAndNoAttachment` | An app-only or other-identity fallback in the thread read | No (weak by nature: the double returns nothing to a non-reader). |
| `ReadRegardingAppOnly_ContactReadingAMessageThatHasAttachments_ReturnsTheMessageWithNoAttachments` | `CommunicationThreadReadService.cs:834` `EmptyAttachments` replaced by any attachment read (either seam) | Yes: replaced with `LoadAttachmentsAsync(..., callerSystemUserId ?? Guid.Empty)`. Test failed ("Attachments to be empty"). Restored. |

All seeded edits were reverted by reverse edit; `git diff -- src` is empty.

**Criterion 7 (unreadable document id, filter 403).** Not repeated. Covered by task 004's
`tests/integration/contract/Api/Communication/CommunicationRecordAuthorizationContractTests.cs`
(`Send_AMessageNamingAnAttachmentTheCallerCannotRead_Is403_AndNothingIsSentOrRead`, `:833`); referenced in the new class's remarks.

Run: `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --filter "FullyQualifiedName~Services.Communication"`: 2306 passed, 0 failed.

Placement flag: the file is outside the KEEP paths (`tests/CLAUDE.md`: new files go under a KEEP path). The brief and the POML name this path; at
test-diet it would be classified by its content (it protects an access contract, so it likely moves to `tests/integration/auth/`).

**Location (main session, 2026-12-08):** moved to `tests/integration/auth/Communication/MessageAttachmentAccessTests.cs` (KEEP path, tests/CLAUDE.md: new test files go under a KEEP path; that folder compiles into Sprk.Bff.Api.Tests). The POML's `tests/unit/.../Services/Communication/` path was wrong for a new file; the secure-source rule tests should go in the same folder.
