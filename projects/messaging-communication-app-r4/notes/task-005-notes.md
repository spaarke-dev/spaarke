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

## 9. uac-r2 answers (2026-12-08) — unblocked

- **Q1 → option A**, built in this project under uac-r2's gate (decisions.md). No second copy of the walk anywhere (no lookup list, polymorphic handling or held/stale logic outside `RecordContainerResolver`).
- **Q2 → two layers.**
  1. Pre-flight participants: sender + To ∪ Cc ∪ Bcc (decisions.md).
  2. Other readers (record team, share holders flagged external who are not addressees): not enumerated. Instead, when the source is Restricted or under a Restricted parent, the copy `sprk_document` is created with its own Restricted narrowing (D7) in the same create, so `DecideNewDocumentAccessPermissionAsync` stores max(own, inherited). That create block is word-add-in-r1's: tell it first and only pass the own value. **This adds behaviour beyond FR-09 as written (POML escalation trigger 2) → owner asked before it is built.**
- **Q3 → approved**, `failedDocumentId` allowed.
- **§4 → known limit** (fail closed); the secure-record census job reports failures on dev, so the state may exist there.
- Two verifier passes; send uac-r2 the diff (resolver split first if the PR is split).
- **Owner 2026-12-08:** approved (c) (spec FR-09 amended) and confirmed word-add-in-r1 = [126a86]. Notice of the create-block change and #3924 sent; held by that session (permission mode), not yet delivered.

## 10. FR-09 (a) + (b) layer 1 built (implementer, 2026-12-08) — uncommitted

Layer (c) (copy created own-Restricted) is NOT built (awaiting the owner / word-add-in-r1). `MessageAttachmentMaterializer` is untouched.

### Files changed

**Resolver split (option A).**
- `RecordContainerResolver.cs`:
  - `:265` adds the new internal `ResolvePreparedRowWithFixedFallbackAsync(Entity preparedRow, fallback, ct)`, beside `ResolveForRecordWithFixedFallbackAsync`. Its §11 text is in the XML remarks.
  - `ResolveCoreAsync` gains an optional `preparedRow`. At `:414` a prepared row stands in for the `ReadRecordAsync` result. `AsReadRow` (`:462`) keeps only the requested non-null columns, as Dataverse returns them, and refuses another entity.
  - `:488` adds `DecideFromRowAsync`, the private core over an `Entity`. It holds the original body from `var isSecure` to `return decision`, unchanged, and both entries call it. There is no second copy of the walk.
  - `StaleAsync` (`:1598`) does not enqueue a re-stamp for `Guid.Empty` (an unsaved row); the refusal stands.
- `CommunicationContainerResolver.cs:126` adds `ResolvePreparedContainerAsync(preparedCommunication, archiveContainerId, ct)`, next to `ResolveContainerAsync`: the same securability check, then the prepared-row entry. §11 text in remarks.
- §11: (1) Existing: `ResolveForRecordWithFixedFallbackAsync`. (2) Extension: the same walk over an unsaved row. (3) Cost of doing nothing: FR-09 (a) cannot be decided before the send.

