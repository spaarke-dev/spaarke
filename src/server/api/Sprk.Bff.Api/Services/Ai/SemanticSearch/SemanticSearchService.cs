using System.Diagnostics;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;

namespace Sprk.Bff.Api.Services.Ai.SemanticSearch;

/// <summary>
/// Implements hybrid semantic search using Azure AI Search with vector and keyword search.
/// Supports RRF (Reciprocal Rank Fusion), vector-only, and keyword-only search modes.
/// </summary>
/// <remarks>
/// <para>
/// Search pipeline:
/// <list type="number">
/// <item>Query preprocessing (IQueryPreprocessor - no-op for R1)</item>
/// <item>Generate query embedding via IOpenAiClient (with caching)</item>
/// <item>Build OData filter via SearchFilterBuilder</item>
/// <item>Execute search in Azure AI Search (hybrid/vector/keyword modes)</item>
/// <item>Result post-processing (IResultPostprocessor - no-op for R1)</item>
/// </list>
/// </para>
/// <para>
/// On embedding failure, falls back to keyword-only search with EMBEDDING_FALLBACK warning.
/// </para>
/// </remarks>
public sealed class SemanticSearchService : ISemanticSearchService
{
    private readonly IKnowledgeDeploymentService _deploymentService;
    private readonly IOpenAiClient _openAiClient;
    private readonly IEmbeddingCache _embeddingCache;
    private readonly IQueryPreprocessor _queryPreprocessor;
    private readonly IResultPostprocessor _resultPostprocessor;
    private readonly IDocumentDataverseService _documentService;
    private readonly ILogger<SemanticSearchService> _logger;

    // GitHub #3488: the time limit for ONE Dataverse enrichment read (since #3500, one batch of documents). The shared Dataverse
    // client waits up to 4 minutes, and the reads run one after another, so a single hung read held the whole search (and the
    // caller) for that long.
    internal static readonly TimeSpan DefaultEnrichmentReadTimeout = TimeSpan.FromSeconds(5);

    // GitHub #3488: the time limit for ALL enrichment reads of one search. A page holds up to 150 rows (scope=all draws a deeper
    // pool), so a per-read limit alone still allows more than one limit's worth when several reads hang. Rows left when it is
    // spent keep their search result without the Dataverse details; the endpoint's caller-scoped document trim still decides
    // whether each row is returned.
    internal static readonly TimeSpan DefaultEnrichmentBudget = TimeSpan.FromSeconds(15);

    // GitHub #3500: how many documents one enrichment read covers. One read per row took a round trip per row (up to 150 for
    // scope=all, about 16 s on DEV); a batch makes that at most 3 queries. A batch that times out or fails costs its rows their
    // details only, so the size also bounds what one slow read loses.
    internal const int EnrichmentBatchSize = 50;

    private readonly TimeSpan _enrichmentReadTimeout;
    private readonly TimeSpan _enrichmentBudget;
    private readonly int _enrichmentBatchSize;

    /// <summary>Test seam: the limits this instance applies, so a test can pin what the public constructor wires.</summary>
    internal (TimeSpan PerRead, TimeSpan Total) EnrichmentLimits => (_enrichmentReadTimeout, _enrichmentBudget);

    // Semantic configuration name from the index definition
    private const string SemanticConfigurationName = "knowledge-semantic-config";

    // Vector field name (3072-dim text-embedding-3-large)
    private const string VectorFieldName = "contentVector3072";

    // Search fields for keyword queries
    // Note: parentEntityname (lowercase 'n') exists in index but not added to search fields yet
    private static readonly string[] SearchFields = ["content", "fileName", "knowledgeSourceName"];

    /// <summary>
    /// Initializes a new instance of the <see cref="SemanticSearchService"/> class.
    /// </summary>
    public SemanticSearchService(
        IKnowledgeDeploymentService deploymentService,
        IOpenAiClient openAiClient,
        IEmbeddingCache embeddingCache,
        IQueryPreprocessor queryPreprocessor,
        IResultPostprocessor resultPostprocessor,
        IDocumentDataverseService documentService,
        ILogger<SemanticSearchService> logger)
        : this(deploymentService, openAiClient, embeddingCache, queryPreprocessor, resultPostprocessor,
            documentService, logger, DefaultEnrichmentReadTimeout, DefaultEnrichmentBudget)
    {
    }

