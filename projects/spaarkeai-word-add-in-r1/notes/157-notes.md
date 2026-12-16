# Task 157 notes

## 157a — server (identity route: C-only answer, C id, attachment sizes)

Route: `POST /api/documents/resolve-email-identity`. Files: `Api/Filters/DocumentEmailIdentityFilter.cs`,
`Api/FileAccessEndpoints.cs`, `Services/Documents/DocumentUrlIdentityResolution.cs`, `Models/FileOperationModels.cs`.

### New response fields (all optional, omitted when null; `reason` values unchanged)

| JSON field | Type | Present when |
|---|---|---|
| `communicationId` | string (GUID, bare lowercase `D` format) | **Resolved .eml answer** (`resolved: true`): the .eml's own `sprk_relatedcommunication`, when the caller may read that communication (check below). A fault or refusal omits it; the rest of the answer is unchanged. **`not_saved` answer** (`resolved: false`, `reason: "not_saved"`): only together with `communicationRecord` (both or neither). |
| `communicationRecord` | object, same shape as `relatedRecord`: `{ entityType, id, name, displayName?, number? }` | Only on a `not_saved` answer, when a communication C matches the email's Message-ID, C is filed (first of `sprk_regardingmatter` / `project` / `invoice` / `workassignment`), the caller may read C, AND the caller may read that record. ~~Never on a resolved answer.~~ Fix round 1 (D-R1): also on a resolved answer, beside `communicationId`, under the same checks: C's OWN filing, which can differ from the `.eml`'s `relatedRecord`. |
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

## 157c — pane wiring (Change, notices, size skip, File to record)

### Decisions

- **Change confirms the email (157b follow-up a).** In `refileDialog.ts` `apply()`, after the move PATCH succeeds, the pane sends the status-only body `{ sprk_associationstatus: 100000000 }` (Resolved; the value in `EmailConnectionsReview.helpers.tsx` and `bffChildWriteAdapter`) to the same `PATCH /api/communications/{id}/filing` (`confirmCommunicationFiling`). Only then is the outcome `changed`; `documentsLeftBehind` is the larger of the two answers. If the status step fails after the move was saved, the outcome is `unfinished` ("The move did not finish; try again"), never success. Clear sends no status step.
- **Same-type picker (157b follow-up b).** `refileTargetTypesFor(currentRecord)` (in `refileDialogProtocol.ts`) gives the picker only the type the email is filed to now (matter → Matter, project → Project). Not filed, or filed to a type the picker cannot offer (an invoice), gives none: then there is no picker and no Change, only Clear. To widen, make that function `return REFILE_TARGET_TYPES;`. **The cross-type move body path is kept but cannot be reached from the UI.** A comment in `communicationFilingService.buildMoveBody` points to the open owner question. I kept it rather than removing it so that widening stays a one-line change. The opener has no hard check: the 157b opener tests still use a cross-type change.
- **Identity fields.**
  - `documentIdentityService` reads 157a's optional fields:
    - `communicationId` on the resolved outcome. It must be a GUID; it is lowercased.
    - `savedAttachmentFiles`, only next to `savedAttachmentNames`.
    - The C-only pair `communicationId` + `communicationRecord` on a `not_saved` answer. Both must be valid, or neither is used.
  - These reach App through an optional third callback argument, sent only when there is something in it. An older server's answer therefore reaches the callback exactly as before, and the App tests that check the two-argument call still pass.
  - A C-only answer with no saved names calls the callback with `names` undefined ("not determined").
- **Where Change shows.**
  - It shows beside "Filed to" in the saved bar, in two cases:
    - the resolved box, for an email already in Spaarke;
    - the post-save bar, once the identity re-read brings `communicationId` for that saved document.
  - It needs all of the following: C's id is known, the email is filed, and the filing is known. When DialogApi 1.2 is missing, the bar shows the one-line note instead. When anything else is missing, it shows nothing.
  - `RelatedRecordCard` is unchanged: it does not render for a resolved email (the box shows instead), so it is not where the filed email shows.
  - On a `changed` / `cleared` outcome:
    - the resolved box and the C-only notice re-read the identity (`onRetryDocumentIdentity`);
    - the saved bar re-reads through the existing attachments-refresh path (`requestAttachmentsRefresh(documentId, [])`), which applies the identity's record or `null` to the bar.
  - Any other outcome changes nothing in the pane.
- **C-only.** "This email is in Spaarke, filed to {record}" (`data-testid="email-communication-filed"`) shows with Change, or with the note when DialogApi 1.2 is missing. The Save form stays in place.
- **`emailFiledTo`.**
  - Carried on `SaveAttachmentsAnswer.emailFiledTo` (parsed by `readEmailFiledTo`).
  - On a first save, the saved bar names that record (not the pick), and "This email is filed to {X}" (`email-filed-to-notice`) shows.
  - Change appears in that notice once the identity re-read names C. The bar's own Change is suppressed while the notice shows, so there is one Change only.
  - The notice is dropped after a Change or Clear succeeds.
  - An add (`isAdd`) ignores it.
