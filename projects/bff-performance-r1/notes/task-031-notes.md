# Task 031 notes - wizards stop calling index-file

Spec FR-02 (amended 2026-12-08, `decisions.md#upload-wizard`). Depends on task 030 (the attach route queues the indexing job).

## What changed

| Surface | Change |
|---|---|
| `services/EntityCreationService.ts` | `indexUploadedFiles` removed (no remaining caller). The stale OBO comment went with it; the two other comments that pointed at it were corrected. |
| `CreateMatterWizard/matterService.ts` | indexing step and its warning removed; constructor `tenantId` argument kept (renamed `_tenantId`, unread) so hosts compile. |
| `CreateWorkAssignmentWizard/workAssignmentService.ts` | same as matter. |
| `CreateProjectWizard/CreateProjectWizard.tsx`, `CreateEventWizard/CreateEventWizard.tsx` | indexing step and warning removed; the `tenantId` prop stays in the props interface (documented as no longer read) and is no longer destructured. |
| `DocumentUploadWizard/services/uploadOrchestrator.ts` | `kickOffBackgroundTasks` and `triggerRagIndexing` removed (they only sent the index request); the pipeline still emits `complete` per created file. `tenantId` removed from `UploadOrchestratorConfig`; `DocumentUploadWizardDialog.tsx` no longer resolves it. |

No exported type lost a field a consumer reads: the wizards' `tenantId` props and the `MatterService` / `WorkAssignmentService` constructor argument stay.

## Consumers checked

- Callers of `indexUploadedFiles` (whole `src`): the four Create wizards only (Matter, Work Assignment, Project, Event). None read the returned list except to append to `warnings`, so the escalation trigger did not fire.
- `index-file` callers: only `DocumentUploadWizard/services/findSimilarIndexing.ts` (kept, see below) and the "Send to Index" command (`useDocumentActions.ts` / `sprk_DocumentOperations.js`, which post the route themselves, unchanged). `services/sdap/operations/IndexFileOperation.ts` + `SdapApiClient.indexFile` were first recorded here as the "Send to Index path"; that was wrong (they had no production caller), and the review round deleted them (see "Review").
- `Spaarke.AI.Widgets` (`CreateAnalysisWizardWidget.tsx`, `SummarizeAnalysisStep.tsx`): upload through `uploadFilesToSpe` / attach and never called the index endpoint, so nothing to remove; they now get the queued index from the attach route for free.
- Other code pages / PCF / add-ins: no source caller of `indexUploadedFiles` or `rag/index-file`. Built `bundle.js` files under `src/**/Solution` and `src/dataverse` are build output and not edited.
- Consumers of the Finish result `warnings`: the wizards' success screens only render the list; dropping the indexing entries needs no code change there.

## Left unchanged on purpose (open question for the coordinator)

`DocumentUploadWizard` "Find Similar" next step (`NextStepsStep.tsx` -> `findSimilarIndexing.ts`) still posts `index-file` once per document when the user explicitly opens Find Similar. It is a user-triggered "make sure it is indexed before the viewer opens" action, the same family as Send to Index, and it shows its own failure message. The owner decision names only the upload's inline call. After this change a first-time upload is indexed by the queued job and again by this explicit request; the route already handles a re-index. Dropping or keeping it is the owner's call. Only its source comment was updated.

## Deploy order

This client change must reach dev only after the BFF build that contains task 030 is live there; otherwise newly created documents are not indexed at all (the wizards no longer index, and the attach route would not yet queue it). Task 040 orders it. The shared library changes ship in every consumer (Create wizards' code pages and widgets, Document Upload wizard), each through its deploy skill with the owner's OK.

## Verification

- Shared library jest (EntityCreationService, the four Create wizard folders, `services/sdap`): 61 suites, 517 tests, all pass. Includes the new `CreateEventWizard.noIndexRequest.test.tsx` and the changed Matter, Work Assignment and Project tests (each asserts no `index-file` request / no indexing warning; the Project and Event doubles keep an `indexUploadedFiles` sentinel that must stay uncalled).
- `DocumentUploadWizard` jest (`src/services`): 3 suites, 32 tests, all pass (`uploadOrchestrator.test.ts` now pins no `index-file` request and no per-file warning; `findSimilarIndexing.test.ts` unchanged and green).
- `tsc --noEmit`: both packages report only errors that exist without this change (missing `@spaarke/auth` build output, `JSX` / `ComponentFramework` / `DOMPurify` namespaces from the sparse install); none is in a file this task touched.
- Self-review (code-review / adr-check checklist, run in the task session; no independent reviewer): ADR-012 (changes stay in `@spaarke/ui-components` and its named consumer), ADR-021 (no UI change), ADR-038 (tests assert the removed call and warning per wizard; the Event test is new because no Finish test existed for it). Independent review is pending for the coordinator.

## Class sweep

`indexUploadedFiles|rag/index-file` across `src`: remaining matches are the kept Find Similar / Send to Index paths, a comment in `AssociateToStep.tsx`, build-output bundles, and tests that pin the absence.

## Review

Fix round after the independent review:

- **F2 dead code, deleted.** `SdapApiClient.indexFile`, `operations/IndexFileOperation.ts` and the `IndexFileRequest` / `IndexFileResult` types and exports (`services/index.ts`, `services/sdap/index.ts`, `services/sdap/types/index.ts`) had no production caller once the wizards stopped calling `POST /api/ai/rag/index-file`; only their own unit test used them. `git grep` over `src` (code pages, `Spaarke.AI.Widgets`, office add-ins, PCF; built `bundle.js` output excluded) found no importer. The `SdapApiClient.test.ts` indexFile case became a test that the method is gone. `ParentEntityContext` is still exported but now only a comment mentions it; left for the owner of that barrel (not part of this fix).
- **Stale comments.** `findSimilarIndexing.ts` and `ragIndexFileBody.ts` no longer claim the explicit parent cannot be overwritten: the queued index derives its parent from the document row; Find Similar's request names the parent explicitly.
- **POML.** The constraint and the negative criterion now state the owner decision (`decisions.md#upload-wizard`, FR-02 amended): the Document Upload wizard also stops calling index-file.

Known limits (not defects today):

- (a) Documents filed under a contact or an account are now indexed with no parent, because the row names no core record. No user-visible effect today: search does not authorize those parents. It becomes a defect only if that changes.
- (b) The attach can succeed on the server while the reply is lost; the client then deletes the row, and the queued job may raise a bell about a missing document. Task 030's fix round handles the missing-row bell.
- (c) Deploy order: ship the client only after the BFF build with task 030 is live (see "Deploy order"); task 040 orders it.

rework: none task 031
