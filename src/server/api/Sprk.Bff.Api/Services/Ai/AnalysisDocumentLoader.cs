using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Handles document loading, text extraction, and analysis caching for the analysis pipeline.
/// Extracted from AnalysisOrchestrationService to reduce constructor dependency count (ADR-010).
/// </summary>
public class AnalysisDocumentLoader
{
    private readonly IAnalysisDataverseService _analysisService;
    private readonly IDocumentDataverseService _documentService;
    private readonly ISpeFileOperations _speFileStore;
    private readonly Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver _containerResolver;
    private readonly ITextExtractor _textExtractor;
    private readonly ITenantCache _cache;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<AnalysisDocumentLoader> _logger;

    // ITenantCache resource name (FR-05 redis remediation r1). Final on-wire key:
    // spaarke:tenant:{tenantId}:document-analysis:{analysisId}:v1
    private const string CacheResource = "document-analysis";
    private const int CacheVersion = 1;

    /// <summary>
    /// TTL for cached analysis entries. Entries expire after 2 hours of inactivity.
    /// </summary>
    private static readonly TimeSpan AnalysisCacheTtl = TimeSpan.FromHours(2);

    public AnalysisDocumentLoader(
        IAnalysisDataverseService analysisService,
        IDocumentDataverseService documentService,
        ISpeFileOperations speFileStore,
        Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver containerResolver,
        ITextExtractor textExtractor,
        ITenantCache cache,
        IHttpContextAccessor httpContextAccessor,
        ILogger<AnalysisDocumentLoader> logger)
    {
        _analysisService = analysisService;
        _documentService = documentService;
        _speFileStore = speFileStore;
        _containerResolver = containerResolver ?? throw new ArgumentNullException(nameof(containerResolver));
        _textExtractor = textExtractor;
        _cache = cache;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
    }

