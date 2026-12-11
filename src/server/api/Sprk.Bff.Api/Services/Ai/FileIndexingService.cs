using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Implementation of unified RAG file indexing with multiple entry points.
/// All entry points converge to the same internal pipeline for consistent results.
/// </summary>
/// <remarks>
/// <para>
/// Pipeline flow:
/// 1. Download file (entry point specific) or use provided content
/// 2. Extract text via ITextExtractor
/// 3. Chunk text via ITextChunkingService
/// 4. Build KnowledgeDocument objects for each chunk
/// 5. Batch index via IRagService.IndexDocumentsBatchAsync
/// 6. Return FileIndexingResult with statistics
/// </para>
/// </remarks>
public sealed class FileIndexingService : IFileIndexingService
{
    private readonly ISpeFileOperations _speFileOperations;
    private readonly ITextExtractor _textExtractor;
    private readonly ITextChunkingService _chunkingService;
    private readonly IRagService _ragService;
    private readonly ILogger<FileIndexingService> _logger;
    private readonly RecordContainerResolver _containerResolver;
    private readonly DocumentMatterTypeResolver _matterTypeResolver;
    private readonly IGenericEntityService? _dataverse;

    // internal: RagIndexingJobHandler reads the same two columns before and after an index (GitHub #3667).
    internal const string DocumentTable = "sprk_document";
    internal const string OrganizationColumn = "sprk_extractorganization";
    internal const string PeopleColumn = "sprk_extractpeople";

    /// <summary>
    /// The <see cref="FileIndexingResult.SkipReason"/> for a file in a container that is never indexed. This service skips no container
    /// since ebilling-r1 task 092 retired <c>Finance:EbillingOutputContainerId</c> (export files are Stored Files, never SPE documents);
    /// the reason stays part of the skip contract the indexing callers report through.
    /// </summary>
    public const string NonIndexedContainerReason = "container_not_indexed";

