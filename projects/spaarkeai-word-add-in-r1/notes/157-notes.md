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

## 157b — client dialog (Outlook Change / Clear filing)

All under `src/client/office-addins`. Pane wiring (Change button, notices, refresh after success) is 157c.

### Files

| File | What |
|---|---|
| `shared/taskpane/services/communicationFilingService.ts` | `PATCH /api/communications/{id}/filing` client: `buildMoveBody`, `buildClearBody`, `patchCommunicationFiling`, `changeCommunicationFiling`, `clearCommunicationFiling`. Uses `authenticatedJsonFetch` (as `documentFilingService.ts`). Never throws. |
| `shared/commands/refileDialogProtocol.ts` | The message protocol types, parsers and the pinned words. Pure, React-free; type-only imports from the pane, so the dialog bundle does not pull in auth or fetch. |
| `shared/commands/refileDialog.ts` | Pane side: `openRefileDialog`, `canChangeFilingInDialog`, `REFILE_DIALOG_PAGE_PATHS`, `RefileOutcome`; re-exports the protocol module. Imports `DIALOG_OPTIONS` from `quickSaveDialog.ts` (not copied) and the theme from `readHostThemeKind()`. |
| `shared/commands/refile-dialog/refileDialogBridge.ts` | Page side of the protocol: `connectRefileDialog(ui)` registers `dialogParentMessageReceived`, then posts `ready`, resolves with the pane's `init` and a `RefileDialogBridge` (`search`, `change`, `clear`, `close`). |
| `shared/commands/refile-dialog/RefileDialogPage.tsx` | The UI: `RelatedToPicker` (exact path, Matter + Project, no "+ New"), Change / Clear (with confirm) / Cancel, outcome text. Fluent v9 tokens only. |
| `shared/commands/refile-dialog/RefileDialogApp.tsx` | React root: `FluentProvider` with `dialogThemeFor(?theme=)` (light / dark / high-contrast; none → `prefers-color-scheme`), loading and "could not connect" states. |
| `shared/commands/refile-dialog/index.tsx`, `refile-dialog.html` | Webpack entry `shared/refile-dialog`; the template loads office.js from the CDN and sets only `color-scheme` before paint (no colour literals). |
| `webpack.config.js` | The entry plus two `HtmlWebpackPlugin` pages: `outlook/refile-dialog.html`, `word/refile-dialog.html` (same origin; no manifest change). |

### Exported API for 157c

```ts
import { openRefileDialog, canChangeFilingInDialog, REFILE_DIALOG_PAGE_PATHS,
         CHANGE_NEEDS_NEWER_OUTLOOK_TEXT, type RefileOutcome } from '@shared/commands/refileDialog';

canChangeFilingInDialog(): boolean   // false → no Change button; show CHANGE_NEEDS_NEWER_OUTLOOK_TEXT
openRefileDialog({
  communicationId,                   // identity answer `communicationId`
  currentRecord,                     // ResolvedRelatedRecord | null (relatedRecord / communicationRecord); null → no Clear
  pagePath: REFILE_DIALOG_PAGE_PATHS.outlook,
  apiBaseUrl, getAccessToken,
  search: relatedSearch,             // SaveFlow's (query, type) => Promise<EntitySearchResult[]> (access=file)
}): Promise<RefileOutcome>
```

`RefileOutcome` (settles exactly once, never rejects):

