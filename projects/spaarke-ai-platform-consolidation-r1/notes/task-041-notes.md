# Task 041 notes: party names on the files index (FR-19, D6)

## What changed

- `infrastructure/ai-search/spaarke-files-index.json`: two new `Collection(Edm.String)` fields, `organizations` and `people` (names match `spaarke-records-index`). Flags: retrievable, filterable, searchable (`standard.lucene`), facetable, not sortable (Azure forbids sortable on collections; the `// override-sortable` comment says so, as the records index does). No existing field changed, so the index is additive.
- `Models/Ai/KnowledgeDocument.cs`: `Organizations` and `People` (`IList<string>?`, JSON `organizations` / `people`, omitted when null). Only `FileIndexingService` sets them, so the discovery, session-files and references writes, and `POST /api/ai/rag/index`, are byte-for-byte unchanged.
- `Services/Ai/ProfilePartyNames.cs` (new, internal static): splits the stored column text into names. Reads a delimited list (comma, semicolon, line break) or a JSON array of strings; trims, drops blanks, drops repeats ignoring case (first spelling kept). Never throws, never logs.
- `Services/Ai/FileIndexingService.cs`: new optional trailing constructor argument `IGenericEntityService? dataverse = null`; `ReadPartyNamesAsync` retrieves `sprk_extractorganization` and `sprk_extractpeople` from the `sprk_document` row once per document and stamps a separate list on every chunk.
  - Row read, columns null or blank: empty lists, written (merge-or-upload would otherwise keep names a previous profile left).
  - No document id, document id not a GUID, no reader, row missing, or the read throws: both fields null (omitted, previous names stay). A failed read logs one warning with the document id and the exception type; it never fails indexing.
- `docs/architecture/AI-SEARCH-INDEX-CATALOG.md`: files-index row (scope and invariants) and a new subsection "Party names on the files index".
- `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/FileIndexingServiceTests.cs`: new region (see Checks).

## Deviations and decisions

1. **FileIndexingService did not read the document row.** The POML (ADR-013 constraint) says "the document row it already reads". It reads none: the pointer check (`RecordContainerResolver`) answers a bool, and `DocumentMatterTypeResolver` reads `sprk_document` only for `sprk_email`. So this adds one two-column retrieve of the row per indexed document, through `IGenericEntityService` (already registered; the resolver uses it). No new service, no new CRUD-to-AI dependency beyond the type FileIndexingService's sibling resolver already uses. If the owner wants zero extra reads, the alternative is to pass the names in on `FileIndexRequest` from the callers (a wider change across the producers).
2. **Optional constructor argument, not required.** Four other test files construct `FileIndexingService` (`Issue3223_ReindexReplacesParentEntityTests`, `Issue3304_ReindexLeavesNoOldChunksTests`, `VersionSaveAiRefreshSeamTests`, `FileIndexingServiceMatterTypeTests`) and are outside this task's files and shared with parallel agents. DI supplies the argument in production (`IGenericEntityService` is registered and the container fills optional parameters it can resolve); a caller built without one indexes as before. No DI line was added.
3. **Stored format.** The Document Profiler Action is told to write a comma-separated list and the mapper stores a string as given, so this is a parseable list (escalation trigger 2 does not fire). Two real variants are also read: a JSON array (the mapper stores an array the model returned as raw JSON text) and the legacy node path's `", "` join. A name that itself contains a comma (`Acme, Inc.`) is split at it; the profile cannot distinguish it, and no parser guessing was added. Standalone fragments such as `Inc.` can therefore appear as entries (and as facet values).
4. **Parity test.** `SearchIndexCatalogSeedParityTests` pins the Semantic Search picker seed rows against `CanonicalIndexCatalog` and `Entity.xml`; it does not read the files-index JSON, so this change cannot affect it. It is run as the POML requires.

## Escalation trigger 1 (timing of profile versus first index write): OPEN, owner decision needed

The trigger: if the profile usually completes after the first index write, new documents are indexed with empty party fields and need a re-index trigger that does not exist yet; STOP and escalate rather than add a job. No job was added. Evidence from the code (no run telemetry is available from the repo):

| Path | Order | Re-index after the profile? |
|---|---|---|
| Interactive upload wizard (`uploadOrchestrator.ts` `kickOffBackgroundTasks`) | RAG index is fired right after the upload; the profile runs later in wizard Step 2 (`AnalysisEndpoints.ExecuteDocumentProfilePipelineAsync`) | **Yes.** Step 6 `TryEnqueueDocumentProfileIndexingAsync` re-indexes synchronously after the profile row is written (`PostUploadIndexingEnqueuer.EnqueueIfApplicableAsync`, no idempotency skip on that sync path). Party names are covered. |
| Compose / `DocumentProfileAi` (OBO) | profile then index through the same enqueuer in the caller | Covered when the caller indexes after the profile (not verified per caller). |
| App-only paths: external upload and Console door (`PostUploadFollowUp.QueueIndexingAndProfileAsync`), email and communication (`IncomingCommunicationProcessor`, `CommunicationEnrichmentService`), Office add-in (`OfficeProfileQueue`, `UploadFinalizationWorker`) | Index job and profile job are queued side by side, in parallel ("the two run side by side") | **No.** `AppOnlyDocumentAnalysisJobHandler` / `AppOnlyAnalysisService.ProfileViaLinearActionAsync` write the profile and stop; nothing re-indexes afterwards. Whichever finishes first decides: if the index job reads the row before the profile lands, those chunks have empty party lists until the next full re-index. |

