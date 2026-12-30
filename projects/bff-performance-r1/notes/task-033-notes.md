# Task 033 notes - overlap steps in every Create wizard Finish sequence

Spec FR-03 (P9). Builds on task 032 (bounded, order-preserving chains in `EntityCreationService`). Client-side only: no `src/server` change (task 021 is changing the BFF send path in parallel).

Rigor FULL; model opus @ high; steps directional. Escalation trigger "PR #3907 changes the same Finish code": checked, it does not (it is merged and touches no Finish sequence). Trigger "uac-r2 finds a race": pending uac-r2's review of the summary below.

## What changed

| Part | Change |
|---|---|
| `EntityCreationService.uploadAndCreateDocuments` (new public method on the existing class) | ONE chain per file: that file's upload, then its document create, then its attach, at most 3 chains at once. A file's document is created as soon as its own upload finishes. Task 032's rules still hold: a file over 10 MiB uploads with no other upload in flight (chains past their upload carry on); same-named files run their whole chains one after another in the order chosen; results, errors and warnings in input order with the same texts. `navigationProperty` may be a promise (discovered while the uploads run); a rejected one is each file's create failure with the usual warning text. `upload: null` uploads record-less (`/api/obo/me/files`, the Analysis wizard). The `/analyze` requests start after the last chain and are returned unawaited as `documentProfile` (never rejects); every caller awaits it before its Finish ends. |
| `uploadFilesToSpe` / `createDocumentRecords` | Unchanged contracts; now share the private `_runFileChains` and `_createAndAttachDocument` with the new method (no duplicated logic). No production caller left in `src/**`; kept as public API of the shared library. |
| `composeOnlySend.emailAttachesWizardFiles` | New module export (NOT added to the package index): true when the email has a recipient and keeps at least one wizard file, i.e. exactly when `attachWizardFilesToEmail` would attach or warn. Used by the five record wizards. |
| Matter (`matterService.ts`) | Files step, counsel step, summary send and email send started together after the matter create; see sequences. |
| Project (`CreateProjectWizard.tsx`), Event (`CreateEventWizard.tsx`) | Files step and email step run together; `createEventDocumentRecords` replaced by `uploadEventDocuments` (module export, not in any barrel; only a test used the old one). |
| To Do (`todoService.ts`, `TodoWizardDialog.tsx`) | `createTodo` takes the Finish email (4th parameter) and sends it inside the create, alongside the files; its warnings come back in a new `emailWarnings`, which the dialog appends after the create's own (where it used to append them). |
| Work Assignment (`workAssignmentService.ts`, `formTypes.ts`, `WorkAssignmentWizardDialog.tsx`) | Same as To Do: `createWorkAssignment` takes the Finish email (6th parameter), returns `emailWarnings`; `status` still reflects only the create's own warnings, as before. |
| Analysis (`Spaarke.AI.Widgets/.../CreateAnalysisWizardWidget.tsx`) | Uses `uploadAndCreateDocuments(null, …)`; 032's primary-document rule kept (first chosen file that has a document). The analysis create and the later steps run while `/analyze` is in flight; the Finish ends after `documentProfile` on every outcome (`.finally`), so no request outlives a failed Finish. |

`onProgress` contract: adopted unchanged. Matter and Work Assignment forward their `onUploadProgress` to the joined method; no wizard passes one today (as found in 032).

### Component justification (root §11) for `uploadAndCreateDocuments`
1. Existing: `uploadFilesToSpe` + `createDocumentRecords` on the same class.
2. Extension: they cannot be extended to do this, because each returns only after ALL its files are done, so a file's create always waits for the slowest upload; the new method is a sibling on the same class that reuses both methods' internals.
3. Cost of doing nothing: the POML criterion "a file's document is created as soon as its own upload finishes" fails, and every Finish pays the slowest upload before the first document exists.
`emailAttachesWizardFiles`: Existing `isWizardFileIncluded`/`attachWizardFilesToEmail`; extension: neither answers "does this email need the documents first" without building the email; cost of doing nothing: the same three-line predicate copied into five wizards.

