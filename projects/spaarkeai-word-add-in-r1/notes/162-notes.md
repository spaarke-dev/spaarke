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
