using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Exceptions;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// <see cref="IRelocatedFileIndexing"/> over the EXISTING indexing seams (CLAUDE.md §11: no new indexing pipeline):
/// <see cref="IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync"/> for the new item (the app-only
/// <c>RagIndexing</c> job, its idempotency key and its applicability rules unchanged) and
/// <see cref="IRagService.DeleteSupersededFileChunksAsync"/> for the old item's chunks.
/// </summary>
/// <remarks>
/// <para><b>Two callers.</b> <see cref="ReindexRelocatedFileAsync"/> serves the container relocator (the file moved to a new
/// item). <see cref="RefreshRefiledDocumentIndexAsync"/> serves the email-document filing mirror (word-add-in-r1 task 154):
/// the item stays, only the document's filing changed, so it queues one app-only job whose handler re-reads the parent
/// from the document row, and it deletes no chunks. The Order and Indexes notes below apply to the relocator method
/// only.</para>
/// <para><b>Third caller family.</b> <see cref="IndexBffUploadedDocumentAsync"/> serves the BFF app-only uploads (the external upload
/// routes and the Console intake door, via <c>PostUploadFollowUp</c>) and the document attach route (bff-performance-r1 FR-02, with
/// the uploader for the final-failure bell): one app-only job for a newly written file, nothing deleted.</para>
/// <para><b>Order.</b> The old chunks are removed only after the new item's index job is ENQUEUED (durable on Service
/// Bus). An enqueue that fails or is switched off leaves the old chunks in place and answers pending, so the document is
/// never made unsearchable by a re-index that will not come; the relocator's repeat call retries both steps (the enqueue
/// is idempotent per item, the delete finds nothing the second time).</para>
/// <para><b>Indexes.</b> The old chunks are removed from the index the document was last stamped into
/// (<c>sprk_searchindexname</c>) and from the tenant default — the two places the file pipeline writes them. An index the
/// allow-list no longer admits is unreachable for search as well, so it is skipped and logged.</para>
/// <para><b>Tenant.</b> The same configuration every app-only indexing producer uses (<c>TENANT_ID</c>, else
/// <c>AzureAd:TenantId</c>); none configured = pending, never a guess.</para>
/// <para>Scoped (its enqueuer is Scoped) and registered UNCONDITIONALLY with the enqueuer: the relocator and the mirror that
/// consume it serve unconditionally mapped routes (bff-extensions.md §F.1). With AI off, <see cref="NullRagService"/> answers
/// "nothing is indexed here", which settles the old-chunk step.</para>
/// </remarks>
public sealed class RelocatedFileIndexing : IRelocatedFileIndexing
{
    /// <summary>The <c>Source</c> tag of the index job (telemetry / debugging).</summary>
    internal const string SourceTag = "DocumentRelocation";

    private readonly IPostUploadIndexingEnqueuer _enqueuer;
    private readonly IRagService _rag;
    private readonly IConfiguration _configuration;
    private readonly ILogger<RelocatedFileIndexing> _logger;

