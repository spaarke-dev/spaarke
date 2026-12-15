# Task 157 notes

## 157a — server (identity route: C-only answer, C id, attachment sizes)

Route: `POST /api/documents/resolve-email-identity`. Files: `Api/Filters/DocumentEmailIdentityFilter.cs`,
`Api/FileAccessEndpoints.cs`, `Services/Documents/DocumentUrlIdentityResolution.cs`, `Models/FileOperationModels.cs`.

### New response fields (all optional, omitted when null; `reason` values unchanged)

| JSON field | Type | Present when |
|---|---|---|
| `communicationId` | string (GUID, bare lowercase `D` format) | **Resolved .eml answer** (`resolved: true`): the .eml's own `sprk_relatedcommunication`, when the caller may read that communication (check below). A fault or refusal omits it; the rest of the answer is unchanged. **`not_saved` answer** (`resolved: false`, `reason: "not_saved"`): only together with `communicationRecord` (both or neither). |
| `communicationRecord` | object, same shape as `relatedRecord`: `{ entityType, id, name, displayName?, number? }` | Only on a `not_saved` answer, when a communication C matches the email's Message-ID, C is filed (first of `sprk_regardingmatter` / `project` / `invoice` / `workassignment`), the caller may read C, AND the caller may read that record. Never on a resolved answer (it names its record in `relatedRecord`). |
| `savedAttachmentFiles` | array of `{ name: string, size?: number }` | Exactly when `savedAttachmentNames` is present (both branches). One entry per saved attachment document the names cover (same documents, after the same `read` check). `name` = `EmailAttachmentAddPlanner.AttachmentNameOf` (the `savedAttachmentCounts` key); `size` = `sprk_filesize` in bytes, omitted when the document records none. Two documents with the same name are two entries. |

Pane reading (for 157b/c):
- `resolved: false` + `communicationRecord` → "This email is in Spaarke, filed to {record}" with Change; Save still offered. Use `communicationId` for `PATCH /api/communications/{id}/filing`.
- `resolved: true` + `communicationId` → Change can call the PATCH with that id. `resolved: true` without it → no Change (the caller cannot read C, or the check faulted, or the .eml has no communication link).
- An older pane ignores all three fields.
- Attachment skip (S17): skip only when a `savedAttachmentFiles` entry has the same name (case-insensitive, as `savedAttachmentCounts`) AND the same size. A same-name entry without `size` cannot prove the same file.

### The Read check on C (`DocumentEmailIdentityFilter.CallerMayReadCommunicationAsync`)

1. `CommunicationThreadReadService.ReadVisibleCommunicationAsync` — the check `CommunicationRecordAuthorizationFilter` runs as "communication visibility" on the communication routes (`CanSeeCommunicationAsync`). It is the caller's own impersonated read (Read on C; No Access entries; Restricted for a flagged external user as Dataverse grants it, since the Restricted bar never grants or removes shares for external-flagged users, uac-r2 task 198), then `ICommunicationAccessFilter` (an internal-only C is hidden from a caller who is not internal), then for an external caller D7 (C's thread explicitly Open). A caller with no Dataverse systemuser (a guest with no user row) gets its 403 `THREAD_READ_FORBIDDEN`, folded here into "no".
2. For a caller who is not a resolved internal systemuser (`InternalPlaneDocumentNarrowing.IsExternalOrUnknownCallerAsync`: flagged external, no active row, or a lookup that failed), the Restricted veto on C's own `sprk_accesspermission` (`InheritedAccessPermission.RanksAsRestricted`: Restricted or an unknown value). This is the same leg the external document narrowing applies to an email document's communication (task 160), so a Restricted email reads alike for its documents and for C. On the C-only path the value comes from the app-only lookup (a field-security mask on the caller cannot hide it); on the resolved path it is read app-only only for such a caller.

Why step 2 is there: step 1 alone relies on Dataverse never granting an external-flagged user Read on a Restricted C. A role at business-unit depth could still give Read, so the veto is applied at read time too, as for documents.

The record: `FileAccessEndpoints.CallerMayReadDerivedRecordAsync` (task 132's derived-record check, moved from a local function to an `internal static` method so the filter can use it; body unchanged). Display name and number come from `ResolveRelatedRecordDisplayAsync` only after both checks pass.

### Refusals and faults

- Byte-identical `not_saved` (asserted by comparing the serialized bodies with the no-C answer): C not readable, record not readable, guest (unresolved caller), external caller on a Restricted C, external caller on an internal-only C, unfiled C, refused .eml with unreadable C. Both `not_saved` branches (no .eml, refused .eml) go through one `NotSavedAsync` call, so they stay identical.
- 503 `identity_resolution_unavailable` (today's rule): the C lookup query faults, or the caller's impersonated C read faults. The record check keeps its own rule (a fault is "no", so `not_saved`).
- C lookup: one app-only `QueryExpression` on `sprk_communication`, `sprk_internetmessageid` = the RFC Message-ID, `statecode = 0`, newest `createdon` then `sprk_communicationid`, `TopCount 1`.

### Tests

- `tests/integration/contract/Api/Documents/DocumentEmailIdentityCommunicationOnlyContractTests.cs` (16) with host `DocumentEmailCommunicationIdentityHost` (same file: slots for the impersonated communication query, caller resolver, externality, document service).
- `tests/integration/contract/Api/Documents/DocumentEmailIdentitySavedAttachmentSizesContractTests.cs` (6).
- Failing first on unmodified code: 7 of 16 and 4 of 6 (the must-fire tests). The negative tests (byte-identical refusals, omitted id or sizes) pass before and after by construction: before the change nothing was ever reported.
- Existing strict doubles needed a setup for the new communication query (it finds none): `DocumentEmailIdentityContractTests.SavedCopy`, `DocumentEmailIdentityStandaloneAttachmentsContractTests.Host`, `DocumentEmailIdentityFilterTests` constructor,
  `OfficeAttachmentSaveNamingTests.IdentityHost`. No assertion changed.
- The C lookup reads `sprk_accesspermission` through `InheritedAccessPermission.Column`: a new constant holding that column fails the
  task 189 ArchTest (`DocumentAccessPermissionWriterGuardTests`).

### Known limits

- Only C's four typed regarding lookups count as "filed" (the rule `ResolveDerivedRelatedRecordAsync` already uses). A C filed only to another type (organization, person…) reads as unfiled: `not_saved`.
- The resolved path uses the .eml's own `sprk_relatedcommunication`; an older pane-saved .eml without that link gets no `communicationId` (no extra lookup by Message-ID there).
- A deactivated C is not looked up (`statecode = 0`).
- When several active communications carry the same Message-ID, only the newest is checked (one candidate, one check, as the archive lookup). An older readable one is not searched.
- Response time differs between "no C" and "C refused" (extra reads); bodies and status do not (same accepted limit (b) as the filter's remarks).
- During an outage of the impersonated read, a key with a C answers 503 while a key without one answers `not_saved` (the filter's accepted limit (a), extended).
