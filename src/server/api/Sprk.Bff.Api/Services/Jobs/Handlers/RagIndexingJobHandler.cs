using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Jobs.Handlers;

/// <summary>
/// Job handler for RAG document indexing jobs.
/// Processes document indexing requests from Service Bus using app-only authentication.
///
/// Follows ADR-004 for job contract patterns and idempotency requirements.
/// Uses FileIndexingService for the actual indexing pipeline.
/// </summary>
/// <remarks>
/// This handler enables background RAG indexing for documents via:
/// - Email-to-document automation (FR-10)
/// - Document events (Phase 4)
/// - Bulk import operations
///
/// Idempotency key pattern: rag-index-{driveId}-{itemId}
///
/// Final failure (bff-performance-r1 FR-02): when the payload names a document and its uploader (only the document attach
/// route does), a job that is poisoned or fails on its final delivery sends that person ONE bell
/// (<see cref="NotificationKind.DocumentIndexFailed"/>), at most one per document: the <see cref="IndexFailedBellKeyFor"/>
/// marker is set before the bell is created (the archive bell's pattern), so a redelivery or a re-drive adds none.
/// </remarks>
public class RagIndexingJobHandler : IJobHandler
{
    private readonly IFileIndexingService _fileIndexingService;
    private readonly IIdempotencyService _idempotencyService;
    private readonly IDocumentDataverseService _documentService;
    private readonly ISearchIndexNameResolver _searchIndexNameResolver;
    private readonly DocumentIndexParentResolver _parentResolver;
    private readonly RagTelemetry _telemetry;
    private readonly NotificationService _notifications;
    private readonly ILogger<RagIndexingJobHandler> _logger;

    /// <summary>
    /// Job type constant - must match the JobType used when enqueuing RAG indexing jobs.
    /// </summary>
    public const string JobTypeName = "RagIndexing";

    /// <summary>How long the bell marker is kept (beyond the broker's redelivery window; as the archive bell's).</summary>
    internal static readonly TimeSpan BellMarkerRetention = TimeSpan.FromDays(7);

    /// <summary>The bell's title and body: fixed text that names no record, file or content (as the archive bell's, D-123).</summary>
    internal const string IndexFailedBellTitle = "A file you added could not be made searchable";
    internal const string IndexFailedBellBody =
        "The file is saved, but search and AI features cannot find it yet. Use Send to Index on the document to try again.";

    /// <summary>The marker set BEFORE the index-failed bell is created: at most one bell per document, whatever the redeliveries.</summary>
    internal static string IndexFailedBellKeyFor(string documentId) =>
        $"rag-index-bell:{(Guid.TryParse(documentId, out var id) ? id.ToString("N") : documentId.Trim().ToLowerInvariant())}";

    public RagIndexingJobHandler(
        IFileIndexingService fileIndexingService,
        IIdempotencyService idempotencyService,
        IDocumentDataverseService documentService,
        ISearchIndexNameResolver searchIndexNameResolver,
        DocumentIndexParentResolver parentResolver,
        RagTelemetry telemetry,
        NotificationService notifications,
        ILogger<RagIndexingJobHandler> logger)
    {
        _fileIndexingService = fileIndexingService ?? throw new ArgumentNullException(nameof(fileIndexingService));
        _idempotencyService = idempotencyService ?? throw new ArgumentNullException(nameof(idempotencyService));
        _documentService = documentService ?? throw new ArgumentNullException(nameof(documentService));
        _searchIndexNameResolver = searchIndexNameResolver ?? throw new ArgumentNullException(nameof(searchIndexNameResolver));
        _parentResolver = parentResolver ?? throw new ArgumentNullException(nameof(parentResolver));
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => JobTypeName;

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var outcome = await IndexAsync(job, ct);

        // FR-02: the same condition ServiceBusJobProcessor dead-letters on — poisoned, or failed on the final delivery.
        if (outcome.Status == JobStatus.Poisoned || (outcome.Status == JobStatus.Failed && job.IsFinalDelivery))
        {
            await BellIndexFailedOnceAsync(job, ct);
        }

        return outcome;
    }