    /// <summary>
    /// Test seam: the same service with its own time limits for each Dataverse enrichment read and for all of them. Not
    /// public, so dependency injection keeps using the public constructor.
    /// </summary>
    internal SemanticSearchService(
        IKnowledgeDeploymentService deploymentService,
        IOpenAiClient openAiClient,
        IEmbeddingCache embeddingCache,
        IQueryPreprocessor queryPreprocessor,
        IResultPostprocessor resultPostprocessor,
        IDocumentDataverseService documentService,
        ILogger<SemanticSearchService> logger,
        TimeSpan enrichmentReadTimeout,
        TimeSpan enrichmentBudget,
        int enrichmentBatchSize = EnrichmentBatchSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(enrichmentBatchSize, 1);
        _enrichmentReadTimeout = enrichmentReadTimeout;
        _enrichmentBudget = enrichmentBudget;
        _enrichmentBatchSize = enrichmentBatchSize;
        _deploymentService = deploymentService;
        _openAiClient = openAiClient;
        _embeddingCache = embeddingCache;
        _queryPreprocessor = queryPreprocessor;
        _resultPostprocessor = resultPostprocessor;
        _documentService = documentService;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<SemanticSearchResponse> SearchAsync(
        SemanticSearchRequest request,
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId, nameof(tenantId));

        var totalStopwatch = Stopwatch.StartNew();
        var embeddingStopwatch = new Stopwatch();
        var searchStopwatch = new Stopwatch();
        var warnings = new List<SearchWarning>();

        var hybridMode = request.Options?.HybridMode ?? HybridSearchMode.Rrf;
        var limit = request.Options?.Limit ?? 20;
        var offset = request.Options?.Offset ?? 0;
        var includeHighlights = request.Options?.IncludeHighlights ?? true;
        var minScore = request.Options?.MinScore ?? 0.0;

        // Associated-only mode: bypass Azure AI Search and query Dataverse directly so
        // just-uploaded documents appear immediately (no indexing lag).
        if (request.AssociatedOnly)
        {
            return await SearchAssociatedOnlyAsync(request, limit, offset, totalStopwatch, cancellationToken);
        }

        _logger.LogDebug(
            "Starting semantic search for tenant {TenantId}, mode={Mode}, query length={QueryLength}",
            tenantId, hybridMode, request.Query?.Length ?? 0);

        try
        {
            // Step 1: Query preprocessing (no-op for R1)
            var preprocessResult = await _queryPreprocessor.ProcessAsync(request, tenantId, cancellationToken);
            var processedRequest = preprocessResult.ProcessedRequest;

            // GitHub #3239 (same defect as record search): a query of just "*" is Azure AI Search's match-all, not text to
            // embed. Embedded, it would go out as "*" plus a query vector — a PURE VECTOR query, on which Azure rejects the
            // highlight option (400). It is treated like the empty query (the Refresh / initial-load path): no embedding.
            var matchAll = MatchAllQuery.IsMatchAll(processedRequest.Query);

            // Step 2: Generate embedding for vector modes
            ReadOnlyMemory<float> queryEmbedding = default;
            var embeddingFailed = false;

            if (hybridMode != HybridSearchMode.KeywordOnly && !matchAll && !string.IsNullOrWhiteSpace(processedRequest.Query))
            {
                embeddingStopwatch.Start();
                try
                {
                    queryEmbedding = await GetEmbeddingWithCacheAsync(processedRequest.Query, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Embedding generation failed, falling back to keyword search");
                    embeddingFailed = true;
                    warnings.Add(new SearchWarning
                    {
                        Code = SearchWarningCode.EmbeddingFallback,
                        Message = "Embedding generation failed. Results from keyword search only."
                    });
                    hybridMode = HybridSearchMode.KeywordOnly;
                }
                embeddingStopwatch.Stop();
            }

            // Step 3: Get SearchClient for tenant.
            //
            // multi-container-multi-index-r1 FR-BFF-07 (part 1): thread the caller-supplied
            // `searchIndexName` from the request DTO through to the resolver. When omitted
            // (null/whitespace), invoke the existing 2-arg overload UNCHANGED to preserve
            // NFR-02 backward-compat — every existing test fixture sets up a 2-arg Moq
            // expression (`GetSearchClientAsync(tenantId, ct)`) which would not match a
            // 3-arg call. The 3-arg overload is reserved for the explicit-index path,
            // where validation against `AiSearchOptions.AllowedIndexes` runs in
            // `KnowledgeDeploymentService` (FR-BFF-02 / NFR-08, delivered by task 010).
            var searchClient = !string.IsNullOrWhiteSpace(request.SearchIndexName)
                ? await _deploymentService.GetSearchClientAsync(tenantId, request.SearchIndexName, cancellationToken)
                : await _deploymentService.GetSearchClientAsync(tenantId, cancellationToken);

            // Step 4: Build filter using SearchFilterBuilder — authors the unconditional
            // `tenantId eq '{tenantId}'` OData predicate per §4D tenant-isolation invariant I2 /
            // FR-29 (customer-provisioning-orchestration-r1). See SearchFilterBuilder.cs
            // (BuildTenantFilter + BuildFilter) — the emitted filter shape is:
            //     tenantId eq '{tenantId}' AND {scope-filter} AND {optional-filters}
            // Inline mention preserved so the tenant-isolation ArchTest (I2) can see the
            // required substring in this call file.
            var filter = SearchFilterBuilder.BuildFilter(
                tenantId,
                processedRequest.Scope,
                processedRequest.EntityType,
                processedRequest.EntityId,
                processedRequest.DocumentIds,
                processedRequest.Filters);

            // GitHub #3306: with no query text to rank by (empty, or "*"), the index returns chunks in index order, so one
            // long document could fill the page. Fetch one row per document instead; the summary below keeps the
            // caller's own filter.
            var hasQueryText = !matchAll && !string.IsNullOrWhiteSpace(processedRequest.Query);
            var indexFilter = hasQueryText ? filter : SearchFilterBuilder.WithOneRowPerDocument(filter);

            // Step 5: Build search options
            searchStopwatch.Start();
            var searchOptions = BuildSearchOptions(
                hybridMode,
                queryEmbedding,
                indexFilter,
                limit,
                offset,
                includeHighlights,
                hasQueryText);

            // Step 6: Execute search
            var searchText = !matchAll && hybridMode != HybridSearchMode.VectorOnly && !string.IsNullOrWhiteSpace(processedRequest.Query)
                ? processedRequest.Query
                : "*";

            // GitHub #3462 review: an index with more than one replica may rank and break ties differently on each, so the
            // pages of one ranked search, and the prefix read below, ask for the same replica. The session id is derived
            // from the search itself, so every page of the same search carries the same one.
            var sessionId = hasQueryText ? RankedSearchSessionId(processedRequest.Query!, indexFilter, hybridMode, limit) : null;
            searchOptions.SessionId = sessionId;

            // GitHub #3462: a ranked search pages by index row (chunk), and a document has several chunks with different
            // scores, so its chunks fall into different pages and the document came back on more than one. Before a page
            // after the first, read which documents the rows before it hold (keys only), and skip those documents on this
            // page. This relies on the same stable-order assumption as offset paging (#3422): the same search returns the
            // same rows in the same order. A failed read fails the request, as a failed page query does; a page that may
            // repeat is never returned instead.
            IReadOnlySet<string>? alreadyPaged = null;
            if (hasQueryText && offset > 0)
            {
                alreadyPaged = await ReadDocumentKeysBeforeAsync(
                    searchClient,
                    searchText,
                    (skip, size) =>
                    {
                        var prefixOptions = BuildSearchOptions(
                            hybridMode, queryEmbedding, indexFilter, limit, skip, includeHighlights, hasQueryText,
                            size, keysOnly: true);
                        prefixOptions.SessionId = sessionId;
                        return prefixOptions;
                    },
                    offset,
                    cancellationToken);
            }

            Response<SearchResults<KnowledgeDocument>> response;
            try
            {
                response = await searchClient.SearchAsync<KnowledgeDocument>(
                    searchText, searchOptions, cancellationToken);
            }
            catch (RequestFailedException ex) when (ex.Status == 400 && searchOptions.OrderBy.Count > 0)
            {
                // GitHub #3422: an index created before documentId was made sortable refuses the sort. Search without
                // it rather than fail every search with no query text; paging such an index can then repeat or skip
                // documents, which the warning names so the index can be rebuilt.
                _logger.LogWarning(ex,
                    "Index {IndexName} refused a sort by document id; searched without it. Rebuild the index with a sortable documentId field for stable paging.",
                    searchClient.IndexName);
                searchOptions.OrderBy.Clear();
                response = await searchClient.SearchAsync<KnowledgeDocument>(
                    searchText, searchOptions, cancellationToken);
            }
            var searchResults = response.Value;
            searchStopwatch.Stop();

            // Step 7: Process results
            var (results, rowsRead) = await ProcessSearchResultsAsync(
                searchResults,
                includeHighlights,
                offset,
                alreadyPaged,
                cancellationToken);

            // GitHub #3422: where the next page starts. The index returned every row asked for, so more may follow
            // right after the last one read. A short read is the end of the results.
            int? nextOffset = rowsRead > 0 && rowsRead >= limit ? NextOffsetWithinLimit(offset + rowsRead) : null;

            // The raw count from Azure AI Search is the number of CHUNKS matching the
            // filter (RAG-indexed docs are split into multiple chunks). After
            // ProcessSearchResultsAsync dedupes by documentId (within the page, and against the
            // documents of earlier pages, #3462), the meaningful count is the number of UNIQUE
            // documents on THIS page — that's what the UI should display.
            // (Previously: var totalResults = searchResults.TotalCount ?? results.Count
            //  which reported chunk count and caused "12 found / 2 shown" mismatches.)
            var totalResults = results.Count;

            // Step 7b: Enrich results with Dataverse metadata (createdBy, summary, tldr)
            var resultsBeforeEnrichment = results.Count;
            results = await EnrichResultsWithDataverseMetadataAsync(results, cancellationToken);

            // Documents deleted in Dataverse were dropped; the count follows the page. The number dropped is logged at Information
            // (one line per search, not per row), so a run of empty pages is visible without a fault per row.
            var dropped = resultsBeforeEnrichment - results.Count;
            totalResults -= dropped;
            if (dropped > 0)
            {
                _logger.LogInformation(
                    "Document search dropped {DroppedCount} of {ResultCount} results whose document no longer exists in Dataverse",
                    dropped, resultsBeforeEnrichment);
            }

            // Step 7c: Apply server-side score threshold so the total count reflects
            // what the UI will actually show. Before this, the count included low-relevance
            // hits the user couldn't see, causing the "68 found / 49 shown" mismatch.
            //
            // IMPORTANT: only apply threshold when there's an actual search query. When the
            // query is empty (Refresh button / initial load), Azure AI Search returns docs
            // by filter only and the scores are RRF/BM25 values in the 0.01-0.05 range
            // (no semantic intent to rank against). Applying a 0.5 threshold to those
            // wipes EVERYTHING, leaving the user with an empty grid for what should be a
            // "show me everything in scope" query.
            var hasQuery = hasQueryText;
            if (minScore > 0.0 && hasQuery)
            {
                var beforeCount = results.Count;
                results = results.Where(r => r.CombinedScore >= minScore).ToList();
                totalResults = results.Count;

                // Rows come back best score first, so once one falls below the threshold every later row does too.
                if (results.Count < beforeCount)
                {
                    nextOffset = null;
                }
                _logger.LogDebug(
                    "Applied MinScore={MinScore} filter: {Before} → {After} results",
                    minScore, beforeCount, results.Count);
            }
            else if (minScore > 0.0 && !hasQuery)
            {
                _logger.LogDebug(
                    "Skipping MinScore={MinScore} filter — empty query (no semantic relevance to threshold)",
                    minScore);
            }

            // Step 8: Build applied filters summary
            var appliedFilters = BuildAppliedFilters(processedRequest, filter);

            // Step 9: Build response
            var searchResponse = new SemanticSearchResponse
            {
                Results = results,
                Metadata = new SearchMetadata
                {
                    TotalResults = totalResults,
                    ReturnedResults = results.Count,
                    SearchDurationMs = searchStopwatch.ElapsedMilliseconds,
                    EmbeddingDurationMs = embeddingStopwatch.ElapsedMilliseconds,
                    ExecutedMode = embeddingFailed ? HybridSearchMode.KeywordOnly : hybridMode,
                    AppliedFilters = appliedFilters,
                    Warnings = warnings.Count > 0 ? warnings : null,
                    NextOffset = nextOffset
                }
            };

            // Step 10: Result post-processing (no-op for R1)
            var postprocessResult = await _resultPostprocessor.ProcessAsync(
                searchResponse, processedRequest, tenantId, cancellationToken);

            totalStopwatch.Stop();

            _logger.LogInformation(
                "Semantic search completed for tenant {TenantId}: {ResultCount}/{TotalCount} results in {TotalMs}ms " +
                "(embedding={EmbeddingMs}ms, search={SearchMs}ms, mode={Mode})",
                tenantId, results.Count, totalResults, totalStopwatch.ElapsedMilliseconds,
                embeddingStopwatch.ElapsedMilliseconds, searchStopwatch.ElapsedMilliseconds, hybridMode);

            return postprocessResult.ProcessedResponse;
        }
        catch (RequestFailedException ex)
        {
            _logger.LogError(ex, "Azure AI Search error during semantic search for tenant {TenantId}", tenantId);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<SemanticSearchCountResponse> CountAsync(
        SemanticSearchRequest request,
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId, nameof(tenantId));

        _logger.LogDebug("Starting semantic search count for tenant {TenantId}", tenantId);

        try
        {
            // Get SearchClient for tenant.
            //
            // multi-container-multi-index-r1 FR-BFF-07 (part 1): mirror the SearchAsync
            // thread-through so the count and search paths agree on which physical index
            // is being queried. Backward-compat: when `request.SearchIndexName` is
            // null/whitespace, call the 2-arg overload UNCHANGED (NFR-02).
            var searchClient = !string.IsNullOrWhiteSpace(request.SearchIndexName)
                ? await _deploymentService.GetSearchClientAsync(tenantId, request.SearchIndexName, cancellationToken)
                : await _deploymentService.GetSearchClientAsync(tenantId, cancellationToken);

            // Build filter using SearchFilterBuilder
            var filter = SearchFilterBuilder.BuildFilter(
                tenantId,
                request.Scope,
                request.EntityType,
                request.EntityId,
                request.DocumentIds,
                request.Filters);

            // Build count-only search options. GitHub #3306: one row per document, so the count is of documents, not
            // chunks (a count ignores any query text, so it is always the no-query case).
            var searchOptions = new Azure.Search.Documents.SearchOptions
            {
                Filter = SearchFilterBuilder.WithOneRowPerDocument(filter),
                Size = 0, // We only want count
                IncludeTotalCount = true
            };

            // Execute search to get count
            var response = await searchClient.SearchAsync<KnowledgeDocument>(
                "*", searchOptions, cancellationToken);
            var searchResults = response.Value;

            var count = searchResults.TotalCount ?? 0;

            _logger.LogInformation(
                "Semantic search count completed for tenant {TenantId}: {Count} documents",
                tenantId, count);

            return new SemanticSearchCountResponse
            {
                Count = count,
                AppliedFilters = BuildAppliedFilters(request, filter),
                Warnings = null
            };
        }
        catch (RequestFailedException ex)
        {
            _logger.LogError(ex, "Azure AI Search error during count for tenant {TenantId}", tenantId);
            throw;
        }
    }

    #region Private Methods

    /// <summary>
    /// Gets embedding with caching support.
    /// </summary>
    private async Task<ReadOnlyMemory<float>> GetEmbeddingWithCacheAsync(
        string text,
        CancellationToken cancellationToken)
    {
        // Try cache first
        var cachedEmbedding = await _embeddingCache.GetEmbeddingForContentAsync(text, cancellationToken);
        if (cachedEmbedding.HasValue)
        {
            return cachedEmbedding.Value;
        }

        // Cache miss - generate and cache
        var embedding = await _openAiClient.GenerateEmbeddingAsync(text, cancellationToken: cancellationToken);
        await _embeddingCache.SetEmbeddingForContentAsync(text, embedding, cancellationToken);

        return embedding;
    }

    /// <summary>
    /// The Azure AI Search session id for a ranked search (GitHub #3462 review): the same for every page of the same search,
    /// so its pages and prefix reads go to the same replica. A hex digest, so it never starts with "_" (reserved).
    /// </summary>
    internal static string RankedSearchSessionId(string searchText, string filter, string hybridMode, int limit)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(string.Join('\n', searchText, filter, hybridMode, limit.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes), 0, 16);
    }

    /// <summary>
    /// Builds Azure AI Search options based on hybrid mode and parameters.
    /// </summary>
    /// <remarks>
    /// The page query and the key-only prefix query of GitHub #3462 are both built here, so they cannot drift apart: the same
    /// filter, search fields, query type, semantic configuration and vector query. <paramref name="limit"/> alone sets the
    /// vector query's neighbour count, so a prefix of any <paramref name="size"/> ranks the same rows as the page query.
    /// <paramref name="size"/> defaults to <paramref name="limit"/>. <paramref name="keysOnly"/> asks for no total, no
    /// highlights, no captions and only the fields that identify a document.
    /// </remarks>
    private static Azure.Search.Documents.SearchOptions BuildSearchOptions(
        string hybridMode,
        ReadOnlyMemory<float> queryEmbedding,
        string filter,
        int limit,
        int offset,
        bool includeHighlights,
        bool hasQueryText,
        int? size = null,
        bool keysOnly = false)
    {
        var searchOptions = new Azure.Search.Documents.SearchOptions
        {
            Filter = filter,
            Size = size ?? limit,
            Skip = offset,
            IncludeTotalCount = !keysOnly
        };

        if (keysOnly)
        {
            searchOptions.Select.Add("documentId");
            searchOptions.Select.Add("speFileId");
        }

        // GitHub #3422: with no query text every row scores the same, and the index does not promise to return equal
        // scores in the same order every time. Paging needs the same order on every request, so sort by document id
        // (one row per document on this path, #3306, so the order is total).
        if (!hasQueryText)
        {
            searchOptions.OrderBy.Add("documentId asc");
        }

        // Configure based on mode
        var useVector = hybridMode != HybridSearchMode.KeywordOnly && queryEmbedding.Length > 0;
        var useKeyword = hybridMode != HybridSearchMode.VectorOnly;

        // Add vector search if needed
        if (useVector)
        {
            searchOptions.VectorSearch = new VectorSearchOptions
            {
                Queries =
                {
                    new VectorizedQuery(queryEmbedding)
                    {
                        KNearestNeighborsCount = limit * 2, // Retrieve more for RRF fusion
                        Fields = { VectorFieldName }
                    }
                }
            };
        }

        // Add keyword search fields
        if (useKeyword)
        {
            foreach (var field in SearchFields)
            {
                searchOptions.SearchFields.Add(field);
            }
        }

        // Enable semantic ranking for hybrid and keyword modes, only when there is query text: with none (empty or "*")
        // there is nothing for the ranker to rank, and the sort above may not be combined with semantic ranking (the
        // index answers 400; GitHub #3422 review).
        if (useKeyword && hasQueryText)
        {
            searchOptions.QueryType = SearchQueryType.Semantic;
            searchOptions.SemanticSearch = new SemanticSearchOptions
            {
                SemanticConfigurationName = SemanticConfigurationName,
                QueryCaption = keysOnly ? null : new QueryCaption(QueryCaptionType.Extractive)
            };
        }

        // Enable highlighting — only when a keyword query runs. A vector-only request is sent with the match-all text "*",
        // i.e. a pure vector query, and Azure AI Search rejects highlighting on those (400).
        // A search with no query text has no terms to mark.
        if (includeHighlights && useKeyword && hasQueryText && !keysOnly)
        {
            searchOptions.HighlightFields.Add("content");
        }

        return searchOptions;
    }

    /// <summary>
    /// Processes search results into response format.
    /// Deduplicates by documentId, keeping only the highest-scoring chunk per document.
    /// Normalizes semantic reranker scores from 0-4 range to 0-1 range.
    /// Also returns how many index rows were read, and records on each result the index row where its document first
    /// appeared (<paramref name="offset"/> + row number), so a caller can say where the next page starts (GitHub #3422).
    /// A row of a document in <paramref name="alreadyPaged"/> (one on an earlier page, #3462) is read and counted but not
    /// returned.
    /// </summary>
    private async Task<(IReadOnlyList<SearchResult> Results, int RowsRead)> ProcessSearchResultsAsync(
        SearchResults<KnowledgeDocument> searchResults,
        bool includeHighlights,
        int offset,
        IReadOnlySet<string>? alreadyPaged,
        CancellationToken cancellationToken)
    {
        // Dictionary to track best result per document (by documentId)
        var documentResults = new Dictionary<string, SearchResult>(StringComparer.OrdinalIgnoreCase);
        var rowsRead = 0;

        await foreach (var result in searchResults.GetResultsAsync().WithCancellation(cancellationToken))
        {
            var indexPosition = offset + rowsRead;
            rowsRead++;

            if (result.Document == null) continue;

            var doc = result.Document;

            // GitHub #3462: this document was on an earlier page. The row still counts toward rowsRead and the index
            // positions above, so the next offset means the same as before.
            var pagedKey = DocumentKeyOrNull(doc);
            if (pagedKey is not null && alreadyPaged?.Contains(pagedKey) == true) continue;

            var rawScore = result.Score ?? 0;

            // Use semantic reranker score if available (0-4 range)
            if (result.SemanticSearch?.RerankerScore.HasValue == true)
            {
                rawScore = result.SemanticSearch.RerankerScore.Value;
            }

            // Normalize score to 0-1 range
            // Semantic reranker scores are typically 0-4, so divide by 4
            // Clamp to ensure we stay within 0-1 bounds
            var normalizedScore = Math.Clamp(rawScore / 4.0, 0.0, 1.0);

            var documentId = DocumentKeyOrNull(doc) ?? Guid.NewGuid().ToString();

            // Check if we already have a result for this document
            if (documentResults.TryGetValue(documentId, out var existingResult))
            {
                // Keep the higher scoring result
                if (normalizedScore > existingResult.CombinedScore)
                {
                    documentResults[documentId] = CreateSearchResult(doc, normalizedScore, includeHighlights ? GetHighlights(result) : null)
                        with
                    { IndexPosition = existingResult.IndexPosition };
                }
                // Optionally merge highlights from multiple chunks
                else if (includeHighlights && existingResult.Highlights != null)
                {
                    var newHighlights = GetHighlights(result);
                    if (newHighlights != null && newHighlights.Count > 0)
                    {
                        // Keep existing result but add unique highlights (up to 3 total)
                        var mergedHighlights = existingResult.Highlights
                            .Concat(newHighlights)
                            .Distinct()
                            .Take(3)
                            .ToList();
                        documentResults[documentId] = existingResult with { Highlights = mergedHighlights };
                    }
                }
            }
            else
            {
                // First result for this document
                documentResults[documentId] = CreateSearchResult(doc, normalizedScore, includeHighlights ? GetHighlights(result) : null)
                    with
                { IndexPosition = indexPosition };
            }
        }

        // Return results sorted by score descending; equal scores keep the index's order.
        var ordered = documentResults.Values
            .OrderByDescending(r => r.CombinedScore)
            .ThenBy(r => r.IndexPosition)
            .ToList();

        return (ordered, rowsRead);
    }

    /// <summary>The key a document is deduplicated by (documentId, else speFileId), or null when a row has neither.</summary>
    private static string? DocumentKeyOrNull(KnowledgeDocument doc) => doc.DocumentId ?? doc.SpeFileId;

    // The most rows one Azure AI Search request may return (its $top ceiling).
    private const int MaxRowsPerSearchRequest = 1000;

    /// <summary>
    /// The documents held by the first <paramref name="rowCount"/> rows of a ranked search: the documents of every earlier
    /// page (GitHub #3462). Only keys are read; the rows are never enriched or returned.
    /// </summary>
    /// <param name="buildOptions">The same options as the page query, for a skip and a size (see <see cref="BuildSearchOptions"/>).</param>
    /// <remarks>
    /// A request for 1000 or fewer rows is one query; more are read in chunks of at most 1000 (the largest offset a request
    /// may send is 1000, so this is a safety margin). A row with no key is ignored: it never matches a page row, which
    /// takes a random key. A failure propagates to the caller, so a page that may repeat is never served.
    /// </remarks>
    private static async Task<IReadOnlySet<string>> ReadDocumentKeysBeforeAsync(
        SearchClient searchClient,
        string searchText,
        Func<int, int, Azure.Search.Documents.SearchOptions> buildOptions,
        int rowCount,
        CancellationToken cancellationToken)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var read = 0;

        while (read < rowCount)
        {
            var size = Math.Min(MaxRowsPerSearchRequest, rowCount - read);
            var response = await searchClient.SearchAsync<KnowledgeDocument>(
                searchText, buildOptions(read, size), cancellationToken);

            var rows = 0;
            await foreach (var row in response.Value.GetResultsAsync().WithCancellation(cancellationToken))
            {
                rows++;
                if (row.Document is { } doc && DocumentKeyOrNull(doc) is { } key)
                {
                    keys.Add(key);
                }
            }

            // A short read is the end of the results.
            if (rows < size) break;
            read += rows;
        }

        return keys;
    }