### Behaviour kept on purpose
- Warning texts and ORDER are unchanged: each step collects its own warnings; they are pushed in the order the steps used to run (files, then counsel, summary, email), whatever order the steps finish in. Every step settles (`Promise.allSettled`) before any result is read, so no request is left running behind a returned result.
- Matter: the sends still wait for the counsel update when that is chosen (they are filed under the matter; kept conservative). No UI passes counsel or summary today (`CreateMatterWizard.tsx` sets only `sendEmail`), so in production the Matter email starts right after the matter exists.
- Project: files and email still start after the create, the secure provisioning, and the work-assignment and event follow-ons (the email is filed under the project; the secure hold-back logic and the SPE-not-configured branch are unchanged).
- An email that attaches wizard files waits for ALL file chains, not just the chosen files' (identical in the default case where every file is chosen; simpler to reason about).
- Work Assignment: the old catch around the document step ("Uploaded files saved to storage but document records could not be created.") is gone: nav-prop discovery and the joined method never reject, so it was unreachable.
- Not overlapped (out of scope): the Work Assignment dialog's follow-on event (after the create returns), the Project's work-assignment/event follow-ons, and the Analysis email (needs the analysis id).

## Finish sequences, before (HEAD 42afdfef8b, after task 032) and after

"chains" = per file: `PUT …/files/{name}` → `POST /api/v1/child-records/sprk_document` → `POST /api/v1/documents/{id}/file`, ≤3 at once. "analyze" = `POST /api/documents/{id}/analyze` per document, ≤3 at once.

| Wizard | Before | After |
|---|---|---|
| Matter | create matter → all uploads → nav-prop discovery → all document chains → analyze (awaited) → counsel → summary send → email send | create matter → { chains (nav-prop discovered during the uploads) ‖ counsel → { summary send ‖ email send } }; an email WITH wizard files starts after the last attach, overlapping analyze; await analyze → result |
| Project | create → secure provisioning → work assignment / event follow-ons → all uploads → all document chains → analyze → email send | create → secure provisioning → follow-ons → { chains ‖ email send } (attaching email after the last attach, overlapping analyze); await analyze → result |
| Event | create event → all uploads → all document chains → analyze → email send | create event → { chains ‖ email send } (attaching email after the last attach, overlapping analyze); await analyze → result |
| To Do | create → all uploads → nav-prop discovery → all document chains → analyze → (dialog) broadcast → email send | create → { chains (nav-prop discovered during the uploads) ‖ email send } (attaching email after the last attach, overlapping analyze); await analyze → (dialog) broadcast |
| Work Assignment | create → all uploads → nav-prop discovery → all document chains → analyze → (dialog) email send → follow-on event | create → { chains (nav-prop discovered during the uploads) ‖ email send } (attaching email after the last attach, overlapping analyze); await analyze → (dialog) follow-on event |
| Analysis | all record-less uploads → all document chains → analyze (awaited) → analysis create → to-do / session mint / email / Compose open → success | record-less chains → { analysis create → to-do / session mint / email / Compose open ‖ analyze } → await analyze → success |

## Concurrency summary for the uac-r2 review

What is NEW against the server compared with task 032 (which uac-r2 cleared on 2026-12-08: chains ≤3 under one parent, post-create steps write only to their own document). All requests are the signed-in user's, from one browser tab, after the parent record exists.