    /// <summary>
    /// The index-failed bell (bff-performance-r1 FR-02): ONE per document, to the person who attached the file (the payload's
    /// <see cref="RagIndexingJobPayload.UploaderObjectId"/>, from the attach request's validated token), resolved to their
    /// enabled systemuser. A payload without a document or an uploader (every producer but the attach route) sends none, and
    /// neither does a document whose row no longer exists (deleted after the attach: there is nothing left to send to index).
    /// Never fails the job: its outcome is already decided.
    /// </summary>
    private async Task BellIndexFailedOnceAsync(JobContract job, CancellationToken ct)
    {
        var payload = ParsePayload(job.Payload);
        if (payload is null || string.IsNullOrWhiteSpace(payload.DocumentId) || string.IsNullOrWhiteSpace(payload.UploaderObjectId))
        {
            return;
        }

        // Task 030 review: one read. A row that is gone (null) sends no bell; a read that faults does not prove the row is
        // gone, so the bell still goes (a failure is never made silent by a failed check).
        try
        {
            if (await _documentService.GetDocumentAsync(payload.DocumentId, ct) is null)
            {
                _logger.LogInformation(
                    "RAG indexing job {JobId}: document {DocumentId} no longer exists; no index-failed bell.",
                    job.JobId, payload.DocumentId);
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "RAG indexing job {JobId}: whether document {DocumentId} still exists could not be read ({ExceptionType}); the bell still goes.",
                job.JobId, payload.DocumentId, ex.GetType().Name);
        }

        await RaiseIndexFailedBellOnceAsync(
            _idempotencyService, _notifications, _logger, payload.DocumentId, payload.UploaderObjectId,
            $"RAG indexing job {job.JobId}", ct);
    }