    /// <summary>
    /// A next-page offset, or null when it is past the largest offset a request may send (GitHub #3422).
    /// </summary>
    internal static int? NextOffsetWithinLimit(int nextOffset) =>
        nextOffset <= Sprk.Bff.Api.Models.Ai.SemanticSearch.SearchOptions.MaxOffset ? nextOffset : null;

    /// <summary>
    /// Creates a SearchResult from a KnowledgeDocument.
    /// </summary>
    private static SearchResult CreateSearchResult(
        KnowledgeDocument doc,
        double normalizedScore,
        IReadOnlyList<string>? highlights)
    {
        return new SearchResult
        {
            DocumentId = doc.DocumentId,
            SpeFileId = doc.SpeFileId,
            Name = doc.FileName,
            DocumentType = doc.DocumentType,
            FileType = doc.FileType,
            CombinedScore = normalizedScore,
            Similarity = null, // Reserved for R2
            KeywordScore = null, // Reserved for R2
            Highlights = highlights,
            ParentEntityType = doc.ParentEntityType,
            ParentEntityId = doc.ParentEntityId,
            ParentEntityName = doc.ParentEntityName,
            FileUrl = null, // To be populated by endpoint if needed
            RecordUrl = null, // To be populated by endpoint if needed
            CreatedAt = doc.CreatedAt,
            UpdatedAt = doc.UpdatedAt,
            // FR-BFF-01: initial ModifiedAt sourced from the AI Search index's `updatedAt`
            // field; will be overwritten by the Dataverse post-search lookup with the
            // canonical `modifiedon` system value (Dataverse is authoritative).
            ModifiedAt = doc.UpdatedAt
        };
    }

