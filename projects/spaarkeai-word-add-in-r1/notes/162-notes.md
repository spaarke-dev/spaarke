# Task 162 — an editable copy of a secure document is stored in the canonical's secure container (#4105)

Status: plan, sent to uac-r2 for review before any code (2026-12-11). Base: origin/master 93d0b2e7e6 (contains #4112 / task 161).

## 1. Map of the copy path (as found on master)

- **Where the copy is detected.** `OfficeService.SaveCoreAsync`, after the SPE upload: `_documentPersistence.ResolveEditableContentIdentityAsync(driveId, itemId)` reads the uploaded item's SPE `quickXorHash` (`ContentDedupDetector.ResolveContentIdentityAsync` → `SpeFileStore.GetQuickXorHashAsync`) and looks up an active `sprk_document` with that `sprk_canonicalhash` and no `sprk_canonicaldocument` (`FindCanonicalByHashAsync`). Only editable content (`SaveContentType.Document`) takes this path.
- **What identifies the canonical.** The content hash, and nothing else. The identity inputs the POML lists (task 012 cloud URL, task 014 stamp, `existingDocumentId`) identify the document the user has open, not a byte-identical canonical, and a version save (`existingDocumentId`) never creates a copy.
- **Where the container is chosen.** Before the job row and before the upload, on the regular path's `else` branch (`ResolveContainerAsync`, then task 161's secure-owner check). The owner used there (`createdDocumentOwner`) is asked WITHOUT the canonical.
- **Where the canonical is learned.** Only after the upload (above). The owner is asked again with the canonical as a Secure-only parent (`copyOwner`, UAC 194b V-fix 3), and the row is created owned by that answer, while the file is already in the pick's container. That is the defect.

## 2. Which saves can be copies at all

On the create path the Document bytes are stamped (task 014) with a freshly minted document id before the upload (`OfficeDocumentStamp.Stamp(bytes, preAssignedDocumentId)`). A stamped package is unique, so its hash cannot equal any stored canonical's. A byte-identical canonical can only match bytes the stamp leaves unchanged:

- `PassedThrough`: not a Word package (any non-OOXML-Word bytes sent as a Document save);
- `Unsupported`: a Word package in a shape the stamp writer refuses.

**DEV count (read-only, 2026-12-11, Dataverse Web API):** 0 active `sprk_document` rows with `sprk_canonicaldocument` set, so 0 secure-owned copies outside a secure container. Consistent with the stamp analysis: the path is rare in practice, and the fix is still needed because the route accepts these byte shapes.

## 3. Plan (option (a) with (c) as the fail-closed fallback)

1. **Identify the canonical before the upload, server-side, from the bytes the add-in sends.** SPE's `quickXorHash` is a published algorithm (160-bit XOR with an 11-bit shift per byte, length folded into the last 8 bytes). Compute it locally over the exact bytes that will be uploaded, and look the canonical up with the same query the detector uses. Only for a Document create whose stamp outcome leaves the bytes unchanged (`PassedThrough` / `Unsupported`); a `Stamped` package skips the lookup (no canonical possible, no extra query on ordinary Word saves). Never a client-supplied id.
   - To know the bytes before the container decision, the Document arm's decode and stamp computation moves ahead of the container block; the Corrupt refusal stays where it is (same job-row behaviour), it only reuses the precomputed result.
2. **Ask the pre-upload owner question with the canonical** (`DocumentOwnershipOf(..., canonicalDocumentId: canonical)`), so `createdDocumentOwner` is the owner the row will get.
3. **Placement (161's branch, extended).** When that owner is secure and the pick's container is not:
   - the secure parent is the canonical: the caller must hold **Read on the canonical** (M5's primitive, `GetCallerRightsForRecordsOrUnknownAsync`, fixed entity set `sprk_documents`); no answer is M5's undecided refusal (retryable), no Read is OFFICE_014 (not retryable, naming no record);
   - the container is the **canonical's own drive** (`sprk_graphdriveid`, read server-side from the canonical row), accepted only when `RecordContainerResolver.ResolveOwningRecordAsync(drive)` names a secure record that claims it (a secure record's own container); otherwise OFFICE_014, not retryable;
   - the secure parent is the communication C (no canonical): task 161 unchanged;
   - both C and a canonical present (not reachable today: copies are Document saves, which have no C): accepted only when both give the same secure container, else OFFICE_014.
4. **Post-upload guard, option (c).** The existing post-upload identity read stays. If it finds a canonical different from the pre-upload one (a hash mismatch or a canonical created meanwhile) and its owner answer is secure while the upload is not in a secure container chosen for it, the upload is deleted (only when no row references it, the existing `IsUploadUnreferencedAsync` guard) and the save refuses with OFFICE_014, no row. Same canonical: proceeds as today.
5. **Unchanged:** a copy of a non-secure canonical, non-copy saves, version saves, the Filed path, the pick path for C (161), attachment adds. No new error code, service, interface or DI registration.

## 4. New surface (root CLAUDE.md §11)

One static algorithm, `SpeQuickXorHash` (Services/Documents), and one detector method computing the identity of bytes (`ContentDedupDetector`, beside `ResolveContentIdentityAsync`, sharing `FindCanonicalByHashAsync`).
1. Existing: SPE's own hash read (`SpeFileStore.GetQuickXorHashAsync`) works only after an upload; no local implementation exists in `src/`.
2. Extension: the detector method extends the existing detector; the hash itself is an algorithm with no existing home.
3. Cost of doing nothing: the canonical is known only after the upload, so a copy of a secure document can only be refused after it has been written to a shared container (and SPE's delete leaves it in that container's recycle bin).

Verification: the published rclone test vectors (sizes 0–64, 111, 128, 222, 256, 333) as unit tests; and the post-upload guard (step 4) keeps a wrong local hash fail-closed (a refusal, never a misplacement).

## 5. Points for uac-r2

- **The delete fallback leaves a copy in the shared container's recycle bin.** Graph `DELETE` on a drive item moves it to the container's recycle bin. That holds for the existing V-fix 3 refusal too. Placement before the upload (step 1) makes the fallback rare; a permanent delete is not proposed here.
- **"Fix the class": Compose's create-on-save** (`ComposeCreateOnSavePromoter`) also links a copy after its upload, from the uploaded item's hash. Listed for its owner; not changed here.
- Escalation triggers: (1) does not fire, the canonical is identified before the upload from the bytes sent; (2) does not fire, the container is the canonical row's own drive verified server-side; (3) does not fire, a copy is moved or refused only when its owner is secure and the pick's container is not, which is misplaced today.

## 6. As built (2026-12-11; rules agreed with uac-r2, option (a) plus the hash-glitch rule)

Scope: Document (editable) CREATE saves only. Version saves, attachment adds, the Filed path and Email/Attachment content are untouched.

**`ContentDedupDetector.FindCanonicalForHashAsync(hash)`** (new, `virtual`): the canonical for a hash the caller computed, through the existing private `FindCanonicalByHashAsync` (the same query: active, `sprk_canonicalhash` equal, `sprk_canonicaldocument` null). A blank hash or a failed lookup answers null (never throws).

**`OfficeService`** (one new constructor dependency, `ContentDedupDetector`, already registered; no new registration, interface or error code):
- `SaveCoreAsync`, before the owner question (inside `!IsVersionSave`): for a Document save whose content decodes (`DecodeDocumentContentOrNull`), `preAssignedDocumentId` is minted and the stamp computed once (`documentCreateStamp`). For `PassedThrough` / `Unsupported` only, `PreUploadCanonicalAsync` hashes the bytes to be uploaded (`SpeQuickXorHash.Compute`) and looks the canonical up; `Stamped` runs no lookup. Undecided Read refuses (`CopyAccessUndecided`, OFFICE_014, retryable, neutral words) before any write; no Read is no canonical.
- The owner question now passes `canonicalDocumentId: preUploadCanonicalId`, so `createdDocumentOwner` is the owner the row gets.
- Container block (regular path): a secure owner with a non-secure pick container AND a pre-upload canonical → `ResolveCanonicalSecureContainerAsync`: the canonical row's own drive (`OfficeDocumentPersistence.ResolveVersionTargetAsync(canonical).DriveId`, server-side), accepted only when `RecordContainerResolver.ResolveOwningRecordAsync(drive)` names a secure claimant; no row, no drive, no claimant, or a fault → `SecureCopyPlacementRefusal` (OFFICE_014, not retryable, task 161's words, names no record), before the job row. With a communication C as well (not reachable today: Document saves resolve no C), C's caller Read and 161's container are asked and must equal the canonical's (`IsSameContainer`), else the same refusal. No canonical: task 161 unchanged. `pickContainerIsSecure` records the regular path's own decision for the guard below.
- Document arm: a create reuses `documentCreateStamp` (no second stamp); the Corrupt refusal and the Unsupported log stay in the arm, after the job row, as before. A version save stamps there as before.
- Post-upload (V-fix 3 block): the SPE identity read stays. Not found while a canonical was accepted before the upload: the hash glitch, logged `office_copy_canonical_not_found_after_upload` (job id only); secure container and owner stand, nothing linked (**superseded in gate pass 1: refused retryable, own upload removed**). Found and different from the accepted one (or none was accepted; **gate pass 1 K2-fix: a different one than the accepted one is refused retryable**): `CallerReadOfCanonicalAsync` — undecided deletes this request's own unreferenced upload, records the job Failed (`CopyAccessUndecided` phase) and refuses retryable; no Read clears `CanonicalDocumentId` in the identity passed to the create (the hash is still stamped) and keeps the pre-upload owner; Read asks `copyOwner` as before, and a secure `copyOwner` outside a secure container for that canonical (`!pickContainerIsSecure && !IsCanonicalsSecureContainerAsync`) deletes the own unreferenced upload, records the job Failed (`SecureCopyPlacement`) and refuses OFFICE_014 with no row. The same canonical as accepted proceeds as before. The `!copyOwner.IsOwned` refusal stays.
- `DeleteOwnCopyUploadAsync` (rule 5 as amended 2026-12-11, uac-r2 + owner): used by the new guards and by the existing V-fix 3 refusal (`!copyOwner.IsOwned`). (1) The ids are `upload.DriveId` / `upload.ItemId` from this request's own upload result, in memory; no request field and no name/path lookup reaches it. (2) Immediately before the delete, `OfficeDocumentPersistence.IsUploadUnreferencedByAnyRowAsync`: no `sprk_document` (`sprk_graphitemid`, the existing `IsUploadUnreferencedAsync`) and no `sprk_communicationattachment` (`sprk_graphitemid`) references the item; a referenced item or a failed read deletes nothing. `sprk_fileversion` has no drive-item column (its only writer, `DocumentCheckoutService.CreateFileVersionAsync`, stores the document lookup, version number and checkout fields), so a version row reaches a file only through its document, which the first read covers. (3) `OfficeStorageUploader.PermanentDeleteFromSpeAsync` → `SpeFileStore.PermanentDeleteAsync` → `DriveItemOperations.PermanentDeleteFileAsync` (Graph `POST /drives/{d}/items/{i}/permanentDelete`, the client from `SpeContainerOwnershipGuard.ForOwnedContainerAsync`, exactly as `DeleteFileAsync`); success logs `office_copy_upload_permanently_deleted` (Information; job, drive, item, canonical ids). (4) Any failure (not found, refused, not supported, an exception) falls back to the recycle-bin delete (`DeleteFromSpeAsync`) and the error-level `office_copy_upload_in_recycle_bin` alert (same ids). Never a purge from the recycle bin. The dedup (FR-C3) cleanup is unchanged: still the recycle-bin delete with the document-only check.
- ArchTest `tests/Spaarke.ArchTests/SpePermanentDeleteCallerPinTests.cs` pins each hop to its one caller by type and source method: `DriveItemOperations.PermanentDeleteFileAsync` ← `SpeFileStore.PermanentDeleteAsync` ← `OfficeStorageUploader.PermanentDeleteFromSpeAsync` ← `OfficeService.DeleteOwnCopyUploadAsync`. Must-fire control: a seeded caller elsewhere is reported; must-not-fire control: a call to the recycle-bin `DeleteFileAsync` is not. The pin is two hops deep (via the uploader) because OfficeService reaches SPE only through `OfficeStorageUploader` (ADR-007); the chain ends at OfficeService's one method.
- `CreateDocumentWithSpePointersAsync` is always passed OfficeService's checked identity for editable content (`editableContentIdentity: editableIdentity`), so it never resolves and links an unchecked canonical on this path.