    /// <summary>
    /// Sends the index-failed bell (<see cref="NotificationKind.DocumentIndexFailed"/>, fixed text) to the uploader, at most ONE
    /// per document: the <see cref="IndexFailedBellKeyFor"/> marker is set BEFORE the create, so a redelivery, a re-drive, or a
    /// job failure after the attach route already belled (decision #enqueue-fail) adds none. A create that faults is logged and
    /// not retried (at most once). Shared by the job's final failure and the attach route's enqueue failure.
    /// </summary>
    /// <param name="origin">Who raises it, for the log (the job, or the attach route).</param>
    internal static async Task RaiseIndexFailedBellOnceAsync(
        IIdempotencyService idempotency,
        NotificationService notifications,
        ILogger logger,
        string documentId,
        string uploaderObjectId,
        string origin,
        CancellationToken ct)
    {
        var bellKey = IndexFailedBellKeyFor(documentId);
        try
        {
            if (await idempotency.IsEventProcessedAsync(bellKey, ct))
            {
                return;
            }

            var recipient = Guid.TryParse(uploaderObjectId, out var uploader) && uploader != Guid.Empty
                ? await notifications.ResolveSystemUserIdAsync(uploader, ct)
                : null;
            if (recipient is not { } userId || userId == Guid.Empty)
            {
                logger.LogError(
                    "{Origin}: index-failed bell not raised for document {DocumentId}: the uploader's enabled user could not be resolved.",
                    origin, documentId);
                return;
            }

            await idempotency.MarkEventAsProcessedAsync(bellKey, BellMarkerRetention, CancellationToken.None);

            await notifications.CreateNotificationAsync(
                userId: userId,
                title: IndexFailedBellTitle,
                body: IndexFailedBellBody,
                category: "documents",
                kind: NotificationKind.DocumentIndexFailed,
                cancellationToken: ct);

            logger.LogInformation(
                "{Origin}: the index-failed bell for document {DocumentId} went to user {UserId}.",
                origin, documentId, userId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(
                "{Origin}: the index-failed bell for document {DocumentId} was not created ({ExceptionType}).",
                origin, documentId, ex.GetType().Name);
        }
    }

    private async Task<JobOutcome> IndexAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            _logger.LogInformation(
                "Processing RAG indexing job {JobId} for subject {SubjectId}, Attempt {Attempt}, CorrelationId {CorrelationId}",
                job.JobId, job.SubjectId, job.Attempt, job.CorrelationId);

            // Parse payload to get indexing parameters
            var payload = ParsePayload(job.Payload);
            if (payload == null || string.IsNullOrEmpty(payload.DriveId) || string.IsNullOrEmpty(payload.ItemId))
            {
                _logger.LogError("Invalid payload for RAG indexing job {JobId}", job.JobId);
                _telemetry.RecordRagIndexingJobFailure("invalid_payload");
                return JobOutcome.Poisoned(job.JobId, JobType, "Invalid job payload", job.Attempt, stopwatch.Elapsed);
            }

            _logger.LogDebug(
                "Processing RAG indexing for file {FileName} (DriveId: {DriveId}, ItemId: {ItemId})",
                payload.FileName, payload.DriveId, payload.ItemId);

            // Build idempotency key - per ADR-004 pattern: rag-index-{driveId}-{itemId}
            var idempotencyKey = job.IdempotencyKey;
            if (string.IsNullOrEmpty(idempotencyKey))
            {
                idempotencyKey = $"rag-index-{payload.DriveId}-{payload.ItemId}";
            }

            // Check idempotency - prevent duplicate processing
            if (await _idempotencyService.IsEventProcessedAsync(idempotencyKey, ct))
            {
                _logger.LogInformation(
                    "File {FileName} already indexed (idempotency key: {IdempotencyKey})",
                    payload.FileName, idempotencyKey);

                _telemetry.RecordRagIndexingJobSkippedDuplicate();
                stopwatch.Stop();
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            // Try to acquire processing lock
            if (!await _idempotencyService.TryAcquireProcessingLockAsync(idempotencyKey, TimeSpan.FromMinutes(10), ct))
            {
                _logger.LogWarning(
                    "Could not acquire processing lock for file {FileName} (idempotency key: {IdempotencyKey})",
                    payload.FileName, idempotencyKey);

                // Return success to prevent retry - another instance is processing
                _telemetry.RecordRagIndexingJobSkippedDuplicate();
                stopwatch.Stop();
                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }

            try
            {
                // #1510 (unified-access-control-r2 task 177): a producer that knows the document but sent no parent — the
                // relocation after a secure transition, an Office new-item save, the post-analysis re-index — would write
                // chunks with no parent, and the document would drop out of record search and parent-scoped RAG. Recover
                // the parent from the document row (the derivation Send-to-Index uses).
                //
                // GitHub #3223: the chunks' parent is REPLACED only when it was decided here — a parent in the payload, or the
                // resolver's answer about the row (a decided "none", including its fail-closed secure-state answer, clears
                // the old parent). A payload that names neither a parent nor a document decided nothing and leaves the stored
                // parent alone. A row that cannot be read decides nothing either, and writing "no parent" from it would
                // un-file the document with the job reported as a success: the job fails instead, so it is retried.
                var parentEntity = payload.ParentEntity;
                var replaceParent = parentEntity is not null;
                if (parentEntity is null && !string.IsNullOrEmpty(payload.DocumentId))
                {
                    var decision = await _parentResolver.DecideAsync(payload.DocumentId, ct);
                    if (decision.RowUnreadable)
                    {
                        _logger.LogWarning(
                            "RAG indexing job {JobId}: document {DocumentId}'s row could not be read, so its parent is undecided; failing the job to retry.",
                            job.JobId, payload.DocumentId);
                        _telemetry.RecordRagIndexingJobFailure("parent_undecided");
                        return JobOutcome.Failure(
                            job.JobId, JobType,
                            "The document's parent could not be decided (its row could not be read)",
                            job.Attempt, stopwatch.Elapsed);
                    }

                    parentEntity = decision.Parent;

                    // bff-performance-r1 task 030 review: a first index (the attach route) replaces the parent only when the row
                    // names a record (a fail-closed "none" about a named record still clears it). A row that names nothing
                    // leaves the chunks' parent alone, so a parent another index of the same new file already wrote (the
                    // wizard's, #3299) is not cleared. Every other producer keeps the #3223 rule.
                    replaceParent = !payload.FirstIndex || parentEntity is not null || decision.Named.Count > 0;
                    if (parentEntity is not null)
                    {
                        _logger.LogInformation(
                            "RAG indexing job {JobId}: no parent in the payload; document {DocumentId} is filed under {ParentType} {ParentId}.",
                            job.JobId, payload.DocumentId, parentEntity.EntityType, parentEntity.EntityId);
                    }
                }

                // Build the file index request. It names no index (task 041, FR-40): the file lands in the content
                // type's index whatever the payload, the document, its parent or the parent's business unit names.
                var request = new FileIndexRequest
                {
                    TenantId = payload.TenantId,
                    DriveId = payload.DriveId,
                    ItemId = payload.ItemId,
                    FileName = payload.FileName,
                    DocumentId = payload.DocumentId,
                    KnowledgeSourceId = payload.KnowledgeSourceId,
                    KnowledgeSourceName = payload.KnowledgeSourceName,
                    Metadata = payload.Metadata,
                    ParentEntity = parentEntity,
                    ReplaceParentEntity = replaceParent,
                };

                // Call FileIndexingService using app-only authentication.
                var result = await _fileIndexingService.IndexFileAppOnlyAsync(request, ct);

                if (!result.Success)
                {
                    _logger.LogError(
                        "RAG indexing failed for file {FileName}: {Error}",
                        payload.FileName, result.ErrorMessage);

                    // Check if this is a permanent or transient failure
                    if (IsPermanentFailure(result.ErrorMessage))
                    {
                        _telemetry.RecordRagIndexingJobFailure("permanent_failure");
                        return JobOutcome.Poisoned(
                            job.JobId, JobType,
                            $"RAG indexing failed: {result.ErrorMessage}",
                            job.Attempt, stopwatch.Elapsed);
                    }

                    // Transient failure - allow retry
                    _telemetry.RecordRagIndexingJobFailure("transient_failure");
                    return JobOutcome.Failure(
                        job.JobId, JobType,
                        result.ErrorMessage ?? "RAG indexing failed",
                        job.Attempt, stopwatch.Elapsed);
                }

                // Mark as processed
                await _idempotencyService.MarkEventAsProcessedAsync(
                    idempotencyKey,
                    TimeSpan.FromDays(7), // Keep record for 7 days
                    ct);

                if (result.Skipped)
                {
                    // Deliberately not indexed (E-Billing Output Files container, ebilling-r1 FR-16): the job is done,
                    // but nothing was indexed — no index-status stamp and no indexing-success telemetry.
                    _logger.LogInformation(
                        "RAG indexing job {JobId}: {FileName} was not indexed ({SkipReason})",
                        job.JobId, payload.FileName, result.SkipReason);
                    return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
                }

                // Update Dataverse tracking fields when DocumentId is provided
                // Same pattern as RagEndpoints.cs manual indexing.
                // R3 FR-3H3.2 dual-write: set new sprk_searchindexcompletedon AND keep legacy
                // sprk_searchindexed=true + sprk_searchindexedon for the transition window
                // (R3 + one sprint per spec assumption line 366). Removal deferred to R4.
                if (!string.IsNullOrEmpty(payload.DocumentId))
                {
                    try
                    {
                        var completedAt = DateTime.UtcNow;
                        // FR-26 / G-9, task 041: stamp the index the file actually landed in — the single
                        // canonical default from ISearchIndexNameResolver.GetDefaultIndexName() (AiSearchOptions.
                        // KnowledgeIndexName). This closes the read/write split-brain: the stamp no
                        // longer reads the deprecated Analysis:SharedIndexName.
                        var stampedIndexName = _searchIndexNameResolver.GetDefaultIndexName();
                        var updateRequest = new UpdateDocumentRequest
                        {
                            // New canonical lifecycle marker (R3+)
                            SearchIndexCompletedOn = completedAt,
                            // Legacy dual-write (preserved during transition)
                            SearchIndexed = true,
                            SearchIndexedOn = completedAt,
                            // Index routing (canonical single setting per FR-26)
                            SearchIndexName = stampedIndexName
                        };

                        await _documentService.UpdateDocumentAsync(payload.DocumentId, updateRequest, ct);

                        _logger.LogInformation(
                            "Updated Dataverse search index tracking for document {DocumentId}: SearchIndexCompletedOn={CompletedAt}, SearchIndexed=true (dual-write), IndexName={IndexName}",
                            payload.DocumentId, completedAt, stampedIndexName);
                    }
                    catch (Exception ex)
                    {
                        // Log but don't fail - indexing succeeded, Dataverse update is non-critical
                        _logger.LogWarning(ex,
                            "Failed to update Dataverse search index tracking for document {DocumentId}: {Error}. Indexing was successful.",
                            payload.DocumentId, ex.Message);
                    }
                }

                _telemetry.RecordRagIndexingJobSuccess(stopwatch.Elapsed, result.ChunksIndexed);

                _logger.LogInformation(
                    "RAG indexing job {JobId} completed in {Duration}ms for file {FileName}, {ChunksIndexed} chunks indexed",
                    job.JobId, stopwatch.ElapsedMilliseconds, payload.FileName, result.ChunksIndexed);

                return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
            }
            finally
            {
                // Always release the lock
                await _idempotencyService.ReleaseProcessingLockAsync(idempotencyKey, ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "RAG indexing job {JobId} failed: {Error}", job.JobId, ex.Message);

            // Check for retryable vs permanent failures
            var isRetryable = IsRetryableException(ex);
            _telemetry.RecordRagIndexingJobFailure(isRetryable ? "transient_error" : "permanent_error");

            if (isRetryable)
            {
                return JobOutcome.Failure(job.JobId, JobType, ex.Message, job.Attempt, stopwatch.Elapsed);
            }

            // Permanent failure
            return JobOutcome.Poisoned(job.JobId, JobType, ex.Message, job.Attempt, stopwatch.Elapsed);
        }
    }

    private RagIndexingJobPayload? ParsePayload(JsonDocument? payload)
    {
        if (payload == null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<RagIndexingJobPayload>(payload, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse RAG indexing job payload");
            return null;
        }
    }

    /// <summary>
    /// Determines if the failure is permanent (should not retry).
    /// </summary>
    private static bool IsPermanentFailure(string? errorMessage)
    {
        if (string.IsNullOrEmpty(errorMessage))
            return false;

        // Permanent failures that should not be retried. A failed container check (the file is not in a container its document
        // may use) fails the same way on every delivery: the pointer does not change between attempts.
        return errorMessage.Contains(FileIndexingResult.StorageUnverifiedError, StringComparison.Ordinal) ||
               errorMessage.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
               errorMessage.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
               errorMessage.Contains("extraction failed", StringComparison.OrdinalIgnoreCase) ||
               errorMessage.Contains("empty", StringComparison.OrdinalIgnoreCase) ||
               errorMessage.Contains("Document storage could not be verified", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines if an exception represents a transient failure that should be retried.
    /// </summary>
    private static bool IsRetryableException(Exception ex)
    {
        // HTTP 429 (throttling), 503 (service unavailable), timeouts
        if (ex is HttpRequestException)
        {
            return true;
        }

        // Check for known transient exception types
        var exceptionName = ex.GetType().Name;
        return exceptionName.Contains("Throttling", StringComparison.OrdinalIgnoreCase) ||
               exceptionName.Contains("ServiceUnavailable", StringComparison.OrdinalIgnoreCase) ||
               exceptionName.Contains("Timeout", StringComparison.OrdinalIgnoreCase) ||
               exceptionName.Contains("Transient", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Payload structure for RAG indexing jobs.
/// </summary>
public class RagIndexingJobPayload
{
    /// <summary>
    /// Tenant ID for multi-tenant isolation.
    /// </summary>
    public string TenantId { get; set; } = string.Empty;

    /// <summary>
    /// SharePoint Embedded drive ID.
    /// </summary>
    public string DriveId { get; set; } = string.Empty;

    /// <summary>
    /// SharePoint Embedded item ID.
    /// </summary>
    public string ItemId { get; set; } = string.Empty;

    /// <summary>
    /// File name for display and extension detection.
    /// </summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// Optional Dataverse document ID (sprk_document).
    /// </summary>
    public string? DocumentId { get; set; }

    /// <summary>
    /// Optional knowledge source ID (sprk_analysisknowledge).
    /// </summary>
    public string? KnowledgeSourceId { get; set; }

    /// <summary>
    /// Optional knowledge source display name.
    /// </summary>
    public string? KnowledgeSourceName { get; set; }

    /// <summary>
    /// Optional metadata dictionary for extensibility.
    /// </summary>
    public Dictionary<string, string>? Metadata { get; set; }

    /// <summary>
    /// Optional parent entity context for entity-scoped search.
    /// When provided, enables filtering search results by the business entity
    /// (Matter, Project, Invoice, Account, Contact) that owns this document.
    /// </summary>
    public ParentEntityContext? ParentEntity { get; set; }

    /// <summary>
    /// Source of the indexing request: "EmailAttachment", "DocumentEvent", "Manual", etc.
    /// </summary>
    public string? Source { get; set; }

    /// <summary>
    /// When the job was enqueued.
    /// </summary>
    public DateTimeOffset? EnqueuedAt { get; set; }

    /// <summary>
    /// bff-performance-r1 FR-02: the Entra object id of the person who attached the file, from the validated token of the
    /// attach request. Set only by the document attach route; with <see cref="DocumentId"/> it names who gets the one bell
    /// when the index fails on its final delivery. Null (every other producer, and payloads queued before the change): no bell.
    /// </summary>
    public string? UploaderObjectId { get; set; }

    /// <summary>
    /// bff-performance-r1 task 030 review: the producer knows this is the file's FIRST index (set only by the document attach
    /// route). With no parent in the payload and a document row that names no record, the job then leaves the parent on the
    /// chunks alone instead of clearing it. False (every other producer, and payloads queued before the change): unchanged.
    /// </summary>
    public bool FirstIndex { get; set; }

    // No index name (field-mapping-server-write-path-r1 task 041, FR-40): a payload queued before the change that still
    // carries "searchIndexName" deserializes and the value is ignored.

    // No stale-chunk switch (GitHub #3304): every index removes the file's leftover chunks (FileIndexingService). A
    // payload queued before the change that still carries "ReplaceStaleChunks" deserializes and the value is ignored.
}
