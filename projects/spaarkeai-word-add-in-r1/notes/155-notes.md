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

**Open with the owner:** whether the standalone attachment save (task 143) follows C. Today it is hand-linked (`LinkedOnly`), so it stays on the pick. It gets the C link (`sprk_relatedcommunication`) but no access decision at create, so its Access Permission is null, which reads as Standard. That is unchanged from before. `CreateDocumentRequest.SourceType` is never staged by `CreateDocumentAsync`.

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