Consequence worth knowing: a copy stored in the canonical's container under the canonical's own file name collides there (Fail conflict behaviour) and gets the existing name-collision answer ("Keep both" renames).

**Tests.** New `OfficeCopyOfSecureCanonicalPlacementTests` (19 cases) on `OfficeCopyOfSecureCanonicalHost`, a fixture derived from the shared `OfficeVersionSaveTestWebAppFactory` (shared-host mode, one host for the class) whose only addition is a log capture emptied before every test, needed for the alert and glitch codes. The fake world gained default-off seams (`UsesSpeQuickXorHash`, `AnswersSecureContainerClaimants`, `FailPermanentDeletes`, `AttachmentRowsReferenceEveryItem`, `FailAttachmentReferenceLookup`) and records (`CanonicalHashQueries`, `UploadedItems`, `PermanentlyDeletedItems`, `RecycledItemIds`, `AttachmentReferenceQueries`); its SPE double answers `PermanentDeleteAsync` (a permanent delete also counts in `DeletedItemIds`, which holds every removal, so existing "upload removed" assertions keep their meaning). Rule-5 amendment cases: the permanent delete of the own upload (ids equal the upload's, logged with ids only); the fallback when it fails (recycle bin, error alert); a theory where an attachment row references the upload, the attachment read fails, or the document read fails (nothing deleted at all); a request carrying other ids (`IdempotencyKey`, `Title`, `VersionComment` naming the canonical's drive/item) still deletes exactly the upload's ids. uac-r2's `OfficeCopyOfCanonicalOwnershipTests` amended as approved (2026-12-11): the secure-copy test renamed `ACopyOfASecureCanonical_IsStoredInTheCanonicalsSecureContainer_OwnedByTheSecureTeam_AndLinked` (real hash, a secure claimant of `b!doc-drive`, the upload-drive assertion added), and its old world kept as `ACopyOfASecureCanonical_WhoseContainerIsNotASecureRecords_IsRefused_AndItsUploadRemoved`. Two changes beyond the approved list, both required for the approved assertions: the world switch `UsesSpeQuickXorHash = true` (else the read after the upload finds no canonical and nothing is linked), and the canonical seeded under another file name (`Notes (original).txt`; the copy is uploaded into the same drive, where the same name collides).

Beyond the closed set (one line each): the theory pins the C-vs-canonical comparison because that case is not reachable through the route; the no-Read test also asserts the owner is never asked with the canonical (the "reveals nothing" contract).

## 7. Fail-before (seeding proofs; each break applied to `OfficeService.cs`, built, run, restored, file touched)

Run over both classes (19 tests). Batches group breaks whose failing tests do not overlap, except where noted.

| Break | Rule | Tests that failed |
|---|---|---|
| a. accept the canonical's drive with no secure claimant | 3 | `ASecureCanonical_WhoseDriveNoSecureRecordClaims_…` |
| b. undecided Read before the upload treated as no canonical | 2 (undecided) | `ACanonical_TheCallersRightsCannotBeRead_…` (an upload happened) |
| c. post-upload: a canonical without Read is linked | 4 / 2 | `NoCanonicalBeforeTheUpload_ASecureOneAfterIt_TheCallerMayNotReadIt_…`, `ASecureCanonical_TheCallerMayNotReadIt_…` |
| d. hash-glitch code not logged | glitch | `ACanonicalAcceptedBeforeTheUpload_NotFoundAfterIt_…` |
| e. a Stamped create runs the lookup too | must-not-fire | `AStampedWordCreate_RunsNoLookupBeforeTheUpload` |
| (batch 1 total) | | 6 failed / 13 passed |
| g. no canonical before the upload | 1 | (a) placement test, no-drive, no-claimant, hash-glitch, uac-r2's renamed secure-copy test |
| j. recycle-bin alert not logged | 5 | `NoCanonicalBeforeTheUpload_ASecureOneAfterIt_TheCallerMayReadIt_…_Alerted` |
| (batch 2 total) | | 6 failed / 13 passed |
| h. a caller without Read keeps the canonical before the upload | 2 (no Read) | `ASecureCanonical_TheCallerMayNotReadIt_…` |
| i. post-upload secure owner accepted in any container | 4 | `…_TheCallerMayReadIt_OwnUploadRemoved_…_Alerted`, uac-r2's `…_WhoseContainerIsNotASecureRecords_IsRefused_…` |
| k. containers always compare equal | 3 (C) | the three `false` rows of `CAndTheCanonical_DisagreeingSecureContainers_…` |
| (batch 3 total) | | 6 failed / 13 passed |

Batches 1–3 ran before the rule-5 amendment (the recycle-bin delete; test `…_OwnUploadRemoved_…_Alerted`, since renamed `…_OwnUploadPermanentlyDeleted_…_Logged`). Restored after each batch (hash-equal to the committed file); that tree passed 19/19.

Rule-5 amendment (permanent delete), run over both classes (24 tests) and the ArchTest class:

| Break | Condition | Tests that failed |
|---|---|---|
| p1. only documents re-checked before the delete (attachment rows ignored) | 2 | the theory rows "an attachment row references it" and "the attachment read fails" |
| p2. no permanent delete (straight to the recycle bin) | 3 | `…_OwnUploadPermanentlyDeleted_…_Logged`, `ARequestCarryingOtherIds_…` |
| (batch 4 total) | | 4 failed / 20 passed |
| p3. no fallback when the permanent delete fails | 4 | `ThePermanentDeleteFails_TheOwnUploadGoesToTheRecycleBin_AndTheAlertIsLogged` |
| p4. the deleted item taken from a request field (`IdempotencyKey`) | 1 | `ARequestCarryingOtherIds_CannotNameTheDeletedItem_…` |
| (batch 5 total) | | 2 failed / 22 passed |
| q. a second caller of `SpeFileStore.PermanentDeleteAsync` (a new method in `OfficeStorageUploader`, the allowed type) | 5 (ArchTest) | `OnlyTheOwnUploadRemovalReachesThePermanentDelete` ("reached from […OfficeStorageUploader.RogueSeedQ]"); 1 failed / 2 passed |

Each break restored (hash-equal) and the file touched; the clean tree passes 24/24 and the ArchTest class 3/3.

## 8. Other callers of the editable identity / link path

