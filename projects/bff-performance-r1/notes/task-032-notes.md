# Task 032 notes - order-preserving concurrent file chains

Spec FR-03 (P9). Depends on task 031 (index-file removed from the same service). Client-side only: no `src/server` change.

Rigor FULL; model opus @ high; steps directional.

## What changed

Only `src/client/shared/Spaarke.UI.Components/src/services/EntityCreationService.ts` (plus one new test file).

| Part | Before | After |
|---|---|---|
| `_uploadEach` (behind `uploadFilesToSpe` and `uploadFilesWithoutRecord`) | one file at a time | up to 3 uploads at once; results written to one slot per input file and read back in input order |
| Files with the same name (case-insensitive) in one batch | first chosen kept the name, later ones got the name-conflict refusal | unchanged: same-named files run one after another in input order inside one lane, so the first chosen still wins |
| `createDocumentRecords` | per file: create row, attach file (delete the row if the attach is refused), one file at a time | the same per-file chain, up to 3 chains at once; `createdDocumentIds`, `documentIdByClientFileId` and `warnings` read back in input order |
| `_triggerDocumentAnalysis` (`POST /api/documents/{id}/analyze`) | one after another, after all documents | all at once (`Promise.all`), still only after every chain has finished |
| `IUploadProgress.current` | 1-based position of the file being processed | count of files finished (uploaded or failed) when the event fires; never decreases; JSDoc states the contract |

The runner is a private, unexported function (`mapInInputOrder`) and a private constant (`FILE_CHAIN_CONCURRENCY = 3`) in the same file: no new export, package or service (ADR-012, §11 justification in the POML).

Result shapes are unchanged. A failed file still has no entry in `uploadedFiles` / `createdDocumentIds` (as before); its error or warning sits at its own input position among the failures, and the warning text is unchanged (`Failed to create document record for "<name>": <message>`).

### Deviation from the POML wording (directional mode)

