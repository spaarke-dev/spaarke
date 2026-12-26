# sprk_document — Search-Index Lifecycle Fields

> **Project**: spaarke-platform-foundations-r3 (Part 3 / Workstream H3 — FR-3H3.2)
> **Task**: R3-061 (schema migration) → R3-062 (mapping-layer dual-write) → R3-063/064 (consumer migration; verify-empty per inventory) → future R4 task (drop legacy bool)
> **Created**: 2026-06-21
> **Status**: Phase 1 deployed to spaarkedev1 (new datetime fields added; legacy bool preserved for dual-write transition)
> **Schema script**: [`scripts/Migrate-SprkSearchIndexedSchema.ps1`](../../scripts/Migrate-SprkSearchIndexedSchema.ps1) (idempotent)

> **Note on scope**: This document covers ONLY the search-index lifecycle attributes on `sprk_document`. The full `sprk_document` column catalog lives in [`sprk_financial-related-entities.md`](sprk_financial-related-entities.md) (rows tagged "Document / sprk_document"). The new fields are also reflected there for catalog completeness; this doc is the authoritative migration narrative.

---

## Why this migration

The legacy `sprk_searchindexed` (Boolean / Yes-No) column was authored to track whether a document had been indexed by the Azure AI Search side of the RAG pipeline. In practice it became misleading:

1. **Naming asymmetry vs. semantics** — "searchindexed = true" is read by humans as "indexing has happened," but the writer call-sites (`RagIndexingJobHandler`, `RagEndpoints.IndexFile`, `RagEndpoints.SendToIndex`) only set it **after** the AI Search write completes. There is no field representing "the indexing job is en-route" — so an operator looking at the Dataverse row cannot distinguish "never indexed" from "queued, still running" without inspecting Service Bus.
2. **No completion timestamp** — `sprk_searchindexedon` exists but is not consistently written; the boolean carries the only state signal at most call-sites.
3. **Documented known-pitfall** — Surfaced as a "Known Pitfall" in [`docs/architecture/playbook-architecture.md`](../architecture/playbook-architecture.md) (lines 256, 394: "`sprk_searchindexed = true` means enqueued, not completed").

R3 FR-3H3.2 replaces the single bool with **two explicit DateTime columns** representing the two distinct lifecycle moments:

| Moment | New column | Set by |
|---|---|---|
| **Enqueued** — Service Bus message published, handler has not yet acknowledged | `sprk_searchindexqueuedon` | Producer side (e.g., `RagEndpoints.SendToIndex` immediately before `JobSubmissionService.SubmitAsync`). Task 062 instruments this site. |
| **Completed** — AI Search confirmed successful write of the document body+chunks | `sprk_searchindexcompletedon` | Consumer side (`RagIndexingJobHandler.HandleAsync` after AI Search returns success; `RagEndpoints.IndexFile` for OBO single-doc path). Task 062 instruments these sites. |

If only `sprk_searchindexqueuedon` is set, the document is in-flight. If both are set with `completedon >= queuedon`, the document is indexed. If neither is set, the document has never been submitted.

---

## Search-index lifecycle fields (`sprk_document`)

| # | Column | Type | Required | Format / DateTimeBehavior | Status | Purpose |
|---|---|---|---|---|---|---|
| 1 | `sprk_searchindexqueuedon` | DateTime | Optional | DateAndTime / UserLocal | **NEW** (deployed 2026-06-21 by R3-061) | Set when an indexing job is **enqueued** for this document. Pairs with `sprk_searchindexcompletedon` to give true "enqueued vs done" visibility. |
| 2 | `sprk_searchindexcompletedon` | DateTime | Optional | DateAndTime / UserLocal | **NEW** (deployed 2026-06-21 by R3-061) | Set when the AI Search indexer **confirms successful indexing**. Pairs with `sprk_searchindexqueuedon`. |
| 3 | `sprk_searchindexed` | Boolean (Yes/No) | Optional | — | **LEGACY — preserved for dual-write transition** (DO NOT remove in R3) | Original "is indexed" bool. Will be dual-written by the mapping layer (task 062) for the duration of R3 + one sprint after; removed in a future R4 task once consumer migration is confirmed in prod (per spec assumption, line 366). |
| 4 | `sprk_searchindexedon` | DateTime | Optional | DateAndTime / UserLocal | **LEGACY sibling — preserved** | Original "last indexed on" timestamp. Inconsistently written at call-sites today. Not part of the rename, but listed here for catalog completeness. Functionally superseded by `sprk_searchindexcompletedon` once consumer migration is done. |

---

## Dual-write transition contract

