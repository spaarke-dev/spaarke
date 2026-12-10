# Task 155: email documents created or linked after C exists copy C's filing (incl. #3879)

Started 2026-12-08 on the owner's "Yes, start #3879". Worktree `C:\wt155`, branch `task/wai-155-email-docs-filing-at-create`, from origin/master d2b48b089e (contains #3907 / task 158 at 77481bba14).

## 1. Re-scope: what task 158 already did

Task 158 added THE create-time helper `EmailDocumentFilingMirror.CreateFiling` (`Services/Communication/EmailDocumentFilingMirror.CreateFiling.cs`). It derives a document's filing from C exactly as the mirror and the backfill do: Resolved only (Q1), C's full filing (Q2), the owner through `ResolveOwnerAsync(ForChild)`, and the Access Permission through `DecideNewDocumentAccessPermission` (M6). It writes all of that in one create, and when filing cannot be decided the document is created unfiled with a retry entry.

| 155 path (POML) | State on master | 155 scope |
|---|---|---|
| Inbound archive + attachments (`IncomingCommunicationProcessor`) | Routed through the helper (`IncomingCommunicationProcessor.cs` ~1611; 158) | Done. ACs 1-2 are covered by 158's tests. No change. |
| Send-time attachments (`CommunicationService`) | Routed through the helper (`CreateEmailDocumentAsync` ~4157; 158) | Done. AC 3 is covered by 158's tests. No change. |
| Outbound archive + on-demand archive | Routed through the helper (158) | Done |
| **Office save .eml** (`OfficeService.SaveAsync` → `OfficeDocumentPersistence.CreateDocumentWithSpePointersAsync`) | Direct lookup from the PICK (`DocumentAssociationMap.TryApply`), owner and container from the pick, `sprk_relatedcommunication` = C | **#3879: in scope** |
| **Office save attachment children** (`UploadFinalizationWorker` ~1584-1604) | Same: pick lookup, parent's owner | **In scope** |
| **Office standalone attachment** (`OfficeService` ~742-767, task 143) | Same | **In scope** |
| Worker fallback create (`UploadFinalizationWorker` ~776-824, "should not happen in production") | Same | In scope; it takes the same filing the save decided (carried in the payload) |
| `CrossPathLink.FindAndLinkArchiveDocumentsAsync` | Writes `sprk_relatedcommunication` only | **In scope** |
| `EmailArchiveCommunicationLinkSweepJob` | Writes `sprk_relatedcommunication` only (Apply) | **In scope** |
| `MessageAttachmentMaterializer` (chat/ACS) | Out (R11) | Out; AC "chat/ACS unchanged" |
| Invoice submission documents | Excluded by the helper (`IsSubmissionDocument`) | AC "unchanged" |

