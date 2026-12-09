# Task 012 notes: one writer for records-index documents (FR-03, #3655)

## What changed

- `RecordSyncJob` now exposes the one write path as static members: `MapToSearchDocument` (already public), `WriteBatchAsync` (MergeOrUpload of one batch, rejected documents logged by key and status, returns the accepted count), `WriteBatchWithRetryAsync` (the same plus the 429 backoff) and `RetryOnThrottleAsync` (the one retry loop). The job's instance members (`DoUploadBatchAsync`, `UploadBatchWithRetryAsync`, `GetRetryDelay`, the sweep's retry) delegate to them, so the scheduled job behaves as before and its test seams are unchanged.
- `DataverseIndexSyncService` no longer maps or uploads on its own: `TransformToDocument`, `UploadDocumentsAsync`, its private `EntityConfig` and `SupportedEntities` are gone. Bulk, incremental and single-record sync read Dataverse with the job's `RecordSyncJob.Entities` catalogue, map with `MapToSearchDocument` and upload through `WriteBatchWithRetryAsync`. `RemoveRecordAsync` and `GetStatusAsync` are unchanged (status keeps its `tenantId eq` filter, so `I2_AiSearchTenantIdFilterTests` is unaffected).
- `SearchIndexDocument` stays as the read model of `RecordSearchService` and `RecordMatchService`. `ContentVector` is removed: no reader uses it (no source reference outside the class) and the index declares `contentVector` as `retrievable: false`, so a read never returns it.
- No DI change: `AnalysisServicesModule.cs` and `JobProcessingModule.cs` are untouched (so no overlap with PR #1507), and there is no new interface (ADR-010). The admin service keeps building its own `SearchClient` from `DocumentIntelligence:*`, so its endpoint, index name and key are unchanged.
- A second, `internal` constructor on `DataverseIndexSyncService` takes the search clients (test seam, same pattern as `RecordSyncJob.BuildSearchClient`). The public constructor chains to it.

## Deviations and decisions

1. **The admin re-sync now reads the job's record-type catalogue.** Before, the admin list had three types with its own column names. Two of them disagree with the job's list: matter description `sprk_description` (job: `sprk_matterdescription`, the column other BFF code reads, e.g. `OfficeSearchService` and `DailyBriefingCollector`) and invoice name `sprk_invoicename` (job: `sprk_name`, per the FinanceSummaryService note in the job). Mapping with the job's mapper while reading the admin's columns would not have produced "the same field names for the same record", so the catalogue is shared. Consequence: the default record types of `/sync` and `/sync-incremental` are now all five of the job's types (matter, project, invoice, contact, account), where they were three; `RecordsByType` in the response can carry `contact` and `account`. The response shape is unchanged. The two OpenAPI strings in `RecordMatchingAdminEndpoints.cs` (description of `/sync`, the "valid values" comment) were updated to say so; authorization and routes are untouched (ADR-008).
2. **Found and fixed on the admin path (F1, in scope):** `_httpClient.BaseAddress = new Uri(".../api/data/v9.2")` had no trailing slash, so every relative read (`sprk_matters?...`) resolved to `/api/data/sprk_matters`, dropping `v9.2`. Whether Dataverse accepts the unversioned root was not checked (no live calls in this task); the fix is a trailing slash and the regression test pins the request path. If dev admin re-sync worked before, it still does.
3. **Admin upload semantics kept:** a batch that cannot be written is logged and counted in `RecordsFailed`, and the next batch is still tried (the old loop did the same). The batch size is now the job's 50 (was 1000) and a 429 is retried with the job's backoff (the admin path had no retry before).
4. **Per-document rejections** are now logged for every rejected document (the admin loop logged the first five). Keys, status and the index's message only (ADR-015).
5. `escalation` triggers: neither fired. No reader uses `contentVector`; the index JSON schema and `RecordSearchDocument` agree on every field (15 fields; `contentVector` is the only one no writer fills, as before).

## Tests

- `tests/integration/regression/Issue3655_RecordsIndexOneWriterTests.cs` (new): for each of the five record types, one record through the job and through the admin bulk, incremental and single-record sync (real services, in-memory Dataverse, real SDK client over an in-memory index wire) serializes to the same document and the same property names, including `privilege_group_ids`, `tenantId` and `matterTypeId`; the written names equal the index schema's fields minus `contentVector`; a record with empty name, description and reference maps identically without exception on every path; the admin reads the job's columns from `/api/data/v9.2/`; an unsupported type is reported and writes nothing.
- `RecordSyncJobTests.cs` (extended): mapper writes tenant, lower-cased matter type and an empty `privilege_group_ids`; mapper of an empty record does not throw; `WriteBatchAsync` counts only accepted documents.
- Beyond the stated contract (one-line justification, per the acceptance criterion): the schema-subset assertion is there because the POML's own pattern says documents follow the index JSON schema exactly, and the `/api/data/v9.2/` assertion pins the fix in deviation 2.

## Not done here

- Live check ("record search matches a re-synced row in dev") belongs to task 016 (needs a deploy).
- Organizations and people stay empty (task 042; the TODO in `MapToSearchDocument`).
- Publish size: no package or reference changed and net code went down, so the delta is expected to be a few KB. The binding fresh-master two-worktree publish was not run here (other agents build in this worktree; deep paths make the numbers incomparable): run it at PR time from short-path worktrees.

rework: none task 012