    /// <summary>
    /// Extracts highlights from search result.
    /// </summary>
    private static IReadOnlyList<string>? GetHighlights(Azure.Search.Documents.Models.SearchResult<KnowledgeDocument> result)
    {
        // Try regular highlights first
        if (result.Highlights?.TryGetValue("content", out var highlights) == true)
        {
            return highlights.ToList();
        }

        // Try semantic captions if available
        if (result.SemanticSearch?.Captions?.Count > 0)
        {
            return result.SemanticSearch.Captions
                .Select(c => c.Highlights ?? c.Text)
                .Where(h => !string.IsNullOrEmpty(h))
                .ToList()!;
        }

        return null;
    }

    /// <summary>
    /// Enriches search results with Dataverse details (created/modified by and on, file size, summary, TL;DR, SPE ids).
    /// GitHub #3500: the details are read in batches (<see cref="EnrichmentBatchSize"/> documents), one query per batch, not
    /// one read per row. A row whose document is absent from a batch that was read no longer exists and is dropped; a row
    /// whose batch timed out, failed or was not reached keeps its search result without the details.
    /// </summary>
    private async Task<IReadOnlyList<SearchResult>> EnrichResultsWithDataverseMetadataAsync(
        IReadOnlyList<SearchResult> results,
        CancellationToken cancellationToken)
    {
        if (results.Count == 0) return results;

        // A document id that is not a GUID cannot name a Dataverse document: its row keeps its search result as it is
        // (before #3500 its read failed and the row was kept the same way).
        var documentIds = results
            .Select(r => Guid.TryParse(r.DocumentId, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();

        var details = new Dictionary<Guid, DocumentEntity>();
        var notRead = new HashSet<Guid>();
        var elapsed = Stopwatch.StartNew();
        var documentsLeftUnread = 0;
        var budgetSpent = false;

        foreach (var batch in documentIds.Chunk(_enrichmentBatchSize))
        {
            // The caller gave up (GitHub #3488): stop before the next read, with no warning for the rows after it.
            cancellationToken.ThrowIfCancellationRequested();

            // GitHub #3488: once the budget for this search is spent, the remaining batches are not read. Their rows keep
            // their search result without the Dataverse details (one summary warning below).
            var remaining = _enrichmentBudget - elapsed.Elapsed;
            if (budgetSpent || remaining <= TimeSpan.Zero)
            {
                documentsLeftUnread += batch.Length;
                notRead.UnionWith(batch);
                continue;
            }

            // A read capped by what is left of the budget that then times out has spent the budget, whatever the stopwatch
            // says: a timer can fire a few milliseconds before the stopwatch reaches the limit.
            var cappedByBudget = remaining < _enrichmentReadTimeout;
            var readLimit = cappedByBudget ? remaining : _enrichmentReadTimeout;

            try
            {
                var docs = await ReadDetailsWithTimeLimitAsync(batch, readLimit, cancellationToken);
                foreach (var doc in docs)
                {
                    if (Guid.TryParse(doc.Id, out var id))
                    {
                        details[id] = doc;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller gave up: the request ends. This is not a slow read, and it is not swallowed as one.
                throw;
            }
            catch (EnrichmentReadTimedOutException)
            {
                budgetSpent = cappedByBudget;
                // The rows keep their search result without the Dataverse details, as for any failed read. Any later per-row
                // authorization still applies to them.
                _logger.LogWarning(
                    "Dataverse metadata read for {DocumentCount} documents timed out after {TimeoutMs} ms; returning those results without it",
                    batch.Length, (long)readLimit.TotalMilliseconds);
                notRead.UnionWith(batch);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read Dataverse metadata for {DocumentCount} documents; returning those results without it", batch.Length);
                notRead.UnionWith(batch);
            }
        }

        if (documentsLeftUnread > 0)
        {
            _logger.LogWarning(
                "Dataverse metadata enrichment stopped after {BudgetMs} ms; {RowCount} results are returned without it",
                (long)_enrichmentBudget.TotalMilliseconds, documentsLeftUnread);
        }

        var enriched = new List<SearchResult>(results.Count);
        foreach (var result in results)
        {
            if (!Guid.TryParse(result.DocumentId, out var documentId) || documentId == Guid.Empty || notRead.Contains(documentId))
            {
                enriched.Add(result);
                continue;
            }

            if (details.TryGetValue(documentId, out var doc))
            {
                enriched.Add(result with
                {
                    // The person in sprk_createdbyperson; empty when that is empty, never the app user in createdby (GitHub #3677).
                    CreatedBy = doc.CreatedBy,
                    // FR-BFF-01: ModifiedAt from the Dataverse system field `modifiedon`. Dataverse is authoritative; the
                    // earlier AI-Search-sourced ModifiedAt is overwritten here.
                    ModifiedAt = doc.ModifiedOn,
                    // The modifiedby user when that is a person, else the person in sprk_modifiedbyperson; empty otherwise, never the
                    // app user (GitHub #3677; the rule is Spaarke.Dataverse's ModifierName).
                    ModifiedBy = doc.ModifiedBy,
                    // FileSize from sprk_filesize — enables the Documents PCF email wizard's 25 MB attachment-cap warning.
                    FileSize = doc.FileSize,
                    Summary = doc.Summary,
                    Tldr = doc.Tldr,
                    // Populate SPE drive + item IDs so the client can invoke AI analysis (Document Profile playbook) per result.
                    DriveId = result.DriveId ?? doc.GraphDriveId,
                    SpeFileId = result.SpeFileId ?? doc.GraphItemId,
                });
            }
            else
            {
                // The document no longer exists in Dataverse: the index still holds chunks of it, but it is not a result.
                _logger.LogDebug("Dropped search result for document {DocumentId}: it no longer exists in Dataverse", result.DocumentId);
            }
        }

        return enriched;
    }

    /// <summary>
    /// One batched enrichment read with its own time limit. The token handed to the read is cancelled at the limit, and the
    /// wait is bounded as well, because the Dataverse SDK call may never observe its token. On a timeout the read is abandoned:
    /// its token is cancelled so it stops at its next check, and its later fault (if any) is observed. The caller's own
    /// cancellation is kept separate: it surfaces as an <see cref="OperationCanceledException"/> on the caller's token.
    /// </summary>
    private async Task<IReadOnlyList<DocumentEntity>> ReadDetailsWithTimeLimitAsync(
        IReadOnlyCollection<Guid> documentIds, TimeSpan readLimit, CancellationToken cancellationToken)
    {
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        readCts.CancelAfter(readLimit);

        // Same pattern as InvoiceSubmissionService.PrecheckHoldWarningAsync.
        var read = _documentService.GetDocumentSearchDetailsAsync(documentIds, readCts.Token);
        try
        {
            // No list is a failed read (the rows are kept), never "none of these documents exist" (the rows would be dropped).
            return await read.WaitAsync(readLimit, cancellationToken)
                ?? throw new InvalidOperationException("The document detail read returned no list.");
        }
        catch (TimeoutException)
        {
            readCts.Cancel();
            _ = read.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw new EnrichmentReadTimedOutException();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller gave up while the read was pending: the linked token has cancelled the read; observe its fault.
            _ = read.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The read observed its time limit before the wait did.
            throw new EnrichmentReadTimedOutException();
        }
    }

    private sealed class EnrichmentReadTimedOutException : Exception
    {
    }

    /// <summary>
    /// Builds applied filters summary for response.
    /// </summary>
    private static AppliedFilters BuildAppliedFilters(SemanticSearchRequest request, string filterExpression)
    {
        return new AppliedFilters
        {
            Scope = request.Scope,
            EntityType = request.EntityType,
            EntityId = request.EntityId,
            DocumentIdCount = request.DocumentIds?.Count,
            EntityTypes = request.Filters?.EntityTypes,
            DocumentTypes = request.Filters?.DocumentTypes,
            FileTypes = request.Filters?.FileTypes,
            MatterTypes = request.Filters?.MatterTypes,
            Tags = request.Filters?.Tags,
            DateRange = request.Filters?.DateRange is not null
            ? new AppliedDateRange { From = request.Filters.DateRange.From, To = request.Filters.DateRange.To }
            : null
        };
    }

    #endregion

    #region Associated-Only path (Dataverse-direct, no AI Search)

    /// <summary>
    /// Queries Dataverse directly for documents associated with the parent record via
    /// the relevant lookup (<c>_sprk_matter_value</c> / <c>_sprk_project_value</c> /
    /// <c>_sprk_invoice_value</c>) and returns them as <see cref="SearchResult"/>s.
    /// </summary>
    /// <remarks>
    /// This path bypasses Azure AI Search so just-uploaded documents are visible
    /// immediately. The optional <c>Query</c> is applied as a case-insensitive substring
    /// match against the document name. Results carry <c>CombinedScore=0.0</c> because
    /// there is no semantic relevance to rank by — sort order is recency DESC then name.
    /// </remarks>
    private async Task<SemanticSearchResponse> SearchAssociatedOnlyAsync(
        SemanticSearchRequest request,
        int limit,
        int offset,
        Stopwatch totalStopwatch,
        CancellationToken cancellationToken)
    {
        var queryStopwatch = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(request.EntityType) || string.IsNullOrWhiteSpace(request.EntityId))
        {
            throw new ArgumentException(
                "associatedOnly=true requires scope=entity with valid entityType and entityId.",
                nameof(request));
        }

        if (!Guid.TryParse(request.EntityId, out var parentGuid))
        {
            throw new ArgumentException($"entityId '{request.EntityId}' is not a valid GUID.", nameof(request));
        }

        // Dispatch on parent entity type — these are the lookup fields the upload wizard sets.
        // Accept both shorthand ("workassignment") and Dataverse logical name ("sprk_workassignment")
        // since the PCF caller and BFF contract both occur in the wild.
        IEnumerable<DocumentEntity> documents = request.EntityType.ToLowerInvariant() switch
        {
            "matter" or "sprk_matter" => await _documentService.GetDocumentsByMatterAsync(parentGuid, null, ct: cancellationToken),
            "project" or "sprk_project" => await _documentService.GetDocumentsByProjectAsync(parentGuid, null, cancellationToken),
            "invoice" or "sprk_invoice" => await _documentService.GetDocumentsByInvoiceAsync(parentGuid, null, cancellationToken),
            "workassignment" or "sprk_workassignment" => await _documentService.GetDocumentsByWorkAssignmentAsync(parentGuid, null, cancellationToken),
            _ => throw new ArgumentException(
                $"associatedOnly is not supported for entityType '{request.EntityType}' " +
                "(supported: matter, project, invoice, workassignment).",
                nameof(request))
        };

        // Optional client-supplied filters: substring name match, file-type filter, date range.
        var queryText = request.Query?.Trim();
        if (!string.IsNullOrEmpty(queryText))
        {
            documents = documents.Where(d =>
                (d.Name?.Contains(queryText, StringComparison.OrdinalIgnoreCase) ?? false)
                || (d.FileName?.Contains(queryText, StringComparison.OrdinalIgnoreCase) ?? false)
                || (d.DocumentType?.Contains(queryText, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        if (request.Filters?.FileTypes is { Count: > 0 } fileTypes)
        {
            var fileTypeSet = new HashSet<string>(fileTypes, StringComparer.OrdinalIgnoreCase);
            documents = documents.Where(d => d.FileName is not null
                && fileTypeSet.Contains(System.IO.Path.GetExtension(d.FileName).TrimStart('.')));
        }

        if (request.Filters?.DocumentTypes is { Count: > 0 } docTypes)
        {
            var docTypeSet = new HashSet<string>(docTypes, StringComparer.OrdinalIgnoreCase);
            documents = documents.Where(d => d.DocumentType is not null && docTypeSet.Contains(d.DocumentType));
        }

        if (request.Filters?.DateRange is { } dateRange)
        {
            if (dateRange.From is { } from) documents = documents.Where(d => d.CreatedOn >= from.UtcDateTime);
            if (dateRange.To is { } to) documents = documents.Where(d => d.CreatedOn <= to.UtcDateTime);
        }

        // Sort: most recent first, then name ascending for stable ordering.
        var sortedAll = documents
            .OrderByDescending(d => d.CreatedOn)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var pageResults = sortedAll
            .Skip(offset)
            .Take(limit)
            .Select(d => MapDocumentEntityToSearchResult(d, request.EntityType!, parentGuid))
            .ToList();

        queryStopwatch.Stop();
        totalStopwatch.Stop();

        _logger.LogInformation(
            "Associated-only search for {EntityType} {EntityId}: {Total} matched, {Returned} returned in {Ms}ms",
            request.EntityType, request.EntityId, sortedAll.Count, pageResults.Count, totalStopwatch.ElapsedMilliseconds);

        return new SemanticSearchResponse
        {
            Results = pageResults,
            Metadata = new SearchMetadata
            {
                TotalResults = sortedAll.Count,
                ReturnedResults = pageResults.Count,
                NextOffset = offset + pageResults.Count < sortedAll.Count
                    ? NextOffsetWithinLimit(offset + pageResults.Count)
                    : null,
                SearchDurationMs = queryStopwatch.ElapsedMilliseconds,
                EmbeddingDurationMs = 0,
                ExecutedMode = "associatedOnly",
                AppliedFilters = new AppliedFilters
                {
                    Scope = request.Scope,
                    EntityType = request.EntityType,
                    EntityId = request.EntityId,
                    DocumentTypes = request.Filters?.DocumentTypes,
                    FileTypes = request.Filters?.FileTypes,
                    DateRange = request.Filters?.DateRange is not null
                        ? new AppliedDateRange { From = request.Filters.DateRange.From, To = request.Filters.DateRange.To }
                        : null
                },
                Warnings = null
            }
        };
    }

    /// <summary>
    /// Maps a Dataverse <see cref="DocumentEntity"/> to a <see cref="SearchResult"/>
    /// shaped like an AI Search response, so the client can treat both paths uniformly.
    /// </summary>
    /// <param name="parentId">
    /// The parent record this query was keyed by. Passed in rather than re-derived from the document's
    /// own lookup fields.
    /// </param>
    /// <remarks>
    /// <b>Why <paramref name="parentId"/> is a parameter (unified-access-control-r2 task 070).</b>
    /// This method used to recover the parent from a switch over <paramref name="parentEntityType"/>
    /// covering only <c>matter</c> / <c>project</c> / <c>invoice</c>, falling to <c>(null, null)</c>
    /// otherwise — while the caller's dispatch also accepts <c>workassignment</c> and every
    /// <c>sprk_</c>-prefixed logical name ("both occur in the wild"). Those rows came back with a null
    /// parent id. That was invisible until task 070 began authorizing results by parent, at which point
    /// a null parent correctly fails closed and the whole result set silently vanished.
    ///
    /// <para>Re-deriving was never necessary: <c>SearchAssociatedOnlyAsync</c> queries BY the parent FK,
    /// so every row it returns is a child of that parent by construction. Passing the id it already has
    /// makes the invariant true for all entity types instead of for three of them.</para>
    /// </remarks>
    private static SearchResult MapDocumentEntityToSearchResult(
        DocumentEntity doc, string parentEntityType, Guid parentId)
    {
        // Only the display NAME still depends on which lookup holds it; the id is now authoritative
        // from the query itself. An unmapped type loses the friendly name, not the row.
        var parentName = parentEntityType.ToLowerInvariant() switch
        {
            "matter" or "sprk_matter" => doc.MatterName,
            "project" or "sprk_project" => doc.ProjectName,
            "invoice" or "sprk_invoice" => doc.InvoiceName,
            _ => null
        };

        var fileExt = doc.FileName is not null
            ? System.IO.Path.GetExtension(doc.FileName).TrimStart('.').ToLowerInvariant()
            : null;

        return new SearchResult
        {
            DocumentId = doc.Id,
            SpeFileId = doc.GraphItemId,
            DriveId = doc.GraphDriveId,
            Name = doc.Name,
            DocumentType = doc.DocumentType,
            FileType = string.IsNullOrEmpty(fileExt) ? null : fileExt,
            // No semantic score on the Dataverse-direct path — the client should hide
            // any "relevance" UI when ExecutedMode == "associatedOnly".
            CombinedScore = 0.0,
            ParentEntityType = parentEntityType,
            ParentEntityId = parentId.ToString(),
            ParentEntityName = parentName,
            CreatedAt = doc.CreatedOn,
            UpdatedAt = doc.ModifiedOn,
            CreatedBy = doc.CreatedBy,
            // FR-BFF-01: associated-only direct path mirrors the AI-Search + Dataverse
            // enrichment shape. Dataverse `modifiedon` is authoritative on this code path too.
            ModifiedAt = doc.ModifiedOn,
            // As on the enrichment path (GitHub #3677): a person, never the application user.
            ModifiedBy = doc.ModifiedBy,
            FileSize = doc.FileSize,
            Summary = doc.Summary,
            Tldr = doc.Tldr
        };
    }

    #endregion
}