For the duration of R3 + one sprint after merge:

1. **Writers** (task 062, in the `Spaarke.Dataverse` mapping layer per inventory §6.2 recommendation) MUST update **both** the legacy `sprk_searchindexed` bool AND the appropriate new datetime column on every successful index operation:
   - On enqueue → set `sprk_searchindexqueuedon = UtcNow`.
   - On completion → set `sprk_searchindexcompletedon = UtcNow` AND `sprk_searchindexed = true` AND (if maintained) `sprk_searchindexedon = UtcNow`.
2. **Readers** (none in-repo per inventory §3 — verify-empty tasks 063/064; future maker-side audit for Power Automate flows / form columns / view filters) MAY continue reading the legacy bool during the window; they should migrate to the explicit datetime predicate (`sprk_searchindexcompletedon NEQ null`) when convenient.
3. **Drop step** (post-R3, separate task) — Once the consumer migration is confirmed and one sprint has elapsed with no regressions, a follow-up task will:
   - Remove the legacy `sprk_searchindexed` bool from the schema.
   - Remove the dual-write branch from the mapping layer.
   - Update the data-model docs.
   - Update [`docs/architecture/playbook-architecture.md`](../architecture/playbook-architecture.md) to remove the "Known Pitfall" entry (the migration eliminates the pitfall).

---

## Stamps under a retired index (GitHub #3492)

Every indexing path stamps `sprk_searchindexname` with the one index it writes and search reads, `AiSearch:KnowledgeIndexName` (`ISearchIndexNameResolver`). A stamp naming any other index is stale: the document is in an index search no longer reads. Changing `KnowledgeIndexName`, or replacing an index, makes every older stamp stale.

The scheduled job `stale-index-name-reindex` (`Services/Ai/Jobs/StaleIndexNameReindexJob.cs`, daily, on by default, kill switch `StaleIndexNameReindex:Enabled`) repairs them. It finds active documents with `sprk_searchindexed = true` and an index name other than the current one, or none. For each one it:

1. reads the stamp again, and leaves the document alone if it was indexed again in the meantime;
2. removes the document's chunks from the stamped index, while the stamp still points there (an index the allow-list no longer admits, or that no longer exists, is skipped; any other failure is logged with the index, document and item, and the repair goes on);
3. sets `sprk_searchindexed = false` and clears `sprk_searchindexname` and `sprk_searchindexcompletedon`;
4. queues a re-index through the app-only indexing queue. The indexing job stamps the document indexed again when it succeeds.

A document that is not queued for a reason of its own (no file, a type with no text, too large), or whose job fails, stays not indexed and can be sent to the index by hand. The job does not pick it up again. If the queue refuses a job, that document's stamp is put back and the run fails, so the retry finds it again. While `Indexing:PostUploadEnqueueEnabled` is false the job skips the whole run. At most `StaleIndexNameReindex:MaxDocumentsPerRun` documents (default 200, clamped to 1–5000) are handled per run, oldest first.

This is the only server path that writes `sprk_searchindexed = false`.

---

## Documents never indexed (GitHub #3657)

Two paths now repair a document whose index attempt failed, so it no longer waits for someone to press Send to Index (a third, below, re-indexes a document once its profile has written the party names):

1. **Retry at upload.** When `PostUploadIndexingEnqueuer.EnqueueIfApplicableAsync` indexes inline and the attempt fails or throws, and the request names a document, it queues one app-only `RagIndexing` job for the file (idempotency key `rag-index-{drive}-{item}-version-retry-{correlationId}`) and sets `sprk_searchindexqueuedon`. The caller's result and the upload are unchanged. A request with no document id is not retried (a queued job cannot read the file as the user).
2. **Catch-up.** The scheduled job `unindexed-document-catch-up` (`Services/Ai/Jobs/UnindexedDocumentCatchUpJob.cs`, hourly, **off by default**, switch `UnindexedDocumentCatchUp:Enabled`) finds active documents with a file (`sprk_graphdriveid` and `sprk_graphitemid`) and no `sprk_searchindexcompletedon`, created more than `GraceMinutes` ago (default 60), whose `sprk_searchindexqueuedon` is empty or older than `RetryAfterHours` (default 24). It queues each through the same app-only seam (key `rag-index-{drive}-{item}-version-catchup`, so a second run sends the same key), then sets `sprk_searchindexqueuedon`. It never writes the completion fields. It queues at most `MaxDocumentsPerRun` (default 50, clamped to 1–1000) per run, reads in pages of 200 and at most 5000 rows, oldest first, and skips the run while `Indexing:PostUploadEnqueueEnabled` is false.

