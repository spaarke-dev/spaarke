using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Telemetry;
using AnalysisDocumentResult = Sprk.Bff.Api.Models.Ai.DocumentAnalysisResult;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Handles RAG (Retrieval-Augmented Generation) search, caching, and tenant resolution
/// for the analysis pipeline.
/// Extracted from AnalysisOrchestrationService to reduce constructor dependency count (ADR-010).
/// </summary>
public class AnalysisRagProcessor
{
    private readonly IRagService _ragService;
    private readonly RagQueryBuilder _ragQueryBuilder;
    private readonly ITenantCache _cache;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IRetrievalAccessTrim _accessTrim;
    private readonly AnalysisOptions _options;
    private readonly ILogger<AnalysisRagProcessor> _logger;

    // ITenantCache resource name (FR-05 redis remediation r1). Final on-wire key:
    // spaarke:tenant:{tenantId}:rag-cache:{queryHash}:v1
    private const string CacheResource = "rag-cache";
    private const int CacheVersion = 1;

    /// <summary>
    /// TTL for cached RAG search results. Short TTL ensures index updates are reflected quickly.
    /// </summary>
    private static readonly TimeSpan RagCacheTtl = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Limits concurrent RAG searches to prevent overwhelming Azure AI Search.
    /// Per ADR-013: no unbounded Task.WhenAll on throttled services.
    /// </summary>
    private static readonly SemaphoreSlim _ragSearchSemaphore = new(5);

    public AnalysisRagProcessor(
        IRagService ragService,
        RagQueryBuilder ragQueryBuilder,
        ITenantCache cache,
        IHttpContextAccessor httpContextAccessor,
        IRetrievalAccessTrim accessTrim,
        IOptions<AnalysisOptions> options,
        ILogger<AnalysisRagProcessor> logger)
    {
        _accessTrim = accessTrim ?? throw new ArgumentNullException(nameof(accessTrim));
        _ragService = ragService;
        _ragQueryBuilder = ragQueryBuilder;
        _cache = cache;
        _httpContextAccessor = httpContextAccessor;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Gets the tenant ID from the current HTTP context claims.
    /// </summary>
    public string? GetTenantIdFromClaims()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (user == null)
        {
            return null;
        }

        return user.FindFirstValue("tid") ??
               user.FindFirstValue("http://schemas.microsoft.com/identity/claims/tenantid") ??
               user.FindFirstValue("tenant_id");
    }

    /// <summary>
    /// Process knowledge sources, replacing RAG types with inline content from search results.
    /// This implements RAG (Retrieval-Augmented Generation) by querying Azure AI Search.
    /// Uses <see cref="RagQueryBuilder"/> to construct metadata-aware queries from the
    /// DocumentAnalysisResult rather than the naive first-500-characters approach.
    /// </summary>
    /// <remarks>
    /// Task 176 (#1511): every knowledge-source page is trimmed to the documents <paramref name="callerObjectId"/> can
    /// read, AFTER the tenant-scoped RAG cache (which therefore holds untrimmed rows and is never returned as is). With
    /// no verified caller the RAG sources contribute nothing.
    /// </remarks>
    public async Task<AnalysisKnowledge[]> ProcessRagKnowledgeAsync(
        AnalysisKnowledge[] knowledge,
        AnalysisDocumentResult analysisResult,
        string? callerObjectId,
        CancellationToken cancellationToken)
    {
        if (knowledge.Length == 0)
        {
            return knowledge;
        }

        var ragSources = knowledge.Where(k => k.Type == KnowledgeType.RagIndex).ToArray();
        if (ragSources.Length == 0)
        {
            _logger.LogDebug("No RAG knowledge sources to process");
            return knowledge;
        }

        var tenantId = GetTenantIdFromClaims();
        if (string.IsNullOrEmpty(tenantId))
        {
            _logger.LogWarning("Cannot process RAG knowledge: TenantId not found in claims");
            return knowledge;
        }

        if (!_accessTrim.CanEvaluate(callerObjectId))
        {
            // Task 176 (#1511): no verified caller, so no document text from the index. The non-RAG sources are kept.
            _logger.LogWarning(
                "RAG knowledge withheld for {RagCount} source(s): no verified caller for this analysis (task 176, fail closed)",
                ragSources.Length);
            return knowledge.Where(k => k.Type != KnowledgeType.RagIndex).ToArray();
        }

        _logger.LogInformation("Processing {RagCount} RAG knowledge sources for tenant {TenantId}",
            ragSources.Length, tenantId);

        var ragQuery = _ragQueryBuilder.BuildQuery(analysisResult, tenantId);

        _logger.LogDebug(
            "Built RAG query: searchText length={SearchTextLength}, filter={Filter}",
            ragQuery.SearchText.Length, ragQuery.FilterExpression);

        var nonRagSources = knowledge.Where(k => k.Type != KnowledgeType.RagIndex).ToList();

        var parallelStopwatch = Stopwatch.StartNew();

        var ragSearchTasks = ragSources.Select(async source =>
        {
            await _ragSearchSemaphore.WaitAsync(cancellationToken);
            try
            {
                var sourceStopwatch = Stopwatch.StartNew();

                var pageSize = Math.Max(_options.MaxKnowledgeResults, 1);
                var searchOptions = new RagSearchOptions
                {
                    TenantId = tenantId,
                    DeploymentId = source.DeploymentId,
                    KnowledgeSourceId = source.Id.ToString(),
                    // 2× candidate pool so the access trim below still fills the page (task 176).
                    TopK = RetrievalAccessTrim.CandidatePoolSize(pageSize),
                    MinScore = _options.MinRelevanceScore,
                    UseSemanticRanking = true,
                    UseVectorSearch = true,
                    UseKeywordSearch = true
                };

                _logger.LogDebug("Searching RAG index for knowledge source {SourceId}: {SourceName}",
                    source.Id, source.Name);

                var ragCacheId = ComputeRagCacheId(source.Id.ToString(), ragQuery.SearchText);
                var cached = await GetOrSearchRagCacheAsync(
                    tenantId, ragCacheId, ragQuery.SearchText, searchOptions, cancellationToken);

                // Task 176 (#1511): trim to the caller's readable documents; a withheld check keeps no rows.
                var trim = await _accessTrim.TrimAsync(
                    cached.Results, r => r.DocumentId, callerObjectId, cancellationToken);
                var page = trim.Rows.Take(pageSize).ToList();
                var searchResult = cached with { Results = page, TotalCount = page.Count };

                sourceStopwatch.Stop();

                if (searchResult.Results.Count == 0)
                {
                    _logger.LogDebug("No RAG results found for knowledge source {SourceId} in {Duration}ms",
                        source.Id, sourceStopwatch.ElapsedMilliseconds);
                    return (AnalysisKnowledge?)null;
                }

                var ragContent = new StringBuilder();
                ragContent.AppendLine($"Retrieved from knowledge base: {ModelFileName.Of(source.Name)}");
                ragContent.AppendLine();

                foreach (var result in searchResult.Results)
                {
                    ragContent.AppendLine($"### {ModelFileName.Of(result.DocumentName)} (Relevance: {result.Score:P0})");
                    ragContent.AppendLine(result.Content);
                    ragContent.AppendLine();
                }

                var inlineSource = source with
                {
                    Type = KnowledgeType.Inline,
                    Content = ragContent.ToString()
                };

                _logger.LogInformation(
                    "RAG search for {SourceName} returned {ResultCount} results in {SourceDuration}ms",
                    source.Name, searchResult.Results.Count, sourceStopwatch.ElapsedMilliseconds);

                return (AnalysisKnowledge?)inlineSource;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to search RAG index for knowledge source {SourceId}: {SourceName}",
                    source.Id, source.Name);
                return (AnalysisKnowledge?)null;
            }
            finally
            {
                _ragSearchSemaphore.Release();
            }
        }).ToArray();

