using System.Text.Json;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Default implementation of <see cref="IPostUploadIndexingEnqueuer"/>. Two paths:
/// <see cref="EnqueueIfApplicableAsync"/> indexes synchronously in the request scope via
/// <see cref="IFileIndexingService.IndexFileAsync"/>, which reads app-only after the document-pointer check when the
/// request names a <c>sprk_document</c> and OBO only when it names none; <see cref="EnqueueAppOnlyIfApplicableAsync"/>
/// queues the app-only <c>RagIndexing</c> job (the Create wizards' attach route among its callers, bff-performance-r1
/// FR-02). The paragraphs below up to "Since task 171" describe the 2026-06-08 state and are kept as history.
/// </summary>
/// <remarks>
/// <para>
/// **History**: Originally (Phase 1 — commit fd9dda7d) this helper enqueued
/// a Service Bus job via <c>JobSubmissionService.SubmitJobAsync</c> consumed by
/// <c>RagIndexingJobHandler</c> running under MI auth. UAT (2026-06-08) revealed
/// the MI handler 403'd on user-OBO-uploaded files — SPE container ACLs include
/// the writer's identity, and Spaarke's MI is intentionally NOT registered on
/// the container type as a guest app (per <c>sdap-auth-patterns.md</c> Pattern 4
/// + <c>managed-identity-resource-rbac.md</c>).
/// </para>
/// <para>
/// **Fix**: dispatch synchronously inline using <see cref="IFileIndexingService.IndexFileAsync"/>
/// which uses OBO (user's token, threaded through <see cref="HttpContext"/>). This is the same
/// path that the production <c>/api/ai/rag/index-file</c> and <c>/api/ai/rag/send-to-index</c>
/// endpoints have always used — and that DocumentUploadWizard's <c>uploadOrchestrator.triggerRagIndexing</c>
/// already calls. The 4 Create* wizards (Matter / Project / WorkAssignment / Event) now converge on
/// this same proven OBO indexing path through this helper.
/// </para>
/// <para>
/// **Trade-off**: upload request now waits ~5-10 s for indexing to complete (chunk + embed + write
/// to AI Search). The "fast response + async indexing" goal of Phase 1's design is impossible to
/// honor with the existing SPE permission model — async would require either MI guest-app
/// registration on the container type (architectural deviation from Pattern 4) or OBO token
/// persistence (complex; tokens expire).
/// </para>
/// <para>
/// **Since task 171** (unified-access-control-r2, 2026-10-06) <see cref="IFileIndexingService.IndexFileAsync"/>
/// reads app-only whenever the request names a <c>sprk_document</c>, so the identity limit above applies only to
/// drive items no record stands behind. The history is kept for context.
/// </para>
/// <para>
/// **Lifetime**: <b>Scoped</b> (changed from Singleton in Phase 1). Required because
/// <see cref="IFileIndexingService"/> is scoped — it depends on per-request services.
/// </para>
/// </remarks>
public sealed class PostUploadIndexingEnqueuer : IPostUploadIndexingEnqueuer
{
    // Content-type prefixes that have no extractable text (skip indexing).
    private static readonly string[] SkipPrefixes =
    {
        "video/",
        "audio/",
    };