Files the indexing seam skips by rule (empty, too large, a type with no text) are counted, not queued and not stamped, so they match every run; the run reports `scanLimitReached` if they ever fill the 5000-row read. Documents of an unreleased import batch and documents whose content was not migrated are left out by the job's query, so they use none of that read.

### A finished profile re-indexes its document (GitHub #3657, owner decision 2026-12-09)

The document profile writes the party names (`sprk_extractorganization`, `sprk_extractpeople`) that the files index stamps on every chunk (`organizations`, `people`). On the app-only upload paths (external, Console, email, Office) the upload queues its first index before the profile exists, so those chunks would keep empty party lists. So when the `AppOnlyDocumentAnalysis` job's profile **completes** (`sprk_filesummarystatus` written as Completed, the service returned success), `AppOnlyDocumentAnalysisJobHandler` queues ONE more app-only `RagIndexing` job for that document through the same seam (`IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync`). That job reads the names from the row when it runs.

- **Key**: `rag-index-{drive}-{item}-version-profile-{profileJobId}`. It differs from the upload's own key (`rag-index-{drive}-{item}`), which the index handler marks processed for 7 days and would otherwise turn the re-index into a no-op; a redelivery of the same profile job repeats it (the index handler drops the second send); every later profile request is a new job and so queues again.
- **Not queued** when the profile did not complete (Failed, NotSupported, any error), when `Indexing:PostUploadEnqueueEnabled` is false, when the seam skips the file (empty, too large, a type with no text), when the row has no file pointer, or when no tenant is configured. No new switch.
- **A failed send never fails the profile.** It is logged (document id, job id, correlation id and the exception type only) and the profile result stands; the profile job is not retried for it. The send runs before the job's processed marker, so a crash between the two redelivers the job, which repeats the same key.
- **The catch-up above does not compare profile time to index time.** No existing column says which came last (`sprk_filesummarydate` is written only by the browser client; `modifiedon` moves on every write), and a profile that lands between the index's read of the row and its completion stamp would be missed by any such comparison. The profile's own completion event closes that window, so the catch-up still selects only by the missing `sprk_searchindexcompletedon`.

---

## Acceptance traceability

| Acceptance criterion | Source | Status |
|---|---|---|
| AC-H3.2 | spec.md line 303 | ✅ Phase 1 (schema migration) deployed; ⏳ consumer migration tracked under tasks 062/063/064 |
| Dual-write transition window | spec.md line 366 (assumption) | ✅ Documented above; binding for R3 |
| Idempotent schema script | CLAUDE.md task-execute protocol; mirror of R3-015 pattern | ✅ Verified — re-run produces "skipped (already exists)" for both new attributes; no destructive operations |

---

## Cross-references

- **Inventory of all consumers** (writers / readers / schema / docs): [`projects/spaarke-platform-foundations-r3/notes/sprk-searchindexed-consumer-inventory.md`](../../projects/spaarke-platform-foundations-r3/notes/sprk-searchindexed-consumer-inventory.md) — produced by R3-060.
- **Spec**: [`projects/spaarke-platform-foundations-r3/spec.md`](../../projects/spaarke-platform-foundations-r3/spec.md) §FR-3H3.2, §FR-3H3.3, §FR-3H3.4, §AC-H3.2.
- **Mapping-layer dual-write target** (task 062): [`src/server/shared/Spaarke.Dataverse/DataverseWebApiService.cs`](../../src/server/shared/Spaarke.Dataverse/DataverseWebApiService.cs) lines 610-614, 787-791 + [`src/server/shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs`](../../src/server/shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs) lines 122, 531-540, 1094-1098.
- **DTO that exposes the property** (will gain two new properties in task 062): [`src/server/shared/Spaarke.Dataverse/Models.cs`](../../src/server/shared/Spaarke.Dataverse/Models.cs) `DocumentRequest.SearchIndexed` (line 177), `DocumentEntity.SearchIndexed` (line 286).
- **Test fixture** (will gain assertions for new fields in task 062): [`tests/unit/Sprk.Bff.Api.Tests/Integration/DataverseEntitySchemaTests.cs`](../../tests/unit/Sprk.Bff.Api.Tests/Integration/DataverseEntitySchemaTests.cs) line 85.
- **Documented known-pitfall** (will be retired post-migration): [`docs/architecture/playbook-architecture.md`](../architecture/playbook-architecture.md) lines 256, 394.
- **Full sprk_document column catalog** (rows updated to add the two new fields): [`docs/data-model/sprk_financial-related-entities.md`](sprk_financial-related-entities.md).