| kind | When | Pane (157c) |
|---|---|---|
| `changed` `{ record: ResolvedRelatedRecord, documentsLeftBehind }` | 204 / 200 on Change; settles at once | re-read the identity, show the new filing |
| `cleared` `{ documentsLeftBehind }` | 204 / 200 on Clear; settles at once | re-read the identity (saved, not filed) |
| `refused` `{ detail }` | last attempt was a 403, then the dialog closed | keep the old filing |
| `unfinished` | last attempt was a 409 `refile_unfinished`, then the dialog closed | keep the old filing (M3) |
| `error` `{ message }` | last attempt failed otherwise, then the dialog closed | keep the old filing |
| `cancelled` | closed (Cancel, the host's X) with no attempt | nothing |
| `unavailable` | no DialogApi 1.2, the dialog could not open, or the page never said `ready` within `REFILE_READY_WAIT_MS` (20 s), or it failed to load | nothing (optionally a one-line notice) |

On success with `documentsLeftBehind = 0` the pane closes the dialog; with `> 0` the dialog stays open showing success plus "Some of its saved files could not be moved." until the user closes it (the promise has already settled). A failure is shown in the dialog; the user may pick again or close.

### Protocol (JSON strings)

Dialog → pane (`messageParent`): `{type:'ready'}` · `{type:'search', requestId, query, entityType}` (Matter / Project only; others ignored) · `{type:'change', requestId, record: EntitySearchResult}` · `{type:'clear', requestId}` (sent only after the page's confirm) · `{type:'close'}`.

Pane → dialog (`messageChild`): `{type:'init', currentRecord}` (after `ready`; nothing about the email goes in the URL, only `theme`) · `{type:'search-result', requestId, results}` · `{type:'search-error', requestId, message}` · `{type:'apply-result', requestId, result}` with `result.status` `changed` / `cleared` / `refused {detail}` / `unfinished` / `error {message}`.

A second Change / Clear while one runs or after a success is answered `error` without a request.

### Bodies (decisions)

- **Change** = the move shape `EmailDocumentFilingMirrorRoutesTests.FileUnderMatter` pins, `{"sprk_Regarding{Type}@odata.bind": "/{set}({id})"}`. When the picked record's type differs from the current one, the current record's lookup is nulled in the same body (`"sprk_Regarding{OldType}@odata.bind": null`) so C is filed to the picked record only ("re-filing means moving", Q8). No ADR-024 pair column is sent: the server's update planner moves the pair with a same-type lookup move, and clears it when the lookup it repeated is cleared (`OwnedChildWrite.PlanRegardingPairAsync` rule 4).
- **Clear** = the brief's pinned shape (`CommunicationStatusOnlyFilingPatchTests.ClearTheFilingAsync`): `sprk_regardingrecordid: null`, `sprk_regardingrecordname: null`, `"sprk_Regarding{Type}@odata.bind": null` for the current record. The review panel's Undo client (`ConnectionsWriteHandler.clearPrimaryRegarding`) also nulls `…recordnumber`, `…recordurl` and `sprk_RegardingRecordType@odata.bind`; those are left to the planner's rule 1 ("a cleared id: the type and the display columns go with it"), as the pinned test does.
- Navigation names are static (`sprk_RegardingMatter`, `…Project`, `…Invoice`, `…WorkAssignment` → `sprk_matters`, `sprk_projects`, `sprk_invoices`, `sprk_workassignments`), the four types the identity answer reports C filed to. The panel discovers them from metadata; the add-in has no Xrm.
- Answer mapping: 204 → ok; 200 → ok with `documentsLeftBehind` (missing / non-number → 0); 403 → refused with ProblemDetails `detail` (fallback text when none); 409 `reasonCode=refile_unfinished` → unfinished; other 409 → error with its detail; anything else → error via `describeFetchFailure`; network / token failure → error. A 404 (no AppendTo on a record C is already filed to: the core's uniform not-found) is an error, not refused.

### Tests (new files)

- `shared/taskpane/services/__tests__/communicationFilingService.test.ts` (23): both body shapes, each status mapping, no request for a non-filing type or a non-GUID id.
- `shared/commands/__tests__/refileDialog.opener.test.ts` (23): DialogApi 1.2 gate, Quick Save options imported, theme in the URL (dark / light) and nothing else, init after ready, search round-trip and error, Change 204 / 200 / 403 / 409, Clear, cancel and the host's X send nothing, ready timeout, load failure.
- `shared/commands/__tests__/refileDialog.roundTrip.test.ts` (9): the page bridge wired to the opener through a fake dialog channel.
- `shared/commands/__tests__/RefileDialogPage.test.tsx` (14): picker types, Change enabled only for another record, refused / unfinished / left-behind words, Clear confirm (Back sends nothing), no Clear when unfiled, Cancel, light and dark FluentProvider themes.
- Failing first: each suite failed on unmodified code (the modules did not exist).
- Not added to `ci-gated-suites.txt` (brief); the four paths above are the new suites to gate.

### Known limits

- No DialogApi 1.2 → no Change at all (157-brief decision); no reopen fallback, no second sign-in path.
- Clear and a cross-type move null only the ONE record lookup the identity answer reports. A C also filed to another of the four types (the identity reports the first of matter / project / invoice / work assignment) keeps that other filing; the next identity read then reports it.
- A cross-type move clears C's ADR-024 display pair (planner rule 4) instead of moving it to the new record (read from the planner's doc comment, not run against Dataverse); the typed lookup is right and the identity answer reads the typed lookups. Same-type moves move the pair.
- A page request the pane never answers (pane reloaded while the dialog is open) leaves the page waiting; the user closes the dialog.
- The dialog is 20 × 20 % (Quick Save's size); search results scroll inside it.
- The dialog bundle contains the pane's `AuthService` module (inert: its constructor does nothing; `initialize` is never called in the dialog, and MSAL itself is a lazy chunk that is never loaded). It comes in through the reused picker: `RelatedToPicker` → `CreateRecordForm` → `useCreateRecordFormData` (value import `REFERENCE_LIST_PLURAL`) → `referenceListService` → `authenticatedJsonFetch`. Dropping it needs a change to those pane files; not done here (scope). Dialog chunk `js/shared/refile-dialog.*.js` is 13 KB; the rest is the shared `vendors` chunk.

### Gates (157b)

- New suites 69 tests + `quickSaveDialog` (2 suites) + `RelatedToPicker` (4 suites): 10 suites, 152 tests, all pass.
- `npm run typecheck`: 0 errors in production files, 0 in the new files (68 remaining, all in pre-existing test files).
- `npm run build` with the workflow's env, including `NODE_ENV=production` (without it `webpack.config.js` asks `office-addin-dev-certs` for dev HTTPS certs, which tries to install a CA certificate and waits on a Windows prompt): succeeds; `dist/outlook/refile-dialog.html` and `dist/word/refile-dialog.html` emitted.
