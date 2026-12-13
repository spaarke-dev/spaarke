# Fix: task 043 double index when the profile and the first index race (#3667)

Issue #3667 (Epic #421, follow-up of #3657 / task 043 criterion 7). Branch `fix/consolidation-043-double-index`, cut from `origin/master` at `b2414faad9`.

## What was seen on dev (candidate 77, 2026-12-11)

Outbound email saved as `.eml` document `1f6e698a-…`: the post-send job creates the document and the Document Profile starts at once (14:17:15); the profile finishes with 7 fields written (14:17:19); `[ProfileReindex]` queues a `RagIndexing` job keyed `…-version-profile-<hash>`, which indexes 1 chunk (14:17:20); the post-send enrichment step (`CommunicationEnrichmentService.RunRagIndexingAsync`, ~:412) then queues the FIRST index keyed `rag-index-<drive>-<item>`, which rewrites the same chunk ("kept 1, removed 0") (14:17:21). Both runs read the same row after the profile, so one of them (about 1.5 s plus the embedding calls) was wasted. Every app-only upload that is profiled can do the same.

## Step 1: facts from the code

1. **Where an index gets the profile fields: from Dataverse, at run time.** `FileIndexingService.IndexTextInternalAsync` calls `ReadPartyNamesAsync` (`sprk_extractorganization`, `sprk_extractpeople`) after chunking and BEFORE the embeddings and the batch write; the names are stamped on every chunk. The `RagIndexingJobPayload` carries no profile field. The profile fields the index uses are only these two (matter type is resolved separately and is not a profile field).
2. **What ProfileReindex checked before enqueuing (task 043, master).** `AppOnlyDocumentAnalysisJobHandler.QueueReindexAsync`, after `AnalyzeDocumentAsync` returned success (fields and `Completed` status already written), checked only: the indexing seam is present, a tenant is configured, the row exists and has a file pointer; then the seam's own rules (`Indexing:PostUploadEnqueueEnabled`, empty / too large / no-text file). It never looked at whether the document had been indexed, or was about to be.
3. **The two keys, and dedupe.** Both come from `PostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync`: `rag-index-{drive}-{item}` when the request has no `VersionDiscriminator`, `rag-index-{drive}-{item}-version-{discriminator}` when it has one; ProfileReindex passes `profile-{profileJobId:N}` (the dev log shows the Service Bus message id, which `JobSubmissionService` hashes when the key is over 128 characters). Nobody dedupes across them: `RagIndexingJobHandler` checks the processed marker (7 days) and the processing lock of its own key only, and duplicate detection is off on the `sdap-jobs` queue (`JobSubmissionService` comment, ISS-025), so the MessageId is not a dedupe either. The key difference is deliberate (043 notes, "The key" (a)): the first index's key is marked processed for 7 days, so the re-index must not share it.
4. **Producers of a document's first index.** Through `RagIndexingJobHandler` (the item key, no discriminator), each paired with an app-only profile job queued by the same flow:
   - document attach route (wizards): `DataverseDocumentsEndpoints` ~:1138 → `RelocatedFileIndexing.IndexBffUploadedDocumentAsync` (`FirstIndex`, uploader); profile via `POST /api/documents/{id}/analyze` (`DocumentOperationsEndpoints` ~:632);
   - external upload and Console door: `PostUploadFollowUp.QueueIndexingAndProfileAsync` (index and profile queued side by side);
   - outbound email: `CommunicationEnrichmentService.RunRagIndexingAsync` ~:412 (parent from the communication's regarding); profile `CommunicationService.EnqueueDocumentAnalysisAsync` ~:5321;
   - inbound email: `IncomingCommunicationProcessor.EnqueueRagIndexingAsync` ~:1781 (parent from the regarding); profile ~:1719;
   - Office add-in: `UploadFinalizationWorker.EnqueueRagIndexingAsync` ~:1909 (a version save adds its discriminator); profiles ~:1110 and, for attachments, ~:1827.
   Inline (no job, no key): `PostUploadIndexingEnqueuer.EnqueueIfApplicableAsync` for the Compose save (`ComposeService` ~:2293; its profile is the OBO `ProfileDocumentAsUserAsync`, not the app-only job) and the linear profile (`AnalysisEndpoints` ~:1136, which indexes after its own profile). Other indexers that are not a first index: `/api/ai/rag/index-file` (inline), `/send-to-index`, `/enqueue-indexing` (item key), `AnalysisResultPersistence` ~:407 (item key), check-in (`checkin-reindex-…`), `DeliverToIndexNodeExecutor`, relocation and re-file, `StaleIndexNameReindexJob`, `UnindexedDocumentCatchUpJob` (`catchup`), the 043 retry (`retry-{correlationId}`), `BulkRagIndexingJobHandler`, the Office `IndexingWorkerHostedService`. Every one that indexes a document stamps `sprk_searchindexcompletedon` after it.

## Step 2: the fix and why it is safe in both orders

Two parts, both in 043's own area (ProfileReindex and the RagIndexing handler). No key format changed, no new column, no new store, no change to `Services/Intake/**`, `Api/Mcp/**` or `CommunicationEnrichmentService`.

1. **ProfileReindex queues only when the document already has a completed index** (`AppOnlyDocumentAnalysisJobHandler.HasCompletedIndex`: `sprk_searchindexcompletedon`, or a legacy `sprk_searchindexedon` / `sprk_searchindexed=true` for documents indexed before R3). The row it already read carries all three; no extra call. Otherwise it logs `[ProfileReindex] No re-index after the profile: the document has no completed index yet, …` and queues nothing.
2. **`RagIndexingJobHandler` catches a profile that lands while it indexes.** For a job that names a document it reads the two party columns before calling `IndexFileAppOnlyAsync`, and again after its completion stamp. When they changed (`PartyNamesChangedDuringIndex`, compared as `ProfilePartyNames` parses them), it logs `[ProfileReindex] … indexing it again`, indexes once more in the same job and lock, and stamps again. If that second pass fails or throws, it clears the job's processed marker and returns the usual failure outcome (or rethrows), so the Service Bus retry indexes again. The reader is an optional trailing constructor parameter (`IGenericEntityService`, registered unconditionally), so existing constructions are unchanged and skip the check.

Why one alone is not enough: the option "ProfileReindex only when a first index has completed" (part 1) leaves the overlap open (an index that read the row before the profile wrote it and stamps after the profile looked: the profile sees no stamp and queues nothing). The option "the first index skips when a profile re-index already ran" would drop what only the first index carries (the email paths' parent from the communication's regarding, the attach route's `FirstIndex` and uploader), and would need a marker of its own; not chosen. A read-only "is a first index in flight" check is not available either (`IIdempotencyService` has no lock query, and its acquire is get-then-set and fails open).

**The argument.** The profile writes its fields (F), then reads the row in `QueueReindexAsync` (C), F before C. An index job reads the names before the index (B), the index reads them (R, inside `FileIndexingService`), stamps (S), reads them again (A); B < R < S < A. Dataverse reads see earlier writes of the same row.
- R after F: the index carries the names. Nothing else is needed, and if C came after S the profile also queues one (order B below).
- R before F (the chunks lack the names):
  - C after S: the profile sees the stamp and queues its re-index (task 043's guarantee).
  - C before S: then F < C < S < A, so A sees the names; B < R < F, so B did not. The names changed, and the job indexes again.
  Either way one index reads the row after F.
- **Profile first** (dev's order): no stamp at C, nothing queued; the first index runs later, B and A agree, one index. **First index first**: the stamp is there at C, one re-index (same as 043). **No profile**: the profile job never reaches C, and B and A agree: one index.

Cost: two small Dataverse reads (two columns) per document-index job. The waste removed: one full index (download, extract, embed, write) per profiled upload in the profile-first order.

## Known limits (K-class)

- K11. A profile that lands in the few milliseconds between an index job's stamp and its second read makes both parts fire: the profile queues its re-index and the job indexes again (three indexes; correct names). Pinned by `Overlap_TheProfileLandsRightAfterTheStamp_…`.
- K12. Indexers that do not go through `RagIndexingJobHandler` (inline OBO `EnqueueIfApplicableAsync`, `/index-file`, the bulk handler, the Office indexing worker) do not read the names again. None of them is paired with the app-only profile job on a new document (Compose profiles OBO; the linear profile indexes after its own profile), but a user-run one (Find Similar's `/index-file`, Send to Index) that overlaps a first profile could leave its chunks without the names. Before this fix the profile's re-index covered that case.
- K13. An index job whose completion stamp fails to write (043's K3) and whose profile completes later: the profile sees no stamp and queues nothing. The document has no completion stamp, so `UnindexedDocumentCatchUpJob` re-indexes it (once it is enabled, task 044).
- K14. A document whose first index was never queued (the producer's enqueue failed) is no longer indexed by the profile's re-index by accident; the catch-up job is the path for it, as before 043.
- K15. A party-name read that fails before the index counts as "changed" when the row has names (one extra pass); a read that fails after the stamp counts as "unchanged" (logged, ids and exception type only).
- K16. Names that change and change back (A, B, A) within one index run are read as unchanged. It needs two profiles to finish inside one index run.
- K17. A second pass that fails on the job's final delivery sends the attach route's index-failed bell (the job's existing final-failure rule), although the file is searchable from the first pass (without the names). Needs the overlap and three failed deliveries.
- Not changed: a version save (re-profile plus its own version index on an already indexed document) still indexes twice when the profile finishes first; the document has an earlier completion stamp, so part 1 cannot tell. Out of scope (not a first-index race).

## Files

- `src/server/api/Sprk.Bff.Api/Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs`: `HasCompletedIndex`, the check in `QueueReindexAsync`, comments.
- `src/server/api/Sprk.Bff.Api/Services/Jobs/Handlers/RagIndexingJobHandler.cs`: optional `IGenericEntityService` reader, the read before and after, the second pass; the stamp and the failure outcome moved into `StampIndexCompletedAsync` / `IndexFailureOutcome` (unchanged behaviour) so the second pass reuses them.
- `src/server/api/Sprk.Bff.Api/Services/Ai/FileIndexingService.cs`: the three column constants `private` → `internal` (the handler reads the same columns).
- `tests/integration/regression/Issue3667_ProfileReindexDoubleIndexTests.cs` (new).
- `tests/integration/regression/Issue3657_ProfileCompletionReindexTests.cs`: the fixture's document now has a completion stamp (the order those tests pin: the first index ran before the profile).

## Tests and seeding proofs

`Issue3667_ProfileReindexDoubleIndexTests` (15 cases, advisory Tier 2, compiled into `Sprk.Bff.Api.Tests`). Both handlers and the real enqueuer run over ONE in-memory document row (the profile writes the names into it, the index job stamps it, the index pipeline double "reads" the names from it when it runs, as `FileIndexingService` does). Order hooks let a profile land inside an index pass or right after the stamp.

- Profile first (the dev order): the profile queues nothing and logs why; the first index then runs once and carries the names.
- First index first: the profile queues one re-index (key `…-version-profile-…`); after it the chunks carry the names. A document with only the legacy stamp still gets the re-index.
- Overlap: the profile lands after the index read the row and before its stamp: nothing queued, the index job indexes again, the last pass carries the names. The profile lands right after the stamp: the chunks end with the names (2 or 3 passes, K11). The second pass fails, or throws: the processed marker is cleared and the job fails, so it is retried.
- No profile: one index, no queue, no second pass, no marker cleared. A profile that fails queues nothing, even with a completed index.
- `HasCompletedIndex` (5 cases) and `PartyNamesChangedDuringIndex` (7 assertions) on their own.

`Issue3657_ProfileCompletionReindexTests` (043, 28 cases): fixture only (see Files); every assertion unchanged.

Seeding proofs (each seed applied alone, the two files run, the source restored; `git diff --stat` identical after):

| Seed | What it breaks | Tests that failed |
|---|---|---|
| S1 | ProfileReindex ignores the completion check (master's behaviour) | 2: `ProfileFirst_…` (two indexes), `Overlap_…BeforeItsStamp…` (a re-index queued) |
| S2 | the handler never indexes again (`PartyNamesChangedDuringIndex` = false) | 3: `Overlap_…BeforeItsStamp…` (last pass lacks the names), `Overlap_TheSecondPassFails…`, the rule's own test |
| S3 | ProfileReindex never sees a completed index | 15: `FirstIndexFirst_…` (both), `Overlap_…RightAfterTheStamp…`, `HasCompletedIndex` cases, and 9 of 043's own tests (no re-index queued) |
| S4 | the handler always indexes again | 6: both `NoProfile_…`, `ProfileFirst_…`, `FirstIndexFirst_…`, `Overlap_…RightAfterTheStamp…`, the rule's own test |
| S5 | the second pass's failure does not clear the marker | 1: `Overlap_TheSecondPassFails_…` |
| S6 | a second pass that throws does not clear the marker | 1: `Overlap_TheSecondPassThrows_…` |

S1-S5 ran over the 42 cases of the two files before the throw test existed; S6 over 43. (S5's first form, `if (false)`, did not compile: CS0162 with warnings as errors; re-run as `if (!await Task.FromResult(true))`.)

## Checks

- `dotnet build src/server/api/Sprk.Bff.Api -p:NuGetAudit=false --no-incremental --warnaserror`: 0 warnings, 0 errors (final code).
- `Sprk.Bff.Api.Tests`, the new and 043 files (`Issue3667` + `Issue3657_ProfileCompletionReindex`): 43 passed.
- Related set (filters: `Issue3667`, `Issue3657`, `PostUploadIndexingEnqueuer`, `Issue3492`, `Issue3351`, `RelocatedFileIndexing`, `DocumentContainerRelocator`, `Issue3223`, `Issue3304`, `RagIndexingJobHandler`, `FileIndexingService`, `ProfilePartyNames`, `AppOnlyDocumentAnalysis`, `AppOnlyAnalysisService`, `Issue1086`, `OfficeGenerateProfile`, `VersionSaveAiRefresh`, `ProfileSummary`, `DocumentModifiedByPerson`, `BulkRagIndexing`, `DeliverToIndexNode`, `CommunicationEnrichment`, `IncomingCommunication`, `CommunicationPostSend`, `ArchivalFlow`, `UploadFinalization`, `PostUploadFollowUp`, `ExternalProjectData`, `RegistrationModuleGate`, `ScheduledJob`): 792 passed, 0 failed, 0 skipped (final code).
- `dotnet format whitespace --verify-no-changes` on the three changed source files (BFF project) and the two test files (test project): no changes; all five files CRLF.
- `tests/Spaarke.ArchTests`, in-repo, Debug: 3409 passed, 0 failed, 0 skipped (19 min 30 s) on the final code (`404ffa24cc`); also 3409 passed on the first commit (`9a45056feb`).
- Not run: anything on dev (no Dataverse or Azure call). The owner's dev check: save an email (or upload a file) whose profile finishes before its first index, and confirm one `RagIndexing` run and the `[ProfileReindex] No re-index after the profile: the document has no completed index yet` line.

## Placement Justification (for the PR; `.claude/constraints/bff-extensions.md`)

- Existing: `AppOnlyDocumentAnalysisJobHandler` (task 043's re-index) and `RagIndexingJobHandler` (the index job). Both are extended; nothing new is added.
- Extension: yes. One condition on the re-index (a column already in the row it reads) and one re-read in the index job (the same two columns `FileIndexingService` already reads, through the already-registered `IGenericEntityService`).
- Host (ADR-052): unchanged, the BFF's existing Service Bus job handlers. No endpoint, job type, scheduled job, project or package.
- Cost of doing nothing: every app-only upload whose profile finishes before its first index is indexed twice (download, extraction, embedding, write; about 1.5 s and the embedding calls each on dev).
- Publish size: about 120 lines of source, no package; delta well under 0.1 MB (not measured by publish).
