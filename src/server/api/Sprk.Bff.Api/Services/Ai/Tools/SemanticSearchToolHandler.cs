using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Schemas;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Services.Ai.Tools;

/// <summary>
/// Tool handler for semantic search across documents.
/// Enables Copilot to search knowledge bases via the tool framework.
/// </summary>
/// <remarks>
/// <para>
/// Unlike other tool handlers that analyze a single document, this handler
/// searches across documents in a knowledge base. The search parameters are
/// provided via the tool Configuration JSON.
/// </para>
/// <para>
/// Configuration parameters:
/// - query: The search query text (required)
/// - scope: Search scope - "entity" or "documents" (default: "entity")
/// - entityType: Parent entity type when scope is "entity"
/// - entityId: Parent entity ID when scope is "entity"
/// - documentIds: Specific document IDs when scope is "documents"
/// - filters: Optional filters (documentTypes, fileTypes, tags, dateRange)
/// - limit: Maximum results to return (default: 10)
/// </para>
/// <para>
/// <b>Access trim (unified-access-control-r2 task 176, #1511).</b> <see cref="ISemanticSearchService"/> does no per-user
/// check (the HTTP route does that itself), so every page is trimmed through <see cref="IRetrievalAccessTrim"/> to the
/// documents <see cref="ToolExecutionContext.CallerObjectId"/> can read, from a 2× candidate pool. With no verified caller
/// the search is not run and the result carries a withheld warning.
/// </para>
/// </remarks>
public sealed class SemanticSearchToolHandler : IAnalysisToolHandler
{
    private const string HandlerIdValue = "SemanticSearchHandler";
    private const int DefaultLimit = 10;
    private const int MaxLimit = 50;

    private readonly ISemanticSearchService _searchService;
    private readonly IRetrievalAccessTrim _accessTrim;
    private readonly IOpenAiClient _openAiClient;
    private readonly PromptSchemaRenderer _promptSchemaRenderer;
    private readonly ILogger<SemanticSearchToolHandler> _logger;

    public SemanticSearchToolHandler(
        ISemanticSearchService searchService,
        IRetrievalAccessTrim accessTrim,
        IOpenAiClient openAiClient,
        PromptSchemaRenderer promptSchemaRenderer,
        ILogger<SemanticSearchToolHandler> logger)
    {
        _searchService = searchService;
        _accessTrim = accessTrim ?? throw new ArgumentNullException(nameof(accessTrim));
        _openAiClient = openAiClient;
        _promptSchemaRenderer = promptSchemaRenderer;
        _logger = logger;
    }

    /// <inheritdoc />
    public string HandlerId => HandlerIdValue;

    /// <inheritdoc />
    public ToolHandlerMetadata Metadata { get; } = new(
        Name: "search_documents",
        Description: "Search documents in knowledge bases using semantic similarity and keyword matching. Use when users ask to find documents about a topic.",
        Version: "1.0.0",
        SupportedInputTypes: new[] { "application/json" },
        Parameters: new[]
        {
            new ToolParameterDefinition("query", "The search query text", ToolParameterType.String, Required: true),
            new ToolParameterDefinition("scope", "Search scope: 'entity' (search within entity) or 'documents' (specific document IDs)", ToolParameterType.String, Required: false, DefaultValue: "entity"),
            new ToolParameterDefinition("entity_type", "Parent entity type (Matter, Project, Invoice, Account, Contact) when scope is 'entity'", ToolParameterType.String, Required: false),
            new ToolParameterDefinition("entity_id", "Parent entity ID (GUID) when scope is 'entity'", ToolParameterType.String, Required: false),
            new ToolParameterDefinition("document_ids", "Array of document IDs when scope is 'documents'", ToolParameterType.Array, Required: false),
            new ToolParameterDefinition("limit", "Maximum number of results (1-50, default: 10)", ToolParameterType.Integer, Required: false, DefaultValue: 10),
            new ToolParameterDefinition("filters", "Optional filters object with documentTypes, fileTypes, tags, dateRange", ToolParameterType.Object, Required: false)
        });

    /// <inheritdoc />
    public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