- **Size skip (S17).**
  - `classifySavedAttachments(..., savedFiles)` decides a file attachment by size when its name is listed and every listed entry of that name has a size. Same size → saved; other size → not saved. Same-name copies are matched one-to-one.
  - The name rule (names, then counts) still applies to:
    - a name with any entry that has no size;
    - an attached Outlook item (its stored `.eml`/`.ics` is not Outlook's size);
    - a cloud link;
    - a name the server does not list.
  - Only files the server listed count, and the server lists only documents the caller can Read (157a), so an unreadable document never causes a skip.
  - Applied to the email first-save marks only (`standaloneSavedAttachmentFiles`). The add-to-saved-email path keeps names + counts, because the server's add planner skips by name.
- **File to record (owner Q9).**
  - In `saveAttachmentsOnly`, an attachment saved OK, with no record picked and no `emailFiledTo` in its answer, gets its document id from one `GET /api/office/jobs/{jobId}` → `result.artifact.id`. The save completes the job with the document before answering.
  - The ids go on the new `AttachmentsOnlyOutcome.unfiledDocuments`. The outcome type was extended; the server was not changed.
  - The pane offers a picker and "File to record" (`attachments-only-file-to-record`). It files each document with the existing `fileDocumentToRecord` PUT, one at a time, and shows the server's answer per document (`attachments-only-filed`).
  - An attachment whose id cannot be read is not offered.
  - Retrying after a partial failure re-sends only the documents that failed.

### Acceptance criteria → tests (whole task 157)

| AC | Tests |
|---|---|
| 1 Change opens a dialog; the email is re-filed; the pane shows the new filing | `refileDialog.opener.test.ts` (Change 204/200), `refileDialog.roundTrip.test.ts`, `refileDialog.confirm.test.tsx` (move then status, settles changed), `SaveFlow.changeFiling.test.tsx` "filed + Communication id + DialogApi 1.2 → Change…", "changed → the identity is re-read and the new filing shown" |
| 2 Clear after confirm; saved, not filed | `RefileDialogPage.test.tsx` (Clear confirm), `refileDialog.opener.test.ts` (Clear), `refileDialog.confirm.test.tsx` (Clear: one PATCH, no status), `SaveFlow.changeFiling.test.tsx` "cleared → … saved and not filed" |
| 3 Negative: refused shows the server message, nothing changes; cancel changes nothing | `refileDialog.opener.test.ts` (403), `RefileDialogPage.test.tsx` (refused words), `refileDialog.confirm.test.tsx` (refused move sends no status), `SaveFlow.changeFiling.test.tsx` "refused → the old filing stays", "error → …", "cancelled → nothing changes; nothing is sent", "unavailable → …" |
| 4 C without .eml → "This email is in Spaarke, filed to {record}" | `documentIdentityService.communication.test.ts` (C-only pair, both or neither), `SaveFlow.changeFiling.test.tsx` "the C-only answer …" (3 tests) |
| 5 S16 byte-identical not_saved (server) | 157a: `DocumentEmailIdentityCommunicationOnlyContractTests` (see 157a Tests) |
| 6 M3: 409 → "The move did not finish; try again"; old filing kept | `refileDialog.opener.test.ts` (409), `RefileDialogPage.test.tsx` (unfinished words), `refileDialog.confirm.test.tsx` (a status step failing 409/403/500 → unfinished), `SaveFlow.changeFiling.test.tsx` "unfinished (M3) → the old filing stays; no re-read" |
| 7 S17: an unreadable saved document is not used to skip | Server: 157a (listed only when readable). Client: `savedEmailAttachments.sizes.test.ts` "only server-listed files count" |
| 8 A save that names another record shows it, with Change | `SaveFlow.changeFiling.test.tsx` "This email is filed to {X} with Change; the saved bar names X", "a save filed where the user picked … shows no notice" |
| 9 Same name + size not saved again; a different file with the same name is | `savedEmailAttachments.sizes.test.ts` (9), `SaveFlow.changeFiling.test.tsx` "same name + size: saved, not tickable; same name, other size: tickable" |
| 10 Standalone saved attachment with no record → File to record | `SaveFlow.changeFiling.test.tsx` "offers File to record; files each … per document" (includes a 403 per-document message), "a save filed to a record … offers no File to record", "a saved attachment whose document id cannot be read is not offered" |
| 11 Test scope | All of the above; the same-type picker: `refileDialog.confirm.test.tsx` (`refileTargetTypesFor`, Matter-only / Project-only / invoice pages) |

### Tests (157c, new files)

- `shared/taskpane/services/__tests__/communicationFilingService.confirm.test.ts` (5)
- `shared/commands/__tests__/refileDialog.confirm.test.tsx` (12)
- `shared/taskpane/services/__tests__/documentIdentityService.communication.test.ts` (8)
- `shared/taskpane/services/__tests__/savedEmailAttachments.sizes.test.ts` (9)
- `shared/taskpane/components/__tests__/SaveFlow.changeFiling.test.tsx` (20)
- Failing first: 5 suites, 37 of 54 tests failed on the code before 157c. The 17 that passed are negatives that hold by construction (for example "no Change when …").
- 157b tests updated to the new rules:
  - three call-count assertions (1 → 2: the move plus the status step), in `refileDialog.opener.test.ts` (2) and `refileDialog.roundTrip.test.ts` (1);
  - one picker assertion in `RefileDialogPage.test.tsx` (no Project radio for a Matter-filed email).
- Suites to add to `ci-gated-suites.txt` (not edited here): the five paths above, plus the four 157b suites listed in the 157b section.

### Known limits

- Size comparison: Outlook's attachment `size` against the server's `sprk_filesize`. If Outlook reports a size that differs from the stored bytes for the same file (encoding), a same-name same-file attachment is treated as different and saved again: a duplicate, never a loss. Names with an unsized entry keep the name-only rule.
- The add-to-saved-email path (a resolved `.eml`) still skips by name and count, as the server's add planner does.
- After a save, Change appears only once the identity re-read brings `communicationId`. That read is the existing post-save attachments re-read, so Change appears shortly after "Saved", not at once. If the caller cannot read C, no Change appears.
- File to record on a standalone attachment that is linked to a C re-files C as well (task 156 behaviour of `PUT /api/v1/documents/{id}` for an email document). In practice this is not reached: a standalone attachment of a filed C comes back with `emailFiledTo` and is not offered.
- File to record needs one extra GET per saved attachment, and only when no record was picked. If that GET fails, the attachment is not offered; it is still saved.
- `RelatedRecordCard` is unchanged (see Decisions).
- Cross-type Change remains an open owner question (see Decisions).

### Gates (157c)

- Spaarke.Auth `npm run build`: OK. `npm install --legacy-peer-deps --no-audit --no-fund`: up to date; `package-lock.json` restored.
- Full office-addins jest: 201 suites, 2564 tests, all pass.
- `npm run typecheck`: 68 errors, all in files that have not changed since 098dd79cd6 (`shared/__mocks__/office-js.ts`, which is a test mock, and five pre-existing test files). None are in production source, in touched files or in new files.
- `npm run build` with the workflow env and `NODE_ENV=production`: exit 0, no errors; `dist/outlook/refile-dialog.html` and `dist/word/refile-dialog.html` emitted.

## Fix round 1 (adversarial review, 2026-12-15)

Brief: `notes/157-fix-round-1.md`. D-R1, D-R2 and D-R3 applied as written. The item 5 STOP condition was not hit: the route accepts nulls on lookups that are already empty.

### Finding → fix → test

| # | Finding | Fix | Test (failing first on the branch head before the fix) |
|---|---|---|---|
| 1 | S16 503 oracle: a caller with no Read privilege on `sprk_communication` got 503 when a filed C matched, `not_saved` when none did | `DocumentEmailIdentityFilter.CallerMayReadCommunicationAsync` catches `DataverseForbiddenException` when `IsMissingReadPrivilegeOn("sprk_communication")` (the existing helper `RecordFamilyReader` uses) → "cannot read" → the byte-identical `not_saved`. Every other 403 (impersonation privilege, another table, another code) and every other fault stays 503 | `DocumentEmailIdentityCommunicationOnlyContractTests.CallerWithoutReadPrivilegeOnCommunication_IsByteIdentical_ToTheAnswerWithNoCommunication` (red: 503). `TheCallersCommunicationReadFaults_AnswersUnavailable_NeverNotSaved` is now a theory: plain fault, impersonation-privilege 403, `prvReadsprk_communicationthread` 403, other-code 403 → all 503 |
| 2 | Change / Clear acted on the `.eml`'s `relatedRecord`, not on C's filing (D-R1) | Server: the resolved answer carries `communicationRecord` (`ReadableCommunicationAsync`: one app-only read of C's regarding columns plus Access Permission, shared by the Restricted veto; the record goes through `CallerMayReadDerivedRecordAsync`; a fault or refusal omits the record only). Client: `documentIdentityService` reads it (only beside a valid `communicationId`). `SaveFlow` passes it as `currentRecord` from the resolved box, the saved bar and the filed-to notice; without it, no Change | Server: `ResolvedEml_WhoseCommunicationTheCallerMayRead_CarriesTheCommunicationIdAndItsRecord` (replaces the 157a test that pinned "no record on a resolved answer"), `ScenarioA_…ReportsTheCommunicationsOwnRecord` (red), `ScenarioB_…CarriesNoCommunicationRecord`, `…RecordTheCallerMayNotRead_OmitsTheCommunicationRecord`. Client: `documentIdentityService.communicationRecord.test.ts` (3), `SaveFlow.changeFiling.test.tsx` "fix round 1, D-R1" (3: scenario A → the dialog gets C's record; scenario B → no Change; after a save → Change only once the re-read names C's record) |
| 3 | Size skip compared Outlook's `AttachmentDetails.size` (D-R3) | `savedEmailAttachments`: `attachmentsToMeasure` (a file attachment whose name matches a listed name where every entry has a size), `decodedBase64Length`; `classifySavedAttachments(…, contentLengths)` compares the measured length only, and an unmeasured attachment keeps the name rule. New hook `useAttachmentContentLengths` reads with `hostAdapterEmailReader(hostAdapter).getAttachmentContent` (the save's read). SaveView passes it to SaveFlow (`readAttachmentContent`, only when `canGetAttachments`) | `savedEmailAttachments.contentLength.test.ts` (12: Outlook size differs but content equal → saved; Outlook size equal but content differs → unsaved; not measured → name rule; no name match → never read), `useAttachmentContentLengths.test.ts` (3), the S17 SaveFlow test (now through the content read) |
| 4 | X-close during apply settled `cancelled` | `refileDialog.ts`: a close (host X or the page's `close`) while `applying` sets `closedWhileApplying`; the run settles with its real outcome (success → `changed` / `cleared`, so the pane re-reads; failure → that failure) | `refileDialog.fixRound1.test.ts` "finding 4" (5: Change + X → changed; Clear + X → cleared; X then 403 → refused; page close mid-Change → changed; must-not-fire: X with nothing in flight → cancelled) |
| 5 | Clear removed one record only | `buildClearBody` nulls all four typed lookups (`sprk_RegardingMatter/Project/Invoice/WorkAssignment@odata.bind`, the names in `docs/data-model/sprk_communication.md`) plus `sprk_regardingrecordid/name/number/url` and `sprk_RegardingRecordType@odata.bind` | `communicationFilingService.fullClear.test.ts` (7). Server: new `tests/integration/data-mutation/RecordOwnership/CommunicationFullClearFilingPatchTests.cs` (2): exactly this body on a Resolved C filed to a matter AND a project → 204, C holds no filing, its documents are unfiled; and confirm-then-clear on a Suggested C (D-R2 order) |
| D-R2 (**superseded by fix round 3, D-R4**: Clear never confirms) | Clear order | Clear = status-only confirm, then the clear body. A failed confirm sends no clear and is reported as it is (refused / error / unfinished). A clear that fails after the confirm was saved → `unfinished`. `documentsLeftBehind` = the larger of the two answers | `refileDialog.fixRound1.test.ts` "D-R2" (7) |
| 6 | File to record on a saved attachment re-files the email (task 156) without saying so | Before the PUT, once a record is picked: "This files the email and its saved files to {record}." (`attachments-only-files-the-email`). Result line: "The email and its saved files were filed to {record}" | `SaveFlow.changeFiling.test.tsx` "finding 6" (the text shows before any PUT), and the existing per-document test now expects the new line |
| 7 | Restricted veto tests | (tests only) | `InternalCaller_OnARestrictedCommunication_IsReported` (must-not-fire), `ResolvedEml_ExternalCaller_OnARestrictedCommunication_OmitsTheCommunicationIdAndRecord`, with the control `ResolvedEml_ExternalCaller_OnAStandardCommunication_CarriesTheCommunicationIdAndRecord`. These pass before and after, because the veto was already in place |
| 8 | K3 | `apply()` refuses a Change whose record type is not in `refileTargetTypesFor(currentRecord)` (`isRefileTargetAllowed`) and sends no request. Messages whose shape does not validate were already ignored | `refileDialog.fixRound1.test.ts` "K3" (7) |

Failing first:
- Server: 4 of the 26 contract tests were red on the branch head (the must-fire ones). The data-mutation test checks what the server already does, so it has no red run.
- Client, dialog and service: 17 of 26 were red on the old source. The 9 that passed are must-not-fire controls.
- Client, pane: 19 of 39 were red on the old source. The 20 that passed are existing tests and must-not-fire controls; the hook suite could not load because the module did not exist yet.

### Test changes in 157b/c files (the decisions changed)

- `communicationFilingService.test.ts`: the clear-body assertions now use `toMatchObject` or `buildClearBody(...)`; the full body is pinned in the new suite.
- `refileDialog.opener.test.ts`: the email is filed to a project, so the Change tests' project row is a same-type move (K3). The move body has no null for the old lookup. Clear makes two PATCHes.
- `refileDialog.roundTrip.test.ts`, `refileDialog.confirm.test.tsx`: Clear = confirm, then clear.
- `savedEmailAttachments.sizes.test.ts`: measured length = `size` (a wrapper). What the suite pins is unchanged.
- `SaveFlow.changeFiling.test.tsx`: the `savedEmail` helper gives `communicationRecord` (by default the `.eml`'s record).
- `SecureChildOwnershipAiToolTests.cs` (shared scripted Dataverse metadata): adds `sprk_communication.sprk_regardingworkassignment` → `sprk_RegardingWorkAssignment`, a live lookup. Without it, the double refused the bind as undeclared (400 `child_record.invalid_payload` from `DataverseWriteItemMapper`).

### Known limits (fix round 1)

- Review scenarios A and B: the review text was not available in the worktree. They are taken as: A = the `.eml` is filed elsewhere than C; B = the `.eml` is filed and C is not (or C's record is unreadable).
- D-R3 reads the content of every name-matched attachment once per change of the attachment list or the saved list (Mailbox 1.8, read mode). It never reads an attachment with no name match. Until the read ends, the name rule shows.
- K3 checks the type against the same-type rule. Widening `refileTargetTypesFor` widens the check with it.
- The resolved box offers Change only while the `.eml` shows "Filed to" (`resolvedRelatedRecord.kind === 'associated'`). A filed C under an `.eml` that shows unfiled gets no Change there; it keeps "File to record".

## Rule 5 (owner 2026-12-15 "Server fills the type"; agreed by uac-r2 and field-mapping-r1)

Brief: `notes/157-rule5-brief.md`. Commits: `7f2ef6899a` (the catalog read by table), `1193558405` (tests), `8541fff1c5` (the rule), `d9850f0339` (the client widening).

### The rule as implemented

`OwnedChildWrite.PlanRegardingPairAsync`, inside `if (change.WritesPair)`, after rule 2 and before rule 3 (`typeAfter` is read after it):

- **When.** The update sets a pair id that parses to a non-empty GUID other than the row's, and sends no type.
- **Candidates ((c)).** The agreement lookups the row will hold, i.e. the update's own and the ones it keeps (`fillFrom`: on a push, the row's kept lookups only, so a lookup the push maps itself never counts). Each counts only if `FillRecords` (judged over `after`) would use it, so an I-1 stamp column (`sprk_regardingproject` and the others) never counts while an intermediate stamp source (for example communication's `sprk_regardinginvoice`) is bound. Two lookups naming the id, of any tables, mean no answer. None means no answer.
- **The read.** New `RegardingPairReaders.TypesOfTable`: the active `sprk_recordtype_ref` rows whose `sprk_recordlogicalname` is the lookup's table, `$top=2`. Caller paths read as the caller, like `Type`. App-only paths use `IGenericEntityService.RetrieveMultipleAsync`.
- **The outcome.** One row: the type is filled (`columns[sprk_regardingrecordtype]`, the caller path's `{relatedTable, recordId}`, or the app path's `sprk_RegardingRecordType@odata.bind` via `RegardingRecordTypeNavigationPropertyOf(table)`), and rule 3 re-derives the display from the new type. None, several, 403 or 404: no fill, and the write goes as sent. Any other failure is the read's own failure, and nothing is written. A filled type equal to the row's own type is not written again (rule 4's precedent).
- **Unchanged.** A body that sends a type is left to rules 1–4 ((b)). Columns the update itself sends are never overwritten. `BffManagedPairTables` (the project) still returns early. The planner summary's numbered list gains item 5.
- **Checks see the filled type.** On caller paths the planner's columns merge into the body before `RefileAsync` / `CheckCallerMayRefileByPairAsync` / `PairTargetAsync`. A filled type on a catalog row the caller cannot read is therefore the same uniform 404 (`child_record.not_found`) as a sent one.

K (uac-r2, 2026-12-15): the filled-type control uses a catalog row the caller cannot read (same 404 as a sent type); ruled harmless and pre-existing, no issue.

### Tests (failing first: the reader committed, the rule absent)

| File | Tests | Red before |
|---|---|---|
| `tests/unit/domain/Dataverse/RegardingPairRule5PlannerTests.cs` | 20 cases. Must-fire: communication matter→project; event matter→project; an untyped pair typed; every display column sent, type still filled; a push filling from a kept lookup; app-only invoice through its own navigation property. Must-not-fire: same type not rewritten; a sent type; two lookups naming the id; none; catalog 403 and 404; zero and two rows; a push's own mapped lookup; the row's own id; a stamp column while an intermediate is bound; the project and a table with no pair. Read failure: 500 and 503 are the read's failure | 10 of 20 (all must-fire, 403/404, and 500/503) |
| `tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.RegardingPairRule5.cs` | 4: communication filing and event filing PATCH write the project's type and display; a filled type on an unreadable catalog row gets the same 404 as a sent one; no catalog row means written as sent | 4 of 4 |
| `tests/integration/data-mutation/RecordOwnership/CommunicationCrossTypeChangeAccessRefreshTests.cs` ((e)) | 2: Standard matter → Restricted project means C becomes Restricted; Restricted matter → Standard project means C's inherited value follows the project | 2 of 2 (no type in the PATCH) |
| `SecureChildOwnershipAiToolTests.ChildRecordRoutes.cs` `EventFiling_TheRegardingLookupsAndTheResolverFields_AreTheFiling_AndAreWrittenAsTheCaller` | Changed deliberately: the resolver payload sends the matter id and no type, so the matter's type is now filled and written | — |

**(e), waiting on #4311.** The tests run the inherited refresh as it is today. The narrowing assertion (that a cross-type move narrows exactly as the access model says) is added once #4311 lands.

### Client widening

- `refileTargetTypesFor`: Matter and Project for an email filed to either. Unfiled, or filed to an invoice: none, as before (no Change, only Clear). K3 widens with it.
- `buildMoveBody`, cross-type: the new typed bind, the old typed lookup nulled, and `sprk_regardingrecordid` set to the new id, with no type or display column. Then the status-only confirm, as today. Same-type: unchanged (the bind alone).
- Tests: new `shared/commands/__tests__/refileDialog.crossType.test.tsx` (6; 4 red on the old source). Changed deliberately: `RefileDialogPage.test.tsx` (now expects the Project radio), `refileDialog.confirm.test.tsx` (picker types), `refileDialog.fixRound1.test.ts` (the K3 refused type is now an invoice), `communicationFilingService.test.ts` (cross-type body and the pair-column rule).
- The new suite is **not** yet in `ci-gated-suites.txt`, which this round did not touch. It needs adding.

### Known limits (rule 5)

- An email filed to an invoice still gets no Change (`refileTargetTypesFor` → []), unchanged.
- A filled type equal to the row's type is not written. The move is then today's rule 4 move.
- `DataverseUpdateRecordHandlerTests` (task 156's AI-tool re-stamp tests, 3): the move sends the invoice's id with no type, and the row keeps the invoice lookup. Rule 5 therefore asks the catalog, which the loose mock did not answer (`INTERNAL_ERROR`). `SetupEventMetadata` now answers the catalog query with no invoice row. Rule 5 then fills nothing, and the tests keep their intent (the re-stamp).

### Gates (rule 5 round)

- `dotnet build src/server/api/Sprk.Bff.Api/ -c Release`: 0 warnings, 0 errors.
- ArchTests (including `PairTypeBindSpellingGuardTests`): 3505 passed, 0 failed.
- Full `Sprk.Bff.Api.Tests` (single process): 66120 passed, 4 failed, 47 skipped. Three were the `DataverseUpdateRecordHandlerTests` above, fixed (35/35 after). The fourth is `ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut_…` (1 m 23 s, a timeout test in external access, which rule 5 does not touch). Re-run alone: the class passes 55/55, so this was a timing flake under the full single-process run.
- `dotnet format --verify-no-changes` on the changed C# files: clean.
- office-addins: full jest 207 suites, 2618 tests, all pass. `npm run typecheck`: 68 errors, the same pre-existing set (`shared/__mocks__/office-js.ts` and five test files), none in changed files. `npm run build` (production, workflow env): exit 0, `dist/outlook/refile-dialog.html` emitted.

## Fix round 2 (uac-r2 access review pass 1, 2026-12-15)

Brief: `notes/157-fix-round-2.md`, at `175a6e9016`.

### Finding → fix → test

| # | Finding | Fix | Test (failing first at `175a6e9016`) |
|---|---|---|---|
| 1 | F2: Clear failing after a saved confirm leaves C confirmed under the old record | **Done in fix round 2b** (below); **reverted by fix round 3 (D-R4)**: Clear no longer confirms, so there is nothing to restore. Round 2 returned it to the main session: the restore needs C's status from before the confirm, which the client did not have; the main session chose option (a), the identity answer carries it | see fix round 2b |
| 2 | F2: the pane kept the old filing after `unfinished`, but C had already moved (409 `refile_unfinished`, or a saved move whose confirm failed) | `SaveFlow.handleChangeFiling`: `unfinished` also calls `target.refresh()`. `refused` / `error` / `cancelled` / `unavailable` are unchanged | `SaveFlow.changeFiling.test.tsx` "fix round 2, finding 2" (red: `retry` called 0 times). `unfinished (M3)` is removed from the "old filing stays" table, which pinned the old behaviour |
| 3 | F4: known limit (b) did not cover the communication path | Comment only, `DocumentEmailIdentityFilter` remarks (b): the status and body are identical, but an absent or unfiled C returns before the caller's check, so the timing and the `[THREAD-READ]` warning differ | — (comment) |
| 4 | Notes | The "Finding: AppendTo on the catalog row" section is now the one-line K above. This section was added | — |

### Known limits (fix round 2)

- An external caller with no Read on `sprk_communicationthread` gets a 503 on `not_saved` (the caller's read faults; the fix round 1 catch covers only `sprk_communication`). This is reachable only after C was found visible, so it is not an oracle.
- `FindEmailCommunicationAsync` offers only the newest active C for the Message-ID. An older C the caller may read is not searched (fails closed: `not_saved`).

### Gates (fix round 2)

- office-addins: full jest 207 suites, 2618 tests, all pass. `npm run typecheck`: 68 errors, the same pre-existing set (`shared/__mocks__/office-js.ts` and five test files), none in changed files. `npm run build` (NODE_ENV=production, the deploy workflow env): exit 0, `dist/outlook/refile-dialog.html` emitted.
- `dotnet build src/server/api/Sprk.Bff.Api/ -c Release`: 0 warnings, 0 errors (comment change).
- No new suite, so `ci-gated-suites.txt` is unchanged.

## Fix round 2b (uac-r2 pass 1, item 1, 2026-12-15)

Brief: `notes/157-fix-round-2b.md` (main-session decision, option a: the identity answer carries C's association status).

**Reverted by fix round 3 (D-R4).** Both the restore (`restoreCommunicationStatus`, the Resolved skip, `currentStatus`) and the `communicationStatus` field (server and client) are gone; see "Fix round 3" below. This section is kept as history.

### Finding → fix → test

| # | Finding | Fix | Test (failing first) |
|---|---|---|---|
| 1 (server) | The client could not know C's status before the confirm | `DocumentIdentityResponse.CommunicationStatus` (raw `sprk_associationstatus`, omitted when null). Read in the reads that already fetch C (`FindEmailCommunicationAsync` column set + `EmailCommunication.AssociationStatus`; `ReadableCommunicationAsync` column set); given ONLY with `communicationRecord` (C-only and resolved answers), after the same checks. No extra Dataverse call | `DocumentEmailIdentityCommunicationOnlyContractTests` "fix round 2b" (the doubles return the status only to a read that asks for the column): present on both answers (red: 4 failed); absent with no status; absent on a resolved answer without `communicationRecord` (unfiled, record unreadable, C unreadable, external + Restricted); every refusal case with a status set is byte-identical to no C. The existing byte-identical tests are unchanged and green |
| 1 (client) | Clear failing after a saved confirm left C confirmed under the old record | `documentIdentityService` reads `communicationStatus` (integer, with the record only); the pane passes it as `currentStatus`. `refileDialog` Clear: Resolved → the clear alone; otherwise confirm, clear, and on a refused / faulted clear one status-only PATCH with the prior status (`null` when none; `restoreCommunicationStatus`). Outcome = the clear's own (`refused{detail}` on 403, `error` otherwise); restore failing → `unfinished` | `refileDialog.restoreStatus.test.ts` (new, CI-gated), `documentIdentityService.communicationRecord.test.ts` and `SaveFlow.changeFiling.test.tsx` round 2b cases (red: 13 failed). `refileDialog.fixRound1` "clear fails → unfinished" now names its failing restore (updated deliberately) |

### Decision taken in the build (for review)

- A clear answered 409 `refile_unfinished` WAS saved (C is unfiled; some documents did not follow), so nothing is restored and the outcome stays `unfinished` (the pane re-reads, fix round 2). The brief's "error otherwise" was read as applying to a clear that did not save; restoring here would leave an unfiled C at its old, unconfirmed status.

### Gates (fix round 2b)

- `dotnet build src/server/api/Sprk.Bff.Api/ -c Release`: 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~DocumentEmailIdentity"` (single process, built): 207 passed, 0 failed.
- ArchTests: 3514 passed, 0 failed.
- `dotnet format --verify-no-changes` on the changed C# files: clean.
- office-addins: full jest 208 suites, 2640 tests, all pass. `npm run typecheck`: 68 errors, the same pre-existing set, none in changed files. `npm run build` (NODE_ENV=production, the deploy workflow env): exit 0, `dist/outlook/refile-dialog.html` emitted.
- New suite `refileDialog.restoreStatus.test.ts` added to the task 157 block of `ci-gated-suites.txt`.

## Fix round 3 (uac-r2 pass 2, 2026-12-15, at c9fa1ed991)

Brief: `notes/157-fix-round-3.md`. Commits: `eb31d1b8dc` (brief), `0614291c45` (server: `communicationStatus` removed), `bcc6ac9f56` (client: `communicationStatus` and the restore removed), `fb7f307be1` (Clear never confirms), `e6a1b2d14e` (route test). The item 3 STOP condition was not hit: the route clears a C that is not Resolved.

### Finding → decision → fix → test

| # | Finding | Fix | Test (failing first) |
|---|---|---|---|
| F2 | When Clear confirmed first on a C that was not Resolved, task 158's mirror filed C's unfiled `.eml` and attachments under R, the record the user was leaving. If the clear then failed, round 2b's restore put the status back, but the documents stayed filed to R (`EmailDocumentFilingMirror` moves nothing on a non-Resolved status). | **D-R4 (main session; supersedes D-R2 and round 2b's restore): Clear never confirms.** `refileDialog.ts`: Clear = the clear PATCH alone (`buildClearBody`, the nine-key null body), whatever C's status. Outcome = the clear's own: 204/200 → `cleared` (with `documentsLeftBehind`), 403 → `refused{detail}`, 409 `refile_unfinished` → `unfinished` (the pane re-reads), anything else → `error`. A Resolved C's following documents are unfiled with it by the mirror, as before; a C that is not Resolved never had documents follow it (task 158), so they keep their own filing. Change keeps move-then-confirm (task 140). | Client: new `refileDialog.fixRound3.test.ts` (9, CI-gated): one PATCH, the clear body with no status key, for a Suggested, a Resolved, a no-status and an unstated C; 200 → cleared with its count; refused (Suggested and Resolved), 409 and 500, each one PATCH with the clear body. Red on `c9fa1ed991`: 7 failed, 2 passed (the Resolved cases, where round 2b already sent one PATCH). Server (must-fire): `CommunicationFullClearFilingPatchTests.TheDialogsClearBody_AloneOnASuggestedC_…` — the body alone on a Suggested C filed to a matter → 204/200, C holds no filing, its status is still Suggested, its `.eml` (filed on its own to another matter) keeps that filing and the mirror writes no document. The route needed no change, so the test passes on the old route; probe: sending round 1's confirm before the clear makes it fail (status found Resolved). |
| — | `communicationStatus` was used only by the restore | Removed end to end (no unused field stays in the contract, CLAUDE.md §11): `DocumentIdentityResponse`, `FileAccessEndpoints`, both reads (`FindEmailCommunicationAsync`, `ReadableCommunicationAsync`; the `sprk_associationstatus` column is no longer fetched); `documentIdentityService.ts`, `SaveFlow.tsx`, `App.tsx` (`currentStatus`), `restoreCommunicationStatus`. The tests that only pinned it are deleted (the round 2b cases in `DocumentEmailIdentityCommunicationOnlyContractTests`, `documentIdentityService.communicationRecord.test.ts`, `SaveFlow.changeFiling.test.tsx`), and so is `refileDialog.restoreStatus.test.ts` (out of `ci-gated-suites.txt`). Every byte-identical refusal test is unchanged and green. | — (removal) |
| opt. | uac-r2: assert C's access record in the (e) control | `CommunicationCrossTypeChangeAccessRefreshTests` control: C's access record has floor = Standard (the project), no own value, parents = the project and not the matter. | Pins existing behaviour; passes before and after. |

### Test changes (updated deliberately: they pinned D-R2)

- `refileDialog.fixRound1.test.ts`: the "D-R2" block is deleted (its cases are in `refileDialog.fixRound3.test.ts`); the finding 4 "Clear in flight" case now holds the clear itself.
- `refileDialog.confirm.test.tsx`, `refileDialog.opener.test.ts`, `refileDialog.roundTrip.test.ts`: Clear makes one PATCH, with no status key.
- `CommunicationFullClearFilingPatchTests.ConfirmThenClear_…` is renamed to the review panel Undo's order (the dialog no longer sends it); its assertions are unchanged.

### Known limits (fix round 3)

- A clear whose response is lost (network failure or no answer) comes back from `patchCommunicationFiling` as `error`. The dialog shows the error, and the pane keeps the old filing: it re-reads only on `changed`, `cleared` and `unfinished`, never on `error` (M3). If the clear was in fact saved, the pane shows the old record until the email is re-read (reopening the pane or the item). A retried Clear is harmless: the route accepts the null body on lookups that are already empty and answers 204.
- A Clear on a C that is not Resolved leaves C at its status (for example Suggested, with no record). This is task 158's rule: its documents never followed it, so they keep their own filing.
- Round 2b's known limits: round 2b recorded none in these notes, so there was nothing to drop.

### Gates (fix round 3)

GATES_PLACEHOLDER

## Fix round 4 (PR #4356 review, F1)

### Finding

`src/client/office-addins/shared/commands/refileDialog.ts` (~line 209): after an `unfinished` outcome (the move was saved but the confirm failed, or the server answered 409 `refile_unfinished`) the dialog stayed open and the user could pick again. Every retry built its body from the original `request.currentRecord`, which is stale once C has moved. Example: Matter A -> Project B moved, confirm failed; a retry with Matter C builds a same-type move relative to Matter A, so it never nulls Project B, and C ends on both Project B and Matter C, reported as success.

### Fix (decided)

An `unfinished` outcome ENDS the dialog. `apply()` settles `{ kind: 'unfinished' }` and calls `closeDialog()` (the same way a success with nothing left behind closes it), so the pane re-reads the filing (it already refreshes on `unfinished`) and the next Change starts from the real filing. Nothing is sent to the page for it. The close-while-applying path is unchanged (that run settles the promise; the dialog is already closed). `apply()` also refuses any message once the promise has settled (`applying || done || settled`), as a second guard behind the closed-dialog handler check. Refused and error outcomes are unchanged: shown in the dialog, the user may pick again (nothing was written). Header comment of `refileDialog.ts` and the `SaveFlow.tsx` comment above `handleChangeFiling` updated.

### Tests

New suite `refileDialog.fixRound4.test.ts` (in the task 157 block of `ci-gated-suites.txt`):

1. a Change whose move succeeds and whose confirm fails settles unfinished and closes; a later `change` message sends no PATCH;
2. a Change answered 409 `refile_unfinished`: same;
3. a Clear answered 409: same (a later change or clear sends no PATCH);
4. a refused Change keeps the dialog open; the second pick sends a PATCH and settles changed.

Failing first on `7de2d46d57`: (1)-(3) fail, (4) passes (it pins unchanged behaviour).

Updated deliberately (they pinned stay-open-after-unfinished): `refileDialog.confirm.test.tsx` (the three "status step that fails" cases), `refileDialog.opener.test.ts` (409 case), `refileDialog.roundTrip.test.ts` (unfinished case; the page no longer gets an answer, so it asserts the pane's settle and close), `refileDialog.fixRound3.test.ts` (clear 409 case). `sentToPage` in `refileDialog.confirm.test.tsx` became unused and was removed.

### Pane notice on unfinished (coordinator follow-up, same round)

Closing the dialog silently on `unfinished` left the user with no explanation. The pane now says it itself: `SaveFlow.tsx` `handleChangeFiling`, after `target.refresh()`, sets `filingChangeUnfinished` and calls `announce(FILING_CHANGE_UNFINISHED_TEXT, 'polite')` (the pane already announces `changed` / `cleared`). The text, defined next to `CHANGE_NEEDS_NEWER_OUTLOOK_TEXT` in `refileDialogProtocol.ts`: "The filing change did not finish. The filing shown is the email's current filing; use Change to try again." It shows in a visible warning `MessageBar` (`data-testid="filing-change-unfinished"`, the same kind the pane uses for its other non-blocking notices), rendered in both the pre-save form and the saved form, and stays until the next Change starts. Refused / error / cancelled / unavailable / changed / cleared show nothing new.

Tests (`SaveFlow.changeFiling.test.tsx`, new "fix round 4" block; the visible element is found with `.filter(el => !el.closest('.sr-only'))`): the visible message appears after unfinished and the re-read, beside the re-read filing and its Change button; the same text reaches the sr-only live region; no other outcome shows it; the next Change clears it. Failing first against HEAD `SaveFlow.tsx`: the visible-message, announced and next-Change-clears cases fail (3 failed / 30 passed); with the change 33 pass. The suite's header comment is updated.

### Known limits (fix round 4)

- None open. The earlier limit (the dialog closed with no message of its own on `unfinished`, and the pane did not announce it) is resolved by the pane notice above.
- The notice is both a `MessageBar` (which Fluent announces on mount) and an `announce()` call, so a screen reader may read it twice; the other pane notices use the MessageBar alone. Kept as the coordinator asked (announce like `changed` / `cleared`); drop the `announce()` line if the double read is a problem.
### Gates (fix round 4)

Full office-addins jest: 209 suites, 2633 tests, all pass. `npm run typecheck`: 68 errors (the known 68; none in changed files). `npm run build` with NODE_ENV=production and the deploy-office-addins.yml env values: exit 0, no errors.