The POML describes "each file's upload → document create → attach chain". The service exposes upload and document creation as two methods that every caller calls in sequence (`uploadFilesToSpe`, then `discoverNavProps`, then `createDocumentRecords`). Joining them into one per-file chain would change the public API and every caller's Finish sequence, which is task 033's scope. This task makes each phase concurrent inside the existing methods; callers and their result handling are untouched. Task 033 can overlap `discoverNavProps('sprk_document')` with the uploads in the sequences (it does not live in this service, so P9's "may start during the uploads" item falls to 033 as the POML allows).

## Consumers checked (escalation trigger)

Trigger: "any consumer depends on per-file steps finishing before the next file starts (beyond ordering of results)". Not fired.

- `uploadFilesToSpe` callers: Matter (`matterService.ts`), Work Assignment (`workAssignmentService.ts`), Project, Event, To Do wizards. `uploadFilesWithoutRecord`: Analysis wizard widget, EmailComposer (one file per call). `createDocumentRecords`: Matter, Work Assignment, Project, Event, To Do, Analysis widget.
- Each reads only the returned arrays, `success` / `failureCount`, `warnings` and `documentIdByClientFileId` after the call resolves. None reads intermediate state between files.
- The Analysis wizard reads `uploadedFiles[0]` and `createdDocumentIds[0]` as the primary document: kept by input order and pinned by a test that mirrors its flow with the first file finishing last.
- `onProgress`: no live caller passes one. `MatterService.createMatter` and `WorkAssignmentService.createWorkAssignment` forward an `onUploadProgress` parameter, but neither wizard passes it (`CreateMatterWizard.tsx`, `WorkAssignmentWizardDialog.tsx`). `DocumentUploadWizard/uploadOrchestrator.ts` reads `currentFileName` from its own `MultiFileUploadService`, not this one. So the semantics change breaks no consumer today; task 033 owns any consumer update.
- Event's `createDocumentRecords` wrapper and the Project / To Do wizards: unchanged call shapes.

## Concurrency summary for the uac-r2 review

What a Finish with N wizard files sends to the BFF after this change (all as the signed-in user, from one browser tab). Before this change every request below was strictly one at a time.

1. **Uploads**: up to 3 at once.
   - Record wizards (Matter, Project, Event, To Do, Work Assignment): `PUT /api/obo/records/{entity}/{recordId}/files/{name}`, all under the ONE parent record the wizard just created. Server: authorizes the caller against that record, derives the container from that record, writes the bytes to SPE. Files with the same name (case-insensitive) are never in flight together; they go in the order chosen.
   - Analysis wizard (no parent yet): `PUT /api/obo/me/files/{name}`, up to 3 at once; the server derives the container from the caller's business unit. EmailComposer sends one file per call, so nothing changes there.
2. **Document chains**: up to 3 chains at once, each strictly in this order for its own file:
   - `POST /api/v1/child-records/sprk_document`, payload binding the document to the SAME parent (`{navProp}@odata.bind`) and, where a caller passes `additionalBinds`, the same extra parents for every file. The Analysis wizard binds no parent (standalone documents). Server (`ChildRecordEndpoints.CreateAsync` → `RecordCreationService`): the caller's checks (WhoAmI, column policy, AppendTo on each bound record, pre-write rules, secure-create plan), the owner decision (Secure Record Owners team under a secure parent, the parent's business-unit team otherwise, the caller's business-unit team for an unfiled row), the app-only create, then the post-create steps (I-1 re-stamp, I-16, the sharee mirror, the membership event, "Assigned *" grants where they apply). `sprk_document` is not in `InferMappingSourceTables` and the client names no mapping source, so no field mapping runs.
   - then `POST /api/v1/documents/{id}/file` for that document: the server checks the caller created the row and uploaded the file and that the file sits in the container derived for the row, stamps the pointer, `sprk_hasfile` and `sprk_filepath` app-only, records the caller as modifier, and (task 030) enqueues the app-only RAG indexing job for a first attach.
   - if the attach is refused, the client deletes that row through the host Web API (`deleteRecord('sprk_document', id)`, as the user, not the BFF) before reporting the warning; other chains carry on.
   So up to 3 `sprk_document` creates (and their post-create steps, including the sharee mirror) can run at the same time under one parent, and an attach for one document can overlap the create of another under the same parent.
3. **Document Profile**: once every chain has finished, one `POST /api/documents/{id}/analyze` per created document, overlapped (capped at 3 since the review fixes; each only queues a Service Bus job for an existing document).

The parent record itself is created before all of this and is not touched by these requests except as the bind target. Questions for uac-r2: do concurrent post-create steps under one secure parent (owner decision, sharee mirror) need serialising, and is a cap of 3 acceptable.

## Tests

New `src/services/__tests__/EntityCreationService.concurrentChains.test.ts` (one controllable fetch; tests decide when and in which order each request answers; no timers). Covers exactly the acceptance criteria, plus one test beyond them:
- uploads finishing in reverse come back in input order; all three in flight before any answers
- never more than 3 uploads in flight (7 files) / never more than 3 document chains in flight (6 files)
- a failed middle upload keeps its place in `errors`; a failed middle create keeps its exact warning text and place
- an attach refusal still deletes that file's row while the other chain completes (existing per-file cleanup)
- progress is files finished of total, never decreasing; one `uploading` event per file
- `/analyze` requests go out together and none before the last attach
- Analysis wizard flow: the first file chosen stays `uploadedFiles[0]` and `createdDocumentIds[0]` when it finishes last
- negative: no files → no request, no progress event
- beyond the criteria (justification): same-named files upload in input order, because concurrency would otherwise change which of two same-named files is stored, a behaviour the serial loop guaranteed.

## Verification

Complete installs this time (Spaarke.Auth built, Spaarke.UI.Components, Spaarke.Communication.Components and Spaarke.AI.Widgets installed), so the type checks mean something.

- `Spaarke.UI.Components`: `tsc --noEmit` 0 errors; `npm run build` (tsc) exit 0; eslint on the two changed files clean.
- `Spaarke.UI.Components` jest, scoped to `src/services` (includes the new suite), the Matter, Work Assignment, Project, Event, To Do and EmailComposer folders and `webApiCreateError.test.ts`: 156 suites, 1,827 tests, all pass.
- Perturbation: with the cap set to 1 the new suite goes red (10 of 11 fail; the empty-list test passes by design), then green again at 3.
- `Spaarke.AI.Widgets`: `tsc --noEmit` against the freshly built shared library, 0 errors. Jest `src/widgets/workspace`: 20 of 21 suites passed on the first run; the one failure (`register-workspace-widgets.test.ts`, 3 tests) was `Cannot find module '@fluentui/react-components'` from `Spaarke.Communication.Components`, which had no install. After installing it, that suite and `CreateAnalysisWizardWidget.test.tsx` (which runs the real shared service behind a faked BFF) pass: 2 suites, 85 tests.

## Quality gates

Self-review against the code-review and adr-check checklists in this session; the independent review is pending for the coordinator (one adversarial pass, per root §8.5).
- ADR-012: the change stays inside `@spaarke/ui-components`; no new export, package or barrel entry. ADR-021: no UI. ADR-028: requests still go through the injected `authenticatedFetch`. ADR-038: tests assert behaviour (order, cap, progress, failure slots, cleanup) through the real service and a fetch double at the HTTP boundary.
- Findings, all known-limit (no fix) at the time, both since fixed (see Review fixes): K4 — the `/analyze` requests are not capped (a 20-file Finish sends 20 at once; each only queues a job, and the browser limits connections per host). K4 — a consumer's `onProgress` callback that throws now rejects the whole upload call instead of being recorded as that file's failure; before, a throw on the `complete` event was swallowed into the file's error while the file still counted as uploaded. No consumer passes a callback today.

## Not done here

- Task 033: overlap `discoverNavProps('sprk_document')` with the uploads and overlap the Finish sequences; update any `onProgress` consumer (none today).
- UI tests in the POML (three-file Finish on dev, dark mode): need a deploy of the shared-library consumers, which waits for task 040 and the owner's OK.

## Review fixes (2026-12-08)

The independent review of this task raised the items below; all are fixed here except the known limits listed.

**uac-r2 OK 2026-12-08: post-create steps write only to their own new document; no serialising needed; cap 3 fine.** That answers the two questions in the concurrency summary above.

| Finding | Fix |
|---|---|
| F1 — a large file can time out because it shares bandwidth. Each upload has its own fixed 5-minute timeout (`UploadOperation.put`, `AbortSignal.timeout`); with 3 in flight each can take up to 3× as long, so a file that fitted alone could be aborted. | A file bigger than `LARGE_UPLOAD_BYTES` (10 MiB) uploads with no other upload in flight: it waits for the uploads in flight to finish, and nothing queued behind it starts until it ends (a small FIFO gate, `createUploadGate`, private to the service). Input order of results and same-name sequencing are unchanged. Timeout and `UploadOperation` untouched. |
| Existing defect in a consumer (FR-03's primary-document rule) — `CreateAnalysisWizardWidget` took `uploadResult.uploadedFiles[0]`, `docResult.createdDocumentIds[0]` and `context.uploadedFiles[0].name` as one file. Those lists drop a failed file, so after a failed create the analysis bound file 2's document to file 1's SPE pointer and name (and Compose opened file 1 under file 2's document). | The primary document is the first chosen file (input order) with an entry in `documentIdByClientFileId`; its document id, upload pointer (`id`, `driveId`, matched by `clientFileId`) and name all come from that one file. The Compose open (~:1053-1085) and the document-viewer fallback read only those variables, so they are aligned by the same change; nothing else in the widget reads these lists by position. |
| K4 — a throwing `onProgress` callback rejected one lane and abandoned the other uploads unawaited. | Every progress call goes through `reportProgress` (try/catch, `console.warn`, carry on). |
| K4 — `/analyze` requests were not capped. | They run through `mapInInputOrder` with `ANALYZE_CONCURRENCY = 3`, still only after every chain has finished; a failure is still only logged. |

The `'uploading'` progress event now fires when the upload actually starts (after the gate admits it), not when the lane picks the file; the progress contract (finished of total, never decreasing) is unchanged.

**Why 10 MiB.** A file of size S sharing the link with two others takes up to 3S/B instead of S/B, so sharing can only cause a timeout that would not happen alone when S/B ≤ 300 s < 3S/B. For S ≤ 10 MiB that needs an upstream link slower than 3 × 10 MiB / 300 s ≈ 105 KB/s (about 0.84 Mbit/s), where a single 10 MiB file already takes over 100 s and a Finish takes minutes anyway. Above 10 MiB a file gets the whole link, exactly as before uploads overlapped. 10 MiB is also `FileUploadZone`'s default per-file limit, which every Create wizard and the Analysis wizard use today, so today's wizard files keep the full FR-03 overlap and the alone rule protects any caller that raises the limit. A lower value (e.g. 4 MiB) would protect slower links but would serialise common scanned PDFs and give back much of FR-03's gain; 25 MB would leave 10–25 MB files exposed on links up to 2 Mbit/s.

**Known limits (no fix).**
- K2 — per-user rate limit window: a Finish with 20+ files sends its creates and attaches within about a minute, so it can meet the BFF's per-user rate limit; that normally only queues the requests rather than failing them.
- K1 — same-name grouping compares names with `toLowerCase`, not SharePoint's exact name comparison (Unicode case folding, normalisation). Where they differ, two files might run together and the effect is only which of them keeps the name (the other still gets the server's name-conflict refusal), never a lost or misfiled file.
- K1 — the large-file rule reads `File.size`; a file just under the threshold can still share the link with two others just under it (the 0.84 Mbit/s floor above).

