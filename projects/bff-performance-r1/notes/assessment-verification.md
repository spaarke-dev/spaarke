# Assessment verification — top-tier review (2026-12-07)

> Independent read-only review (Fable, adversarial-reviewer) of `docs/assessments/bff-performance-2026-12.md` against master
> `0797891e33`. Nothing built or run; App Insights figures not re-queried. Paths: `BFF` = `src/server/api/Sprk.Bff.Api`,
> `UI` = `src/client/shared/Spaarke.UI.Components/src`.

## Verdict per item

| Item | Verdict | Correction |
|---|---|---|
| §2.1 / 4.1 queue post-send tail | Partly wrong | Stage order and the ~15 s tail hold. The tail also produces `ArchivedDocumentId` (not only warnings). Four constraints missed (below). |
| 4.2 queue wizard indexing | Accurate, wrong evidence | The job stamps the same four document fields (`FileIndexingService.cs:92-94`, `:182-187`; `RagIndexingJobHandler.cs:230-241`; `RagEndpoints.cs:646-657`). With a document id (the wizard sends one, `EntityCreationService.ts:278`) the inline route already reads the file app-only, so the identity question is settled in code. The `.eml` enqueue cited as proof is not proof (that file is written by the managed identity). |
| 4.3 overlap client steps | Partly wrong | `/analyze` runs after all documents, not per file (`EntityCreationService.ts:728`). Document Upload does not use `indexUploadedFiles`. Missed consumers: `Spaarke.AI.Widgets/.../CreateAnalysisWizardWidget.tsx:801-815` and `SummarizeAnalysisStep.tsx`. |
| 4.4 back off poll | Accurate, risk understated | 5 s is NFR-07. The hook has no change detection and no modal signal; both must be built. |
| 4.5 Document Intelligence polling | **Wrong as written** | SDK 1.0.0 waits max(pollingInterval, Retry-After); if the 2 s gap is the service's Retry-After, a shorter interval does nothing. Only a hand-written `UpdateStatusAsync` loop under the timeout token would, and the Retry-After value is unverified. Once 4.2 lands, no user-visible gain. |
| 4.6 post-create / attach | Partly wrong | `sprk_document` has no autonumber (`RecordTableRules.cs`), so the clearly independent step is absent on document creates; "~1 s per document" unsupported. I-1, I-16 and the mirror all write the new row. |
| 4.7 cache BU/team lookups | **Partly wrong** | `RecordOwnerLookupCache` (`RecordOwnershipResolver.cs:285-317`) already caches these reads per request and never keeps not-found/ambiguous. A 5-minute tenant cache would be a second mechanism for security-configuration reads. Extend the existing cache's scope instead (uac-r2 review). |
| 4.8 metadata via `MetadataService` | **Wrong for chat handlers** | Those reads run under the user's token on purpose (a table the user cannot see fails before any write). `MetadataService` is app-only, shared for 6 h, and its DTO lacks `EntitySetName`/relationships. Safe seam: `CallerMetadataReadMemo`. Count 53/34 correct. |
| 4.9 deploy sender cache | Accurate | — |
| §3.4 enrichment concurrency | Unverified | Propose and create-task both read and write `sprk_emailreviewlog` for the same communication; independence not shown. Needs a test first. |

## What 4.1 missed

1. **Timeline gap:** a message with no thread is not shown by `by-regarding`; deferred, the row has no thread for seconds (minutes on a redelivery). Keep the thread step inline (~850 ms); the job already skips it when the row has one.
2. **Attachment race:** the enqueue runs before the attachment rows are created; the job's archive reads those rows, so with attachments it could archive an `.eml` with none. The enqueue must move after the rows.
3. **Different archive behaviour:** the job's `ArchiveExistingAsync` always runs the attachment-document pass; the inline path only when `ArchiveToSpe` is requested. Requester shape also differs from the shared-mailbox inline path.
4. **Failure surfacing:** an archive failure becomes a bell after final delivery instead of a warning in the response. No UI client reads `archivedDocumentId`/`archivalWarning`; Office add-in and MCP consumers not checked.

## Other missed findings

- **Order dependency:** the Analysis wizard widget takes `uploadedFiles[0]` / `createdDocumentIds[0]` as the primary document; concurrent completion would pick the wrong file. Results must keep input order; `onProgress` (`current: i+1`) needs redefining.
- **Queued indexing fails silently:** today the wizard shows a per-file warning; the job retries three times and leaves `sprk_searchindexed` unset with no message. Enqueue from the attach endpoint with the document id and no parent (a client enqueue before attach fails the pointer check).
- **Client time outside the trace:** `discoverNavProps('sprk_matter')` runs before the first BFF call; wall minus server time is ~3.2 s over 12 calls.
- **Double extraction:** the queued Document Profile job extracts the same file's text again (`AppOnlyAnalysisService.cs:322`) — it also proves app-only reads of wizard files work today.
- **Second send:** `draftSummary` + `sendEmail` runs two full serial sends (`matterService.ts:378-399`).
- **Stale comments:** `PostUploadIndexingEnqueuer` class remarks and `EntityCreationService.ts:211-214` still describe the OBO read.

## Revised savings

Item 1 ~14 s with the thread inline (no-attachment shared-mailbox send; user mode unmeasured). Item 2 ~8 s. Item 3 ~4.5–5 s.
Item 5 ~0 as written. Overall Finish after P1–P3: **~12–13 s without attachments, ~16–18 s with**.

## Safe now (no ruling) vs needs a ruling

- Safe now: deploy the merged create fix + sender cache; P8 call-count tests (test-only); run `discoverNavProps('sprk_document')`
  during uploads; fire `/analyze` calls concurrently; hold one Document Intelligence client; fix stale comments.
- Needs a ruling/review: P1 (communications owner), P2 (failure visibility, search freshness), P3 concurrent create/attach
  (uac-r2 + order-preserving design), P4 (NFR-07), P5 (Retry-After spike first), P6/P7 (uac-r2; memo only for chat handlers),
  enrichment concurrency (test first).