    /// <summary>
    /// Resolve the current request's tenantId from JWT claims for ITenantCache scoping (FR-05).
    /// Falls back to "system" sentinel when no HttpContext is available (e.g., background job
    /// reload of a persisted analysis); justified as system-level NFR-08 exception because the
    /// underlying analysis record itself is keyed by Guid and re-loadable from Dataverse on miss.
    /// </summary>
    private string ResolveTenantIdForCache()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (user == null) return "system";
        return user.FindFirst("tid")?.Value
            ?? user.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value
            ?? "system";
    }

    /// <summary>
    /// Store an analysis model in Redis via ITenantCache with 2-hour TTL.
    /// </summary>
    public async Task CacheAnalysisAsync(Guid analysisId, AnalysisInternalModel analysis)
    {
        var entry = new AnalysisCacheEntry
        {
            AnalysisId = analysisId,
            DocumentId = analysis.DocumentId,
            DocumentText = analysis.DocumentText,
            Status = analysis.Status,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var tenantId = ResolveTenantIdForCache();
        await _cache.SetAsync(
            tenantId, CacheResource, analysisId.ToString(), CacheVersion, entry, AnalysisCacheTtl);
    }

    /// <summary>
    /// Try to retrieve a cached analysis entry from Redis.
    /// Returns null on cache miss.
    /// </summary>
    public async Task<AnalysisCacheEntry?> GetCachedAnalysisAsync(Guid analysisId)
    {
        var tenantId = ResolveTenantIdForCache();
        return await _cache.GetAsync<AnalysisCacheEntry>(
            tenantId, CacheResource, analysisId.ToString(), CacheVersion);
    }

    /// <summary>
    /// Extract text from a document stored in SharePoint Embedded.
    /// Downloads the file APP-ONLY and uses TextExtractor to extract readable text.
    /// </summary>
    /// <remarks>
    /// unified-access-control-r2 task 171 (owner round 69 — broker-only). Every caller authorized the caller on this
    /// document first (the analysis filters, the chat filter, the Compose profile's write gate), so the bytes are read
    /// as the BFF identity — after the document-pointer check, because the row's pointer is followed as the
    /// application. It used to read OBO, which SPE answers only for a caller holding a role on the container: an
    /// analysis of any document on a secure record (no members by design) extracted nothing.
    /// </remarks>
    public async Task<string> ExtractDocumentTextAsync(
        DocumentEntity document,
        CancellationToken cancellationToken) =>
        (await ReadDocumentTextAsync(document, cancellationToken)).Text;

    /// <summary>
    /// <see cref="ExtractDocumentTextAsync"/>, and whether the text is the document's own (#5051): when the file could not be read,
    /// <see cref="ExtractDocumentTextAsync"/> answers a sentence saying so, which a caller that can fail must not analyse as the document.
    /// </summary>
    internal async Task<DocumentTextRead> ReadDocumentTextAsync(
        DocumentEntity document,
        CancellationToken cancellationToken)
    {
        // Check if document has SPE file reference
        var hasValidGraphIds = !string.IsNullOrEmpty(document.GraphDriveId) && !string.IsNullOrEmpty(document.GraphItemId);
        if (!hasValidGraphIds)
        {
            _logger.LogWarning(
                "Document {DocumentId} has no SPE file reference (HasFile={HasFile}, DriveId={DriveId}, ItemId={ItemId})",
                document.Id, document.HasFile, document.GraphDriveId, document.GraphItemId);

            return DocumentTextRead.NotRead($"[Document: {ModelFileName.Of(document.Name)}]\n\nNo file content available for this document.");
        }

        // Check if file type is supported for extraction
        var fileName = document.FileName ?? document.Name ?? "unknown";
        var extension = Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty;

        if (!_textExtractor.IsSupported(extension))
        {
            _logger.LogWarning(
                "File type {Extension} is not supported for text extraction (Document: {DocumentId})",
                extension, document.Id);

            return DocumentTextRead.NotRead($"[Document: {ModelFileName.Of(document.Name)}]\n\nFile type '{extension}' is not supported for text extraction.");
        }

        try
        {
            // Task 171: followed AS THE APPLICATION, so the pointer must name a container this document may use.
            if (!await _containerResolver.IsDocumentPointerContainerAllowedAsync(
                    document.Id, document.GraphDriveId, document.GraphItemId, cancellationToken))
            {
                return DocumentTextRead.Faulted($"[Document: {ModelFileName.Of(document.Name)}]\n\nThe document's file in storage could not be verified.");
            }

            _logger.LogInformation(
                "Downloading document {DocumentId} from SPE (Drive={DriveId}, Item={ItemId}, FileName={FileName})",
                document.Id, document.GraphDriveId, document.GraphItemId, fileName);

            // Fetch file metadata to get ETag for cache key (ADR-009: Redis-first caching).
            string? etag = null;
            try
            {
                var metadata = await _speFileStore.GetFileMetadataAsync(
                    document.GraphDriveId!,
                    document.GraphItemId!,
                    cancellationToken);
                etag = metadata?.ETag;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to get file metadata for ETag (Document {DocumentId}), proceeding without text extraction cache",
                    document.Id);
            }

            // Download file from SharePoint Embedded app-only (task 171)
            using var fileStream = await _speFileStore.DownloadFileAsync(
                document.GraphDriveId!,
                document.GraphItemId!,
                cancellationToken);

            if (fileStream == null)
            {
                _logger.LogWarning("Failed to download document {DocumentId} from SPE - stream is null", document.Id);
                return DocumentTextRead.Faulted($"[Document: {ModelFileName.Of(document.Name)}]\n\nFailed to download file from storage.");
            }

            var streamLength = fileStream.CanSeek ? fileStream.Length : -1;
            _logger.LogInformation(
                "Downloaded document {DocumentId}, stream length: {StreamLength} bytes, extracting text from {FileName}",
                document.Id, streamLength, fileName);

            // Extract text using TextExtractor with Redis cache support (ADR-009).
            var extractionResult = await _textExtractor.ExtractAsync(
                fileStream, fileName, document.GraphDriveId, document.GraphItemId, etag, cancellationToken);

            _logger.LogInformation(
                "Extraction result for {DocumentId}: Success={Success}, Method={Method}, TextLength={TextLength}, Error={Error}",
                document.Id, extractionResult.Success, extractionResult.Method,
                extractionResult.Text?.Length ?? 0, extractionResult.ErrorMessage ?? "none");

            if (!extractionResult.Success)
            {
                _logger.LogWarning(
                    "Text extraction failed for document {DocumentId}: {Error}",
                    document.Id, extractionResult.ErrorMessage);

                return DocumentTextRead.Faulted($"[Document: {ModelFileName.Of(document.Name)}]\n\nText extraction failed: {extractionResult.ErrorMessage}");
            }

            if (extractionResult.IsVisionRequired)
            {
                _logger.LogInformation(
                    "Document {DocumentId} is an image file requiring vision model processing",
                    document.Id);

                return DocumentTextRead.NotRead($"[Document: {ModelFileName.Of(document.Name)}]\n\n[Image file - vision analysis not yet integrated for Analysis feature]");
            }

            _logger.LogInformation(
                "Successfully extracted {CharCount} characters from document {DocumentId} via {Method}",
                extractionResult.Text?.Length ?? 0, document.Id, extractionResult.Method);

            return new DocumentTextRead(extractionResult.Text ?? string.Empty, IsDocumentText: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error extracting text from document {DocumentId}", document.Id);
            return DocumentTextRead.Faulted($"[Document: {ModelFileName.Of(document.Name)}]\n\nError extracting text: {ex.Message}");
        }
    }

    /// <summary>
    /// Get an analysis from the Redis cache, or reload it from Dataverse if cache miss.
    /// This is the "lite" version that does NOT extract document text (no HttpContext needed).
    /// Suitable for GET, save, and export operations that only need the persisted analysis data.
    /// </summary>
    /// <remarks>
    /// ai-advanced-capabilities-analysis-hub-r1 task 064 (spec §13.5 / FR-22, ADR-040 Path A):
    /// this loader no longer reads <c>sprk_chathistory</c> off the <c>sprk_analysis</c> record.
    /// The transcript store-of-record is Cosmos (via <c>ChatEndpoints</c> sessions bound to the
    /// analysis, resolved client-side through <c>GET /api/ai/chat/sessions/by-analysis/{id}</c> —
    /// task 031); this endpoint returns only the anchor + outputs. <see cref="AnalysisInternalModel.ChatHistory"/>
    /// therefore stays at its default empty array for every caller of this method (GET, save,
    /// export) — none of the three read chat history off the Dataverse record any more (verified:
    /// SaveWorkingDocumentAsync uses only WorkingDocument; ExportAnalysisAsync's ExportContext never
    /// referenced ChatHistory even before this change; GetAnalysisAsync's ChatHistory projection is
    /// unconsumed by any live client — WorkspacePane/AnalysisHubWidget read the Cosmos-backed
    /// by-analysis session endpoint instead). See notes/task-064-chathistory-read-drop.md.
    /// </remarks>
    public async Task<AnalysisInternalModel> GetOrReloadFromDataverseAsync(
        Guid analysisId,
        CancellationToken cancellationToken)
    {
        var cached = await GetCachedAnalysisAsync(analysisId);
        if (cached != null)
        {
            return new AnalysisInternalModel
            {
                Id = cached.AnalysisId,
                DocumentId = cached.DocumentId,
                DocumentText = cached.DocumentText,
                Status = cached.Status,
            };
        }

        _logger.LogInformation("Analysis {AnalysisId} not in cache, loading from Dataverse (lite)", analysisId);

        var record = await _analysisService.GetAnalysisAsync(analysisId.ToString(), cancellationToken)
            ?? throw new KeyNotFoundException($"Analysis {analysisId} not found in Dataverse");

        var analysis = new AnalysisInternalModel
        {
            Id = analysisId,
            DocumentId = record.DocumentId,
            DocumentName = record.Name ?? "Analysis",
            ActionId = Guid.Empty,
            Status = "Completed",
            WorkingDocument = record.WorkingDocument,
            StartedOn = record.CreatedOn,
            CompletedOn = record.ModifiedOn,
        };

        await CacheAnalysisAsync(analysisId, analysis);

        _logger.LogInformation(
            "Loaded analysis {AnalysisId} from Dataverse (lite): {DocChars} chars (chat history sourced from Cosmos, not Dataverse — task 064)",
            analysisId, record.WorkingDocument?.Length ?? 0);

        return analysis;
    }

    /// <summary>
    /// Get a document from Dataverse by ID.
    /// Exposes the underlying IDocumentDataverseService.GetDocumentAsync for callers that need
    /// document metadata without the full text extraction pipeline.
    /// </summary>
    public Task<DocumentEntity?> GetDocumentAsync(string documentId, CancellationToken cancellationToken)
    {
        return _documentService.GetDocumentAsync(documentId, cancellationToken);
    }

    /// <summary>
    /// Build a default system prompt for resumed analysis sessions.
    /// </summary>
    internal static string BuildDefaultSystemPrompt()
    {
        return """
            You are an AI assistant helping to analyze and discuss documents.

            ## Instructions
            - Provide helpful, accurate responses to questions about the document
            - Use the document content as your primary source of information
            - If asked to modify or update the analysis, provide the complete updated content
            - Format responses in clear, readable Markdown
            - Be concise but thorough in your answers

            ## Output Format
            Provide your response in Markdown format with appropriate headings and structure.
            """;
    }
}

/// <summary>What <see cref="AnalysisDocumentLoader.ReadDocumentTextAsync"/> read.</summary>
/// <param name="Text">The document's text, or a sentence saying why it could not be read.</param>
/// <param name="IsDocumentText">Whether <paramref name="Text"/> is the document's own text.</param>
/// <param name="IsFault">Not read because storage or the extraction failed, which may be temporary; otherwise the document itself has no usable text.</param>
internal readonly record struct DocumentTextRead(string Text, bool IsDocumentText, bool IsFault = false)
{
    /// <summary>The document itself cannot give text (no file, an unsupported type, an image): a retry answers the same.</summary>
    internal static DocumentTextRead NotRead(string reason) => new(reason, IsDocumentText: false);

    /// <summary>The storage read or the extraction failed. Its cause is not known here: the extractor reports an outage and a damaged file alike.</summary>
    internal static DocumentTextRead Faulted(string reason) => new(reason, IsDocumentText: false, IsFault: true);
}