**Rules.** All in `CommunicationService.cs`:
- `:1008`: the pre-flight now gets the prepared row and the sender id. It was already built at `:998`, before the pre-flight.
- `:4812` `DecideSourceSecurityAsync` + `:4847` `SourceSecurity`: the email archive's source composition (`DeriveDocumentContainersAsync` + `ResolveOwningRecordAsync`), extracted from `ResolveArchiveCopyPlacementAsync` (which now calls it at `:4738`; same skip texts, behaviour unchanged).
- `:5645` → `RefuseProtectedAttachmentSourcesAsync` (`:5686`), after `CheckAttachmentSourcesAsync`.
  - **(a)**: for each source, `DecideSourceSecurityAsync`. Undecided, a fault or no resolver refuses. For a secure source the destination is asked once, lazily: `ResolvePreparedContainerAsync(preparedRecord, Communication:ArchiveContainerId)`. That is the materializer's fallback; the Message caller never sets `request.DriveId`. A fault, a null answer or a different container (`IsSameContainerId`) refuses.
  - **(b) layer 1**: THE narrowing through `InternalRouteDocumentNarrowing` (scope-resolved), all sources in one call; a fault or no seam refuses. `IsRestrictedForCopy` (`:5789`) treats as Restricted a `Faulted` result or any reason other than `Visible` / `CommunicationHidden`. That set is all the brief's reasons plus `ReadFailed`, which fails closed. If any source is Restricted, `FirstWideningParticipantAsync` (`:5801`) applies:
    - participants are the sender plus each address in `DistinctRecipientAddresses` (To ∪ Cc ∪ Bcc), through `FindEnabledSystemUsersByEmailAsync` and `ContactBindingDecision.MatchingEnabledSystemUserIds`;
    - an address the lookup does not read, or that matches no enabled systemuser, is an outside recipient;
    - flags come from `RestrictedExternalShareRemover.ReadUsersAsync` (the 197b read) via the `DataverseWebApiClient` in the scope;
    - a user the read does not return counts as flagged, and a faulted read refuses;
    - `IsExternal == true` is flagged; a blank flag is internal (owner round 67, as `SystemUserRow` documents).
  - **Refusal** (`:5862`, constants `:5650`): 422 `ATTACHMENT_SOURCE_PROTECTED` with the signed-off title and detail; extensions `correlationId` and `failedDocumentId` only. The rule and reason go to a Warning log only.
- No new access predicate was defined: (a) composes the archive's predicate, (b) composes THE narrowing plus the 197b read.