**For the coordinator (F3).** The joined per-file chain (upload → create → attach per file, instead of two phases: all uploads, then all document chains) is handed to task 033, which owns the Finish sequences and the public method shapes. 033's POML is not edited here.

Not changed: `SummarizeAnalysisStep.tsx` (named in the POML) has its own local `createDocumentRecords` and does not use this service.

### Tests added or changed (Spaarke.UI.Components, `EntityCreationService.concurrentChains.test.ts`)
- a large file uploads with no other upload in flight (two 50 MB files among four small ones); the small files still overlap; results in input order
- a progress callback that throws is logged and every upload still finishes
- `/analyze` requests overlapped, at most 3 at once, only after every document exists (replaces "sent together", 5 documents)
- a failed `/analyze` request is logged and does not stop the others

### Test added (Spaarke.AI.Widgets, `CreateAnalysisWizardWidget.test.tsx`)
- uploaded files: when the first file's document fails, the analysis binds the second file's document, and Compose opens with the second file's pointer and name

### Fail-before evidence (the old file copied back temporarily, then restored)
- `EntityCreationService.ts` from 5a8391c808 under the new service suite: 3 failed, 11 passed. The failures are the large-file test, the throwing-callback test and the `/analyze` cap test. The failed-`/analyze` test passes both before and after: it guards the unchanged "failures are only logged" behaviour.
- `CreateAnalysisWizardWidget.tsx` from 5a8391c808 under the new widget test: it fails. Compose opened `sprkDocumentId: doc-second` with `speDriveItemId: item-first.pdf`, `speDriveId: drive-first.pdf` and `fileName`/`displayName: first.pdf`, which is the defect.

### Verification (review fixes)
- `Spaarke.UI.Components`: jest `src/services` + the Matter, Work Assignment, Project, Event and To Do wizard folders: 110 suites, 1,267 tests, all pass (the new suite has 14 tests). `tsc --noEmit` 0 errors; `npm run build` exit 0; eslint and prettier clean on the changed files.
- `Spaarke.AI.Widgets` (built against the fresh shared library; Spaarke.Auth, Spaarke.Communication.Components installed): `tsc --noEmit` 0 errors; jest `src/widgets/workspace`: 21 suites, 292 tests, all pass; prettier clean. The package has no eslint config.

rework: none task 032