1. **Per-file chains instead of two phases** (every wizard). A file's `POST /api/v1/child-records/sprk_document` (bind to the wizard's parent; server: caller checks, owner decision, app-only create, post-create steps incl. the sharee mirror) and `POST /api/v1/documents/{id}/file` (pointer stamp, first-attach RAG indexing job, task 030) can now run while OTHER files are still in `PUT /api/obo/records/{entity}/{parentId}/files/{name}` (server: authorize on the parent, derive its container, write the bytes). Still ≤3 chains; same-named files never overlap; a >10 MiB upload is alone among uploads. Analysis: the same with `PUT /api/obo/me/files/{name}` and unbound documents.
2. **An email WITHOUT wizard files** (Matter, Project, Event, To Do, Work Assignment): `POST /api/communications/send` with the parent as its association now runs at the same time as that parent's document chains (uploads, creates, attaches). Server: the send itself (Graph, as the user or the shared mailbox), the `sprk_communication` record filed under the parent, and the post-send job (task 020/021 path), which for a filed send archives the `.eml` as a new `sprk_document` under the same parent. So the archive document's create can now overlap the wizard's own document creates under that parent.
3. **An email WITH wizard files**: starts only after every chain has finished (all documents created and attached), and now runs at the same time as the `/analyze` requests for those same documents (each queues a Document Profile job that later updates that document's profile fields). The send reads the attached documents and their files; it never waits for analyze.
4. **Create Matter**: the "distribute summary" send and the "send email" send (both associated to the same matter) run at the same time (only when both are chosen; no UI offers the summary today).
5. **Analysis wizard**: `POST /api/v1/child-records/sprk_analysis` (bound to the primary document; field mapping from the association parent) and the follow-on steps (a To Do create, the analysis session mint, the email send filed under the analysis) now run while the `/analyze` requests for the just-created documents are in flight.

Questions for uac-r2: (a) is it fine for the post-send `.eml` archive document create to overlap the wizard's own document creates under the same parent (item 2)? (b) is it fine for a send that attaches documents, and the analysis create bound to a document, to overlap the Document Profile jobs queued for those documents (items 3 and 5)?

uac-r2 review: PENDING (the coordinator sends this summary).

## Tests

All behaviour tests run the real services (and, where named, the wizard's own `onFinish`) over a fetch double at the HTTP boundary that can hold chosen requests in flight (`src/__tests__/helpers/heldFetch.ts`, new test helper).

New:
- `services/__tests__/EntityCreationService.concurrentChains.test.ts`, new describe (10 tests): a file's create and attach start while later uploads are in flight; ≤3 chains with results, `documentIdByClientFileId` and progress in their contracts (7 files, newest answered first); a failed upload gets no document and a failed create keeps its text and place; a large file uploads alone while other chains continue; same-name chains in turn; a nav-prop promise holds back creates, not uploads; a rejected nav-prop is each file's warning; the method returns with `/analyze` still in flight, none before the last attach, `documentProfile` settles after them; record-less Analysis flow keeps the first chosen file first when it finishes last; no files, no request.
- Per wizard, a 3-file Finish (`*.finishOverlap.test.*`): Matter (service), Project and Event (wizard `onFinish`), To Do and Work Assignment (service). Each: an email without wizard files starts while all three attaches are held; an email with them starts only after the last attach and while `/analyze` is held; negative: a failed document for an attached file is left out of the email with today's warnings (`Failed to create document record for "b.pdf": create refused`, then `Not attached to the email: b.pdf. The file was not uploaded or filed as a document.`), uploads finishing in reverse order. Matter also: the summary send and the email send are both in flight at once.
- Analysis (`CreateAnalysisWizardWidget.test.tsx`, 2 tests): the first file's document is created while the third file uploads; the analysis is created while `/analyze` is in flight and the success screen waits for it; the primary document is the first chosen file; when the analysis create fails, the error appears only after `/analyze` settles.
- To Do dialog (`TodoWizardDialog.create.test.tsx`, 3 tests): the email is passed to the create and sent once, filed under the to do; a failed send's warning follows the create's own; negative: no recipient or Send Email not chosen sends nothing.
- Work Assignment dialog (`WorkAssignmentWizardDialog.sendEmail.test.tsx`): the composed email goes to the create (not sent by the dialog); `emailWarnings` follow the create's warnings.

Changed to the new method shape (same assertions): `matterService.cascade`, `matterService.emailFiles`, `workAssignmentService.documentBind`, `CreateEventWizard.documentBind`, `CreateEventWizard.noIndexRequest`, `CreateProjectWizard.emailFiles`, `CreateProjectWizard.secureHoldBack`.

Test scope beyond the criteria (one line each): the nav-prop-promise tests pin the new discovery overlap; the "Finish ends after /analyze on failure" test pins the review fix; the dialog tests pin that moving the send into the services loses no send and no warning.

### Fail-before evidence (the eleven changed source files swapped to HEAD, the new tests run, the files restored)
- Matter: "summary and email go out together" fails (sends started: expected 2, received 0); "attaching email … not after /analyze" fails (no send while `/analyze` held). The warnings test passes before and after (it pins unchanged texts and order).
- Project, Event: "email without wizard files starts before the documents exist" fails (expected 1 send in flight, received 0). Their attaching-email and warnings tests passed against HEAD as first written (the old code sent even later); they now also hold `/analyze` (review item 2), which the old code awaited before sending.
- To Do, Work Assignment: all three fail (the old `createTodo`/`createWorkAssignment` take no email: no send, no `emailWarnings`).
- Service suite (run in band): the 10 new tests fail (`uploadAndCreateDocuments is not a function`), the 14 task-032 tests pass.
- Analysis: fails: `Expected "document first.pdf"`, received `["uploaded first.pdf", "uploaded second.pdf"]` (the old code waits for every upload before the first document).

## Verification

Before the review fix round (whole change set):
- `Spaarke.UI.Components`: `tsc --noEmit` 0 errors; `npm run build` exit 0; eslint on the changed files 0 errors (warnings only in untouched test files); jest scoped to the Matter, Project, Event, To Do, Work Assignment, EmailComposer and CreateRecordWizard folders and `src/services`: 170 suites, 1,837 tests, all pass.
- `Spaarke.AI.Widgets` (against the freshly built shared library): `tsc --noEmit` 0 errors; jest `src/widgets/workspace`: 21 suites, 293 tests, all pass; prettier clean. The package has no eslint config (eslint 9 finds none), as in task 032.

After the fix round (fix diff: the widget `.finally`, test files, two doc comments):
- `Spaarke.UI.Components`: prettier clean on the changed files; `tsc --noEmit` 0 errors; build exit 0; eslint 0 errors; jest `finishOverlap`, `TodoWizardDialog`, `EntityCreationService.concurrentChains`: 9 suites, 48 tests, all pass.
- `Spaarke.AI.Widgets`: `tsc --noEmit` 0 errors; prettier clean; jest `src/widgets/workspace`: 21 suites, 294 tests, all pass.

## Quality gates

- Independent adversarial review (opus, one pass): no defect on a real path. Findings and dispositions:
  - Analysis wizard left `/analyze` running after a failed Finish (K4 as reported) → fixed (`.finally(() => documentProfile)`), test added.
  - Test gap: "never waits for /analyze" proven only for Matter → fixed: Project, Event, To Do, Work Assignment tests hold `/analyze` too.
  - Test gap: nothing tested the To Do dialog hands the email to the service → fixed: 3 dialog tests.
  - Matter multi-failure warning order untested (counsel/summary unreachable from the UI) → K3, order fixed by construction.
  - Matter sends wait for counsel → documented above (deliberate; unreachable in production).
  - Stale doc comments (`EntityCreationService.ts` example, `todoService.ts`) → fixed. The two older public methods are kept, not deprecated (shared-library API).
  - To Do email now leaves before the `sprk_todo:created` broadcast → no visible effect (K4).
  - The widget test's first file finishes first → the service-level Analysis-flow test covers "finishes last".
- adr-check (self): ADR-012 no new package export or barrel entry (two module exports used only inside the package and its tests); ADR-028 every request through the injected `authenticatedFetch`; ADR-038 behaviour tests at the HTTP boundary; ADR-002/write path unchanged (no client mapping, server still owns creates); no `src/server` change.

## Known limits
- K3 — a Matter Finish with several failing follow-on steps has no multi-failure order test (order fixed by construction; counsel and summary not reachable from the UI).
- K1 — the attaching email waits for all file chains, not only the chosen files'.
- UI tests on dev (three-file Finish, dark mode) need a deploy of the shared-library consumers: waits for task 040 and the owner's OK.

rework: none task 033 (one review fix round, inside the task)

## uac-r2 review (2026-12-09)

**OK — nothing needs to stay in order for access.** (a) The queued `.eml` archive create overlapping the wizard's own
document creates under the same parent is fine: each create runs its own server-side decision on its own row (owner, Access
Permission, container, sharee mirror) and none reads or writes a sibling's. (b) A send attaching documents, or an analysis
bound to a document, overlapping the Document Profile jobs is fine: the profile writer cannot change a document's access, so
the send and the analysis read the same access either way. Still relied on: Project keeps its secure-setup hold-back; for the
other wizards an upload, create or post-send archive aimed at a secure parent whose container is not ready is refused
server-side ("provision first"), so the worst case is a refused file with a warning. The secure-source copy rule for
attachments is server-side in the send and unaffected (an email with wizard files still starts after the last attach).