- `OfficeDocumentPersistence.CreateDocumentWithSpePointersAsync`, public overload (no `editableContentIdentity`): resolves the identity itself and links whatever canonical SPE's hash finds, with no caller-Read check. No `src` caller (tests only); OfficeService always passes its checked identity.
- `ComposeCreateOnSavePromoter`: `ResolveContentIdentityAsync` after its own upload, then links the canonical and calls `NotifyLinkedCopyAsync`, app-only, no caller-Read check and no secure-placement check. Filed as #4157 (ISS-049); not changed here.
- `ComposeRecordResolution.GraduateLinkedCopyIfDivergedAsync`: only graduates (clears) a link when the content diverged; never links.
- `OfficeDocumentPersistence.RecordNewVersionAsync`: graduates a copy on a version save; never links.
- `OfficeDocumentPersistence.ResolveEditableContentIdentityAsync`: called only by OfficeService (the checked path above) and by the public overload's fallback.

## 9. §11 answers for new surface

**`ContentDedupDetector.FindCanonicalForHashAsync(hash)`** (new public virtual method).
1. Existing: the private `FindCanonicalByHashAsync` (same query) and `ResolveContentIdentityAsync` (reads SPE's hash of an uploaded item).
2. Extension: it is a thin public wrapper over the existing private query, adding only the blank-hash and fault-to-null handling; the existing public method needs an uploaded item, which is exactly what must not exist yet.
3. Cost of doing nothing: the canonical is found only after the upload, so a secure copy's bytes land in a shared container first (SPE permissions are additive-only), the defect #4105 fixes.

**`SpeFileStore.PermanentDeleteAsync(driveId, itemId)`** (with `DriveItemOperations.PermanentDeleteFileAsync` behind it and `OfficeStorageUploader.PermanentDeleteFromSpeAsync` in front).
1. Existing: `SpeFileStore.DeleteFileAsync` / `DriveItemOperations.DeleteFileAsync` (Graph `DELETE`, recycle bin) and `OfficeStorageUploader.DeleteFromSpeAsync`.
2. Extension: `DeleteFileAsync` cannot take a "permanent" flag without making every one of its callers able to skip the recycle bin; a separate method keeps the irreversible action on one pinned path (ArchTest) while the existing deletes keep their recoverable behaviour.
3. Cost of doing nothing: the DEV test (BFF identity, one test item) showed a Graph `DELETE` leaves the removed upload restorable from the container's recycle bin, so the secure content a refused save uploaded stays recoverable in a shared container.

**`OfficeDocumentPersistence.IsUploadUnreferencedByAnyRowAsync(itemId, canonicalId)`** (new method in an existing file).
1. Existing: `IsUploadUnreferencedAsync` (documents only).
2. Extension: it calls `IsUploadUnreferencedAsync` and adds the attachment read; widening that method itself would change the dedup cleanup path, which rule 6 keeps unchanged.
3. Cost of doing nothing: an item referenced by an attachment row could be permanently deleted, which condition 2 of the amendment forbids.

No new DI registration, interface, error code or package: `SpeFileStore`, `DriveItemOperations` and `OfficeStorageUploader` are already registered, and the Graph SDK already carries the `PermanentDelete` request builder.

## 10. Gates

On the committed tree (c3421a49f9), 2026-12-11:

| Gate | Result |
|---|---|
| BFF build | 0 warnings, 0 errors |
| `FullyQualifiedName~Office` | 1611 passed, 0 failed, 7 skipped (1618) |
| `tests/Spaarke.ArchTests` | 3412 passed, 0 failed (3 new: `SpePermanentDeleteCallerPinTests`) |
| `SpeQuickXorHashTests` | 70/70 |
| `Invoke-TestLeakCheck.ps1` on `OfficeCopyOfSecureCanonicalPlacementTests` | IDENTICAL: 19/19 in normal, reversed and each-alone runs |
| `Compare-TestHostBudget.ps1` (ledger of the Office run) | PASS |
| `dotnet format --verify-no-changes` on the changed .cs files | clean, except IMPORTS ordering in `OfficeDocumentPersistence.cs`, which is pre-existing on master 93d0b2e7e6 (the `XrmEntityReference` alias sits among the usings; this branch changes no using); whitespace verify on that file is clean |

## 11. Fix round 1, Part A (items 1, 3, 4, 5, 8, 9, 10a–e)

Commits: `0e0f5509ae` (1), `4f516a12f9` (3), `73ffd0e673` (4), `014ec72f79` (9), `7c3fa640b1` (5), `3aace68d38` (8), `b753bf2f07` (10a–e).

- **Item 1.** `CanonicalsSecureContainerOrNullAsync` (and through it `IsCanonicalsSecureContainerAsync`) also requires `RecordContainerResolver.IsDocumentPointerContainerAllowedAsync(canonical, drive, item)`; not allowed or a fault: no container, so OFFICE_014 (not retryable, names nothing, zero writes before the upload). Test world: under `AnswersSecureContainerClaimants`, a row stored in a `SecureRecords` container reads with that record's link column (`SecureContainerRowsBelongToTheirRecord`, on by default), so the interim rule's container half holds for seeded canonicals. Needed because uac-r2's `ACopyOfASecureCanonical_IsStoredInTheCanonicalsSecureContainer_…` (not editable in this round beyond item 10e) seeds a canonical with no record link; the world change keeps it passing unchanged.
- **Item 3.** `FindCanonicalByHashAsync` orders by `createdon` ascending (top 1: the oldest active canonical). Consumers, all through the detector: `ContentDedupDetector.ReconcileAsync` (immutable dedup, `OfficeDocumentPersistence.CreateDocumentWithSpePointersAsync`); `ResolveContentIdentityAsync` → `OfficeDocumentPersistence.ResolveEditableContentIdentityAsync` (Office editable identity) and `RecordNewVersionAsync` (version-save graduate), `ComposeCreateOnSavePromoter.PromoteIfEphemeralAsync`, `ComposeRecordResolution.GraduateLinkedCopyIfDivergedAsync`; `FindCanonicalForHashAsync` → the 162 pre-upload lookup. No test relied on the old (unordered) answer: every double that answers this query returns at most one matching row.
- **Item 4.** `FindCanonicalForHashAsync` answers `(Decided, CanonicalId)`: found, none (also a blank hash), or undecided (a lookup fault). Undecided before the upload → `CopyAccessUndecided` (OFFICE_014, retryable), before any write. A stamped create runs no lookup; the post-upload identity read keeps today's fault behaviour (no canonical, hash stamped). World seam `FailCanonicalHashLookups`.
- **Item 5.** The rule-4 guard runs whenever `copyOwner.IsSecureOwner` (the `canonicalId != foundBeforeUpload` skip is gone).
- **Item 8.** Route test for the post-upload undecided-rights branch with a SECURE canonical (retryable refusal, own upload removed). The non-secure / secure-status-undecided branches depend on the K2 split (item 12) and are left to Part C. `DriveItemOperations.PermanentDeleteFileAsync` unit-tested over `SpeContainerGraphStub` (the SDK's `IRequestAdapter` seam; gains `NoContentError`): accepted → true, 404 → false, 403/500 → exception.
- **Item 9.** `SpePermanentDeleteCallerPinTests`: `PostAsync` on any Graph SDK `PermanentDeleteRequestBuilder` under `Microsoft.Graph.Drives` is reached in the BFF assembly only from `DriveItemOperations.PermanentDeleteFileAsync`; must-fire (seeded sender) and must-not-fire (driveItem `DeleteAsync`) controls. Residual: a request built with `ToPostRequestInformation` and sent through the request adapter directly is not a `PostAsync` reference.
- **Item 10.** (a) the Document arm reuses `documentCreateStamp.Bytes`; (b) `OfficeService.IsSameContainer` deleted, `RecordContainerResolver.IsSameContainerId` used, theory re-pointed; (c) a secure copy with a communication C is refused outright (unreachable: a Document save resolves no C); (d) the `documentCreateStamp` comment corrected (a Corrupt package has a result); (e) uac-r2's kept refusal test also asserts not-retryable and names no record (canonical, pick, team). (a), (c), (d) have no behavioural test: (a) and (d) change no behaviour, (c) is not reachable through the route.

**Seeding proofs (Part A).** Each break applied to `OfficeService.cs` / `ContentDedupDetector.cs` (or, for item 9, `DriveItemOperations.cs`), built, run, restored from a copy (git status clean afterwards) and touched.

| Break | Item | Tests that failed |
|---|---|---|
| S1 the pointer check skipped | 1 | both rows of `ASecureCanonical_WhosePointerDoesNotVerify_IsRefusedOffice014_NothingWritten` |
| S3 no `createdon` order | 3 | `FindCanonicalByHash_OrdersByCreatedOnAscending_…` |
| S4 an undecided lookup treated as none (OfficeService) | 4 | `TheCanonicalLookupBeforeTheUploadFails_IsRefusedRetryable_…` |
| S5 the `canonicalId != foundBeforeUpload` skip restored | 5 | `TheSameCanonicalBeforeAndAfterTheUpload_WhoseOwnerBecameSecure_…` |
| S8 post-upload undecided rights proceed | 8 | `NoCanonicalBeforeTheUpload_ASecureOneAfterIt_TheCallersRightsCannotBeRead_…` |
| (batch 1, 3 classes) | | 6 failed / 41 passed — exactly the rows above |
| S4b the detector answers a fault as "none" | 4 | `FindCanonicalForHashAsync_ALookupFault_IsUndecided_NeverNone`, `TheCanonicalLookupBeforeTheUploadFails_…` |
| S10e the placement refusal made retryable | 10e | uac-r2's `ACopyOfASecureCanonical_WhoseContainerIsNotASecureRecords_IsRefused_…` plus every placement-refusal test of the placement class (12) |
| (batch 2) | | 14 failed / 33 passed |
| S9 a second Graph permanentDelete sender (`DriveItemOperations.RogueSeed9`) | 9 | `OnlyThePermanentDeleteFileHopSendsGraphsPermanentDelete` ("sent from [...RogueSeed9]"); 1 failed / 5 passed |

Clean tree after restore: placement 26/26, uac-r2 ownership 5/5, `ContentDedupDetectorTests` 16/16, `DriveItemOperationsPermanentDeleteTests` 4/4, `SpePermanentDeleteCallerPinTests` 6/6; BFF build 0 warnings, 0 errors.

### Part B (items 2, 6, 7; decisions D1, D4)

Commits: `ebaec953b4` (2, D4), `d033bdd00c` (6, D1), `f0e26870de` (7).

- **Item 2.** `DeleteOwnCopyUploadAsync` no longer takes the request's token: the whole removal (reference re-check, hash re-check, permanent delete, recycle-bin fallback) runs on its own `CancellationTokenSource` (`CancellationToken.None` bounded by 30 s, `OwnCopyUploadRemovalTimeout`) and never throws. `office_copy_upload_in_recycle_bin` (error) is logged only when `DeleteFromSpeAsync` answers `true`. Every other outcome that removes nothing logs the error-level `office_copy_upload_not_removed` with ids and a stable reason: `referenced_or_unreadable` (a row references the item, or a reference read failed), `content_not_confirmed` (item 6), `not_found` / `delete_failed` (the permanent delete answered NotFound / Failed and the fallback removed nothing), `timed_out`, `fault`. Test world: `FailRecycleDeletes`; `OnUploadReferenceRecheck` (called when the document item-reference read is asked, i.e. as the removal starts); the removal doubles (reference reads, permanent and recycle-bin deletes) honour a cancelled token as Dataverse and Graph do; `OfficeCopyOfSecureCanonicalHost` gives each request a `RequestAborted` it can cancel (`AbortTheCurrentRequest`, an `IStartupFilter`), the connection staying open so the test reads what the server did.
- **D4.** `OfficeStorageUploader.PermanentDeleteFromSpeAsync` answers `OfficeStorageUploader.PermanentDeleteOutcome` (public, nested, as the class's `UploadResult` / `VersionWriteResult`): `Deleted` (Graph accepted), `NotFound` (Graph 404), `Failed` (anything else, a fault or a cancellation included; never throws). Only `Deleted` ends the removal. `NotFound` also falls back to the recycle-bin delete: an item that is really gone answers "not found" there too and nothing is removed (alerted `not_found`), while an item a 404 misreported is at least taken out of the shared container. The difference shows in the alert's reason. **NotFound from the permanent delete falls back to the recycle-bin delete: accepted as built (fix round 1, C-3).**
- **Item 6 / D1.** After the reference re-check and before ANY delete (permanent or fallback), `OfficeStorageUploader.ReadQuickXorHashAsync` (over `SpeFileStore.GetQuickXorHashAsync`) re-reads the item's SPE hash and compares it, ordinal, with `editableIdentity.CanonicalHash`, the hash SPE returned to this request's own identity read after the upload (`ResolveEditableContentIdentityAsync`). All three callers (the post-upload undecided-rights, V-fix 3 owner and rule-4 placement refusals) run after that read and pass it. No baseline, an unreadable hash or a different one: nothing deleted, `content_not_confirmed`. Not compared with a local `SpeQuickXorHash.Compute`; `OfficeVersionSaveWorld.Hash` semantics unchanged (the test world's stand-in hash is both the baseline and the re-read).
- **Item 7.** `IsUploadUnreferencedByAnyRowAsync` reads `sprk_document` once, the columns of `OfficeDocumentPersistence.DocumentItemReferenceColumns` ORed, any state, top 1; then the attachment read as before. The dedup (FR-C3) cleanup keeps `IsUploadUnreferencedAsync` (pointer only), unchanged. Columns, each proven from code (all `nvarchar` on `sprk_document` in `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Document/Entity.xml`):

| Column | Holds | Proof in code |
|---|---|---|
| `sprk_graphitemid` | the document's own item (the pointer) | `OfficeDocumentPersistence.GraphItemIdAttribute`; `DocumentPointerBinding.ItemIdColumn`; every create writes it |
| `sprk_graphitemidbound` | the field-secured copy of the same item id | `DocumentPointerBinding.BoundItemIdColumn` ("holds the SAME value", written on the same write as the pointer); compared by `RecordContainerResolver.DocumentPointer` |
| `sprk_driveitemid` | legacy copy of the item id | `DocumentContainerRelocator.ReKeyedOwnColumns` ("hold the item id", re-keyed when equal to the source item); matched as an item id by `AiAuthorizationFilter` (`sprk_graphitemid eq … or sprk_driveitemid eq …`), `IRetrievalAccessTrim`, `DataverseObservationMirror` |
| `spk_fileviewerid` | legacy copy of the item id | `DocumentContainerRelocator.ReKeyedOwnColumns` and `ReKeyOwnColumns` (`case "sprk_driveitemid" or "spk_fileviewerid" when value == sourceItem`) |
| `sprk_parentgraphitemid` | a child attachment document's PARENT item | `DataverseServiceClientImpl` writes `CreateDocumentRequest.ParentGraphItemId`, set by `UploadFinalizationWorker`; `DocumentContainerRelocator.ReKeyReferencesAsync` re-keys children by it |

  Not included: `sprk_parentfolderid` (a folder's id, `ReKeyOwnColumns`; the upload is a file, never a folder), `sprk_containerid` / `sprk_graphdriveid` (drive ids), `sprk_filepath` (a path). The reference theory has a row per included column (a document naming the upload in that column alone keeps it); world seam `DocumentRowsReferenceEveryItemBy` answers an OR read when any condition is on the column, an AND read only when all are.

**§11 answers (Part B new surface).**

`OfficeStorageUploader.PermanentDeleteOutcome` (new nested enum; D4).
1. Existing: the method's `bool` answer, which merged a 404 (`false` from `SpeFileStore.PermanentDeleteAsync`) with every caught failure (`false` from the catch).
2. Extension: it replaces that `bool` on the one method (one caller, pinned by `SpePermanentDeleteCallerPinTests`); a nullable `bool?` would encode three outcomes in an implicit convention.
3. Cost of doing nothing: the removal cannot tell an item that is already gone from one Graph refused to delete, so the not-removed alert cannot say which, and an operator cannot tell whether secure content may still be live in a shared container.

`OfficeStorageUploader.ReadQuickXorHashAsync(driveId, itemId)` (new method in an existing file; D1).
1. Existing: `SpeFileStore.GetQuickXorHashAsync` (the facade), `ContentDedupDetector.ResolveContentIdentityAsync` (the hash plus a canonical lookup), `OfficeStorageUploader.ItemHoldsContentAsync` (a byte compare).
2. Extension: OfficeService reaches SPE only through this uploader (ADR-007), so the facade read needs a wrapper here; the detector method adds a Dataverse query the removal does not need, and D1 fixes the baseline as SPE's own hash, not the bytes.
3. Cost of doing nothing: the permanent delete would act on an item id without confirming it still holds this request's upload, so an item reclaimed or rewritten after the identity read would be destroyed for good.

`OfficeDocumentPersistence.DocumentItemReferenceColumns` is a constant list inside the existing method's file (no new service, interface, registration, endpoint or package).

**Seeding proofs (Part B).** Each break built and run over `OfficeCopyOfSecureCanonicalPlacementTests` + `OfficeCopyOfCanonicalOwnershipTests`, restored from a saved copy (hash-equal) and touched.

| Break | Item | Tests that failed |
|---|---|---|
| B2 the HEAD `OfficeService.cs` + `OfficeStorageUploader.cs` (request token, unchecked fallback, no not_removed alert, `bool` answer) | 2, D4 | `TheRequestIsAbortedAfterTheUpload_TheRemovalOfTheOwnUploadStillRuns` (nothing permanently deleted), `ThePermanentAndTheRecycleBinDeletesBothFail_…` (no not_removed alert), the three original rows of `AnUploadThatIsReferenced_…` (no not_removed alert); 5 failed / 28 passed |
| B6 the hash check weakened to "no baseline and no hash" | 6 | both rows of `TheItemNoLongerProvablyHoldsTheOwnUpload_NothingIsDeleted_AndItIsAlerted`; 2 failed / 33 passed |
| S7a only the first column (`sprk_graphitemid`, today's read) | 7 | the `sprk_graphitemidbound`, `sprk_driveitemid`, `spk_fileviewerid`, `sprk_parentgraphitemid` rows; 4 failed / 36 passed |
| S7b the columns ANDed | 7 | all five column rows; 5 failed / 35 passed |

Clean tree after restore: the two classes 40/40 (placement 35, uac-r2 ownership 5); `SpePermanentDeleteCallerPinTests` 6/6; BFF build 0 warnings, 0 errors.

**Noticed, not changed (outside items 2/6/7).** Between the upload and the removal decision, the reads that decide whether to remove (the caller-rights read on the canonical, the owner question, the canonical's container check) still take the request token. The job-status write and the identity read catch their own faults; the other three were not traced. If one of them throws on an aborted request, the save ends before the removal is reached and the upload stays in its container with no `office_copy_upload_not_removed` alert. Listed for the caller. **Fixed in Part C (C-2).**

**Wider run (Part B tree, `f0e26870de`).** `FullyQualifiedName~Office` in `Sprk.Bff.Api.Tests`: 1614 passed, 13 failed, 7 skipped (1634). All 13 failures are in `OfficeSaveNoTargetContainerContractTests` (same result when the class runs alone). They are not caused by Part B; they come from Part A item 4 (`73ffd0e673`). That class's `NoTargetSaveFactory` uses a loose `IDataverseService` mock whose `RetrieveMultipleAsync` answers null. Its Document body (an empty OOXML zip, which the stamp leaves unchanged) therefore runs the pre-upload canonical lookup, which faults on the null collection and is now undecided, so `OfficeService` line 2477 refuses with `CopyAccessUndecided` (502, OFFICE_014, retryable) before any upload. The likely fix is in the fixture (answer the lookup with an empty collection, as real Dataverse does), but it was not made here because it is outside Part B. It is left for Part C or the main session. **Fixed in Part C (C-1).**


### Part C (items 11, 12, 8 (K2 part), 13; C-1, C-2, C-3)

Commits: `bc5a41a7c8` (C-1), `898c6114b9` (11, K1), `3c11c73f21` (12 and 8, K2), `3c827936fd` (C-2), and this notes commit (13).

- **C-1.** `NoTargetSaveFactory` answers an unarranged `RetrieveMultipleAsync(QueryExpression)` with an empty `EntityCollection` (later, specific setups still win). The 13 failures above came from the loose mock's null, read as a failed canonical lookup since item 4. Production never hands the detector a null collection: the registered `IGenericEntityService` is `DataverseServiceClientImpl` (GraphModule singleton), whose `RetrieveMultipleAsync` dereferences the SDK's result (`results.Entities.Count`, in its log line) before returning it, so a null from the SDK would throw inside that wrapper. `FindCanonicalForHashAsync` catches it as a fault, which stays **undecided** (the retryable refusal). Null = fault = undecided; not loosened.
- **Item 11 (uac-r2 K1, decision D3).** A Document create whose bytes the stamp leaves unchanged (`PassedThrough` / `Unsupported`) and that names **no target record** proves the caller's token exchange FIRST and unconditionally, before the hash lookup: `CallerTokenExchangeSucceedsAsync` → `CallerRecordAccessProbe.GetCallerSystemUserIdAsync` (OBO exchange, then `WhoAmI` under it; fails closed to null, never throws). A failure is the retryable undecided refusal (`CopyAccessUndecided`, OFFICE_014, names nothing) before any write, whether or not the bytes match a canonical. Stamped creates run no check (unchanged).
  - D3 resolution: `ICallerSystemUserResolver` performs **no** exchange (it maps the token's oid to a systemuser with a cached app-only lookup), so it cannot prove the exchange; the probe's own exchange step is public and used as is (no new surface beyond a private helper).
  - Verified (code): a save WITH a target already refuses when the exchange fails. `EntityAccessFilter` with a `TargetEntity` calls `CallerRecordAccessProbe.GetCallerRightsAsync`, which answers `AccessRights.None` when the exchange fails, and the filter answers 403 (insufficient rights) before `OfficeService` runs. A save with no target passes the filter untouched, which is the gap K1 closes.
- **Item 12 (uac-r2 K2, decision D2)** and **item 8 (K2 part).** An undecided rights answer on a canonical is split by its secure status, decided with the existing owner question for the copy, the canonical included as a Secure-only parent (`DocumentOwnershipOf(..., canonicalDocumentId: …)` with `RequestedBy`; no new read): `IsSecureOwner` → secure; resolved and not secure → not secure; refused (`ParentUnresolved` included) or a fault → undecided (`CanonicalSecurityAsync`).
  - Not secure: the save goes on **unlinked**, an independent document in the container it would otherwise get, owned as asked without the canonical; logged once as `office_copy_rights_undecided_saved_unlinked` (warning, job id only); no refusal.
  - Secure, or secure status undecided: the retryable undecided refusal. Before the upload: nothing written. After the upload: this request's own upload removed (`DeleteOwnCopyUploadAsync`), job Failed.
  - No Read: unlinked, as before.
  - The same split runs before the upload (`PreUploadCanonicalAsync`) and after it (the post-upload guard, for a canonical the step before did not accept).
  - Consequence of D2 as written: the owner question also carries the target and the communication, so a save whose target is secure, with undecided rights on a not-secure canonical, is refused (conservative).
- **C-2.** After the upload, once SPE's own hash has found a canonical, every decision read (the caller's rights, the owner question, the canonical's container check) runs inside one `try`. Any exception or cancellation (a caller disconnecting mid-decision included) is **undecided**: logged `office_copy_decision_undecided` (job id), this request's own upload removed through the existing removal (own token, D1 hash re-check, D4 outcomes and alerts), the job recorded Failed on `CancellationToken.None`, the retryable undecided refusal naming nothing. Not widened to saves where no canonical was found. The removal and the refusals inside the `try` never throw, so the catch never runs after a removal has started.
- **C-3.** D4's NotFound → recycle-bin fallback is accepted as built (marked in the D4 line above).

**Tests (Part C).** `OfficeCopyOfSecureCanonicalPlacementTests` (on `OfficeCopyOfSecureCanonicalHost`), 9 new cases, 1 renamed:

| Test | Item |
|---|---|
| `NoTargetRecord_TheCallersTokenCannotBeExchanged_IsRefusedRetryable_BeforeTheLookup_TheSameAnswerMatchOrNot` (a match and a non-match: both refused, same status, code, retryable flag and words; no lookup; zero writes) | 11 |
| `NoTargetRecord_AStampedWordCreate_RunsNoExchangeCheck_SavesAsToday` (must-not-fire) | 11 |
| `ASecureCanonical_TheCallersRightsCannotBeRead_IsRefusedRetryable_NamingNothing_NothingWritten` (renamed from `ACanonical_…`) | 12 (secure, before) |
| `ANonSecureCanonical_TheCallersRightsCannotBeRead_IsSavedUnlinked_InThePicksContainer_TodaysOwner_Logged` | 12 (not secure, before) |
| `ACanonicalWhoseSecureStatusCannotBeDecided_TheCallersRightsCannotBeRead_IsRefusedRetryable_NothingWritten` (owner question refused / faults) | 12 (undecided, before) |
| `NoCanonicalBeforeTheUpload_ANonSecureOneAfterIt_TheCallersRightsCannotBeRead_IsSavedUnlinked_InThePicksContainer_Logged` | 8, 12 (not secure, after) |
| `NoCanonicalBeforeTheUpload_OneAfterIt_WhoseSecureStatusCannotBeDecided_TheCallersRightsCannotBeRead_IsRefusedRetryable_OwnUploadRemoved` (two rows) | 8, 12 (undecided, after) |
| `TheRequestIsAbortedDuringTheRightsReadAfterTheUpload_TheOwnUploadIsRemoved_NotLeftUnalerted` (permanent delete, no not-removed alert) | C-2 |

The secure-after case keeps Part A's `NoCanonicalBeforeTheUpload_ASecureOneAfterIt_TheCallersRightsCannotBeRead_…`. Test seams: `OfficeEmailFilingFacts.CallerTokenExchangeFails` (default off) and `OnCallerRightsRead` (called per record as the shared host's rights read is asked; a cancelled request is then rethrown, as the real probe does); the shared host's probe double answers `GetCallerSystemUserIdAsync`; `NoTargetSaveFactory.RecordingProbe` answers it without recording a per-record question.

**Seeding proofs (Part C).** Each break applied, built, run over `OfficeCopyOfSecureCanonicalPlacementTests` + `OfficeCopyOfCanonicalOwnershipTests` + `OfficeSaveNoTargetContainerContractTests` (65), restored from a saved copy (hash-equal) and touched.

| Break | Item | Tests that failed |
|---|---|---|
| P1 the exchange check limited to email saves (never runs for a Word create) | 11 | `NoTargetRecord_TheCallersTokenCannotBeExchanged_…` |
| P2 an undecided rights answer before the upload always refuses (no split) | 12 | `ANonSecureCanonical_TheCallersRightsCannotBeRead_IsSavedUnlinked_…` |
| P3 the C-2 catch excludes `OperationCanceledException` | C-2 | `TheRequestIsAbortedDuringTheRightsReadAfterTheUpload_…` |
| (batch 1: P1–P3 together) | | 3 failed / 62 passed — exactly the rows above |
| P4 an undecided rights answer after the upload always refuses | 8, 12 | `NoCanonicalBeforeTheUpload_ANonSecureOneAfterIt_…`, `ANonSecureCanonical_…` (the pre-upload unlinked save meets the same canonical again after the upload); 2 failed / 63 passed |
| P5 an undecided secure status read as "not secure" (both returns of `CanonicalSecurityAsync`) + P6 the unlinked log demoted to debug | 12 (D2), 12 (log) | both rows of `ACanonicalWhoseSecureStatusCannotBeDecided_…`, both rows of `NoCanonicalBeforeTheUpload_OneAfterIt_WhoseSecureStatusCannotBeDecided_…`, both unlinked tests (log assertion); 6 failed / 59 passed |
| P7 the no-target fixture answers null again | C-1 | the 13 Word-save tests of `OfficeSaveNoTargetContainerContractTests`; 13 failed / 3 passed |

Clean tree after restore: the three classes 65/65 (placement 44, uac-r2 ownership 5, no-target 16).

**Gates (Part C, on the committed code tree `3c827936fd`; the notes commit changes no code), 2026-12-11.**

| Gate | Result |
|---|---|
| BFF build | 0 warnings, 0 errors |
| `FullyQualifiedName~Office` | 1636 passed, 0 failed, 7 skipped (1643) |
| `tests/Spaarke.ArchTests` | 3415 passed, 0 failed |
| `SpeQuickXorHashTests` | 70/70 |
| `Invoke-TestLeakCheck.ps1` on `OfficeCopyOfSecureCanonicalPlacementTests` | IDENTICAL: 44/44 in normal, reversed and each-alone runs |
| `Compare-TestHostBudget.ps1` (`SPRK_TEST_HOST_LEDGER` of the Office run) | PASS |
| `dotnet format --verify-no-changes` on the changed .cs files | whitespace clean on all five; IMPORTS ordering reported in `OfficeDocumentPersistence.cs` and `OfficeSaveNoTargetContainerContractTests.cs`, both pre-existing on master 93d0b2e7e6 (this branch changes no `using` in either: the test file's `Sprk.Bff.Api.Tests.*` usings sit after `Xunit` on master) |

**Publish size.** +0.0238 MB against a fresh master build of 93d0b2e7e6: 142.3316 → 142.3554 MB (full runtime publish; measured by the main session). Part C adds no package and no project reference.

**Known limits (uac-r2 K3).**
- The hash glitch: a canonical accepted before the upload but not found by SPE's hash after it gives a row with the hash stamped and **no** canonical link (placement and owner stand). Sweeps that walk canonical links (owner or placement changes on a canonical carried to its copies) do not reach that row; a sweep by hash would. **Closed in gate pass 1: the save is refused (see "Gate pass 1 fixes").**
- SPE might rewrite an `Unsupported` package on upload, so its hash differs from the local one. That fails closed: the step before the upload already placed and owned the copy for the canonical it found (secure container, secure owner); the post-upload read then finds no canonical (the glitch path, unlinked) or another one, which is checked in full.

### Fix round 1: finding → fix → test → seeding proof

| Item | Finding | Fix | Test | Seeding proof |
|---|---|---|---|---|
| 1 | The secure-container check accepted a container without proving the canonical's own pointer | The pointer check (`IsDocumentPointerContainerAllowedAsync`) joins the container rule; not allowed or a fault → OFFICE_014 | `ASecureCanonical_WhosePointerDoesNotVerify_IsRefusedOffice014_NothingWritten` (2 rows) | Part A S1 |
| 2 | The removal ran on the request's token; recycle-bin outcome assumed; no not-removed alert | Own 30 s token, never throws; `office_copy_upload_not_removed` with a reason | `TheRequestIsAbortedAfterTheUpload_…`, `ThePermanentAndTheRecycleBinDeletesBothFail_…`, `AnUploadThatIsReferenced_…` | Part B B2 |
| 3 | The hash lookup had no order (any matching canonical) | `createdon` ascending, top 1 | `FindCanonicalByHash_OrdersByCreatedOnAscending_…` | Part A S3 |
| 4 | A failed lookup before the upload read as "no canonical" | `(Decided, CanonicalId)`; undecided → retryable refusal | `TheCanonicalLookupBeforeTheUploadFails_…`, `FindCanonicalForHashAsync_ALookupFault_IsUndecided_NeverNone` | Part A S4, S4b |
| 5 | Rule 4 skipped the canonical accepted before the upload | Asked for every canonical | `TheSameCanonicalBeforeAndAfterTheUpload_WhoseOwnerBecameSecure_…` | Part A S5 |
| 6 | The removal deleted an item id without confirming it still held this upload | SPE hash re-read vs the identity read's hash before any delete (D1) | `TheItemNoLongerProvablyHoldsTheOwnUpload_…` (2 rows) | Part B B6 |
| 7 | "Unreferenced" checked the pointer column only | Every column that holds an item id, ORed | `AnUploadThatIsReferenced_…` (5 column rows) | Part B S7a, S7b |
| 8 | Post-upload undecided rights not route-tested | Secure (Part A); not secure / undecided (Part C, K2) | `NoCanonicalBeforeTheUpload_ASecureOneAfterIt_…`, `…_ANonSecureOneAfterIt_…`, `…_WhoseSecureStatusCannotBeDecided_…` | Part A S8; Part C P4, P5 |
| 9 | Nothing pinned who may send Graph permanentDelete | `SpePermanentDeleteCallerPinTests` (must-fire / must-not-fire) | itself | Part A S9 |
| 10a–e | Duplicate stamp, duplicate same-container helper, unreachable C case, stale comment, uac-r2 test asserted too little | As listed in Part A | 10b theory; 10e uac-r2 test (a, c, d change no behaviour / unreachable) | Part A S10e |
| 11 (K1) | A no-target save reached the exchange only on a match: the answer told a match from a non-match | Exchange first, unconditionally, before the lookup (D3) | `NoTargetRecord_TheCallersTokenCannotBeExchanged_…`, `NoTargetRecord_AStampedWordCreate_…` | Part C P1 |
| 12 (K2) | Undecided rights refused even for a canonical that is not secure | Split by secure status (D2): not secure → unlinked + log; secure or undecided → refusal | the four K2 tests above | Part C P2, P4, P5, P6 |
| 13 | Notes | This section | — | — |
| C-1 | 13 no-target tests failed after item 4 (fixture's null collection) | Fixture answers an empty collection; production null = fault = undecided | the 13 tests | Part C P7 |
| C-2 | A fault or cancellation in a post-upload decision read left the upload in place, unalerted | One `try`: undecided → own upload removed, job Failed, retryable refusal | `TheRequestIsAbortedDuringTheRightsReadAfterTheUpload_…` | Part C P3 |
| C-3 | NotFound → recycle-bin fallback | Accepted as built | (Part B tests) | — |

**Decisions.**
- **D1.** The removal's hash baseline is SPE's own hash from this request's identity read after the upload, not a local hash; `OfficeVersionSaveWorld.Hash` semantics unchanged (Part B).
- **D2.** Secure status of a canonical = the existing owner question with the canonical as a Secure-only parent: secure owner → secure; resolved, not secure → not secure; refused / `ParentUnresolved` / fault → undecided. No new read (Part C).
- **D3.** The K1 exchange proof uses `CallerRecordAccessProbe.GetCallerSystemUserIdAsync` (OBO + WhoAmI, fails closed); `ICallerSystemUserResolver` does no exchange. A save with a target is already refused by `EntityAccessFilter` (403) when the exchange fails (Part C).
- **D4.** `PermanentDeleteFromSpeAsync` answers `Deleted | NotFound | Failed`; only `Deleted` ends the removal; NotFound falls back to the recycle-bin delete (accepted, C-3) (Part B).

**Noticed, not changed (Part C).**
- The V-fix 3 owner refusal (`!copyOwner.IsOwned`) and the rule-4 placement refusal still record the job's Failed status on the request's token (pre-existing). The upload is removed either way (own token). If the caller has disconnected at that point, `OfficeJobStatusService.RecordAsync` swallows the cancellation and the job row may stay Running.
- For a save WITH a target, a transient fault in the rights read on a SECURE canonical still refuses while a non-match saves. That is the residual oracle the K2 ruling accepts (it needs a fault, not a broken exchange, which `EntityAccessFilter` already refuses).

## 12. Gate pass 1 fixes (Part D: F4, K2-fix, K3-fix, hash glitch)

Commits: `65850915cc` (K3-fix), `1a72eb0714` (F4), `ae887416a6` (K2-fix), `482436c38b` (hash glitch), and this notes commit. F1 (the pointer check against the canonical's container) waits on an owner decision and is not touched here.

| Item | Finding | Fix | Test | Seeding proof |
|---|---|---|---|---|
| F4 | After the name-collision reclaim (`ResolveNameCollisionAsync`, Replace onto an orphan) the save's upload is a pre-existing item; the reference, hash and (now) eTag checks all pass, and the permanent delete destroyed its version history | `OfficeStorageUploader.UploadResult.CreatedByThisUpload`: `true` only for a success under Fail or Rename, `false` under Replace; the reclaim also sets it `false` explicitly. `DeleteOwnCopyUploadAsync` permanently deletes only an item this request created; a reclaimed one goes to the recycle bin with `office_copy_upload_in_recycle_bin`, reason `reclaimed_item_not_permanently_deleted` (if that delete fails: `office_copy_upload_not_removed`, same reason) | `AReclaimedItem_IsNeverPermanentlyDeleted_ItGoesToTheRecycleBin_WithItsOwnAlertReason` (an orphan under the copy's name in the pick's container; no permanent delete is even sent) | F4a: the `createdByThisUpload` check disabled in `OfficeService` → that test failed (1 failed / 50 passed). F4b: both carriers broken (the uploader answers `true` for every success, the reclaim's explicit `false` removed) → the same test failed (1 / 50) |
| K2-fix | Pre-upload accepted canonical A (copy placed and owned for A, A's secure container included); the post-upload identity read found a different canonical B, and the save went on to B's rights and B's owner question while the copy sat in A's container | A different canonical after the upload than the accepted one is undecided: `office_copy_canonical_changed_after_upload` (job id), the own upload removed through the existing removal, the job recorded Failed (`CopyAccessUndecided`, on `CancellationToken.None`), the retryable undecided refusal (OFFICE_014, names nothing). Item 3's `createdon` order makes this rare | `ACanonicalAcceptedBeforeTheUpload_ADifferentOneFoundAfterIt_IsRefusedRetryable_OwnUploadRemoved_NeverTakesTheSecondsOwner` (names neither canonical nor container; the owner question is never asked with B; the upload in A's container permanently deleted) | K2: the guard disabled → that test failed (1 / 51; the save went on to B and was refused not-retryable by the placement rule) |
| K3-fix | A race between the re-checks (reference, D1 hash) and the permanent delete: an item changed in between was still deleted for good | The permanent delete sends `If-Match` with the eTag this request's own upload returned (`UploadResult.ETag`, from `FileHandleDto.ETag`, which `UploadSessionManager.UploadSmallCoreAsync` fills from Graph's upload response), through `SpeFileStore.PermanentDeleteAsync` → `DriveItemOperations.PermanentDeleteFileAsync` (ADR-007; the existing `If-Match` idiom of `ReplaceFileContentAsync`). A 412 throws the existing `EtagPreconditionFailedException`; the uploader answers the new `PermanentDeleteOutcome.PreconditionFailed`; the removal deletes NOTHING and does not fall back: `office_copy_upload_not_removed`, reason `item_changed_since_upload`. A blank tag is refused in `DriveItemOperations` before any request; an upload that returned no eTag is never permanently deleted (recycle bin, reason `no_etag`). The recycle-bin alert now carries its reason (`not_found` / `delete_failed` for the fallback) | Route: `TheItemChangesAfterTheReChecks_ThePermanentDeleteIsRefusedByItsETag_NothingIsDeleted_NoRecycleBinFallback` (a metadata change moves the eTag, not the hash); the If-Match equals the upload's eTag (asserted in the permanent-delete route test). Unit, over `SpeContainerGraphStub` (which now records each no-content request with its headers): `TheRequestCarriesTheCallersETag_AsIfMatch`, `PreconditionFailed_ThrowsTheTypedException_NamingTheTag`, `ABlankETag_SendsNothing` (2 rows) | One batch: K3a the `PreconditionFailed` branch disabled in `OfficeService` (falls back to the recycle bin), K3b no `If-Match` header sent, K3c no 412 catch in `DriveItemOperations` → exactly the route 412 test, the header test and the 412 unit test failed (3 failed / 55 passed) |
| Hash glitch | Pre-upload accepted canonical A and placed the copy in A's secure container; the post-upload read found no canonical, and the row was saved secure-owned and unlinked (out of reach of every sweep that walks canonical links) | Fail closed: `office_copy_canonical_not_found_after_upload` (job id), the own upload removed through the existing removal, the job recorded Failed (`CopyAccessUndecided`, on `CancellationToken.None`), the retryable undecided refusal. This also covers a failed identity read after an accepted canonical (it finds no canonical): refused, where item 4 had kept today's behaviour; with no SPE hash in hand the removal's D1 re-check deletes nothing and alerts `content_not_confirmed` | The existing hash-glitch test, renamed `ACanonicalAcceptedBeforeTheUpload_NotFoundAfterIt_IsRefusedRetryable_OwnUploadRemoved_NoRow_LogsTheCode` (refused retryable naming nothing, no row, the upload in A's container permanently deleted, the code logged with no ids beyond the job's) | HG: the refusal removed (log only, as before) → that test failed (1 / 51) |

Each break was applied, built and run over `OfficeCopyOfSecureCanonicalPlacementTests` + `OfficeCopyOfCanonicalOwnershipTests` (and, for K3, `DriveItemOperationsPermanentDeleteTests`), then restored from a saved copy (hash-equal) and touched; the clean tree passed after each restore.

Test support: `OfficeVersionSaveWorld.SpeItem` gained `MetadataRevisions` and `ETag` (moves with every version and metadata revision; unchanged for every existing test), the world records `UploadedETags` and `PermanentDeleteIfMatches`, and its permanent delete answers 412 (`EtagPreconditionFailedException`) when the tag moved. The ArchTest pin's seeded caller passes a tag (signature only).

**Known limits (as the gate ruled).**
- **K1.** A timing difference can reveal only that SOME canonical exists for the bytes, to a caller who already holds those exact bytes. It predates this change.
- **K4.**
  - The name collision in the canonical's container: a copy saved there under the canonical's own file name collides (Fail) and gets the existing name-collision answer.
  - `permanentDelete`, and its `If-Match` precondition, are not verified live. A DEV check after the deploy, with the owner's go. If SharePoint moves an item's eTag after the upload on its own (for example a property write), the conditional delete answers 412 and the upload stays, alerted `item_changed_since_upload` (fail-safe: nothing deleted).
  - A cancellation inside the permanent delete is reported as `delete_failed` (the uploader answers `Failed`).
  - The older refusals (the V-fix 3 owner refusal and the rule-4 placement refusal) write the job's Failed status on the request's token, so after a disconnect the job row may stay Running; the 5-minute abandoned rule covers it.

**Runs (Part D, tree `482436c38b`), 2026-12-11.** BFF build 0 warnings, 0 errors. `FullyQualifiedName~Office|FullyQualifiedName~DriveItemOperationsPermanentDeleteTests` in `Sprk.Bff.Api.Tests`: 1647 passed, 0 failed, 7 skipped (1654). `SpePermanentDeleteCallerPinTests` 6/6. Per class: placement 47 (44 + F4, K2-fix, K3; the glitch test renamed), uac-r2 ownership 5, `DriveItemOperationsPermanentDeleteTests` 8. `dotnet format --verify-no-changes` clean on the eight changed .cs files (the working copies re-materialized with CRLF first; the index is LF as everywhere in the repo). The full ArchTests suite, the leak check and the host budget were not re-run in Part D.

**Noticed, not changed.** The recycle-bin fallback (`DeleteFromSpeAsync`) is not conditional on the eTag (the brief scoped K3 to the permanent delete; a recycle-bin delete is recoverable).

## 13. Gate F1 (option A): the copy is linked to the secure record S, plus K4

Owner chose (A) on 2026-12-12; uac-r2 accepted it with conditions. "S" below is the secure record that claims the canonical X's container; "P" is the pick. Paths are relative to `src/server/api/Sprk.Bff.Api/` unless they are shown in full.

**The fix.** When the save stores the copy in X's secure container (the placement case, `Services/Office/OfficeService.cs:1191-1205`), the create ALSO writes `sprk_related{type}` = S, in the same `CreateDocumentAsync` call, never as a follow-up update. The rules:
- **S is server-derived.** S is the `ResolveOwningRecordAsync` claimant that `CanonicalsSecureContainerOrNullAsync` (`OfficeService.cs:2775`) already verified, together with X's pointer check. It is never taken from the request.
- **The column.** `OfficeDocumentPersistence.SecureContainerRecordLinkOf` (`Services/Office/OfficeDocumentPersistence.cs:1313`) chooses the `DocumentLinkFields.All` entry `sprk_related` + table, which must target S's table and must be accepted by the create's related-filing stager (`EmailDocumentFilingMap.RelatedFieldFor`).
- **No column.** If S's table has none (an agreement, a to-do, a communication), the save is refused with OFFICE_014, not retryable, naming nothing, before any write (`OfficeService.cs:2740`).
- **What is passed to the create.** The value goes in as `secureContainerRecord` (`OfficeService.cs:1967`), only when the create links that same pre-upload canonical.
- **How it is written.** It is applied through `EmailDocumentFilingMap.TryApply` (`OfficeDocumentPersistence.cs:503-517`; an approved caller in `tests/Spaarke.ArchTests/EmailDocumentFilingApplyCallerGuardTests.cs`). A refusal at that point throws before the create.
- **What is unchanged.** `RecordContainerResolver.DocumentPointer.cs` is unchanged. `DocumentHangsOffAsync` now finds the copy hanging off S through its own link.

**STOP check 1: does the create path refuse or mis-stamp a document whose direct lookup is P and whose related lookup is S of the same root type? No stop.**
- The document row carries no stamp columns: "a document ... carry none, so they are never re-stamped" (`Services/Dataverse/CoreAncestorResolver.cs:231`).
- No create-path code derives a root for the document's own row.
- The ownership resolver has no "two roots" refusal. It is secure-if-any, which gives the named Secure team (`Services/Dataverse/RecordOwnershipResolver.cs:5653`).

Finding, fail-closed and not a leak: the document is an INTERMEDIATE for stamped children (`CoreAncestorResolver.cs:209-212` includes the related twins). So a to-do, event, analysis, memo, signal or decision record filed under the copy (`sprk_regardingdocument` = copy) is refused stamp derivation with `MultipleRoots` (`CoreAncestorResolver.cs:762`) when P and S are the same root type (both matters, or both projects). It is not mis-stamped. `SignalWriter.cs:1535` special-cases MultipleRoots. This is reported for the owner; it is not changed here.

**STOP check 2: does the link change the copy's owner, container or share mirror? No stop.**
- **Owner.** The create-time owner comes from the pre-upload question (P, plus X as a Secure-only parent), which gives the named Secure team. The reconciler's question over the written row (P, S and X) gives the same team (`RecordOwnershipResolver.cs:5653`).
- **Container.** The placement is unchanged: S's container. Under strict derivation the link makes the derived container S's (it was P's before), so the relocator no longer tries to move the copy.
- **Mirror.** The secure roots are the Secure-team-owned matter, project or work-assignment rows reachable upward (`Services/Access/SecureChildShareSynchronizer.cs:245-261`). Today that is {S}, through X (`Services/Access/SecureChildLineage.cs:263`, `sprk_canonicaldocument`). Under (A) it is {S} through X and directly, so the mirror is identical. P is not secure, so it adds no root.

**Condition 2(a): creator share.** The Word create path makes no share call; creator shares exist only for secure ROOT creates (`Services/Access/SecureRootInheritance.cs`). The mirror revokes every direct share on the child that is outside the intersection (`SecureChildShareSynchronizer.cs:259-261`).

**Condition 2(b), I-16 at create: STOP, not implemented.**
- The Word Document create writes no Access Permission for any parent: "A Document save is untouched: no link, its Access Permission left at the default" (`OfficeDocumentPersistence.cs:484`). Only email-derived saves set one (`ApplyEmailCommunicationOutcome`, `OfficeDocumentPersistence.cs:169`, `:488`).
- The existing create-time computation, `CoreAncestorResolver.DecideNewDocumentAccessPermissionAsync` (`CoreAncestorResolver.cs:1215`, through `CoreAncestorRestamper.cs:189`), is used only by `Services/RecordCreation/RecordCreationService.cs:1291` and `Services/Communication/EmailDocumentFilingMirror.CreateFiling.cs:190`/`:199`. The Office path does not use it.
- So the copy reads Standard until `ChildAccessPermissionReconciler` runs, for P as well as S. That window is pre-existing on master, because X is already an I-16 lineage parent (`SecureChildLineage.cs:263`).
- (A) does not change the inherited value: the tops are {P, S} with or without the link.
- The brief says to write it at create only "if the create path already supports that for other parents". It does not, so this is reported, not built.
- Mitigation that already exists: external enforcement reads the ROOT's Restricted flag through filing, not the child's display copy (`Infrastructure/ExternalAccess/ExternalVisibility.cs:21-24`). The mirror holds back external sharees of a Restricted record (`SecureChildShareSynchronizer.cs:1060-1061`).

**Access by principal: Read on the copy versus Read on X.** No principal gains anything.

| Principal | Read on the copy | Read on X | Source |
|---|---|---|---|
| S internal members (share on S) | Yes, through the mirror of S (intersection over {S}) | Yes, the same mirror | `SecureChildShareSynchronizer.cs:245-261`; roots unchanged by (A) |
| S external/contact grantees (incl. a service-request requester) | Only if the copy is externally visible: no Restricted linked root, and no hidden lineage parent (S and P both lineage roots), with Read on S | The same rule over X's lineage | `ExternalVisibility.cs:21-33`; the requester is not reached unless X links that service request |
| P members (not on S) | No. The copy is Secure-team-owned, and the mirror is from S only (P is not a secure root) | No | `SecureChildShareSynchronizer.cs:245-250` |
| The creator | Only through S's mirror, like any other S member; no share at create | Same | no share call on the Word create path |
| A user on S's No Access list | No: dropped before any child grant | No | `SecureChildShareSynchronizer.cs:262-269` |

**Known limit for the owner: P's NAME.** Internal S members who cannot read P see P's name on the copy, through `Services/Ai/Narrators/DailyBriefingCollector.cs:1173`, `Services/Ai/Visualization/VisualizationService.cs:914` and the native model-driven form. (A) does not cause this: the copy is already Secure-owned and mirrored from S through `sprk_canonicaldocument` on master, and the same holds under (B) or (C). Owner decision (2026-12-12): hide it in the briefing and the viewer when the viewer cannot read P, as a separate change after this PR. The native form still shows it (known limit: trimming it there would need a plugin).

**Restricted S veto.** A Restricted S hides the copy from external users through the effective root flags (`ExternalVisibility.cs:21-24`). The mirror never gives a Restricted record's external-flagged sharees a share (`SecureChildShareSynchronizer.cs:2528` `FilterFlaggedAsync`, uac-r2 task 191c). The copy's own Restricted display value lags until the reconciler runs (2(b)); it is not what enforcement reads.

**K4 dropped (gate pass 2 F2):** a 412 on the permanent delete deletes nothing; K3's `office_copy_upload_not_removed` / `item_changed_since_upload` alert stays. An identical-bytes Replace by a retried or double-clicked request moves the eTag but not the hash, so "hash unchanged" never proved the item was still this upload. An empty-body 412 (a bare Kiota `ApiException`) is the same precondition failure (`DriveItemOperations.PermanentDeleteFileAsync`).

**F1 rights check on S (gate pass 2 F1):** before the job row, the caller's own rights on S (`GetCallerRightsForRecordsOrUnknownAsync`, OBO) must include Read and AppendTo, since the server writes `sprk_related{type}` = S in an app-only create. No answer: `CopyAccessUndecided` (retryable). Rights missing, or S's entity set unresolved: OFFICE_014 (not retryable, names nothing), before any write. Owner-visible: a View Only member of S can no longer save a copy of S's document to another record.

**Known limit (not new, gate pass 2):** the removal recycles an item this save reclaimed rather than created (`createdByThisUpload` false; `OfficeService.cs` removal fallback), so a double-click's request B can recycle request A's in-flight, identical item. It is recoverable from the recycle bin, and dropping K4 does not widen it.

**Test world (condition 3).**
- `OfficeVersionSaveWorld.DocumentRow.CreatedBySave` is set by the world's `CreateDocumentAsync`. `SecureContainerRowsBelongToTheirRecord` now applies to seeded rows only.
- The create writes `BoundItemId` (`sprk_graphitemidbound`, as `DataverseServiceClientImpl.cs:527` does), and the row read returns it (`ReturnsBoundItemIds`, on by default).
- `CurrentMetadata` (`GetFileMetadataUncachedAsync`) returns the item's LIVE eTag. The save no longer reads it, but the world keeps it (gate pass 2 F3), so a returning K4-style retry reads a real eTag, fires, and fails the F2 theory instead of reading a loose mock's null.
- `OfficeVersionSaveWorld.Hash` is unchanged (D1).

**Tests** (`tests/integration/data-mutation/OfficeVersionSave/OfficeCopyOfSecureCanonicalPlacementTests.cs`; pointer checks go through the host's production `RecordContainerResolver.IsDocumentPointerContainerAllowedAsync`):
- (i) `ACopyPlacedInTheCanonicalsSecureContainer_IsLinkedToTheSecureRecordInItsCreate_AndPassesThePointerCheck`: `RelatedFiling` = [`sprk_relatedproject` = S] in the create request; still filed to the pick; the check is allowed.
- (ii) `..._WithItsSecureRecordLinkRemoved_FailsThePointerCheck`: allowed with the link (control), refused without it.
- (iii) `ACopyWithItsSecureRecordLink_WhosePointerIsReWritten_FailsThePointerCheck` (another item in S's container; another drive): refused with the link intact.
- Must-not-fire: `ACopyOfANonSecureCanonical_GetsNoRelatedLink`.
- No related column: `ACanonicalInTheContainerOfASecureRecordWithNoRelatedColumn_IsRefusedOffice014_NothingWritten` (S = a secure agreement).
- F2 (pass 2): the theory `TheItemChangesAfterTheReChecks_ThePermanentDeleteIsRefusedByItsETag_NothingIsDeleted_NoRecycleBinFallback` ("a metadata write", "an identical-bytes Replace"): one delete, sent with the upload's eTag; nothing deleted; no recycle; the alert logged. Seeding proof (2026-12-12, after EXPO off): with `OfficeService.cs`, `OfficeStorageUploader.cs` and `DriveItemOperations.cs` set back to `7195d100cd` (K4 present) and the world as now, both cases fail with a second delete on the moved eTag (`…,2`); restored.
- F1 (pass 2): must-fire `ASecureRecordTheCallerMayReadButNotAppendTo_IsRefusedOffice014_NotRetryable_NothingWritten` (S shared View Only); control `ASecureRecordTheCallerMayReadAndAppendTo_TheCopyIsPlacedAndLinkedAsBefore`. The unresolved-entity-set refusal fails closed and has no test of its own.
- `DriveItemOperationsPermanentDeleteTests`: an empty-body 412 throws `EtagPreconditionFailedException`; must-not-fire: a bare `ApiException` with 403 or 500 propagates as itself.

**Seeding proofs** (2026-12-12, class `OfficeCopyOfSecureCanonicalPlacementTests`, 54 tests):
- **A.** The three production files (`OfficeService.cs`, `OfficeDocumentPersistence.cs`, `OfficeStorageUploader.cs`) were set back to HEAD `9705875dbe`, keeping the new world and tests: 6 failed, 48 passed. The six failures were (i), (ii) (at its control: the copy is not allowed even with the link, because no link was written), both cases of (iii) (also at the control), the no-column refusal, and the K4 same-content retry (K4 has since been dropped; see the F2 seeding proof above).
- **B.** In the test world only, with production as new: `ReturnsBoundItemIds = false` makes both (iii) cases pass the check, so the field-secured item id carries the trust, not the link. Un-scoping the switch (dropping `!row.CreatedBySave`) makes (ii) pass the check: the switch re-adds S, so the test could not see the real link. 3 failed, 51 passed.
- Restored afterwards, and the timestamps were touched.

**Observed, not changed** (resolver; out of scope; `RecordContainerResolver.DocumentPointer.cs` is not to be edited): with no `sprk_graphitemidbound` on the row (not backfilled, and the backfill flag off), a row re-pointed to an item in a NON-secure drive passes the interim pointer rule, even though the row links a secure record. Rows the create writes always carry the bound id (`DataverseServiceClientImpl.cs:527`), so a copy saved by this path is covered.
