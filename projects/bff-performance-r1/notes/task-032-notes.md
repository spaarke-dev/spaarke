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
3. **Document Profile**: once every chain has finished, one `POST /api/documents/{id}/analyze` per created document, all at once (not capped; each only queues a Service Bus job for an existing document).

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
- Findings, all known-limit (no fix): K4 — the `/analyze` requests are not capped (a 20-file Finish sends 20 at once; each only queues a job, and the browser limits connections per host). K4 — a consumer's `onProgress` callback that throws now rejects the whole upload call instead of being recorded as that file's failure; before, a throw on the `complete` event was swallowed into the file's error while the file still counted as uploaded. No consumer passes a callback today.

## Not done here

- Task 033: overlap `discoverNavProps('sprk_document')` with the uploads and overlap the Finish sequences; update any `onProgress` consumer (none today).
- UI tests in the POML (three-file Finish on dev, dark mode): need a deploy of the shared-library consumers, which waits for task 040 and the owner's OK.

rework: none task 032