    public RelocatedFileIndexing(
        IPostUploadIndexingEnqueuer enqueuer,
        IRagService rag,
        IConfiguration configuration,
        ILogger<RelocatedFileIndexing> logger)
    {
        _enqueuer = enqueuer;
        _rag = rag;
        _configuration = configuration;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<RelocatedFileIndexOutcome> ReindexRelocatedFileAsync(
        RelocatedFileIndexRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var tenantId = _configuration["TENANT_ID"] ?? _configuration["AzureAd:TenantId"];
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return RelocatedFileIndexOutcome.Pending("no tenant id is configured (TENANT_ID / AzureAd:TenantId)");
        }

        // (1) Index the NEW item (app-only: the copy was uploaded by the BFF identity).
        PostUploadIndexingResult enqueued;
        try
        {
            enqueued = await _enqueuer.EnqueueAppOnlyIfApplicableAsync(
                new PostUploadIndexingRequest(
                    TenantId: tenantId,
                    DriveId: request.DriveId,
                    ItemId: request.ItemId,
                    FileName: request.FileName ?? string.Empty,
                    FileSizeBytes: request.FileSizeBytes,
                    ContentType: null,
                    DocumentId: request.DocumentId.ToString("D"),
                    ParentEntity: null,
                    Source: SourceTag,
                    CorrelationId: request.DocumentId.ToString("N")),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[DOCUMENT-RELOCATE] the re-index of document {DocumentId}'s new item could not be enqueued.",
                request.DocumentId);
            return RelocatedFileIndexOutcome.Pending($"the re-index of the new item could not be enqueued ({ex.GetType().Name})");
        }

        string indexed;
        if (enqueued.JobSubmitted)
        {
            indexed = $"re-index of {request.ItemId} enqueued (job {enqueued.JobId})";
        }
        else if (enqueued.FailureReason is { } failure)
        {
            return RelocatedFileIndexOutcome.Pending($"the re-index of the new item could not be enqueued ({failure})");
        }
        else if (enqueued.SkipReason is "FeatureFlagDisabled" or "MissingTenantId" or "MissingSpeIdentifiers")
        {
            // Not a property of the FILE: indexing is switched off or unconfigured. The old chunks stay until it can run.
            return RelocatedFileIndexOutcome.Pending($"the new item was not indexed ({enqueued.SkipReason})");
        }
        else
        {
            // The file itself is not indexable (empty, too large, a non-text type): there is nothing to index for it.
            indexed = $"the new item is not indexable ({enqueued.SkipReason})";
        }

        // (2) Remove the OLD item's chunks.
        var onlyFor = request.OldItemRemoved ? null : request.DocumentId.ToString("D");
        var indexes = new List<string?> { null };
        if (!string.IsNullOrWhiteSpace(request.PreviousSearchIndexName))
        {
            indexes.Insert(0, request.PreviousSearchIndexName.Trim());
        }

        var removed = 0;
        foreach (var index in indexes)
        {
            try
            {
                removed += await _rag.DeleteSupersededFileChunksAsync(tenantId, request.OldItemId, onlyFor, index, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (FeatureDisabledException)
            {
                // AI search is off in this deployment: nothing was ever indexed, so nothing is stale.
                return RelocatedFileIndexOutcome.Done($"{indexed}; no RAG index in this deployment");
            }
            catch (SdapProblemException ex) when (ex.Code == "INDEX_NOT_ALLOWED")
            {
                _logger.LogWarning(
                    "[DOCUMENT-RELOCATE] index {Index} is not on the allow-list; the old item {OldItem}'s chunks there are "
                    + "unreachable for search and are left (document {DocumentId}).", index, request.OldItemId, request.DocumentId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "[DOCUMENT-RELOCATE] the old item {OldItem}'s chunks could not be removed from {Index} (document {DocumentId}).",
                    request.OldItemId, index ?? "(tenant-default)", request.DocumentId);
                return RelocatedFileIndexOutcome.Pending(
                    $"{indexed}; the old item's chunks could not be removed from {index ?? "the tenant default index"} ({ex.GetType().Name})");
            }
        }

        _logger.LogInformation(
            "[DOCUMENT-RELOCATE] index re-keyed: document {DocumentId} {OldItem} -> {NewItem}; {Indexed}; {Removed} old chunk(s) "
            + "removed ({Scope}).", request.DocumentId, request.OldItemId, request.ItemId, indexed, removed,
            request.OldItemRemoved ? "all" : "this document's");
        return RelocatedFileIndexOutcome.Done(
            $"{indexed}; {removed} chunk(s) of the old item removed ({(request.OldItemRemoved ? "all" : "this document's")})");
    }

    /// <inheritdoc />
    public async Task<RelocatedFileIndexOutcome> RefreshRefiledDocumentIndexAsync(
        RefiledDocumentIndexRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var tenantId = _configuration["TENANT_ID"] ?? _configuration["AzureAd:TenantId"];
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return RelocatedFileIndexOutcome.Pending("no tenant id is configured (TENANT_ID / AzureAd:TenantId)");
        }

        // The item did not move: only the index job is enqueued (it re-reads the row's parent when it runs); no chunk is deleted.
        PostUploadIndexingResult enqueued;
        try
        {
            enqueued = await _enqueuer.EnqueueAppOnlyIfApplicableAsync(
                new PostUploadIndexingRequest(
                    TenantId: tenantId,
                    DriveId: request.DriveId,
                    ItemId: request.ItemId,
                    FileName: request.FileName ?? string.Empty,
                    FileSizeBytes: null,
                    ContentType: null,
                    DocumentId: request.DocumentId.ToString("D"),
                    ParentEntity: null,
                    Source: request.Source,
                    CorrelationId: request.DocumentId.ToString("N"),
                    VersionDiscriminator: request.VersionDiscriminator),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[DOCUMENT-REFILE] the index refresh of document {DocumentId} could not be enqueued.",
                request.DocumentId);
            return RelocatedFileIndexOutcome.Pending($"the index refresh could not be enqueued ({ex.GetType().Name})");
        }

        if (enqueued.JobSubmitted)
        {
            return RelocatedFileIndexOutcome.Done($"index refresh of {request.ItemId} enqueued (job {enqueued.JobId})");
        }

        if (enqueued.FailureReason is { } failure)
        {
            return RelocatedFileIndexOutcome.Pending($"the index refresh could not be enqueued ({failure})");
        }

        if (enqueued.SkipReason is "FeatureFlagDisabled" or "MissingTenantId" or "MissingSpeIdentifiers")
        {
            return RelocatedFileIndexOutcome.Pending($"the document was not re-indexed ({enqueued.SkipReason})");
        }

        // The file itself is not indexable (empty, too large, a non-text type): there is nothing to refresh for it.
        return RelocatedFileIndexOutcome.Done($"the document is not indexable ({enqueued.SkipReason})");
    }

    /// <inheritdoc />
    public async Task<RelocatedFileIndexOutcome> IndexBffUploadedDocumentAsync(
        UploadedDocumentIndexRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Identical to what the shared post-upload follow-up always sent: no tenant configured is passed as "" and the enqueuer
        // skips it (MissingTenantId, a skip not a failure), the ParentEntity is null (the app-only handler resolves the governing
        // parent from the document row), and no VersionDiscriminator (a new file's own item key is the idempotency key).
        PostUploadIndexingResult enqueued;
        try
        {
            enqueued = await _enqueuer.EnqueueAppOnlyIfApplicableAsync(
                new PostUploadIndexingRequest(
                    TenantId: string.IsNullOrWhiteSpace(request.CallerTenantId)
                        ? _configuration["TENANT_ID"] ?? _configuration["AzureAd:TenantId"] ?? ""
                        : request.CallerTenantId,
                    DriveId: request.DriveId,
                    ItemId: request.ItemId,
                    FileName: request.FileName,
                    FileSizeBytes: request.FileSizeBytes,
                    ContentType: request.ContentType,
                    DocumentId: request.DocumentId,
                    ParentEntity: null,
                    Source: request.Source,
                    CorrelationId: request.CorrelationId,
                    UploaderObjectId: request.UploaderObjectId,
                    FirstIndex: request.FirstIndex),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Debug, not Warning: the outcome below carries the exception type to the caller (PostUploadFollowUp), which logs the one Warning.
            _logger.LogDebug(ex, "[UPLOAD-INDEX] the index job of uploaded document {DocumentId} could not be enqueued.",
                request.DocumentId);
            return RelocatedFileIndexOutcome.Pending($"the index job could not be enqueued ({ex.GetType().Name})");
        }

        if (enqueued.FailureReason is { } failure)
        {
            // The production enqueuer reports its own failure as a result rather than throwing: the reason is the detail.
            // The upload has no repeat call, and none is needed: the document row exists with no sprk_searchindexcompletedon,
            // which is what UnindexedDocumentCatchUpJob selects (task 043, GitHub #3657), so the refused enqueue is repeated there.
            return RelocatedFileIndexOutcome.Pending(failure);
        }

        // Enqueued, or skipped (indexing off, no tenant, or the file is not indexable): neither is a failure of this upload,
        // and the upload has no repeat call to retry with, so both are settled.
        return RelocatedFileIndexOutcome.Done(enqueued.JobSubmitted
            ? $"index job of {request.ItemId} enqueued (job {enqueued.JobId})"
            : $"not indexed ({enqueued.SkipReason})");
    }
}