    // Exact content types that are non-indexable archives.
    private static readonly HashSet<string> SkipExact = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/zip",
        "application/x-zip-compressed",
        "application/x-rar-compressed",
        "application/vnd.rar",
        "application/x-7z-compressed",
        "application/x-tar",
        "application/gzip",
    };

    // Extensions to skip when content-type is octet-stream or missing.
    // NOTE: .msg / .eml / .pdf are intentionally NOT in this list.
    private static readonly HashSet<string> SkipExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bin", ".iso", ".dmg", ".img", ".so", ".dylib",
    };

    private readonly IFileIndexingService _fileIndexingService;
    private readonly JobSubmissionService _jobSubmissionService;
    private readonly IDocumentDataverseService _documentService;
    private readonly DocumentIndexParentResolver _parentResolver;
    private readonly ISearchIndexNameResolver _searchIndexNameResolver;
    private readonly IOptions<PostUploadIndexingOptions> _options;
    private readonly ILogger<PostUploadIndexingEnqueuer> _logger;

    public PostUploadIndexingEnqueuer(
        IFileIndexingService fileIndexingService,
        JobSubmissionService jobSubmissionService,
        IDocumentDataverseService documentService,
        DocumentIndexParentResolver parentResolver,
        ISearchIndexNameResolver searchIndexNameResolver,
        IOptions<PostUploadIndexingOptions> options,
        ILogger<PostUploadIndexingEnqueuer> logger)
    {
        _fileIndexingService = fileIndexingService ?? throw new ArgumentNullException(nameof(fileIndexingService));
        _jobSubmissionService = jobSubmissionService ?? throw new ArgumentNullException(nameof(jobSubmissionService));
        _documentService = documentService ?? throw new ArgumentNullException(nameof(documentService));
        _parentResolver = parentResolver ?? throw new ArgumentNullException(nameof(parentResolver));
        _searchIndexNameResolver = searchIndexNameResolver ?? throw new ArgumentNullException(nameof(searchIndexNameResolver));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<PostUploadIndexingResult> EnqueueIfApplicableAsync(
        PostUploadIndexingRequest request,
        HttpContext httpContext,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(httpContext);

        var opts = _options.Value;

        // 1. Feature flag — emergency disable
        if (!opts.PostUploadEnqueueEnabled)
        {
            _logger.LogInformation(
                "Skipping RAG indexing: feature flag Indexing:PostUploadEnqueueEnabled is off " +
                "(ItemId={ItemId} Extension={Extension} Source={Source} CorrelationId={CorrelationId})",
                request.ItemId, UploadSessionManager.ExtensionOf(request.FileName), request.Source, request.CorrelationId);
            return PostUploadIndexingResult.Skipped("FeatureFlagDisabled");
        }

        // 2. Tenant context required — missing indicates misconfigured upload path
        if (string.IsNullOrWhiteSpace(request.TenantId))
        {
            _logger.LogError(
                "Skipping RAG indexing: TenantId is missing — likely misconfigured upload path " +
                "(Extension={Extension} DriveId={DriveId} ItemId={ItemId} Source={Source} CorrelationId={CorrelationId})",
                UploadSessionManager.ExtensionOf(request.FileName), request.DriveId, request.ItemId, request.Source, request.CorrelationId);
            return PostUploadIndexingResult.Skipped("MissingTenantId");
        }

        // 3. Required SPE identifiers
        if (string.IsNullOrWhiteSpace(request.DriveId) || string.IsNullOrWhiteSpace(request.ItemId))
        {
            _logger.LogWarning(
                "Skipping RAG indexing: DriveId or ItemId is empty " +
                "(Extension={Extension} DriveId={DriveId} ItemId={ItemId} Source={Source} CorrelationId={CorrelationId})",
                UploadSessionManager.ExtensionOf(request.FileName), request.DriveId, request.ItemId, request.Source, request.CorrelationId);
            return PostUploadIndexingResult.Skipped("MissingSpeIdentifiers");
        }

        // 4-5. Size-based skips only run when caller knows the size.
        if (request.FileSizeBytes.HasValue)
        {
            if (request.FileSizeBytes.Value == 0)
            {
                _logger.LogInformation(
                    "Skipping RAG indexing: file is empty " +
                    "(ItemId={ItemId} Extension={Extension} Source={Source} CorrelationId={CorrelationId})",
                    request.ItemId, UploadSessionManager.ExtensionOf(request.FileName), request.Source, request.CorrelationId);
                return PostUploadIndexingResult.Skipped("EmptyFile");
            }

            if (request.FileSizeBytes.Value > opts.MaxIndexableBytes)
            {
                _logger.LogInformation(
                    "Skipping RAG indexing: file exceeds MaxIndexableBytes " +
                    "(ItemId={ItemId} Extension={Extension} SizeBytes={SizeBytes} MaxBytes={MaxBytes} Source={Source} CorrelationId={CorrelationId})",
                    request.ItemId, UploadSessionManager.ExtensionOf(request.FileName), request.FileSizeBytes.Value, opts.MaxIndexableBytes, request.Source, request.CorrelationId);
                return PostUploadIndexingResult.Skipped("FileTooLarge");
            }
        }

        // 6. Content-type / extension skip-list
        if (IsNonIndexableContent(request.ContentType, request.FileName))
        {
            _logger.LogInformation(
                "Skipping RAG indexing: content type / extension is non-indexable " +
                "(ItemId={ItemId} Extension={Extension} ContentType={ContentType} Source={Source} CorrelationId={CorrelationId})",
                request.ItemId, UploadSessionManager.ExtensionOf(request.FileName), request.ContentType ?? "(null)", request.Source, request.CorrelationId);
            return PostUploadIndexingResult.Skipped("NonIndexableContentType");
        }

        // 7. Dispatch — synchronous OBO indexing via IFileIndexingService. Non-fatal try/catch:
        //    RAG indexing must NEVER fail the upload contract with the caller.
        try
        {
            // #1510 (unified-access-control-r2 task 177): a caller that knows the document but sent no parent (the
            // Compose create-on-save) gets the parent the document row names — the same derivation the app-only job
            // handler and Send-to-Index use — so its chunks stay findable in record search. A parent the caller sent
            // is used as is.
            //
            // GitHub #3223: the stored parent is REPLACED only when it was decided — a parent the caller sent, or the
            // resolver's answer about the row (a decided "none" clears the old parent). A caller that names neither a parent
            // nor a document decided nothing, and a row that cannot be read decides nothing: both index without touching
            // the parent already on the chunks (this seam never fails the upload, so it does not retry).
            var parentEntity = request.ParentEntity;
            var replaceParent = parentEntity is not null;
            if (parentEntity is null && !string.IsNullOrEmpty(request.DocumentId))
            {
                var decision = await _parentResolver.DecideAsync(request.DocumentId, ct);
                parentEntity = decision.Parent;
                replaceParent = !decision.RowUnreadable;
            }

            var fileIndexRequest = new FileIndexRequest
            {
                TenantId = request.TenantId,
                DriveId = request.DriveId,
                ItemId = request.ItemId,
                FileName = request.FileName,
                DocumentId = request.DocumentId,
                ParentEntity = parentEntity,
                ReplaceParentEntity = replaceParent,
            };

            _logger.LogInformation(
                "[PostUploadIndexingEnqueuer] Starting sync OBO indexing for a file of extension {Extension} " +
                "(DriveId={DriveId} ItemId={ItemId} DocumentId={DocumentId} " +
                "Source={Source} TenantId={TenantId} CorrelationId={CorrelationId})",
                UploadSessionManager.ExtensionOf(request.FileName),
                request.DriveId,
                request.ItemId,
                request.DocumentId ?? "(none)",
                request.Source,
                request.TenantId,
                request.CorrelationId);

            var result = await _fileIndexingService.IndexFileAsync(fileIndexRequest, httpContext, ct);

            if (result.Skipped)
            {
                // Deliberately not indexed (E-Billing Output Files container, ebilling-r1 FR-16): no index-status stamp.
                return PostUploadIndexingResult.Skipped(result.SkipReason ?? "NotIndexed");
            }

            if (result.Success)
            {
                _logger.LogInformation(
                    "[PostUploadIndexingEnqueuer] OBO indexing succeeded for a file of extension {Extension} — {ChunksIndexed} chunks in {DurationMs} ms " +
                    "(ItemId={ItemId} DocumentId={DocumentId} Source={Source} CorrelationId={CorrelationId})",
                    UploadSessionManager.ExtensionOf(request.FileName),
                    result.ChunksIndexed,
                    (int)result.Duration.TotalMilliseconds,
                    request.ItemId,
                    request.DocumentId ?? "(none)",
                    request.Source,
                    request.CorrelationId);

                // Stamp the sprk_document index-status fields (dual-write transition contract).
                // Non-fatal: a Dataverse write failure NEVER fails the index/save.
                await WriteSearchIndexTrackingAsync(request, ct);

                return PostUploadIndexingResult.Submitted(Guid.NewGuid());
            }

            // Identifiers only (ADR-015): the result's message can carry file text or names, so it is returned to the caller
            // below and never logged here.
            _logger.LogWarning(
                "[PostUploadIndexingEnqueuer] Inline indexing returned failure " +
                "(DocumentId={DocumentId} DriveId={DriveId} ItemId={ItemId} Source={Source} CorrelationId={CorrelationId})",
                request.DocumentId ?? "(none)",
                request.DriveId,
                request.ItemId,
                request.Source,
                request.CorrelationId);
            await QueueRetryJobAsync(request).ConfigureAwait(false);
            return PostUploadIndexingResult.Failed(result.ErrorMessage ?? "IndexingFailed");
        }
        catch (Exception ex)
        {
            // Non-fatal: the SPE upload already succeeded and indexing is best-effort, so this never reaches the caller as an
            // exception. The attempt is handed to the queue as a retry (consolidation-r1 task 043, #3657) instead of being left to
            // a manual Send to Index. Identifiers and the exception type only (ADR-015): a message can carry file text.
            _logger.LogWarning(
                "[PostUploadIndexingEnqueuer] Inline indexing threw {ExceptionType} " +
                "(DocumentId={DocumentId} DriveId={DriveId} ItemId={ItemId} Source={Source} CorrelationId={CorrelationId})",
                ex.GetType().Name,
                request.DocumentId ?? "(none)",
                request.DriveId,
                request.ItemId,
                request.Source,
                request.CorrelationId);
            await QueueRetryJobAsync(request).ConfigureAwait(false);
            return PostUploadIndexingResult.Failed(ex.GetType().Name);
        }
    }

    /// <summary>
    /// The most the retry (the enqueue and the queued stamp together) may add to the request: it runs after the request's own token may
    /// have been cancelled, and a send normally takes well under a second. A queue that cannot take the job in this time leaves the
    /// document to the catch-up, which is better than a slow upload response.
    /// </summary>
    private static readonly TimeSpan RetryQueueBudget = TimeSpan.FromSeconds(5);

    /// <summary>The <c>Source</c> the retry job carries in its payload (telemetry and logs), in place of the caller's.</summary>
    internal const string RetrySource = "PostUploadIndexRetry";

    /// <summary>
    /// Hands a failed inline index attempt to <see cref="RagIndexingJobHandler"/> as a retryable job (GitHub #3657). Never throws and
    /// never changes the result the caller gets: the upload succeeded, and a document whose retry cannot be queued either is left for
    /// <c>UnindexedDocumentCatchUpJob</c>, which finds it by its missing <c>sprk_searchindexcompletedon</c>.
    /// </summary>
    /// <remarks>
    /// <para><b>Only for a request that names a document.</b> <see cref="IFileIndexingService.IndexFileAsync"/> reads app-only when
    /// the request names a <c>sprk_document</c> (task 171), so the handler reads the file the same way and cannot 403 where the inline
    /// attempt did not. A request with no document id is read as the user (OBO), which a queued job cannot repeat, and the catch-up
    /// has no row to find it by: it is logged and left, as before.</para>
    /// <para><b>Idempotency key.</b> Per document item and per attempt: the item's key with this request's correlation id appended (a
    /// fresh id when the caller sent none), so the handler's 7-day completion marker from an earlier index or retry of the same item
    /// never turns this retry into a no-op, while the same attempt always yields the same key. The payload carries identifiers only
    /// (ADR-004).</para>
    /// <para><b>Lifecycle.</b> Once the job is queued the document's <c>sprk_searchindexqueuedon</c> is set (the producer-side stamp
    /// of the document lifecycle), which also keeps the catch-up from queueing a second job for the same file while this one is
    /// still in flight. A failed stamp is logged and changes nothing else.</para>
    /// </remarks>
    private async Task QueueRetryJobAsync(PostUploadIndexingRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DocumentId))
        {
            _logger.LogWarning(
                "[PostUploadIndexingEnqueuer] No retry job: the request names no document, so a queued job cannot read the file " +
                "(DriveId={DriveId} ItemId={ItemId} Source={Source} CorrelationId={CorrelationId})",
                request.DriveId, request.ItemId, request.Source, request.CorrelationId);
            return;
        }

        try
        {
            using var budget = new CancellationTokenSource(RetryQueueBudget);
            var retry = request with
            {
                Source = RetrySource,
                VersionDiscriminator = string.IsNullOrWhiteSpace(request.CorrelationId)
                    ? $"retry-{Guid.NewGuid():N}"
                    : $"retry-{request.CorrelationId}",
            };

            var outcome = await EnqueueAppOnlyIfApplicableAsync(retry, budget.Token).ConfigureAwait(false);

            if (outcome.JobSubmitted)
            {
                _logger.LogInformation(
                    "[PostUploadIndexingEnqueuer] Retry indexing job {JobId} queued after a failed inline attempt " +
                    "(DocumentId={DocumentId} ItemId={ItemId} Source={Source} CorrelationId={CorrelationId})",
                    outcome.JobId, request.DocumentId, request.ItemId, request.Source, request.CorrelationId);

                try
                {
                    await _documentService.UpdateDocumentAsync(
                        request.DocumentId,
                        new UpdateDocumentRequest { SearchIndexQueuedOn = DateTime.UtcNow },
                        budget.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        "[PostUploadIndexingEnqueuer] The retry job was queued but the document could not be stamped queued ({ExceptionType}) " +
                        "(DocumentId={DocumentId} ItemId={ItemId} CorrelationId={CorrelationId})",
                        ex.GetType().Name, request.DocumentId, request.ItemId, request.CorrelationId);
                }

                return;
            }

            if (outcome.FailureReason is { } failure)
            {
                // The queue refused the job (the enqueue logged the exception type). The document has no completion stamp, so the
                // catch-up finds it.
                _logger.LogWarning(
                    "[PostUploadIndexingEnqueuer] The retry indexing job could not be queued ({FailureReason}); the document is left for " +
                    "the unindexed-document catch-up (DocumentId={DocumentId} ItemId={ItemId} Source={Source} CorrelationId={CorrelationId})",
                    failure, request.DocumentId, request.ItemId, request.Source, request.CorrelationId);
                return;
            }

            // Skipped for a reason of its own (a type with no text, too large, empty, indexing off): a job would not index it either.
            _logger.LogInformation(
                "[PostUploadIndexingEnqueuer] No retry job queued ({SkipReason}) " +
                "(DocumentId={DocumentId} ItemId={ItemId} Source={Source} CorrelationId={CorrelationId})",
                outcome.SkipReason ?? "unknown", request.DocumentId, request.ItemId, request.Source, request.CorrelationId);
        }
        catch (Exception ex)
        {
            // Never fails the upload.
            _logger.LogWarning(
                "[PostUploadIndexingEnqueuer] The retry indexing job could not be queued ({ExceptionType}); the document is left for " +
                "the unindexed-document catch-up (DocumentId={DocumentId} ItemId={ItemId} Source={Source} CorrelationId={CorrelationId})",
                ex.GetType().Name, request.DocumentId, request.ItemId, request.Source, request.CorrelationId);
        }
    }

    /// <inheritdoc/>
    public async Task<PostUploadIndexingResult> EnqueueAppOnlyIfApplicableAsync(
        PostUploadIndexingRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var opts = _options.Value;

        // Same applicability checks as the OBO path
        if (!opts.PostUploadEnqueueEnabled)
        {
            _logger.LogInformation(
                "Skipping app-only RAG enqueue: feature flag disabled (ItemId={ItemId} Extension={Extension} Source={Source})",
                request.ItemId, UploadSessionManager.ExtensionOf(request.FileName), request.Source);
            return PostUploadIndexingResult.Skipped("FeatureFlagDisabled");
        }
        if (string.IsNullOrWhiteSpace(request.TenantId))
        {
            _logger.LogError(
                "Skipping app-only RAG enqueue: TenantId missing (ItemId={ItemId} Extension={Extension} Source={Source})",
                request.ItemId, UploadSessionManager.ExtensionOf(request.FileName), request.Source);
            return PostUploadIndexingResult.Skipped("MissingTenantId");
        }
        if (string.IsNullOrWhiteSpace(request.DriveId) || string.IsNullOrWhiteSpace(request.ItemId))
        {
            _logger.LogWarning(
                "Skipping app-only RAG enqueue: missing SPE identifiers (ItemId={ItemId} Extension={Extension} Source={Source})",
                request.ItemId, UploadSessionManager.ExtensionOf(request.FileName), request.Source);
            return PostUploadIndexingResult.Skipped("MissingSpeIdentifiers");
        }
        if (request.FileSizeBytes.HasValue)
        {
            if (request.FileSizeBytes.Value == 0)
            {
                return PostUploadIndexingResult.Skipped("EmptyFile");
            }
            if (request.FileSizeBytes.Value > opts.MaxIndexableBytes)
            {
                return PostUploadIndexingResult.Skipped("FileTooLarge");
            }
        }
        if (IsNonIndexableContent(request.ContentType, request.FileName))
        {
            return PostUploadIndexingResult.Skipped("NonIndexableContentType");
        }

        // Dispatch via Service Bus — non-fatal try/catch.
        // Callers: files a sprk_document stands behind (the handler reads app-only after the document-pointer
        // check, task 171) and files the BFF wrote itself. See IPostUploadIndexingEnqueuer and auth.md.
        try
        {
            // Task 029: a version of an already-indexed item. Its key is per-save (the item-keyed one was marked
            // by the item's earlier index and would skip this version for 7 days), and its job replaces the
            // item's previous chunks. Absent for every other caller: key and payload unchanged.
            var versionDiscriminator = string.IsNullOrWhiteSpace(request.VersionDiscriminator)
                ? null
                : request.VersionDiscriminator;

            var jobPayload = new RagIndexingJobPayload
            {
                TenantId = request.TenantId,
                DriveId = request.DriveId,
                ItemId = request.ItemId,
                FileName = request.FileName,
                DocumentId = request.DocumentId,
                ParentEntity = request.ParentEntity,
                Source = request.Source,
                EnqueuedAt = DateTimeOffset.UtcNow,
                UploaderObjectId = string.IsNullOrWhiteSpace(request.UploaderObjectId) ? null : request.UploaderObjectId,
                FirstIndex = request.FirstIndex,
            };

            var job = new JobContract
            {
                JobId = Guid.NewGuid(),
                JobType = RagIndexingJobHandler.JobTypeName,
                SubjectId = request.DocumentId ?? request.ItemId,
                CorrelationId = request.CorrelationId,
                IdempotencyKey = versionDiscriminator is null
                    ? $"rag-index-{request.DriveId}-{request.ItemId}"
                    : $"rag-index-{request.DriveId}-{request.ItemId}-version-{versionDiscriminator}",
                Attempt = 1,
                MaxAttempts = 3,
                CreatedAt = DateTimeOffset.UtcNow,
                Payload = JsonDocument.Parse(JsonSerializer.Serialize(jobPayload)),
            };

            await _jobSubmissionService.SubmitJobAsync(job, ct);

            _logger.LogInformation(
                "[PostUploadIndexingEnqueuer] Enqueued app-only RAG indexing job {JobId} for a file of extension {Extension} " +
                "(DriveId={DriveId} ItemId={ItemId} DocumentId={DocumentId} Source={Source})",
                job.JobId, UploadSessionManager.ExtensionOf(request.FileName), request.DriveId, request.ItemId,
                request.DocumentId ?? "(none)", request.Source);

            // NOTE: do NOT stamp the sprk_document search-index completion fields here. This is the
            // app-only path — indexing has only been ENQUEUED, not performed. RagIndexingJobHandler
            // stamps SearchIndexCompletedOn / SearchIndexed / SearchIndexedOn / SearchIndexName on
            // REAL completion after the background job actually indexes the file. Stamping at enqueue
            // time would leave a false "searchable" marker if the job later fails/poisons. (The OBO
            // path in EnqueueIfApplicableAsync stamps correctly, AFTER synchronous IndexFileAsync
            // returns Success — there is no async gap to mis-report there.)

            return PostUploadIndexingResult.Submitted(job.JobId);
        }
        catch (Exception ex)
        {
            // Identifiers and the exception type only (ADR-015, task 043): the message and the file name can carry file text.
            _logger.LogWarning(
                "[PostUploadIndexingEnqueuer] Failed to enqueue app-only RAG indexing: {ExceptionType} " +
                "(DocumentId={DocumentId} DriveId={DriveId} ItemId={ItemId} Source={Source})",
                ex.GetType().Name, request.DocumentId ?? "(none)", request.DriveId, request.ItemId, request.Source);
            return PostUploadIndexingResult.Failed(ex.GetType().Name);
        }
    }

    /// <summary>
    /// Stamps the <c>sprk_document</c> search-index status fields after a successful index,
    /// honoring the "Dual-write transition contract" (docs/data-model/sprk_document-search-index-lifecycle.md).
    /// Mirrors <c>RagIndexingJobHandler</c> and <c>RagEndpoints.IndexFile</c>.
    /// </summary>
    /// <remarks>
    /// Best-effort: a Dataverse write failure logs a warning and NEVER fails the index/save.
    /// No-op when the caller supplied no DocumentId. Fixes the Compose-save STEP 4 path and
    /// the 4 Create* wizards (Matter / Project / WorkAssignment / Event) that share this helper.
    /// </remarks>
    private async Task WriteSearchIndexTrackingAsync(PostUploadIndexingRequest request, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.DocumentId))
        {
            return;
        }

        // The index the file landed in (task 041, FR-40; G-9): the request named none, so the pipeline wrote the single
        // canonical default (AiSearchOptions.KnowledgeIndexName), never the deprecated Analysis:SharedIndexName.
        var indexName = _searchIndexNameResolver.GetDefaultIndexName();

        try
        {
            var completedAt = DateTime.UtcNow;
            var updateRequest = new UpdateDocumentRequest
            {
                // New canonical lifecycle marker (R3+)
                SearchIndexCompletedOn = completedAt,
                // Legacy dual-write (preserved during transition)
                SearchIndexed = true,
                SearchIndexedOn = completedAt,
                // Index routing (task 041: the content type's index)
                SearchIndexName = indexName
            };

            await _documentService.UpdateDocumentAsync(request.DocumentId, updateRequest, ct);

            _logger.LogInformation(
                "Updated Dataverse search index tracking for document {DocumentId}: SearchIndexCompletedOn={CompletedAt}, SearchIndexed=true (dual-write), IndexName={IndexName}",
                request.DocumentId, completedAt, indexName);
        }
        catch (Exception ex)
        {
            // Log but don't fail - indexing succeeded, Dataverse update is non-critical.
            _logger.LogWarning(ex,
                "Failed to update Dataverse search index tracking for document {DocumentId}: {Error}. Indexing was successful.",
                request.DocumentId, ex.Message);
        }
    }

    /// <summary>
    /// Returns true if the content type / file extension indicates the file has no
    /// extractable text and should not be indexed.
    /// </summary>
    /// <remarks>
    /// .msg / .eml / .pdf are intentionally NOT skipped.
    /// </remarks>
    private static bool IsNonIndexableContent(string? contentType, string fileName)
    {
        if (!string.IsNullOrWhiteSpace(contentType))
        {
            foreach (var prefix in SkipPrefixes)
            {
                if (contentType.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (SkipExact.Contains(contentType))
            {
                return true;
            }
        }

        var isOctetStreamOrMissing = string.IsNullOrWhiteSpace(contentType) ||
            string.Equals(contentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase);

        if (isOctetStreamOrMissing && !string.IsNullOrWhiteSpace(fileName))
        {
            var ext = Path.GetExtension(fileName);
            if (!string.IsNullOrEmpty(ext) && SkipExtensions.Contains(ext))
            {
                return true;
            }
        }

        return false;
    }
}