**Tests and guards.**
- `SpeScopeFactoryStub.cs`: optional `documentNarrowing` / `userReader` parameters. The default is null, which makes the rule refuse (fail closed).
- `CommunicationServiceMessageAttachmentSendTests.cs` (the 004 rig): the real resolver over a world whose root business unit stamps `drive-bu-north`, plus a nothing-narrowed narrowing. Without them the new rule refuses every 004 send.
- `tests/Spaarke.ArchTests/ExternalDocumentNarrowingGuardTests.cs`: added `CommunicationService` to `AllowedSeamConsumers` (K7 allow-list), with its reason (refuse-only, nothing returned). **uac-r2 owns this guard: it must review the entry.**
- NEW `tests/integration/auth/Communication/MessageAttachmentSecureSourceRuleTests.cs`, 18 tests, all through `SendAsync`. Real: the resolver, the communication resolver, `ExternalDocumentNarrowing.ReadAndDecideAsync` over an OData world, `ReadUsersAsync` over a `systemusers` double, and the materializer. Every refusal asserts 422, the exact code, title and detail, no send, no message row, no `sprk_document` or attachment row, and no upload.
  - Must-fire (a): an unfiled message; a message filed to a different secure record.
  - Fail-closed (a): an ambiguous destination (two secure roots); an unreadable destination record.
  - Must-fire (b):
    - own Restricted with a flagged-external To;
    - under a Restricted parent (premise asserted: `AncestorRestricted`) with a flagged-external To;
    - an outside recipient on Cc;
    - a sender flagged external.
  - Fail-closed (b): the narrowing read faults; an unreadable permission value; the user read faults; a participant not returned.
  - Neutral text: both rules give one text, extensions = {correlationId, failedDocumentId}, and no container, id, address or rule word.
  - Must-not-fire:
    - same secure matter (the copy lands in that matter's container: the materializer agrees with the pre-flight);
    - a non-secure filed source with an external addressee;
    - Restricted with only internal participants;
    - hidden only by its internal-only message (premise asserted: `CommunicationHidden`) with an external addressee;
    - a local upload (no permission, business-unit container) with an outside Bcc.
- NEW `tests/integration/auth/Communication/PreparedCommunicationContainerParityTests.cs`, 32 tests:
  - For every `ChildAncestorLinks.For("sprk_communication")` followed link (secure, non-secure, missing) and intermediate link (with and without the root copy, and missing), plus the polymorphic pair, two secure roots, and no link, a prepared row and a saved row with the same values give the same answer (container, or refusal code and status).
  - Also covered: no archive configured, and an anchor that the shapes reach a secure container, the archive, ambiguity and another refusal.

### Seeding proofs (production edit, run, restore; hash-checked)
- (a): replaced the "container differs" `throw` with `continue`. 3 failed: unfiled message, different secure record, neutral-text. The ambiguous and unreadable-destination tests still passed: they refuse on the destination fault path, as designed. Restored.
- (b): made the participant refusal unreachable. 8 failed: own Restricted with external, Restricted parent, outside Cc, sender external, unreadable permission, user read faults, participant not returned, neutral-text. The narrowing-fault test still passed: it refuses before the participant check. Restored.
- Gotcha: `Copy-Item` restores the old mtime, so MSBuild skipped recompiling the restored file. The first verify run tested the seeded binary. Fixed by touching the file and rebuilding; the counts below come from the rebuilt binary.

### Verify
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --filter "FullyQualifiedName~Communication|FullyQualifiedName~RecordContainerResolver|FullyQualifiedName~UnifiedAccessControl"`: **4320 passed, 0 failed, 2 skipped (4322)**.
- `dotnet test tests/Spaarke.ArchTests/`: **3088 passed, 0 failed** (includes K7 with the new allow-list entry).
- Publish size: skipped (brief).

### Known limits and judgment calls (for uac-r2's review)
- The destination is asked only when a source is secure. A destination fault therefore never refuses a send whose sources are all non-secure.
- Sources the archive would SKIP (undecided: the file sits in another secure record's container, etc.) are refused under (a). This includes the §4 known limit: a local upload in a business-unit container claimed by a misprovisioned secure record.
- A blank `sprk_isexternal` is internal (owner round 67). Only `true`, an unreturned user, or a failed read counts as flagged.
- The narrowing is asked for every send with attachments, not only when a participant might be external. One app-only batch read per send.
- (c) is not built: other readers of the message (the record team, share holders not addressed) are not checked at the pre-flight.

## 11. FR-09 (c) — an allowed Restricted source's copy carries its own Restricted (owner 2026-12-08)

Supersedes §10's last known limit ("(c) is not built").

### Where the value is decided, and why the materializer does not call `DecideNewDocumentAccessPermissionAsync`
- `CoreAncestorResolver.DecideNewDocumentAccessPermissionAsync` (`:1215`) is called only by the unified create (`RecordCreationService.InCreateAccessPermissionAsync`, through `CoreAncestorRestamper`). The materializer does NOT go through that create: it calls `IGenericEntityService.CreateAsync` directly, and no helper on that path computes or overwrites Access Permission. So there was nothing to STOP for.
- The copy IS filed: `sprk_relatedcommunication` is a filing lookup of `sprk_document` (`SecureChildLineage` → `DocumentLinkFields`). The reconciler (`ChildAccessPermissionReconciler.DecideDocumentAsync`) and the refresh decide it later with `InheritedAccessPermission.DecideDocument` = max(own, inherited).
- **Why the record is written too, not only the value.** `AccessInheritance.OwnPermissionOf` with NO record reads a stored value equal to the parents' as inherited (`SecureRootInheritance.Cascade.cs:497`). A copy of a Restricted source in a message filed under a Restricted chain would then follow a later widening and show the copy to partners. D7's sanctioned shape for a BFF writer's own narrowing is the value plus `AccessInheritance.OwnNarrowing(level)` (non-provisional) in the same create (`SecureRootInheritance.Cascade.cs:520`, "Without this record, a narrowing that equals the parents' value reads as inherited"). The test below pins this with a no-record control.
- **Column and value:** `sprk_accesspermission` = `OptionSetValue(100000002)` (Restricted), and `sprk_accessinheritance` = `AccessInheritance.OwnNarrowing(100000002).Serialize()`. NOT `OwnNarrowingUntilEmailIdentified` (the round-122 provisional marker).
- **Writer reused, no new writer:** the two writes go through the already-approved D7 writer `CommunicationService.StageEmbeddedAttachmentNarrowing(document, level)`. It is task 177 F1b's own-narrowing stager for the archived `.eml`, listed in `DocumentAccessPermissionWriterGuardTests.DocumentWriters`. Its approved-writer reason now names the second caller. `null` writes nothing.

### The change
- `CommunicationService.CheckedAttachmentSource`: an init-only `int? OwnAccessPermission`. It is not positional, so every existing construction is unchanged.
- `RefuseProtectedAttachmentSourcesAsync` now returns the sources. When (b) allows a send with a Restricted-for-copy source (no widening participant), it marks each such source `OwnAccessPermission = Restricted`, using the SAME `narrowed` answer and `IsRestrictedForCopy` (the narrowing is not read again). Every other path returns the sources unchanged. `PreflightMessageAttachmentsAsync` returns that result.
- `MaterializeMessageAttachmentsAsync` passes `OwnAccessPermission = source.OwnAccessPermission`.
- A Standard source and a local upload are never marked, so their copies' create is byte-for-byte what it was.

### Materializer diff (the whole of it)
```diff
@@ -288,6 +288,7 @@ public sealed class MessageAttachmentMaterializer
             ["sprk_graphdriveid"] = driveId,
         };
         owner.ApplyTo(document); // task 146