    /// <summary>
    /// Initializes a new instance of the <see cref="FileIndexingService"/> class.
    /// </summary>
    /// <param name="speFileOperations">File operations for SPE access.</param>
    /// <param name="textExtractor">Text extraction service.</param>
    /// <param name="chunkingService">Text chunking service.</param>
    /// <param name="ragService">RAG indexing service.</param>
    /// <param name="logger">Logger for diagnostic output.</param>
    /// <param name="containerResolver">
    /// Verifies a <c>sprk_document</c> row's pointer before the app-only download (unified-access-control-r2 task 166 r1).
    /// </param>
    /// <param name="matterTypeResolver">
    /// Derives the matter type stamped on every chunk (<c>matterTypeId</c> / <c>matterTypeSourceId</c>) for the Matter Type search filter.
    /// </param>
    /// <param name="dataverse">
    /// Reads the two party columns of the <c>sprk_document</c> row (<c>sprk_extractorganization</c>, <c>sprk_extractpeople</c>) stamped
    /// on every chunk (<c>organizations</c> / <c>people</c>, task 041 FR-19). Registered wherever this service is, so the container
    /// supplies it; left optional only so a caller built without one (a test double) indexes with the party fields unset.
    /// </param>
    public FileIndexingService(
        ISpeFileOperations speFileOperations,
        ITextExtractor textExtractor,
        ITextChunkingService chunkingService,
        IRagService ragService,
        ILogger<FileIndexingService> logger,
        RecordContainerResolver containerResolver,
        DocumentMatterTypeResolver matterTypeResolver,
        IGenericEntityService? dataverse = null)
    {
        _dataverse = dataverse;
        _matterTypeResolver = matterTypeResolver ?? throw new ArgumentNullException(nameof(matterTypeResolver));
        _speFileOperations = speFileOperations;
        _textExtractor = textExtractor;
        _chunkingService = chunkingService;
        _ragService = ragService;
        _logger = logger;
        _containerResolver = containerResolver ?? throw new ArgumentNullException(nameof(containerResolver));
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para><b>Identity (unified-access-control-r2 task 171, owner round 69 — broker-only).</b> A request that names a
    /// <c>sprk_document</c> is indexed APP-ONLY through <see cref="IndexFileAppOnlyAsync"/>, which verifies the row's
    /// pointer first. Every caller that names a document authorized the caller on it before calling (the index-file
    /// route's Targeted filter + the request-to-row hold, send-to-index's per-document Write check, the post-upload
    /// enqueuer after a save the caller was authorized for). The OBO read it used to make worked only for a caller
    /// holding a role on the container, so a secure record's documents were never indexed from the request path.</para>
    /// <para>A request WITHOUT a document id names a drive item that no Dataverse record stands behind, so SPE's answer
    /// for the caller remains the decision and the read stays OBO (task 171 escalation trigger 2 — reported, not
    /// converted).</para>
    /// </remarks>
    public async Task<FileIndexingResult> IndexFileAsync(
        FileIndexRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(request.DocumentId))
        {
            return await IndexFileAppOnlyAsync(request, cancellationToken);
        }

        var stopwatch = Stopwatch.StartNew();

        try
        {
            _logger.LogDebug(
                "Starting OBO file indexing (no document named) for {FileName} (DriveId: {DriveId}, ItemId: {ItemId})",
                request.FileName, request.DriveId, request.ItemId);

            // Download via OBO authentication: no Dataverse record stands behind this item (see remarks).
            await using var stream = await _speFileOperations.DownloadFileAsUserAsync(
                httpContext,
                request.DriveId,
                request.ItemId,
                cancellationToken);

            if (stream is null)
            {
                _logger.LogWarning(
                    "File not found for OBO indexing: {DriveId}/{ItemId}",
                    request.DriveId, request.ItemId);

                return FileIndexingResult.Failed($"File not found: {request.DriveId}/{request.ItemId}");
            }

            // Extract text from file
            var extraction = await _textExtractor.ExtractAsync(
                stream,
                request.FileName,
                cancellationToken);

            if (!extraction.Success || string.IsNullOrWhiteSpace(extraction.Text))
            {
                _logger.LogWarning(
                    "Text extraction failed for {FileName}: {Error}",
                    request.FileName, extraction.ErrorMessage ?? "No text extracted");

                return FileIndexingResult.Failed(extraction.ErrorMessage ?? "Text extraction failed");
            }

            // Use shared pipeline
            return await IndexTextInternalAsync(
                extraction.Text,
                request.FileName,
                request.TenantId,
                request.ItemId,
                request.DocumentId,
                request.KnowledgeSourceId,
                request.KnowledgeSourceName,
                request.Metadata,
                request.ParentEntity,
                request.ReplaceParentEntity,
                stopwatch,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to index file via OBO: {FileName}", request.FileName);

            return new FileIndexingResult
            {
                Success = false,
                ErrorMessage = ex.Message,
                Duration = stopwatch.Elapsed,
                SpeFileId = request.ItemId
            };
        }
    }

    /// <inheritdoc />
    public async Task<FileIndexingResult> IndexFileAppOnlyAsync(
        FileIndexRequest request,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            _logger.LogDebug(
                "Starting app-only file indexing for {FileName} (DriveId: {DriveId}, ItemId: {ItemId})",
                request.FileName, request.DriveId, request.ItemId);

            // task 166 r1 (owner round 21 item 1b): a request that names a sprk_document follows that row's
            // pointer, so the pointer's container is verified before the app-only download (fail closed; an id that
            // is not a GUID is refused). A request with NO document id carries a pointer the server built itself — an
            // orphan file the BFF just uploaded, or the API-key service route — and follows no row.
            if (!string.IsNullOrWhiteSpace(request.DocumentId)
                && !await _containerResolver.IsDocumentPointerContainerAllowedAsync(
                    request.DocumentId, request.DriveId, request.ItemId, cancellationToken))
            {
                return FileIndexingResult.Failed(FileIndexingResult.StorageUnverifiedError);
            }

            // Download via app-only authentication
            await using var stream = await _speFileOperations.DownloadFileAsync(
                request.DriveId,
                request.ItemId,
                cancellationToken);

            if (stream is null)
            {
                _logger.LogWarning(
                    "File not found for app-only indexing: {DriveId}/{ItemId}",
                    request.DriveId, request.ItemId);

                return FileIndexingResult.Failed($"File not found: {request.DriveId}/{request.ItemId}");
            }

            // Extract text from file
            var extraction = await _textExtractor.ExtractAsync(
                stream,
                request.FileName,
                cancellationToken);

            if (!extraction.Success || string.IsNullOrWhiteSpace(extraction.Text))
            {
                _logger.LogWarning(
                    "Text extraction failed for {FileName}: {Error}",
                    request.FileName, extraction.ErrorMessage ?? "No text extracted");

                return FileIndexingResult.Failed(extraction.ErrorMessage ?? "Text extraction failed");
            }

            // Use shared pipeline
            return await IndexTextInternalAsync(
                extraction.Text,
                request.FileName,
                request.TenantId,
                request.ItemId,
                request.DocumentId,
                request.KnowledgeSourceId,
                request.KnowledgeSourceName,
                request.Metadata,
                request.ParentEntity,
                request.ReplaceParentEntity,
                stopwatch,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to index file via app-only: {FileName}", request.FileName);

            return new FileIndexingResult
            {
                Success = false,
                ErrorMessage = ex.Message,
                Duration = stopwatch.Elapsed,
                SpeFileId = request.ItemId
            };
        }
    }

    /// <inheritdoc />
    public async Task<FileIndexingResult> IndexContentAsync(
        ContentIndexRequest request,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            _logger.LogDebug(
                "Starting pre-extracted content indexing for {FileName} ({ContentLength} chars)",
                request.FileName, request.Content.Length);

            if (string.IsNullOrWhiteSpace(request.Content))
            {
                return FileIndexingResult.Failed("Content is empty");
            }

            // Use shared pipeline directly (no download or extraction needed)
            return await IndexTextInternalAsync(
                request.Content,
                request.FileName,
                request.TenantId,
                request.SpeFileId,
                request.DocumentId,
                request.KnowledgeSourceId,
                request.KnowledgeSourceName,
                request.Metadata,
                request.ParentEntity,
                replaceParentEntity: request.ParentEntity is not null,
                stopwatch,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to index pre-extracted content: {FileName}", request.FileName);

            return new FileIndexingResult
            {
                Success = false,
                ErrorMessage = ex.Message,
                Duration = stopwatch.Elapsed,
                SpeFileId = request.SpeFileId
            };
        }
    }

    /// <summary>
    /// Shared pipeline that all entry points converge to.
    /// Handles: chunk → build documents → index batch.
    /// </summary>
    /// <remarks>
    /// field-mapping-server-write-path-r1 task 041 (FR-40): every batch and every trim names no index, so both land in the
    /// tenant-default index (the Shared deployment's, <c>AiSearchOptions.KnowledgeIndexName</c>): the index follows the
    /// content type, never a value a request or a record carries.
    /// </remarks>
    private async Task<FileIndexingResult> IndexTextInternalAsync(
        string text,
        string fileName,
        string tenantId,
        string speFileId,
        string? documentId,
        string? knowledgeSourceId,
        string? knowledgeSourceName,
        Dictionary<string, string>? metadata,
        ParentEntityContext? parentEntity,
        bool replaceParentEntity,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        // Normalize documentId to lowercase. Dataverse GUIDs arrive in inconsistent case
        // depending on the client: Xrm.Page.data.entity.getId() returns "{UPPER}", the
        // Dataverse Web API client typically returns lowercase, and ribbon scripts strip
        // braces but preserve case. Azure AI Search Edm.String filters are case-sensitive,
        // so a Find Similar / chunk lookup keyed on a lowercased GUID would silently miss
        // chunks indexed with an uppercase GUID. Normalize once on write — every downstream
        // path can then assume lowercase.
        documentId = documentId?.ToLowerInvariant();

        // Step 1: Chunk the text
        var chunks = await _chunkingService.ChunkTextAsync(text, null, cancellationToken);

        if (chunks.Count == 0)
        {
            _logger.LogWarning(
                "No chunks generated from content for {FileName}",
                fileName);

            return new FileIndexingResult
            {
                Success = false,
                ErrorMessage = "No chunks generated from content",
                Duration = stopwatch.Elapsed,
                DocumentId = documentId,
                SpeFileId = speFileId
            };
        }

        // Step 2: Build KnowledgeDocument objects for each chunk
        // Always use speFileId as chunk ID base so re-indexing with a documentId
        // overwrites old chunks (instead of creating new ones alongside stale orphans).
        var chunkIdBase = speFileId;
        var fileExtension = Path.GetExtension(fileName)?.TrimStart('.').ToLowerInvariant();
        var now = DateTimeOffset.UtcNow;

        // The matter type of the matter/project the document belongs to, resolved once per document and stamped on every chunk
        // (backs the Matter Type search filter). Never fails indexing: unresolved leaves both fields unset for MatterTypeIndexSyncJob.
        var matterType = await _matterTypeResolver.ResolveAsync(documentId, parentEntity, cancellationToken);

        // The organization and people names the document profile stored on the row (FR-19), read once per document and stamped on every
        // chunk so precedent search can filter by counterparty. Never fails indexing: unread leaves both unset (null, omitted).
        var (organizations, people) = await ReadPartyNamesAsync(documentId, cancellationToken);

        var documents = chunks.Select(chunk => new KnowledgeDocument
        {
            Id = $"{chunkIdBase}_{chunk.Index}",
            TenantId = tenantId,
            DocumentId = documentId,
            SpeFileId = speFileId,
            FileName = fileName,
            FileType = fileExtension,
            Content = chunk.Content,
            ChunkIndex = chunk.Index,
            ChunkCount = chunks.Count,
            KnowledgeSourceId = knowledgeSourceId,
            KnowledgeSourceName = knowledgeSourceName,
            Metadata = metadata is not null
                ? JsonSerializer.Serialize(metadata)
                : null,
            Tags = [], // Required: AI Search index has tags as non-nullable collection
            CreatedAt = now,
            UpdatedAt = now,
            // Parent entity fields for entity-scoped search
            ParentEntityType = parentEntity?.EntityType,
            ParentEntityId = parentEntity?.EntityId,
            ParentEntityName = parentEntity?.EntityName,
            // GitHub #3223: the write is merge-or-upload, which omits a null, so a re-index whose answer is now "no parent" (the
            // document left its record, or the parent decision is withheld) would keep the old parent on every chunk and the
            // document would stay findable under a record it no longer belongs to. The flag sends the three fields as explicit
            // nulls in that case, so the re-index REPLACES them. Only a producer that DECIDED the parent opts in on the request.
            ReplaceParentEntity = replaceParentEntity,
            // A resolved document with no type writes the empty marker, not null: the index write is merge-or-upload, which omits a null,
            // so a null would leave the previous type on the chunk when a re-index finds the matter's type cleared. The Matter Type filter
            // (search.in over record ids) never matches an empty string. Unresolved leaves both fields unset (null, omitted).
            MatterTypeId = matterType.IsResolved ? matterType.MatterTypeId ?? string.Empty : null,
            MatterTypeSourceId = matterType.SourceId,
            // An empty list is written, not omitted: the index write is merge-or-upload, so omitting would keep names a previous profile left.
            Organizations = organizations?.ToList(),
            People = people?.ToList()
        }).ToList();

        // Step 3: Batch index (embeddings generated inside RagService), into the tenant-default index (task 041).
        var results = await _ragService.IndexDocumentsBatchAsync(documents, searchIndexName: null, cancellationToken);

        var successCount = results.Count(r => r.Succeeded);

        // Defensive: when RagService returns an empty result set (no chunks landed), the legacy
        // `successCount == results.Count` check evaluated 0 == 0 => true and silently reported
        // Success with ChunksIndexed=0. Require at least one successful chunk to call this a win.
        var allSucceeded = results.Count > 0 && successCount == results.Count;

        // Log metrics only (no content per ADR-015). TenantId + SpeFileId added for traceability
        // — without these, an "indexed N/M" line cannot be tied to the file in Azure Search.
        _logger.LogInformation(
            "Indexed {FileName} for tenant {TenantId} speFileId={SpeFileId}: {SuccessCount}/{TotalCount} chunks in {Duration}ms",
            fileName, tenantId, speFileId, successCount, results.Count, stopwatch.ElapsedMilliseconds);

        // Task 029 (spaarkeai-word-add-in-r1, owner decision 2026-09-15, option B): a re-index REPLACES the file's
        // chunks. Chunk ids are {speFileId}_{index} and a re-index keeps the item id, so the batch above overwrote
        // chunks 0..N-1 in place — but shorter text would leave the previous index's chunks N..M-1 behind, with the
        // old content, the old parent record and the old document vector (which Find reads). They are removed only
        // AFTER every new chunk is confirmed, and from the SAME index the batch went to, so the file is never
        // without chunks. GitHub #3304: this runs on EVERY index, not only where a caller asked for it — a caller
        // that did not (a bulk sweep without force, /index-file, /enqueue) left the old tail, still findable under
        // the old parent. A first index finds no tail and deletes nothing.
        if (allSucceeded)
        {
            try
            {
                var removed = await _ragService.DeleteChunksBeyondCountAsync(
                    tenantId, speFileId, chunks.Count, searchIndexName: null, cancellationToken);

                _logger.LogInformation(
                    "Replaced previous version's chunks for {FileName} speFileId={SpeFileId}: kept {ChunkCount}, removed {RemovedCount} leftover chunk(s) in {IndexName}",
                    fileName, speFileId, chunks.Count, removed, "(tenant-default)");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The new chunks are in place, so search already answers from the current version; only the
                // leftover tail may remain. Report failure so a retrying caller (the RAG indexing job) runs again; the
                // idempotency key is not marked. LeftoverChunksRemain tells a caller that does not retry (the Office
                // indexing worker) that the document is indexed all the same. The message names the exception TYPE only — never its text — so it can neither leak content
                // (ADR-015) nor trip the handler's permanent-failure words ("not found", "empty", ...).
                _logger.LogWarning(ex,
                    "Indexed {FileName} speFileId={SpeFileId} but could not remove the previous version's leftover chunks in {IndexName}",
                    fileName, speFileId, "(tenant-default)");

                return new FileIndexingResult
                {
                    Success = false,
                    LeftoverChunksRemain = true,
                    ChunksIndexed = successCount,
                    ErrorMessage = $"Indexed {successCount} chunks, but the previous version's leftover chunks could not be removed ({ex.GetType().Name}); retry required",
                    Duration = stopwatch.Elapsed,
                    DocumentId = documentId,
                    SpeFileId = speFileId
                };
            }
        }

        return new FileIndexingResult
        {
            Success = allSucceeded,
            ChunksIndexed = successCount,
            ErrorMessage = allSucceeded
                ? null
                : results.Count == 0
                    ? "RagService returned no index results — pipeline produced zero chunks or all writes were silently dropped"
                    : $"Failed to index {results.Count - successCount} of {results.Count} chunks",
            Duration = stopwatch.Elapsed,
            DocumentId = documentId,
            SpeFileId = speFileId
        };
    }

    /// <summary>
    /// The party names the document profile stored on the <c>sprk_document</c> row, as lists. Both are null ("not read") when there is no
    /// document id, no reader, no row, or the read fails: the chunks then omit the fields and keep what an earlier index wrote. A row
    /// whose columns are null or blank answers two empty lists ("read: none"). Never throws except for cancellation.
    /// </summary>
    /// <remarks>ADR-015: the warning carries the document id and the exception type only; the names are never logged.</remarks>
    private async Task<(List<string>? Organizations, List<string>? People)> ReadPartyNamesAsync(string? documentId, CancellationToken cancellationToken)
    {
        if (_dataverse is null || !Guid.TryParse(documentId, out var id) || id == Guid.Empty)
        {
            return (null, null);
        }

        try
        {
            var row = await _dataverse
                .RetrieveAsync(DocumentTable, id, [OrganizationColumn, PeopleColumn], cancellationToken)
                .ConfigureAwait(false);
            if (row is null)
            {
                return (null, null);
            }

            return (
                ProfilePartyNames.Parse(row.GetAttributeValue<string>(OrganizationColumn)),
                ProfilePartyNames.Parse(row.GetAttributeValue<string>(PeopleColumn)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Party names: document {DocumentId} could not be read ({ExceptionType}); indexing without them.",
                documentId, ex.GetType().Name);
            return (null, null);
        }
    }
}