    /// <inheritdoc />
    public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(context.TenantId))
            errors.Add("TenantId is required.");

        // Parse configuration to validate
        if (string.IsNullOrWhiteSpace(tool.Configuration))
        {
            errors.Add("Configuration with search parameters is required.");
            return ToolValidationResult.Failure(errors);
        }

        try
        {
            var config = ParseConfiguration(tool.Configuration);

            if (string.IsNullOrWhiteSpace(config.Query))
                errors.Add("Query parameter is required.");

            // Validate scope and required parameters
            var scope = config.Scope?.ToLowerInvariant() ?? "entity";
            if (scope == "entity")
            {
                if (string.IsNullOrWhiteSpace(config.EntityType))
                    errors.Add("entity_type is required when scope is 'entity'.");
                if (string.IsNullOrWhiteSpace(config.EntityId))
                    errors.Add("entity_id is required when scope is 'entity'.");
                else if (!Guid.TryParse(config.EntityId, out _))
                    errors.Add("entity_id must be a valid GUID.");
            }
            else if (scope == "documentids")
            {
                if (config.DocumentIds == null || config.DocumentIds.Length == 0)
                    errors.Add("document_ids is required when scope is 'documentIds'.");
            }
            else
            {
                errors.Add($"Invalid scope '{scope}'. Must be 'entity' or 'documentIds'.");
            }

            // Validate limit
            if (config.Limit is < 1 or > MaxLimit)
                errors.Add($"limit must be between 1 and {MaxLimit}.");
        }
        catch (JsonException ex)
        {
            errors.Add($"Invalid configuration JSON: {ex.Message}");
        }

        return errors.Count == 0 ? ToolValidationResult.Success() : ToolValidationResult.Failure(errors);
    }

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(
        ToolExecutionContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        // JPS format detection: if ActionSystemPrompt is JPS, execute search then
        // delegate prompt rendering to PromptSchemaRenderer with search results as template parameters.
        if (IsJpsFormat(context.ActionSystemPrompt))
        {
            return await ExecuteViaJpsAsync(context, tool, cancellationToken);
        }

        var stopwatch = Stopwatch.StartNew();
        var startedAt = DateTimeOffset.UtcNow;

        try
        {
            _logger.LogInformation(
                "Starting semantic search for analysis {AnalysisId}, tenant {TenantId}",
                context.AnalysisId, context.TenantId);

            // Parse configuration
            var config = ParseConfiguration(tool.Configuration!);
            var limit = Math.Clamp(config.Limit ?? DefaultLimit, 1, MaxLimit);

            // Execute search, trimmed to the caller's readable documents (task 176)
            var (response, trim) = await SearchReadableAsync(config, limit, context, cancellationToken);

            stopwatch.Stop();

            // Build result data
            var resultData = new SemanticSearchToolResult
            {
                Query = config.Query!,
                TotalResults = response.Metadata.TotalResults,
                ReturnedResults = response.Metadata.ReturnedResults,
                SearchDurationMs = response.Metadata.SearchDurationMs,
                ExecutedMode = response.Metadata.ExecutedMode,
                Results = response.Results.Select(r => new SearchResultItem
                {
                    DocumentId = r.DocumentId,
                    Name = ModelFileName.IfNamed(r.Name),
                    DocumentType = r.DocumentType,
                    FileType = r.FileType,
                    Score = r.CombinedScore,
                    Highlights = r.Highlights,
                    ParentEntityType = r.ParentEntityType,
                    ParentEntityName = r.ParentEntityName
                }).ToList()
            };

            // Build summary for Copilot
            var summary = BuildSummary(resultData);

            // Calculate confidence based on result quality
            var confidence = CalculateConfidence(response);

            var executionMetadata = new ToolExecutionMetadata
            {
                StartedAt = startedAt,
                CompletedAt = DateTimeOffset.UtcNow,
                ModelCalls = 1 // Embedding generation counts as 1 model call
            };

            _logger.LogInformation(
                "Semantic search completed for {AnalysisId}: {ResultCount}/{TotalCount} results in {Duration}ms",
                context.AnalysisId, response.Metadata.ReturnedResults,
                response.Metadata.TotalResults, stopwatch.ElapsedMilliseconds);

            // Include warnings from search response
            var warnings = response.Metadata.Warnings?
                .Select(w => $"{w.Code}: {w.Message}")
                .ToList() ?? new List<string>();
            if (trim.Withheld)
            {
                warnings.Add($"{WithheldWarningCode}: {trim.WithheldMessage}");
            }

            return ToolResult.Ok(
                HandlerId,
                tool.Id,
                tool.Name,
                resultData,
                summary,
                confidence,
                executionMetadata,
                warnings.Count > 0 ? warnings : null);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Semantic search cancelled for analysis {AnalysisId}", context.AnalysisId);
            return ToolResult.Error(
                HandlerId,
                tool.Id,
                tool.Name,
                "Semantic search was cancelled.",
                ToolErrorCodes.Cancelled,
                new ToolExecutionMetadata
                {
                    StartedAt = startedAt,
                    CompletedAt = DateTimeOffset.UtcNow
                });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Semantic search failed for analysis {AnalysisId}", context.AnalysisId);
            return ToolResult.Error(
                HandlerId,
                tool.Id,
                tool.Name,
                $"Semantic search failed: {ex.Message}",
                ToolErrorCodes.InternalError,
                new ToolExecutionMetadata
                {
                    StartedAt = startedAt,
                    CompletedAt = DateTimeOffset.UtcNow
                });
        }
    }

    /// <summary>
    /// Detects whether a raw prompt string is JPS format.
    /// </summary>
    private static bool IsJpsFormat(string? rawPrompt)
    {
        return !string.IsNullOrWhiteSpace(rawPrompt)
            && rawPrompt.TrimStart().StartsWith("{")
            && rawPrompt.Contains("\"$schema\"");
    }

    /// <summary>
    /// Executes semantic search using custom Azure AI Search integration, then delegates
    /// prompt rendering to PromptSchemaRenderer with search results injected as template parameters.
    /// </summary>
    private async Task<ToolResult> ExecuteViaJpsAsync(
        ToolExecutionContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var startedAt = DateTimeOffset.UtcNow;

        try
        {
            _logger.LogInformation(
                "Starting JPS-based semantic search for analysis {AnalysisId}, tenant {TenantId}",
                context.AnalysisId, context.TenantId);

            // Step 1: Execute Azure AI Search (preserve existing custom logic)
            var config = ParseConfiguration(tool.Configuration!);
            var limit = Math.Clamp(config.Limit ?? DefaultLimit, 1, MaxLimit);
            SemanticSearchResponse response;
            try
            {
                (response, _) = await SearchReadableAsync(config, limit, context, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Graceful fallback: empty results on search error
                _logger.LogWarning(ex,
                    "Search failed for JPS analysis {AnalysisId}, proceeding with empty results",
                    context.AnalysisId);
                response = new SemanticSearchResponse
                {
                    Results = Array.Empty<SearchResult>(),
                    Metadata = new SearchMetadata()
                };
            }

            // Step 2: Format search results for template injection
            var searchResultsJson = FormatSearchResultsForTemplate(response);

            // Step 3: Build template parameters with search results
            var templateParameters = context.TemplateParameters != null
                ? new Dictionary<string, object?>(context.TemplateParameters)
                : new Dictionary<string, object?>();

            templateParameters["searchResults"] = searchResultsJson;
            templateParameters["searchQuery"] = config.Query ?? string.Empty;
            templateParameters["totalResults"] = response.Metadata.TotalResults;
            templateParameters["searchDurationMs"] = response.Metadata.SearchDurationMs;

            // Step 4: Render prompt via PromptSchemaRenderer
            var rendered = _promptSchemaRenderer.Render(
                context.ActionSystemPrompt,
                context.SkillContext,
                context.KnowledgeContext,
                context.Document?.ExtractedText,
                templateParameters,
                context.DownstreamNodes,
                context.AdditionalKnowledge,
                context.AdditionalSkills,
                userFocus: context.UserContext
            );

            var prompt = rendered.PromptText;
            var inputTokens = EstimateTokens(prompt);
            var useStructuredOutput = rendered.JsonSchema != null;

            _logger.LogDebug(
                "Executing JPS semantic search, format: {Format}, structuredOutput: {StructuredOutput}, searchResults: {ResultCount}, estimated tokens: {Tokens}",
                rendered.Format, useStructuredOutput, response.Metadata.ReturnedResults, inputTokens);

            // Step 5: Call AI model with rendered prompt
            string aiResponse;
            if (useStructuredOutput)
            {
                var schemaBinaryData = BinaryData.FromString(rendered.JsonSchema!.ToJsonString());
                var schemaName = rendered.SchemaName ?? "semantic_search_analysis";

                aiResponse = await _openAiClient.GetStructuredCompletionRawAsync(
                    prompt,
                    schemaBinaryData,
                    schemaName,
                    temperature: (float)context.Temperature,
                    cancellationToken: cancellationToken);
            }
            else
            {
                aiResponse = await _openAiClient.GetCompletionAsync(
                    prompt,
                    cancellationToken: cancellationToken);
            }

            var outputTokens = EstimateTokens(aiResponse);
            stopwatch.Stop();

            // Step 6: Parse AI response
            object resultData;
            double confidence = 0.8;

            try
            {
                var jsonResult = JsonSerializer.Deserialize<JsonNode>(aiResponse.Trim());
                if (jsonResult is JsonObject resultObj)
                {
                    if (resultObj.TryGetPropertyValue("confidence", out var confNode))
                    {
                        confidence = Math.Clamp(confNode?.GetValue<double>() ?? 0.8, 0.0, 1.0);
                    }
                    resultData = jsonResult;
                }
                else
                {
                    resultData = new { rawResponse = aiResponse };
                }
            }
            catch (JsonException)
            {
                resultData = new { rawResponse = aiResponse, parseError = true };
                confidence = 0.5;
            }

            // Adjust confidence based on search result quality
            if (response.Results.Count > 0)
            {
                var searchConfidence = CalculateConfidence(response);
                confidence = (confidence + searchConfidence) / 2.0;
            }

            var executionMetadata = new ToolExecutionMetadata
            {
                StartedAt = startedAt,
                CompletedAt = DateTimeOffset.UtcNow,
                InputTokens = inputTokens,
                OutputTokens = outputTokens,
                ModelCalls = 2, // 1 embedding (search) + 1 completion
                ModelName = "gpt-4o"
            };

            _logger.LogInformation(
                "JPS semantic search complete for {AnalysisId}: {ResultCount} search results, AI analysis in {Duration}ms",
                context.AnalysisId, response.Metadata.ReturnedResults, stopwatch.ElapsedMilliseconds);

            return ToolResult.Ok(
                HandlerId,
                tool.Id,
                tool.Name,
                resultData,
                aiResponse,
                confidence,
                executionMetadata);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("JPS semantic search cancelled for analysis {AnalysisId}", context.AnalysisId);
            return ToolResult.Error(
                HandlerId,
                tool.Id,
                tool.Name,
                "Semantic search was cancelled.",
                ToolErrorCodes.Cancelled,
                new ToolExecutionMetadata
                {
                    StartedAt = startedAt,
                    CompletedAt = DateTimeOffset.UtcNow
                });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "JPS semantic search failed for analysis {AnalysisId}", context.AnalysisId);
            return ToolResult.Error(
                HandlerId,
                tool.Id,
                tool.Name,
                $"Semantic search failed: {ex.Message}",
                ToolErrorCodes.InternalError,
                new ToolExecutionMetadata
                {
                    StartedAt = startedAt,
                    CompletedAt = DateTimeOffset.UtcNow
                });
        }
    }

    /// <summary>
    /// Formats search results into a JSON string suitable for template parameter injection.
    /// </summary>
    private static string FormatSearchResultsForTemplate(SemanticSearchResponse response)
    {
        if (response.Results.Count == 0)
        {
            return "[]";
        }

        var results = response.Results.Select(r => new
        {
            documentId = r.DocumentId,
            name = ModelFileName.IfNamed(r.Name),
            documentType = r.DocumentType,
            fileType = r.FileType,
            score = r.CombinedScore,
            highlights = r.Highlights,
            parentEntityType = r.ParentEntityType,
            parentEntityName = r.ParentEntityName
        });

        return JsonSerializer.Serialize(results, new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }

    /// <summary>
    /// Estimate token count for a text string.
    /// </summary>
    private static int EstimateTokens(string text)
    {
        return (int)Math.Ceiling(text.Length / 4.0);
    }

    /// <summary>
    /// Parses the configuration JSON into a typed object.
    /// </summary>
    private static SemanticSearchConfig ParseConfiguration(string configJson)
    {
        return JsonSerializer.Deserialize<SemanticSearchConfig>(configJson, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? new SemanticSearchConfig();
    }

    private const string WithheldWarningCode = "RESULTS_WITHHELD";

    /// <summary>
    /// Runs the configured search from a 2× candidate pool and keeps at most <paramref name="limit"/> rows whose document
    /// the run principal can read (task 176). Counts in the metadata describe the rows returned, never the index count.
    /// With no verified caller the search is not run.
    /// </summary>
    private async Task<(SemanticSearchResponse Response, RetrievalTrimResult<SearchResult> Trim)> SearchReadableAsync(
        SemanticSearchConfig config,
        int limit,
        ToolExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (!_accessTrim.CanEvaluate(context.CallerObjectId))
        {
            _logger.LogWarning(
                "Semantic search tool withheld for analysis {AnalysisId}: no verified run principal (task 176, fail closed)",
                context.AnalysisId);
            var withheld = await _accessTrim.TrimAsync(
                Array.Empty<SearchResult>(), r => r.DocumentId, context.CallerObjectId, cancellationToken);
            return (new SemanticSearchResponse { Results = Array.Empty<SearchResult>(), Metadata = new SearchMetadata() }, withheld);
        }

        var response = await _searchService.SearchAsync(
            BuildSearchRequest(config, RetrievalAccessTrim.CandidatePoolSize(limit)),
            context.TenantId,
            cancellationToken);

        var trim = await _accessTrim.TrimAsync(response.Results, r => r.DocumentId, context.CallerObjectId, cancellationToken);
        if (trim.Withheld)
        {
            _logger.LogWarning(
                "Semantic search tool withheld all rows for analysis {AnalysisId}: {Outcome} (task 176, fail closed)",
                context.AnalysisId, trim.Outcome);
        }
        var page = trim.Rows.Take(limit).ToList();

        return (response with
        {
            Results = page,
            Metadata = response.Metadata with { TotalResults = page.Count, ReturnedResults = page.Count }
        }, trim);
    }

    /// <summary>
    /// Builds a SemanticSearchRequest from the configuration.
    /// </summary>
    private static SemanticSearchRequest BuildSearchRequest(SemanticSearchConfig config, int limit)
    {
        // Normalize scope for comparison, but use proper casing in request
        var scopeNormalized = config.Scope?.ToLowerInvariant() ?? "entity";
        var scopeForRequest = scopeNormalized == "documentids" ? SearchScope.DocumentIds : SearchScope.Entity;

        // Determine values based on scope
        string? entityType = null;
        string? entityId = null;
        IReadOnlyList<string>? documentIds = null;

        if (scopeNormalized == "entity")
        {
            entityType = config.EntityType;
            entityId = config.EntityId;
        }
        else if (scopeNormalized == "documentids" && config.DocumentIds != null)
        {
            // Filter to valid GUID strings only
            documentIds = config.DocumentIds
                .Where(id => Guid.TryParse(id, out _))
                .ToList();
        }

        // Build filters if provided
        SearchFilters? filters = null;
        if (config.Filters != null)
        {
            filters = new SearchFilters
            {
                DocumentTypes = config.Filters.DocumentTypes,
                FileTypes = config.Filters.FileTypes,
                Tags = config.Filters.Tags,
                DateRange = config.Filters.DateRange != null
                    ? new DateRangeFilter
                    {
                        From = config.Filters.DateRange.From,
                        To = config.Filters.DateRange.To
                    }
                    : null
            };
        }

        // Create request using object initializer (all init-only properties)
        return new SemanticSearchRequest
        {
            Query = config.Query,
            Scope = scopeForRequest,
            EntityType = entityType,
            EntityId = entityId,
            DocumentIds = documentIds,
            Filters = filters,
            Options = new SearchOptions
            {
                Limit = limit,
                Offset = 0,
                HybridMode = HybridSearchMode.Rrf,
                IncludeHighlights = true
            }
        };
    }

    /// <summary>
    /// Builds a human-readable summary of the search results.
    /// </summary>
    private static string BuildSummary(SemanticSearchToolResult result)
    {
        if (result.ReturnedResults == 0)
        {
            return $"No documents found matching '{result.Query}'.";
        }

        var summary = $"Found {result.TotalResults} document(s) matching '{result.Query}'.";

        if (result.ReturnedResults > 0 && result.Results.Count > 0)
        {
            summary += " Top results:";
            foreach (var item in result.Results.Take(3))
            {
                summary += $"\n- {item.Name} ({item.FileType ?? "unknown"}, score: {item.Score:F2})";
            }

            if (result.ReturnedResults > 3)
            {
                summary += $"\n... and {result.ReturnedResults - 3} more";
            }
        }

        return summary;
    }

    /// <summary>
    /// Calculates a confidence score based on search result quality.
    /// </summary>
    private static double CalculateConfidence(SemanticSearchResponse response)
    {
        if (response.Results.Count == 0)
            return 0.5; // Neutral confidence for no results

        // Base confidence on top result score and result count
        var topScore = response.Results.First().CombinedScore;
        var resultFactor = Math.Min(response.Results.Count / 5.0, 1.0); // More results = more confidence

        // Normalize: RRF scores are typically 0-1, semantic reranker scores are 0-4
        var normalizedScore = topScore > 1 ? topScore / 4.0 : topScore;

        return Math.Clamp(normalizedScore * 0.7 + resultFactor * 0.3, 0.0, 1.0);
    }
}

/// <summary>
/// Configuration for semantic search tool.
/// </summary>
internal class SemanticSearchConfig
{
    public string? Query { get; set; }
    public string? Scope { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string[]? DocumentIds { get; set; }
    public int? Limit { get; set; }
    public SearchFiltersConfig? Filters { get; set; }
}

/// <summary>
/// Filters configuration for semantic search.
/// </summary>
internal class SearchFiltersConfig
{
    public IReadOnlyList<string>? DocumentTypes { get; set; }
    public IReadOnlyList<string>? FileTypes { get; set; }
    public IReadOnlyList<string>? Tags { get; set; }
    public DateRangeConfig? DateRange { get; set; }
}

/// <summary>
/// Date range filter configuration.
/// </summary>
internal class DateRangeConfig
{
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? To { get; set; }
}

/// <summary>
/// Result structure for semantic search tool output.
/// </summary>
public class SemanticSearchToolResult
{
    /// <summary>The search query that was executed.</summary>
    public string Query { get; set; } = string.Empty;

    /// <summary>Total number of matching documents.</summary>
    public long TotalResults { get; set; }

    /// <summary>Number of results returned in this response.</summary>
    public int ReturnedResults { get; set; }

    /// <summary>Search execution time in milliseconds.</summary>
    public long SearchDurationMs { get; set; }

    /// <summary>The search mode that was executed (rrf, vectorOnly, keywordOnly).</summary>
    public string? ExecutedMode { get; set; }

    /// <summary>The search results.</summary>
    public List<SearchResultItem> Results { get; set; } = new();
}

/// <summary>
/// Individual search result item for tool output.
/// </summary>
public class SearchResultItem
{
    /// <summary>Document identifier.</summary>
    public string? DocumentId { get; set; }

    /// <summary>Document name.</summary>
    public string? Name { get; set; }

    /// <summary>Document type classification.</summary>
    public string? DocumentType { get; set; }

    /// <summary>File type/extension.</summary>
    public string? FileType { get; set; }

    /// <summary>Combined relevance score.</summary>
    public double Score { get; set; }

    /// <summary>Highlighted text snippets.</summary>
    public IReadOnlyList<string>? Highlights { get; set; }

    /// <summary>Parent entity type.</summary>
    public string? ParentEntityType { get; set; }

    /// <summary>Parent entity name.</summary>
    public string? ParentEntityName { get; set; }
}