+        CommunicationService.StageEmbeddedAttachmentNarrowing(document, request.OwnAccessPermission); // r4 task 005 FR-09 (c)
         var documentId = await _genericEntityService.CreateAsync(document, cancellationToken);
@@ -438,6 +439,13 @@ public sealed record MaterializeAttachmentRequest
     /// <summary>Correlation id for tracing / ProblemDetails.</summary>
     public string? CorrelationId { get; init; }
+
+    /// <summary>
+    /// messaging-communication-app-r4 task 005, FR-09 (c): the new document's OWN Access Permission — Restricted when the
+    /// Message pre-flight found its source Restricted for copy, else <see langword="null"/> (nothing written, as before).
+    /// Server-set; never bound from a body.
+    /// </summary>
+    public int? OwnAccessPermission { get; init; }
 }
```

### Tests (`tests/integration/auth/Communication/MessageAttachmentSecureSourceRuleTests.cs`, +4; 22 in the class)
- `..._WithARestrictedSource_AndOnlyInternalParticipants_CreatesTheCopyWithItsOwnRestricted`: the copy row carries Restricted and the exact non-provisional `OwnNarrowing` record (and not the provisional one).
- `..._WithASourceUnderARestrictedParent_AndOnlyInternalParticipants_CreatesTheCopyWithItsOwnRestricted`: the same, for a Standard source under a Restricted parent.
- `..._WithARestrictedSource_FiledToAMatter_TheCopyIsHiddenFromAFlaggedExternalSharee_AndStaysRestricted`: one send with a Restricted source and a Standard source, filed to a matter. The created copy rows are decided by the real `ExternalDocumentNarrowing.ReadAndDecideAsync`:
  - the Restricted copy is `OwnRestricted` (hidden from a flagged-external matter sharee who is not addressed);
  - control: the Standard copy of the same send is `Visible`.
  - The real `InheritedAccessPermission.DecideDocument` over the copy's real filing (`ParentLineage.ParentsIn`):
    - Restricted under a Standard parent (`OwnKept`);
    - Restricted after a Restricted parent widens to Standard;
    - control: the same value WITHOUT its record follows the widening to Standard.
- Must-not-fire `..._WithAStandardSourceAndALocalUpload_CreatesTheirCopiesWithNoOwnAccessPermission`: a mixed send (Standard + local upload + Restricted). The first two copies have neither column; only the Restricted source's copy is marked.

### Seeding proof
- Replaced `OwnAccessPermission = source.OwnAccessPermission` at the materializer call with `null`. **4 failed** (all four new tests), 18 passed. Restored, hash-checked, re-dated, rebuilt.
- Main session, after the 2026-12-08 restart: re-verified. The agent had been stopped before its report; its edits matched its plan. Disabled the materializer's `StageEmbeddedAttachmentNarrowing` call → the same 4 tests failed (the mixed-send test fails on its Restricted copy) → restored (no diff against 50cc32ce05), 22/22.
- Full run: `dotnet build` of the BFF 0 errors; filter Communication | RecordContainerResolver | UnifiedAccessControl 4324 passed / 0 failed / 2 skipped; `tests/Spaarke.ArchTests` 3088 / 0.

## 12. BFF hygiene (root CLAUDE.md §10), pre-merge measurement, 2026-12-09

- Publish size: `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/ -r linux-x64 --self-contained false` (framework-dependent linux-x64, Release), from fresh worktrees at short paths. Zipped with `Compress-Archive -CompressionLevel Optimal`, PDBs included (4).
  - master `905dd6309f` (`C:\r4m5`): 186 files, 42.21 MB.
  - branch `50cc32ce05` (`C:\r4b5`): 186 files, 42.10 MB.
  - Delta −0.11 MB. The branch is 349 commits behind master, so most of that is master's own change. No package was added. Re-measure after the master merge.
- `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.
- `/conflict-check`:
  - Open PR #3973 (provisioning L2 P2) also edits `tests/Spaarke.ArchTests/DocumentAccessPermissionWriterGuardTests.cs`.
  - Master changed `CommunicationService.cs` 7 times since the merge-base (#3907, task 158), including "a secure source's copy is left as built" in the email-archive placement that this task moved into `DecideSourceSecurityAsync`. Expect a conflict there at the master merge.
  - `RecordContainerResolver`, `CommunicationContainerResolver` and `MessageAttachmentMaterializer` are unchanged on master. #3880 is NOT on master yet.
- Placement: in the BFF, inside the existing Message pre-flight. The check is request-bound, runs before the send, and has no queue, schedule or AI dependency. It adds no endpoint, DI registration or package. New surface: one internal resolver entry and one `CommunicationContainerResolver` method (§11 answers in §9).
- **After the master merge (`93e13a9d9c`, 0 behind):** master `905dd6309f` 186 files, 42.21 MB; branch 186 files, 42.23 MB. **Delta +0.02 MB** (same convention as above). This is the whole 002–005 change set. No HIGH CVE.

## 13. Review pass 1 test gaps (F3 x2), 2026-12-09

Two missing tests found by the adversarial review. Tests only; no production change (`git diff -- src/server` is empty).

- `MessageAttachmentSecureSourceRuleTests.SendMessage_WithARestrictedSource_AndAFlaggedExternalAddresseeOnBcc_Is422SourceProtected` (rule (b), Bcc must-fire). To is internal and unflagged; the flagged-external partner is on Bcc alone. Asserts 422, code, title and detail, no send, no message row, no document or attachment row, no upload (the class's `RefusedBeforeTheSendAsync`), plus `failedDocumentId` and the "FR-09 b" warning.
  - Seeding proof: `DistinctRecipientAddresses` made to drop Bcc. The new test failed (1 failed, 22 passed in the class). Restored, rebuilt.
- `PreparedCommunicationContainerParityTests.ResolvePreparedContainerAsync_WithAStaleCopyOfTheRoot_RefusesLikeASavedRow_AndEnqueuesNothingForTheUnsavedRow` (resolver stale-copy guard). A communication filed under its first intermediate (read from `ChildAncestorLinks`), whose stored copy of the root is a non-secure matter while the intermediate's live root is the secure matter. The saved row refuses `container_ancestor_stale` (409) and enqueues (`sprk_communication`, saved id); the prepared row gives the same answer and the `RecordingRestampQueue` double records nothing. The rig's `Resolver` took an optional `CoreAncestorRestampQueue`.
  - Seeding proof: `staleId != Guid.Empty` removed from `RecordContainerResolver.StaleAsync`. The new test failed on "preparedQueue.Children to be empty" (1 failed, 32 passed). Restored, rebuilt.
- Verify: filter `MessageAttachmentSecureSourceRuleTests | PreparedCommunicationContainerParityTests | RecordContainerResolver`: 110 passed, 0 failed.

## 14. Review pass 2 (2026-12-09, opus, on the merged HEAD 6d1d51a077)

- No fail-open in (a), (b) or (c); ordering, 500/leak, prepared-row parity, the row-keyed resolver, the email archive and the master merge (task 158 create-time filing does not touch Message copies; `IsEmail`) were all checked clean. The code page bundles one `@spaarke/auth`.
- **F1 fixed:** an attachment-only send stored `Attached: <all file names>` as `sprk_body`, readable by every reader of the message (an external sharee on the matter, through `ExternalMessageEndpoints`), naming a Restricted source whose row the narrowing hides. `AttachedFallbackLine` now names only sources with no own Restricted marker and counts the rest ("1 protected file" / "N protected files"), in the stored body and the transport text alike. Test `SendMessage_WithAnEmptyBodyAndARestrictedSource_StoresAndSendsABodyThatNeverNamesTheRestrictedFile`; seeded (filter removed → it fails), restored.
- **K, for unified-access-control-r2 to decide:** a Limited source's copy is created Standard (the narrowing ranks Limited as not narrowed, so (c) never marks it), whereas the `.eml` rule (task 177 F1b) keeps Limited. Impact is small (contacts see no message attachments, NFR-01). Asked together with the `CommunicationHidden` question (pass 1 F1, pending).

## 15. Master merge, #3924 and the uac-r2 gate fixes (2026-12-09)

- **Master merged** (`9d4a994d7a`, #3995 / #3980 `GetSecurableContainerOwnersAsync`): the two r4 registry doubles that reach the resolver now set it up. 5039 tests pass.
- **Owner decisions:** the PR no longer waits for #3880 (word-add-in-r1 rebases onto the `OwnAccessPermission` line; Attach stays hidden until #3880 is live), and r4 takes #3924 (decisions.md).
- **#3924** (`6f115e2d96`): compensation in `MaterializeAsync`, covering the row first (found by the uploaded item when a create failed after committing) and then the bytes. `ISpeFileOperations.DeleteFileAsync` added, plus census entries in two ArchTests. Sonnet review: no F-class defect. Its follow-ups were applied: the create-committed-but-reported-failed lookup, the document build moved inside the try, and two tests. Known limit: path-keyed replace upload, with no reachable collision. 8 regression tests.
- **Gate: decision B and K7** (`66afbee208`): new reason `CommunicationRestricted` (`related_communication_restricted`), and the rule moved to the top-level `MessageAttachmentSourceRule`, which replaces `CommunicationService` in the K7 allow-list. Seeding: both must-fire tests fail; the guard fires on direct seam use.
- **Gate F1** (this commit): `LoadAttachmentsAsync` omits, for an external caller, any attachment ref whose document the narrowing does not return as Visible. Undecidable, faulted, no document or no narrowing all fail closed. The new scoped `ThreadAttachmentReadNarrowing` is the listed seam consumer. This also closes the same pre-existing gap for email attachments and the by-regarding / filtered reads. 7 tests; seeding: 6 of 7 fail (the internal control passes).
- **Decision 2 (Limited):** no change, known limit (uac-r2).
- **Flaky, not ours:** `ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut_FailsLoudlyAndLogsTheContainerId` times out under the full filtered run and passes alone (55/55).
- **Publish size:** re-measure against fresh master before the PR (the last measurement was +0.02 MB; since then, three small classes and one registration were added).