        var ragResults = await Task.WhenAll(ragSearchTasks);
        parallelStopwatch.Stop();

        var processedKnowledge = nonRagSources
            .Concat(ragResults.Where(r => r is not null).Cast<AnalysisKnowledge>())
            .ToList();

        _logger.LogInformation(
            "Processed {RagCount} RAG sources in parallel in {TotalDuration}ms ({SuccessCount} succeeded, {FailedCount} failed/empty). Total knowledge: {ProcessedCount}",
            ragSources.Length, parallelStopwatch.ElapsedMilliseconds,
            ragResults.Count(r => r is not null), ragResults.Count(r => r is null),
            processedKnowledge.Count);

        return processedKnowledge.ToArray();
    }

    /// <summary>
    /// Computes the cache "id" component (knowledgeSourceId + query hash) consumed by ITenantCache.
    /// ITenantCache prepends `tenant:{tenantId}:rag-cache:` and appends `:v{version}`.
    /// </summary>
    internal static string ComputeRagCacheId(string knowledgeSourceId, string queryText)
    {
        var queryHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(queryText))).ToLowerInvariant();
        return $"{knowledgeSourceId}:{queryHash}";
    }

    /// <summary>
    /// Cache-aside pattern for RAG search results (ADR-009 + FR-05).
    /// Checks Redis cache first via ITenantCache; on miss, executes the search and caches the
    /// result. Cache failures are handled gracefully -- search proceeds without caching. The
    /// <see cref="_ragSearchSemaphore"/> bounded-concurrency wrapper around the LIVE search is
    /// preserved (ADR-013).
    /// </summary>
    internal async Task<RagSearchResponse> GetOrSearchRagCacheAsync(
        string tenantId,
        string cacheId,
        string searchText,
        RagSearchOptions searchOptions,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();

        // Step 1: Try cache
        try
        {
            var cachedResult = await _cache.GetAsync<RagSearchResponse>(
                tenantId, CacheResource, cacheId, CacheVersion, ct: cancellationToken);
            if (cachedResult is not null)
            {
                sw.Stop();
                CacheMetrics.RecordHit(sw.Elapsed.TotalMilliseconds, "rag");
                _logger.LogDebug("RAG cache HIT for id {CacheId} in {ElapsedMs}ms",
                    cacheId, sw.ElapsedMilliseconds);
                return cachedResult;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RAG cache read error for id {CacheId}, proceeding with live search", cacheId);
        }

        sw.Stop();
        CacheMetrics.RecordMiss(sw.Elapsed.TotalMilliseconds, "rag");

        // Step 2: Cache miss -- execute live search
        var searchResult = await _ragService.SearchAsync(searchText, searchOptions, cancellationToken);

        // Step 3: Store result in cache
        try
        {
            await _cache.SetAsync(
                tenantId, CacheResource, cacheId, CacheVersion,
                searchResult, RagCacheTtl, ct: cancellationToken);

            _logger.LogDebug("RAG cache SET for id {CacheId}, TTL={TtlMinutes}min, results={ResultCount}",
                cacheId, RagCacheTtl.TotalMinutes, searchResult.Results.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RAG cache write error for id {CacheId}", cacheId);
        }

        return searchResult;
    }
}