Neither ordering is guaranteed on the app-only paths and the repo holds no timing data for them. Both jobs download and extract text; the index job then embeds chunks and the profile job makes one LLM call, so the profile is plausibly the later one often. Needed from the owner / a telemetry query: for app-only uploads, compare `RagIndexingJobHandler` job duration (`RecordRagIndexingJobSuccess`) with `AppOnlyDocumentAnalysisJobHandler` duration (`RecordAnalysisJobSuccess`) on dev. If the profile usually finishes last, the options are (a) the profile job enqueues the same app-only index request the wizard path sends after it writes the row (a one-call change in `AppOnlyAnalysisService`/the handler, reusing `IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync`; its idempotency key `rag-index-{drive}-{item}` is marked for 7 days, so a version discriminator would be needed, as task 029 did), or (b) a `MatterTypeIndexSyncJob`-style sweep. Neither was built.

This task's own scope (fields + writer) is complete and harmless without that decision: every path that does index after the profile gets the names.

## Deploy ordering (owed to uac-r2 / task 044)

The writer sends `organizations` and `people` (an empty list when the profile found none) on every document that has a row. Azure Search rejects a document that names a field the live index lacks. **Deploy the index schema to dev before the BFF build that carries this change**, or every files-index write for a document with a row fails with 400. Index deploy is repo-only here; nothing was deployed, no sign-in, no keys. Existing chunks have no names until re-indexed.

## Placement Justification and publish size (for the PR)

- Placement: no new project, service or DI registration. One internal static helper and one reader method inside the existing `FileIndexingService` (Services/Ai); two properties on the existing `KnowledgeDocument`; two fields in the existing schema. Existing: `FileIndexingService` + `spaarke-files-index` (reuse-scan row 7, verdict extend). Extension: yes, additive. Cost of doing nothing: precedent search cannot filter by counterparty.
- Publish size: the change adds about 100 lines of source and no package, so the delta is a few KB of IL. Not measured with a publish (the 60 MB budget is not at risk); the PR should state "delta under 0.1 MB, not measured by publish".
- `/conflict-check` before the PR: not run here (the main session owns PR creation). `FileIndexingService.cs` is on the declared hot path; this change touches the constructor tail, the chunk build and adds one method.

## Checks

- New tests in `FileIndexingServiceTests` (24 cases: 10 facts, a 4-row theory, a 10-row theory):
  - Every chunk carries both lists, one two-column read per document, empty lists reach the JSON, each chunk its own list.
  - Null, blank, delimiter-only and `[]` columns give empty lists and indexing succeeds.
  - Only one column filled; no row, no document id, a non-GUID id, built without a reader: fields null and omitted from the JSON.
  - Read throws (exception text holds the names): indexing succeeds and the one warning carries the document id and exception type only.
  - Negative: a capturing logger over a successful run and over the failed read holds no name (acceptance criterion 4).
  - `ProfilePartyNames.Parse`: comma, semicolon, line breaks, trimming, case-insensitive repeats, JSON array (non-strings skipped), `[]`, a JSON object read as text, malformed JSON read as a list without throwing.
- `Sprk.Bff.Api.Tests` (filtered to `FileIndexingService`, `ProfilePartyNames`, `DocumentProfileOutputMapper`, `PostUploadIndexingEnqueuer`, `Issue3223`, `Issue3304`; intermediate `--artifacts-path`): 147 passed, 0 failed, 0 skipped. The first attempt failed to compile with CS2001 because another agent deleted `AttachmentClassificationJobHandler.cs` (task 032) mid-build; the rerun was clean.
- `tests/Spaarke.ArchTests`, final run in-repo (Debug, no `--artifacts-path`): 3125 passed, 0 failed, 0 skipped (21 min under load). That includes `SearchIndexCatalogSeedParityTests` (acceptance criterion 3: the JSON declares both fields filterable; the parity test does not read the JSON, see deviation 4).
- The control-plane schema-embedding test (`SearchIndexClientProvisionerTests.LoadAndStripSchema_...`) was built (ArchTests references that project) but not run; the new JSON entries use the same keys and `// override-sortable` comment style as the neighbouring fields, and comment keys are stripped before PUT.
- Not run: live search, dev filter check (task 044), a publish-size measurement.

## Owner decision 2026-12-08 (escalation trigger 1)
The owner chose to have task 043's catch-up sweep re-index documents whose profile completed after their last index (the app-only upload paths). No new job is added in 041. The rule is written into 043's acceptance criteria. 041 is complete.