Field-mapping-r1 task 080 (email-document lookups refused as mapping targets) is merged (#3685) and live on dev, so escalation trigger 2 does not fire.

## 2. The Office save today (code-mapper, file:line on d2b48b089e)

`OfficeService.SaveAsync`:
1. Capture C (`CaptureWithOutcomeAsync` :698).
2. `ReconciledEmailFiling.FileIfUnfiledAsync` (:706). This runs only when the save reconciled to an EXISTING C (`ReconciledToExisting`):
   - an unfiled C, with Write on it → filed to the pick;
   - filed to the pick alone and Suggested → confirmed (task 140);
   - otherwise C is never moved.
3. `ResolveEmailCommunicationAsync` (:798).
4. Owner from the PICK (`DocumentOwnershipOf(targetType, targetId, C)` :822-835).
5. Container from the pick (`ResolveContainerAsync(request)` :928).
6. Upload.
7. The .eml create (`OfficeDocumentPersistence` :400): the `TryApply(pick)` direct lookup and `ApplyEmailCommunicationOutcome(C)`.

The worker's attachment children use the same pick lookup and the parent's owner. `SaveResponse.EmailFiling` (task 131) reports what was done to C but never names a record.

## 3. Design (proposed)

**One computation.** The Office save uses the helper's own decision (`CreateFiling.PlanAsync`) and does not compute C's filing a second time. With a probe document (the .eml as it will be built, holding no filing link), the plan gives C's filing columns, the owner and the Access Permission.

**When the plan is Filed (C is a Resolved email filed to X, which may differ from the pick Y):**
- the .eml and every child take C's filing:
  - the primary in the direct lookup, the others in `sprk_related{type}` (owner 2026-12-05, option A);
  - the plan's owner;
  - the plan's Access Permission and inheritance record;
  - `sprk_relatedcommunication` = C on every child (R9).
- The SPE container is X's primary record's (ordering: C's filing → container → owner → upload).
- The create's field-mapping source is X: the record actually written.
- C is never moved (Q3).
- **M5:** before anything is written, `CallerRecordAccessProbe` as the user must answer Read + AppendTo on EVERY record the slots name. Any "no" refuses the whole save with the same body as a non-existent target, and nothing is written. **S15:** that covers a secure X the caller cannot read; `sprk_createdbyperson` is never written there.
- The response tells the pane where the email is filed. This needs a new additive field (§5 question). Per S16, it names X only when the caller can Read X.

**When the plan is not Filed:**
- **New capture.** The save created C, so `ReconciledEmailFiling` does not apply. If the new C is Resolved to the pick, the plan is Filed to the pick and the result is the same as today. If it is not Resolved, the behaviour is the open owner question D3 below. Escalation trigger 1 fires if this changes where a new capture's file lands, so the recommendation keeps the pick.
- **C unconfirmed (Suggested, Pending Review, Ambiguous, Unresolved, no status) or unfiled:** open owner question D3.

**Mechanics.**
- The typed create (`CreateDocumentRequest` → `DataverseServiceClientImpl.CreateDocumentAsync`) stays the Office creator, so field-mapping-r1's guards G1-G6 stay whole.
- `CreateDocumentRequest` gains the related filing lookups beside `Association` (new member, `[JsonIgnore]` per G4). Its §11 justification: the existing `Association` + `RelatedServiceRequestId` cannot carry C's several records; extension is preferred to a second creator; without it the Office .eml cannot be created with C's full filing in one write.
- After the create, the helper's post-create steps run for the Office row too: the re-filed-meanwhile check / retry entry, and the secure sharee mirror. They are exposed from `CreateFiling` and not re-implemented.

**Linkers (`CrossPathLink`, sweep job).** These link an EXISTING archive. When C is a Resolved email and the archive is an unfiled follower, the link also puts the helper's "unfiled at create" entry in C's marker (the helper's own `AddCreateEntryAsync`). The 158 retry then files it with C's filing (one computation; no second writer). An archive already filed to a record is filed on its own and is left (158 rule (2), owner 2026-12-06).
- Known limit: the retry writes only while `EmailDocumentFilingAlignment__WritesEnabled` is on, the same switch as all of 158.
- Alternative if uac-r2 prefers: write C's filing in the link's own update.

## 4. NotPermitted (M6 / AC 13)

An Office save whose C is filed to records the caller lacks Read or AppendTo on is refused as a whole, with the non-existent-target body. Nothing is created: no job row, no upload, no document, and no change to C. This is the same refusal shape as an inaccessible pick today.

## 5. Owner decisions

- **D3, decided 2026-12-08 (owner): "Keep the user's pick".**
  - When C is not a confirmed (Resolved) email, the Office save files its new documents to the pick, as today.
  - The known limit stands: a later confirm of C to another record leaves them on the pick, and 158's dry run counts them.
  - New captures are unchanged, so escalation trigger 1 does not fire.
- **D4, proceeding under Q3 (owner 2026-12-04, "the pane says where it is filed"):**
  - It is an additive response member, written only when the plan was Filed to a record other than the pick and the caller holds Read on it (S16).
  - It is otherwise omitted.
  - The pane text stays task 157's.

- **uac-r2 rulings (2026-12-08/09), all adopted:**
  - **M6.** Keep the shared access decision; do not change `CoreAncestorResolver`.
    - A filed C's stored value equals its roots' value by rule, and the reconciler resets a value set by hand.
    - Read-time `ExternalDocumentNarrowing` covers the window through `sprk_relatedcommunication`, which every 155 document carries in its create (tests 7c/7d must fire).
  - **A Resolved C with an undecided plan.** The whole save is refused before any write, and the refusal names no record:
    - `owner_refused` → OFFICE_022;
    - read faults and `plan_fault` → OFFICE_014, retryable;
    - `filing_conflict` and `access_undecided` → OFFICE_014, not retryable.
  - **D3 / new capture with undecided access.** Never refused. The document is Restricted with `AccessInheritance.OwnNarrowingUntilEmailIdentified`, through the one setter `ApplyEmailCommunicationOutcome`, linked to C in the same create. The next pass releases it to the floor.
  - **A new capture** decides at once and is never refused for access.

## 7. As built (parts 155a–155d) and known limits

**Design choices made during the build:**
- **Probe entity sets.** The M5 probe resolves entity sets through `EntityAccessFilter.TryResolveEntitySet`, then `RegardingNameFields.EntitySetName`, so organization and service request resolve. The filter's lockstep map is not widened. A guard test checks that every target table of the filing map resolves.
- **The 403 body.** The M5 refusal is the filter's own 403, extracted into `EntityAccessFilter.InsufficientRightsProblem`, naming the pick's type.
- **Worker documents.** Attachment children and the worker's fallback create take the save's decision from `UploadFinalizationPayload.EmailFilingDecision`. That includes `PlannedOn`, C as planned, so the re-filed-meanwhile check stays real. A message from before the change behaves as before.
- **Linkers.** After a link, both linkers stamp the C link on the archive's children (the mirror's `StampArchiveChildrenAsync`) and add "unfiled at create" entries (`AddCreateEntryAsync`). 158's 2-minute retry then files them while WritesEnabled is on; there is no new writer.
  - A second hand-over runs after step 4.5, for a C whose status arrives there.
  - One link may stamp children of C's other archives, writing only the C link (accepted).
- **Census waiver.** The probe .eml and the staged decision row are never written, so they are waived in `RecordOwnerAssignmentCensusTests`.
- **Guard false positive.** `SubmissionMarkerWriterGuardTests` now reads a named `linkedAccess:` argument as no submission flag.

**Known limits:**
- A legacy child with no source type is not a follower: it is stamped but not filed, and it is counted.
- An archive with more than 200 children hands over the first 200; the backfill covers the rest.
- A C found only by Message-ID (the capture failed) takes the D3 path.
- M5 refuses any filing table that neither map resolves (fail closed); none are known today.
- On the Filed path the pick's own association is not written; the documents take C's filing (owner Q3).

**Review fixes (155e, 2026-12-09).** These came from one adversarial review (opus) and the code-review / adr-check, and a scoped re-check of the fix diff found no F-class finding.
- **F1:** a Filed plan that names no record column falls back to D3 (`KeepThePickAsync`), and `FiledOwner` requires `IsFiled`.
- **F2:** with no governing record, the container and `EmailFiledTo` come from the plan's first record. When the container cannot be determined, the save is refused before any write: OFFICE_014, not retryable for a 4xx or FailClosed, retryable for a 5xx or a read fault.
- **F3:** an attachments add copies the existing .eml's filing (lookups, owner, and Access Permission with its record), carried as `Pick` plus `Targets`. No decision, M5 or after-create runs for an add.
- **F4:** a null rights answer gives a retryable OFFICE_014.
- **F6:** cancellation propagates in the linkers.
- **F7:** the ArchTest `EmailDocumentFilingApplyCallerGuardTests` allow-lists the callers of `TryApply(CreateDocumentRequest, …)`.
- **Taken to uac-r2 (F5):** the Office setter drops a decided Access Permission that has no `sprk_accessinheritance` record, because the typed stager (task 189) refuses a value without its record. `CreateFiling.CreateAsync` writes the value regardless.

**Further known limits (from the re-check):**
- An added child of a secure .eml gets no immediate secure-sharee mirror; the reconcile pass covers it.
- An add copies the .eml's filing without an M5 probe. The child gets the .eml's container and access, so nothing new is exposed.
- With several non-governing records, the first record follows `OwnedColumns` order.
- An add copies only the 12 owned filing columns.
- The F7 guard allow-lists by file, not by call site.
- On an add, the .eml's team is used even when the pick's owner is refused.

**ADR-008:** the M5 check runs inside `OfficeService`, not in a route filter, because the records to check are known only after the save has read C's filing. It returns the filter's own 403 body through `EntityAccessFilter.InsufficientRightsProblem`. This follows the existing in-service checks (`CallerRecordAccessProbe`, task 140's A1 instance) and is compliant.

**§11 lines:**
- `OfficeService` gains the existing scoped `EmailDocumentFilingMirror` dependency to call `CreateFiling`, the one create-time filing decision. Without it the save would compute filing a second way.
- `CreateFiling.AfterCreateAsync` is the existing after-create step of `CreateAsync`, split out so a typed create can run it. Without it, a document created through `CreateDocumentRequest` would skip the marker and secure-sharee steps.

**Publish size:** +0.03 MB against the merge-base build (42.21 → 42.24 MB zipped, 186 files, no package changes).

**Gate fixes (155f, 2026-12-09), from uac-r2's conditions and field-mapping-r1's nits on PR #3987:**
- **C1 (uac-r2):** a decided Access Permission without its `sprk_accessinheritance` record never creates a wider document. The typed stager refuses a value without its record (task 189), and the Office setter used to drop it, so the document was created Standard. This happens only where documents have no record column (the decision then only raises the value).
  - `CreateFiling.DecideAccessOnlyAsync` (and `PlanAsync`) take `valueNeedsItsRecord`; the Office save passes true, so such a value is undecided (`access_undecided`).
  - A Resolved C is refused before any write (OFFICE_014, not retryable). D3 takes the provisional Restricted through `ApplyEmailCommunicationOutcome`.
  - The setter itself never drops a value above Standard that has no record: it takes the provisional Restricted. A Standard with no record writes nothing, which is the same value.
  - The 158 paths (`CreateAsync`, the retry) pass false and are unchanged: their generic create writes the value without a record.
  - Known limit: in an environment without the record column, the provisional fallback itself writes `sprk_accessinheritance`, so the Dataverse create fails there. The save then fails rather than creating a wider document. This was already true of the unidentified-email fallback.
- **C2 (uac-r2): done as option (b), the second fix uac-r2 offered.** The .eml filed like C keeps the container of the record it is placed with (C's governing record, or under F2 the first record of its filing). When its owner is secure (the plan's owner, `RecordOwnerResolution.IsSecureOwner`) and that container is not a secure record's own (the resolver's outcome is not `ResolvedSecure`: a business-unit or the configured default container), the save is refused before any write: OFFICE_014, not retryable, naming no record. Both facts are already in hand; no new read.
  - Applied to the whole Filed path, at the one point where it picks its container, not only to F2.
  - Option (a), C's own ancestry, was rejected: the resolver holds C's service-request link (`container_ancestor_unverifiable`, 409), so a service-request-only save would become a permanent OFFICE_014, and an organization-only save would move to C's container.
  - The existing service-request-only and organization-only tests pass unchanged (their owner is not secure).
  - The pick path (an unconfirmed C, D3) is not changed: its container is not checked against a secure owner. Filed as ISS-048 (#3988).
- **N1 (field-mapping-r1):** the worker refuses a carried filed decision with no owner team, as it does an incomplete carried decision. The fallback create fails the message and creates nothing; each attachment child counts as a failed attachment. The owner never comes from the pick for a document filed like C.
- **N3:** the G1 guard's comment says how the filed path applies its filing (`EmailDocumentFilingMap.TryApply(CreateDocumentRequest, …)`, create-only by type, callers guarded by F7).

**uac-r2's accepted known limit:** a legacy user-owned .eml, or one holding a value with no record, gives its added children the pick's team or Standard until the reconcile pass. The ancestor leg still hides them externally. After C1, a child of an .eml holding a value above Standard with no record is created provisional Restricted, not Standard.

**Decided by the owner (2026-12-09, "Yes, follow email"):** the standalone attachment save (task 143) follows C exactly as the .eml does. See §155g at the end of this file.

## 5a. Questions as asked

- **D3, an Office save when C is NOT confirmed.** Cases: C Suggested or under review on another record Z, or C left unfiled because the user may not change it, or a new capture that is not Resolved.
  - **(A, recommended)** Keep today's behaviour: the new documents are filed to the record the user picked. Q1 governs only what is copied from C, and the user's pick is their own filing of the document. A new capture's documents never change (trigger 1).
    - Known limit: if C is later confirmed to Z, these documents stay on the pick, because they are filed on their own (158 rule). 158's dry run counts them.
  - **(B)** Create them unfiled with a retry entry, so they follow C once it is confirmed (strict Q1 alignment). The user's pick is not kept on the documents.
- **D4, the response field naming X** (Q3: the pane says where it is filed). It needs an additive `SaveResponse` member, e.g. `emailFiledTo { entityType, id, name }`. It is written only when the plan was Filed to a record other than the pick and the caller can Read it (S16), and omitted otherwise. The pane text stays task 157's.

## 6. Test scope (closed set, per ACs)

- Office save, C Resolved to X, pick Y: C is unchanged; .eml + children carry X (direct + related), X's container and owner; the mapping source is X; the response names X.
- Office save, new capture to Y: unchanged (lookup, container, owner, mapping source Y).
- M5 / S15: a slot naming a record the caller lacks Read or AppendTo on → refused with the non-existent-target body; nothing written; a secure X the caller cannot read → nothing created, no `sprk_createdbyperson`.
- M6: a hand-Restricted C → the document is Restricted, `sprk_relatedcommunication` = C, team owner, hidden from a contact of the record before any reconciler pass. C Standard with an inherited Restricted value → Restricted.
- NotPermitted as defined in §4.
- CrossPathLink + sweep: linking an unfiled archive to a Resolved C files it with C's filing; an already filed archive is left; a Suggested C writes nothing.
- Chat/ACS and invoice-submission documents are unchanged.
- D3 per the owner's answer.

Anything beyond that gets a one-line justification here.

## 155g: standalone attachment follows its email

**Owner decision (2026-12-09):** "Yes, follow email". An Outlook attachment saved on its own (task 143) follows its parent email's communication C exactly as the email's .eml does (task 155b-2).

**The change (brief `155-briefs/brief155g-standalone-attachment.md`, plus the coordinator's scope change to classify in the create):**
- `CreateDocumentRequest` gains `SourceType` (`sprk_sourcetype`) and `IsEmailArchive` (`sprk_isemailarchive`), both `[JsonIgnore]`. `DataverseServiceClientImpl.StageDocumentEmailClassification` stages them in `CreateDocumentAsync`; null writes nothing.
- The Office save's create (`OfficeDocumentPersistence`) and the worker's fallback create (`UploadFinalizationWorker.CreateDocumentRecordAsync`) write `IsEmailArchive = true` for an Email save's .eml and `SourceType = 659490004` (Email Attachment) for an Attachment save. The follow-up update and the worker's Step 2 update no longer write `IsEmailArchive` (one writer). The submission .eml keeps its archive flag, now written at create, and never takes the source type. The worker's attachment children are unchanged.
- `OfficeService` runs the 155b-2 decision for an Attachment save when there is no submission, no attachments-add and no named email add, and the parent's capture gave a non-empty C. "Reconciled to existing" is the parent capture's. The plan probe stages the C link plus the Email Attachment source type (no archive flag); `KeepThePickAsync`'s staged row carries the source type too. M5, C2, F2, the plan's owner, `valueNeedsItsRecord`, `EmailFiledTo`, `AfterCreateAsync`, the refusal mapping and the worker carry are reused unchanged.
- `CreateDocumentWithSpePointersAsync`'s guard admits an email filing for an Email or Attachment save. The submission narrowing stays Email-only, and a filing with no communication still throws.
- The worker's fallback create already handled a carried decision for any email-derived payload (`IsEmailDerived`: Email or Attachment): `ThrowIfFiledWithoutItsTeam`, `ApplyCarriedFilingTargets` and `AfterCarriedFilingCreateAsync` run and the pick is skipped. Only the classification was added there.
- No change to `EmailDocumentFilingMirror*` or `EmailDocumentClassifier`. No new refusal code, endpoint or DI registration.

**Known limit (rewritten now that the classification is at create):** the earlier limit — "a failed follow-up update leaves the document `LinkedOnly`, so it does not follow C" — no longer applies: the source type and the archive flag are in the one create write, so a document that exists is classified. What remains: an attachment saved on its own under an unconfirmed C stays on the pick (D3), like the .eml; if C is later confirmed elsewhere it follows C through the 158 mirror, because it is now an Email Attachment of C, not hand-linked. A standalone attachment whose parent email could not be captured has no C link, is created Restricted with its source type, and the classifier keeps it `LinkedOnly` (it needs the C link) — unchanged from before.

**The attachments-add children:** their follow-up update still writes `SourceType`. It decides nothing: they classify as `ArchiveChild` through `sprk_parentdocument`, so that write has no failure mode that changes their filing, and moving it is not filed.

**§11 for the two new members:**
1. **Existing:** `UpdateDocumentRequest` has both (`SourceType`, `IsEmailArchive`).
2. **Extension:** the update is a second write that can fail after the create; extending it cannot make the classification part of the create.
3. **Cost of doing nothing:** a failed follow-up leaves the document `LinkedOnly`, so it does not move on a later secure re-file of C.

**Create-path readers of `sprk_isemailarchive` / `IsEmailArchive` / `sprk_sourcetype` / `SourceType` across `src/server` (checked for a change in behaviour now that they are in the create):**
- `EmailDocumentMappingTargets.IsEmailDocument` reads `sprk_isemailarchive` on a create payload, but only for `RecordCreationService` and push/Repair; the Office save is a named exception outside it, and the C link already marks the row there.
- `ParentLineage.BffOwnedDocumentColumns` / `RefuseAppOnlyWrite` lists `sprk_isemailarchive` for generic app-only writers; the typed create does not ask it.
- `RecordReparent.ParentChangesOf` reads update lookups only.
- `ExternalDocumentNarrowing.EmailArchiveField` is read-time (submission marker plus the archive flag). The submission .eml's archive flag was already true; it is now written at create.
- The task 095 stager (`StageDocumentCommunicationFields`, the submission marker) does not read these columns.
- Owner resolution (`DocumentOwnershipOf` / `ResolveOwnerAsync`) uses association, communication and caller only.
- The 155 plan reads only its probe entity; the Attachment probe stages the source type by design.
- Dedup (`ContentDedupDetector`, `DocumentUrlIdentityResolution`) runs before the create, over existing rows.
- `CommunicationService.ItemAlreadyBoundAsync` reads `sprk_sourcetype` in outbound-archive repair, not on this path.
- Dataverse-side rules: none (ADR-002, no plugins).

**Tests (closed set):**
- `OfficeVersionSave/OfficeAttachmentSaveFollowsEmailFilingTests.cs` (10): 1 Resolved C with full rights (C's direct + related filing, the plan's owner and container, source type in the create, `EmailFiledTo`, the decision carried); 2 Append To lacking on one record (403 OFFICE_009, nothing written); 3 C2 (OFFICE_014, not retryable, nothing written); 4 C Suggested (pick, source type); 5 new capture (pick); 6 no communication (Restricted, source type, no decision, the guard does not throw); (c) an undecided filing is refused (OFFICE_014); 8 the worker's fallback create for an Attachment payload with a carried Filed decision (targets applied, pick skipped, source type in the create, after-create look at C); (b) the created attachment follows a later re-file of C — approach: the save's own `CreateDocumentRequest`, staged through `StageDocumentEmailClassification`, is seeded into `EmailFilingMirrorWorld` linked to C on the old matter, and `RefileAsync(MoveTo(NewMatter))` moves it; 9/(e) the classifier gives `EmailAttachment`.
- `OfficeVersionSave/OfficeEmailDocumentClassificationAtCreateTests.cs` (8): (a) the .eml is an archive in the create and the update no longer writes the flag; the attachment is an Email Attachment in the create, never an archive; a Document save carries neither; (d) the submission .eml has the archive flag and no source type; 7 the guard admits an Attachment, refuses a Document, refuses the submission narrowing, and refuses an Attachment with no communication.
- `tests/unit/domain/Dataverse/DocumentEmailClassificationStagingTests.cs` (3): the stager writes exactly the source type, exactly the archive flag, or nothing.
- `DocumentCreateOwnershipContractTests.PostDocument_WhenTheBodyNamesAnEmailClassification_NeverTakesIt`: a body naming `sourceType` and `isEmailArchive` leaves both null.
- `OfficeDocumentSaveGuardTests`: `ServerOnlyNames` += `SourceType`, `IsEmailArchive` (field-mapping-r1); new G2 (`CreateDocumentAsync` calls `StageDocumentEmailClassification(document, request)`, with must-fire and must-not-fire controls) and G4 (both members exist and are `[JsonIgnore]`).
- (d) The attachments-add children are unchanged: the existing UploadFinalization suite runs unchanged.
- Existing tests adjusted for the change, none weakened:
  - `OfficeEndpointsContractTests` world (`CreateDocument`): the row now stores the create's `IsEmailArchive` and `SourceType`, as Dataverse does. Without it, 40+ attachments-add tests saw the saved .eml as no archive and refused the add (403), because the flag had moved out of the update the fake read it from.
  - `OfficeEmailSentDateTests`: the email save's update is found by its `EmailDate` (it was found by `IsEmailArchive == true`), and the archive flag is asserted on the create.
  - `OfficeEmailDocumentCommunicationLinkTests` (+ `.ParentFromRequest`), six attachment-save assertions: a standalone attachment linked to C now carries the Access Permission its parents give it (Standard, 100000000) instead of null, exactly as the linked .eml has since 155b-2 (line 94 of that file). Null already read as Standard, so the effective access is unchanged; the value is now written. K1 holds: a client-sent Message-ID with no capture is never reconciled, so it only keeps the pick, never files elsewhere.

**Fail-before evidence:** with `OfficeService.cs` reverted to HEAD (b20ecc5dcf) and everything else kept, `OfficeAttachmentSaveFollowsEmailFilingTests` ran 6 failed / 4 passed. Test 1 failed with "Expected created.Association!.Field.LogicalName to be "sprk_project" … but "sprk_matter"" (the attachment stayed on the pick). Tests 2, 3, 4, 8 and (c) also failed. The 4 that passed are 5, 6, (b) and 9, whose assertions the create-time classification alone satisfies. The 155g file was then restored and its `LastWriteTime` touched. The stager, G2 and G4 tests do not compile or fail without the new members and the stager call.

**Gate results (committed tree 8401183113, after lint-staged):** `dotnet build src/server/api/Sprk.Bff.Api/` 0 errors, 0 warnings. `FullyQualifiedName~Office` 1544 passed / 0 failed / 7 skipped (1551; was 1526/0/7, +18 new Office tests). The six filters (UploadFinalization, EmailDocumentFiling, AccessInheritance, CrossPathLink, EmailArchiveCommunicationLinkSweep, Communication) 4666/0/2 (was 4663/0/2). ArchTests 3133/0/0 (was 3130/0/0, +3: G2, its control, G4). `OfficeDocumentSaveGuardTests` + `EmailDocumentFilingApplyCallerGuardTests` 27/0; no new apply-caller file, G1's site count unchanged. `dotnet format --verify-no-changes` on the touched files is clean except pre-existing findings in lines this task did not touch: IMPORTS in `OfficeDocumentPersistence.cs` (known) and in `OfficeEmailDocumentCommunicationLinkTests.cs`, and IDE1006 at `DataverseServiceClientImpl.cs:41` (`_serviceClient`). The first gate run on 3e9e6367e9 found the 54/13 fixture failures fixed in 8401183113 (listed above).

## 155h: an email re-save adds attachments under an .eml filed like its communication

**Finding (a review finding on PR #3987, P2).** An email whose communication C is a Resolved email filed to X, saved from Outlook with the pick Y, gets an .eml filed like C (to X, in X's container; 155b-2). Saving the same email again with the same pick and more attachments ticked matches the first job's key, so it is task 138's key-matched add. That add placed the new children by the pick: `EmailAttachmentAddPlanner.IsPlacedHereAsync` found the .eml filed to X, not Y, and answered `NotFiledToTheRecord`, and the container check beside it resolved Y's container, not X's. The save returned the first job as a duplicate, and the newly ticked attachments were silently not saved.

**The fix (`OfficeService`, `EmailAttachmentAddPlanner`).** On the key-matched add path, in this order:
1. `AuthorizeEmailAttachmentAddAsync` ("write" on the .eml) still runs first, before anything about the .eml is read.
2. The .eml row's own `sprk_relatedcommunication` is read app-only (`EmailAttachmentAddPlanner.CommunicationOfEmlAsync`); the request's Message-ID lookup is never used for it. No C: the add runs as before (pick placement, pick container). A read that faults: the duplicate answer, as the planner's own faults are.
3. With C, the existing `DecideEmailSaveFilingAsync(request, C, reconciledToExisting: true, …)` runs: one decision, not a copy.
   - A refusal (M5, undecided, unreadable) is the save's answer, the same refusal a first save gets. Nothing is queued.
   - Filed (`Governing` set): the planner places the add with a new mode, `IsFiledExactlyAs(row, decision.AtCreate.Targets)`. Every `DocumentLinkFields.All` column except `sprk_relatedcommunication` and `sprk_email` must hold the target's record, or be empty where the targets name none; a target column outside those links fails closed. `IsFiledTo` and `IsPlacedHereAsync` are unchanged for every other caller. An .eml whose filing differs from C's current filing (C re-filed, the mirror behind) adds nothing: the duplicate answer.
   - Kept on the pick (D3, or F1 with no record column): as before.
4. The container on the Filed path is the Filed path's own derivation: the block the create path used (governing record, F2 `GoverningIsFirstFiled` refusal handling, C2 secure-owner check) is now `ResolveFiledContainerAsync`, called by both the create and this add. A container that differs from the .eml's drive keeps the duplicate answer; a C2 or F2 refusal is the save's answer.
5. The children still copy the .eml row's filing, owner team and Access Permission (155e F3, `EmailFilingAtCreate.CopyOfEmlFiling`); unchanged.
6. The add's response carries `EmailFiledTo` (`EmailFiledToAsync` over the decision), as the first save's does.

**Behaviour change to note:** a key-matched re-save of such an .eml by a caller who has since lost Read or Append To on a record of C's filing now gets the M5 403, where it used to get the duplicate answer. This is the brief's rule (a refusal is the save's answer) and the same answer a first save gets.

**Known limit (field-mapping-r1 re-check, 2026-12-10):** `IsFiledExactlyAs` compares all 15 non-identity link columns, but the 155 filing owns only 12. A Filed .eml that someone later hand-links to a record in one of the other three (an agreement, a vendor organization…) no longer matches: the key-matched re-save adds nothing and answers as a duplicate, as task 138 does for a re-filed .eml. This is the safe direction. A child copies only the 12 owned columns, so adding it would file the child to fewer records than its .eml.

**A faulted read of the .eml's C never reaches the pick-based plan:** `resaveFaulted` skips `PlanEmailAttachmentAddAsync` entirely (plan null → `attachmentAdd` null → the duplicate answer, nothing queued). The pick-based placement, which is the defect, is reached only when the .eml row has no C.

**Named add path (task 141).** It cannot hit the silent skip: the pane sends the record the .eml is filed to (`SaveTarget.record`, from the identity route: the .eml's own direct slot, else C's record), not the picker, and every placement or container mismatch on that path is an explicit refusal (`PlanNamedEmailAttachmentAddAsync`: 403 OFFICE_009), never a duplicate answer. Not changed.

**§11 for the new members:**
- `EmailAttachmentAddPlanner.CommunicationOfEmlAsync`: (1) Existing: `PlanCoreAsync` reads the same column, but only after the decision is needed and with the full filing. (2) Extension: the decision must run before planning, because placement needs its targets, so the plan's own read comes too late. (3) Without it, the add has no C to decide over except the request's Message-ID, which the brief forbids.
- `EmailAttachmentAddPlanner.IsFiledExactlyAs` and the `filedAs` parameter of `PlanAsync` / `PlanCoreAsync` / `PlanEmailAttachmentAddAsync`: (1) Existing: `IsFiledTo` / `IsPlacedHereAsync` (record-by-type placement). (2) Extension: changing them would change the named add and the other callers, which the brief rules out. (3) Without it, the add of an .eml filed like C is refused as not filed to the pick, which is the defect.
- `OfficeService.ResolveFiledContainerAsync`: an extraction of the create path's block, not new behaviour. (1) Existing: that block. (2) Extension: it is the extension. (3) Without it, the add would need a second copy of the F2 and C2 rules.

**Tests** (`tests/unit/Sprk.Bff.Api.Tests/Api/Office/OfficeEmailResaveFollowsCommunicationFilingTests.cs`, 9, over `EmailFilingSaveHost` and the real worker): 1 the bug (C Resolved to X, pick Y: the add is queued, the child carries X's direct and related filing and the .eml's owner, `duplicate` false, `EmailFiledTo` names X); 2 no Append To on X (403 OFFICE_009 `insufficient_rights` for the pick's type, nothing queued); 3 C re-filed (C now holds X alone, the .eml X and the event: duplicate, nothing queued); 4 X's container moved (duplicate, nothing queued); 5 C2 (secure owner, a matter that is not secure: OFFICE_014 not retryable, naming no record, nothing queued); 6 D3 regression (C Suggested, the .eml on Y: the add as today, no `EmailFiledTo`); 7 no C on the .eml row while the request's Message-ID reconciles to a C Resolved to X (the add by the pick, as today); edge: the read of the .eml's C faults (duplicate, nothing queued); edge: an undecided Access Permission for X's filing (OFFICE_014 not retryable, nothing queued).
- Not covered by a new test: the F2 refusal on the add path. It is the extracted helper's unchanged code, which the existing create-path F2 and C2 tests (`OfficeEmailSaveFilingReviewFixTests` F2_*, `OfficeEmailSaveFilingSecureContainerTests`) now run through.
- The file sits at the path the brief named; the 155 siblings are in `tests/integration/data-mutation/OfficeVersionSave/` (same assembly).

**Fail-before evidence.** With `OfficeService.cs` and `EmailAttachmentAddPlanner.cs` reverted to 5a528e27bb and the test file kept, the new file ran 4 failed / 5 passed. Case 1 failed with "Expected response.StatusCode to be HttpStatusCode.Accepted … but found HttpStatusCode.OK", the body being the plain duplicate (`"duplicate":true`, no `attachmentsAdded`). Cases 2, 5 and the undecided edge also failed (each got the duplicate answer instead of its refusal). The five that passed before are the duplicate-answer and as-today cases (3, 4, 6, 7, the read fault), which hold the old behaviour where it must not change. Both files were then restored, their `LastWriteTime` touched, and the file ran 9/9.

**Gate results (committed tree 479a42fcbd, after lint-staged):** `dotnet build src/server/api/Sprk.Bff.Api/` 0 errors, 0 warnings. `FullyQualifiedName~Office` 1553 passed / 0 failed / 7 skipped (1560; +9 new). The six filters of 155g (UploadFinalization, EmailDocumentFiling, AccessInheritance, CrossPathLink, EmailArchiveCommunicationLinkSweep, Communication) 4713/0/2. ArchTests 3268 passed / 1 failed: `WithWebHostBuilderRatchetTests` FR-12 flags `EmailFilingSaveHost.Build` (`OfficeEmailSaveFilingAtCreateTests.cs` line 415), a per-test host the master merge's new ratchet (bff-test-host-sharing-r1) does not baseline. That file is unchanged by 155h; the failure comes with the merge (5a528e27bb), not this fix, and is left for the coordinator (a baseline entry or a conversion to `SharedHostTest`). The new 155h tests build their hosts through that same helper, as the 155 siblings do, so they add no new site.

### 155h review follow-ups (uac-r2 review of PR #3987: accepted, no F findings)

**K1 (known limit, recorded; no code).** The decision now runs before the planner knows whether anything is missing. So a plain re-save with nothing new can get the M5 403 (the caller lost access to a record of C's filing; intended, the same answer a first save gets) or a retryable OFFICE_014 on a transient read fault (new). Both fail closed and reveal nothing. Accepted as a known limit (uac-r2 K1). The optional alternative, answering as a duplicate when the decision refuses and nothing is missing, was not taken, because placement needs the decision's targets before the planner can run.

**K2 (done).** On the key-matched add path, the children's `sprk_relatedcommunication` came from `ResolveEmailCommunicationAsync` (the request's Message-ID), while the decision ran over the .eml row's own C (`resaveCommunicationId`). If the two differed, the children linked to a C other than the one checked. Now, when `resaveCommunicationId` is set on that path, it is the communication the children link to, and everything derived from it on the add path (the `addCommunicationId` gate on `CopyOfEmlFiling`, the owner question) uses it. Other paths are unchanged; the named add (task 141) already used the .eml row's link.

**K3 (done).** `OfficeEmailResaveFollowsCommunicationFilingTests` now 12: case 2 also asserts the refusal body holds no X id anywhere and no `emailFiledTo`; 3b, the reverse of 3 (the .eml's event column empty where C's decision names the event: duplicate, nothing queued); 3c, the .eml re-filed on its own to a matter Z that C does not name, C still Resolved to X (duplicate, no job, no child, no document, row or C write); 8 (K2), the request's Message-ID reconciles to C2 while the .eml row names its own C Resolved to X: the add's child carries the .eml row's C in `sprk_relatedcommunication`, not C2.

**K2 fail-before evidence.** With only `OfficeService.cs` reverted to 4572045888 and the test file kept, the file ran 1 failed / 11 passed: case 8 failed with "Expected child.RelatedCommunicationId to be {…00c7} … but found {…00c1}" (the child linked to C2). The new K3 cases (3b, 3c and case 2's added asserts) pass on both trees: they pin behaviour 479a42fcbd already had. `OfficeService.cs` was then restored, its `LastWriteTime` touched, and the file ran 12/12.


## 155 test-host conversion (bff-test-host-sharing-r1)

**Why.** Master's `WithWebHostBuilderRatchetTests` (FR-12) flagged `EmailFilingSaveHost.Build`, a host per test. Owner decision: convert, no baseline entry. Test-only change; `src/**` unchanged. Commit d68d855d26.

**What.** New class fixture `OfficeVersionSaveEmailFilingHost` (derives from `OfficeVersionSaveCaptureHost`). It registers once: the reconciled filing over the request's own caller probe, `CoreAncestorResolver` over a per-test column-probe slot, and `ISecurableEntityRegistry` as a slot proxy. `EmailFilingSaveHost` stays the tests' API, now over the fixture. When it is made it sets the world and the document owner (`UseWorld`, `UseOwnership`). At the first request, when the per-test host used to be built, it sets the capture, the communication store (the host's own Dataverse, as before), the column probe (`SecureChildShareWorld.ColumnProbe()`, less the document record column when `DocumentsLackAccessRecordColumn`) and the registry (the base host's world-backed one, or the known-tables double when `KnownNonSecurableTables`). The ten classes derive from `SharedHostTest<OfficeVersionSaveEmailFilingHost>`. Only arrange code changed: no assertion, name or attribute. One private static helper became an instance method. `OfficeEmailResaveFollowsCommunicationFilingTests` moved to `tests/integration/data-mutation/OfficeVersionSave/` (same assembly and namespace, so the same test names).

**Not converted.** `ChildAccessPermissionReconcileTests` (Task155 partial, 2 tests) belongs to uac-r2. Sharing would put every one of its tests on the fixture, so it keeps a host per test through `EmailFilingSaveHost(bool existing)`, marked `// Keeps its own host: …`. That file is unchanged. No test asserts on host start-up.

**Counts (per class, before → after; all passed, 0 failed, 0 skipped).** AttachmentSaveFollowsEmailFiling 10 → 10; EmailAttachmentAddCopiesEmlFiling 5 → 5; AtCreateExternalPlane 4 → 4; AtCreate 10 → 10; CarriedToWorker 5 → 5; Gate 4 → 4; Organization 4 → 4; ReviewFix 7 → 7; SecureContainer 6 → 6; Resave 12 → 12; ChildAccessPermission Task155 2 → 2. Name lists are identical (69). BFF hosts went from 65 (one per test that sends a request) to 12: one per converted class plus the 2 kept. Test-seconds went from 583.5 to 263.6, and wall time from 105.6 s to 75.3 s.

**Leak check** (`Invoke-TestLeakCheck.ps1`, the 10 converted classes, 67 tests): before **IDENTICAL** (67 passed in all three runs); after, on the committed tree, **IDENTICAL** (67 passed in all three). There are no LFS exclusions.

**Must-fire.** Each `src` seed was run on the base 76b8b41999 (a throwaway worktree, since removed) and on the conversion, then restored. Failing lists before = after:
- S1 `OfficeService.cs` ~2139: the AppendTo check is dropped from the M5 rights test. Fails 4 (Resave no-AppendTo, AttachmentSave no-AppendTo, AtCreate no-AppendTo on a related record, Organization no-AppendTo).
- S2 ~2136: an unanswered rights read refuses as insufficient rights instead of a retryable OFFICE_014. Fails 1 (ReviewFix F4).
- S3 ~1688: `emailFiledTo` is skipped. Fails 4 (AttachmentSave ResolvedToX, AtCreate ResolvedToX, ReviewFix F2 × 2).

Leak seed: the helper shares one static world across tests. The leak check over `OfficeEmailSaveFilingGateTests` gave **DIFFERENT** (4 of 4; for example, Normal Failed / Alone Passed). The file was then restored and its LastWriteTime touched.

**Gates** (committed tree): `dotnet build src/server/api/Sprk.Bff.Api/` 0 errors, 0 warnings. `FullyQualifiedName~Office` 1556 passed / 0 failed / 7 skipped. UploadFinalization 62/0/0, EmailDocumentFiling 468/0/0, AccessInheritance 10/0/0, CrossPathLink 10/0/0, EmailArchiveCommunicationLinkSweep 37/0/0, Communication 4275/0/2. `tests/Spaarke.ArchTests` 3316 passed / 0 failed (`WithWebHostBuilderRatchetTests` passes; the baseline is not edited).
