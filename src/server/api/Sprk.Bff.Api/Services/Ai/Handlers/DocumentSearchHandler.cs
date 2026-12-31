using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Services.Ai.Handlers;

/// <summary>
/// Chat-side (and playbook-side) typed handler that performs document vector search over the
/// tenant's knowledge index (R6 Wave 8). Replaces the legacy hardcoded
/// <c>DocumentSearch chat-tools</c> class previously instantiated in
/// <c>SprkChatAgentFactory.ResolveTools</c>.
/// </summary>
/// <remarks>
/// <para>
/// <strong>One handler, two methods</strong>: two <c>sprk_analysistool</c> rows
/// (<c>DOCUMENT-SEARCH</c> and <c>DOCUMENT-DISCOVERY</c>) share this single
/// <c>sprk_handlerclass = DocumentSearchHandler</c>. Each row's
/// <c>sprk_configuration.method</c> selects the internal method. This mirrors the
/// <see cref="KnowledgeRetrievalHandler"/> shape (R6 Wave 7c) — distinct LLM tools with
/// distinct descriptions + behavior, one handler class.
/// </para>
/// <list type="bullet">
/// <item><c>method = "SearchDocuments"</c> — targeted hybrid (semantic + vector + keyword)
/// search against the knowledge index, scoped to the playbook's knowledge sources when
/// <see cref="ChatInvocationContext.KnowledgeScope"/> carries
/// <c>RagKnowledgeSourceIds</c>. Emits an <c>output_pane</c> <c>SearchResults</c> widget
/// alongside the text response (preserves the pre-R6 Gap-1 fix behavior).</item>
/// <item><c>method = "SearchDiscovery"</c> — broad discovery search across the documents the caller may open (not
/// knowledge-scoped), through the component Copilot's <c>spaarke_search_documents</c> uses: consolidation-r1 task 050
/// (FR-23, #3664) switched it to <see cref="SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync(HttpContext?, SemanticSearchRequest?, CancellationToken)"/>
/// (CAPABILITY-INDEX row 43) after a parity test on recorded inputs passed. A matter, project or invoice host is
/// <c>scope=entity</c> (the caller's Read on the host is checked first); any other host, or none, is <c>scope=all</c>
/// (each row authorized against its parent record). Hits are documents, not chunks; excerpts are the index highlight,
/// truncated to 300 chars. Also emits an <c>output_pane</c> <c>SearchResults</c> widget with
/// <c>isDiscovery=true</c>.</item>
/// </list>
/// <para>
/// <strong>Citations + widget events</strong>: per the R6 Wave 7b infrastructure contract,
/// the handler returns citation envelopes + widget envelopes via
/// <see cref="ToolResult.Metadata"/> using <see cref="ToolResultMetadataKeys.Citations"/> +
/// <see cref="ToolResultMetadataKeys.Widget"/>. The <c>ToolHandlerToAIFunctionAdapter</c>
/// accumulates citations into the per-chat-turn <c>CitationContext</c> and emits the SSE
/// event via the captured writer delegate.
/// </para>
/// <para>
/// <strong>Capability gate</strong>: NOT set. Per Wave 8 design, both DocumentSearch and
/// DocumentDiscovery should be available to ALL playbooks — mirroring the legacy hardcoded behavior where the only
/// gate was a working search registration (<see cref="IRagService"/> for SearchDocuments; the semantic search
/// component for SearchDiscovery since task 050). The corresponding
/// <c>sprk_requiredcapability</c> column is null/empty (always-available per Wave 7b
/// filter semantics).
/// </para>
/// <para>
/// <strong>Dependencies</strong>: <see cref="IRagService"/> (SearchDocuments only), <see cref="IRetrievalAccessTrim"/> and
/// <see cref="IHttpContextAccessor"/> (SearchDiscovery runs as the request's caller). Resolved via
/// constructor injection (auto-discovered by <c>ToolFrameworkExtensions.AddToolHandlersFromAssembly</c>).
/// </para>
/// <para>
/// <strong>Access trim (unified-access-control-r2 task 176, #1511)</strong>: every row passes through
/// <see cref="IRetrievalAccessTrim"/> before it reaches the text, the citations or the widget, so a caller sees only
/// documents they can Read. The caller is <see cref="ChatInvocationContext.UserId"/> on the chat path and
/// <see cref="ToolExecutionContext.CallerObjectId"/> (the run principal) on the playbook path; without one, or when it is
/// not the request's principal, no rows are returned and the result says so (both methods). SearchDocuments searches the
/// tenant (never bound to the host; the trim is the access control). SearchDiscovery's whole access decision is the
/// shared as-caller method's (task 050): a refusal comes back as a <see cref="ToolResult"/> error carrying the method's
/// <c>ReasonCode</c>. Retrieval never returns an untrimmed tenant-wide page.
/// </para>
/// <para>
/// <strong>Invocation contexts</strong>: <see cref="InvocationContextKind.Both"/>. Playbook
/// path reads <c>query</c> / <c>topK</c> from <see cref="AnalysisTool.Configuration"/> and
/// does NOT emit the widget envelope (playbook orchestration has no SSE channel). Chat path
/// reads from <see cref="ChatInvocationContext.ToolArgumentsJson"/> and returns both
/// citations + widget.
/// </para>
/// <para>
/// <strong>ADR compliance</strong>:
/// </para>
/// <list type="bullet">
/// <item><strong>ADR-010</strong>: auto-discovered; ZERO manual DI line.</item>
/// <item><strong>ADR-013</strong>: lives under <c>Services/Ai/Handlers/</c>; CRUD-side code
/// never injects this handler.</item>
/// <item><strong>ADR-014</strong>: <see cref="ToolInvocationContextBase.TenantId"/> is
/// validated on both paths; SearchDocuments passes it to <see cref="IRagService"/> as a required filter, and
/// SearchDiscovery searches the tenant of the caller's token (the shared method's <c>tid</c> rule), so
/// cross-tenant leakage is impossible. <see cref="ChatInvocationContext.KnowledgeScope"/>
/// adds an optional playbook-level filter on top of the tenant filter
/// (SearchDocuments uses RagKnowledgeSourceIds; SearchDiscovery uses ParentEntity scoping).</item>
/// <item><strong>ADR-015</strong>: telemetry emits handler name + IDs + method discriminator
/// + result count + duration ONLY. NEVER the query text, citation excerpt content, or
/// widget data content. Query text MAY appear at <see cref="LogLevel.Debug"/> only.</item>
/// <item><strong>ADR-029</strong>: BCL-only implementation; per-handler publish-size delta
/// ≤+0.1 MB.</item>
/// </list>
/// </remarks>
public sealed class DocumentSearchHandler : IToolHandler
{
    private const string HandlerIdValue = nameof(DocumentSearchHandler);

    internal const string MethodSearchDocuments = "SearchDocuments";
    internal const string MethodSearchDiscovery = "SearchDiscovery";

    private static readonly HashSet<string> SupportedMethods = new(StringComparer.Ordinal)
    {
        MethodSearchDocuments,
        MethodSearchDiscovery
    };

    private const int DefaultDocumentsTopK = 5;
    private const int DefaultDiscoveryTopK = 10;
    private const int MaxTopK = 20;
    private const int DiscoveryExcerptCap = 300;

    /// <summary>The longest discovery query: the document search route's <c>[StringLength(1000)]</c> on <see cref="SemanticSearchRequest.Query"/>.</summary>
    internal const int MaxDiscoveryQueryLength = 1000;

    /// <summary>Appended when the shared method marked the page <c>PARTIAL_RESULTS</c>.</summary>
    private const string PartialResultsNote =
        "Some matching documents may be missing because their access could not be confirmed or they are filed under records you cannot open.";

    private static readonly string? CheckFailedMessage =
        new RetrievalTrimResult<object>(Array.Empty<object>(), RetrievalTrimOutcome.CheckFailed, 0).WithheldMessage;

    private static readonly Regex HighlightMarkup = new("<[^>]+>", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private const int DocumentsExcerptCap = 400;

    private readonly IRagService _ragService;
    private readonly IRetrievalAccessTrim _accessTrim;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<DocumentSearchHandler> _logger;

    public DocumentSearchHandler(
        IRagService ragService,
        IRetrievalAccessTrim accessTrim,
        IHttpContextAccessor httpContextAccessor,
        ILogger<DocumentSearchHandler> logger)
    {
        _ragService = ragService ?? throw new ArgumentNullException(nameof(ragService));
        _accessTrim = accessTrim ?? throw new ArgumentNullException(nameof(accessTrim));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string HandlerId => HandlerIdValue;

    /// <inheritdoc />
    public ToolHandlerMetadata Metadata { get; } = new(
        Name: "Document Search",
        Description: "Performs hybrid vector + semantic + keyword search across indexed document content. " +
                     "Provides two methods: 'SearchDocuments' is a targeted search scoped to the playbook's " +
                     "knowledge sources (when bound) and is best for specific topics, clauses, or information; " +
                     "'SearchDiscovery' is a broad discovery search across all indexed documents for the " +
                     "tenant (or scoped to a parent entity when host context is provided), useful for " +
                     "exploring what documents are available or finding related content across the corpus. " +
                     "Both methods register citations so the LLM can use [N] markers in its response and emit " +
                     "an output-pane SearchResults widget for the UI.",
        Version: "1.0.0",
        SupportedInputTypes: new[] { "text/plain" },
        Parameters: new[]
        {
            new ToolParameterDefinition("query", "Search query text.", ToolParameterType.String, Required: true),
            new ToolParameterDefinition("topK", "Max number of results. Default 5 (SearchDocuments) / 10 (SearchDiscovery), max 20.", ToolParameterType.Integer, Required: false)
        });

    /// <inheritdoc />
    public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

    /// <inheritdoc />
    public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Both;

    /// <inheritdoc />
    public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool)
    {
        if (string.IsNullOrWhiteSpace(context.TenantId))
            return ToolValidationResult.Failure("TenantId is required.");

        return ToolValidationResult.Success();
    }

    /// <inheritdoc />
    public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool)
    {
        if (string.IsNullOrWhiteSpace(context.TenantId))
            return ToolValidationResult.Failure("TenantId is required.");

        if (string.IsNullOrWhiteSpace(context.ToolArgumentsJson))
            return ToolValidationResult.Failure("Tool arguments JSON is required for chat invocation.");

        var method = ResolveMethod(tool.Configuration);
        if (!SupportedMethods.Contains(method))
        {
            return ToolValidationResult.Failure(
                $"Configured method '{method}' is not supported. Use 'SearchDocuments' or 'SearchDiscovery'.");
        }

        try
        {
            using var doc = JsonDocument.Parse(context.ToolArgumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return ToolValidationResult.Failure("Tool arguments must be a JSON object.");

            if (!doc.RootElement.TryGetProperty("query", out var queryProp) ||
                queryProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(queryProp.GetString()))
            {
                return ToolValidationResult.Failure(
                    "Tool arguments must include a non-empty 'query' string field.");
            }
        }
        catch (JsonException ex)
        {
            return ToolValidationResult.Failure($"Tool arguments JSON is malformed: {ex.Message}");
        }

        return ToolValidationResult.Success();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Playbook-context path. Reads <c>query</c> / <c>topK</c> + <c>method</c> from the tool's
    /// <see cref="AnalysisTool.Configuration"/> JSON. Does NOT emit the widget envelope
    /// (playbook orchestration has no SSE channel). Citations are still returned via
    /// <see cref="ToolResult.Metadata"/> — if a future playbook step wires an accumulator
    /// it will be honored.
    /// </remarks>
    public async Task<ToolResult> ExecuteAsync(
        ToolExecutionContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var startedAt = DateTimeOffset.UtcNow;
        var method = ResolveMethod(tool.Configuration);

        try
        {
            _logger.LogInformation(
                "DocumentSearchHandler executing method '{Method}' for analysis {AnalysisId}, tool {ToolId}",
                method, context.AnalysisId, tool.Id);

            cancellationToken.ThrowIfCancellationRequested();

            var args = ParseChatArgs(tool.Configuration);

            return await DispatchAsync(
                method: method,
                tenantId: context.TenantId,
                query: args.Query,
                topK: args.TopK,
                knowledgeSourceIds: null, // No playbook-level scope on the playbook path (forward-compat)
                parentEntityType: null,
                parentEntityId: null,
                callerObjectId: context.CallerObjectId,
                tool: tool,
                emitWidget: false,
                startedAt: startedAt,
                stopwatch: stopwatch,
                correlationLogId: context.AnalysisId.ToString(),
                cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning(
                "DocumentSearchHandler cancelled for analysis {AnalysisId} method '{Method}'",
                context.AnalysisId, method);
            return BuildCancelledResult(tool, startedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "DocumentSearchHandler failed for analysis {AnalysisId} method '{Method}': {ErrorType}",
                context.AnalysisId, method, ex.GetType().Name);
            return BuildInternalErrorResult(tool, ex, startedAt);
        }
    }

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteChatAsync(
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var startedAt = DateTimeOffset.UtcNow;
        var method = ResolveMethod(tool.Configuration);

        try
        {
            _logger.LogInformation(
                "DocumentSearchHandler chat-invocation method '{Method}' for session {ChatSessionId}, decision {DecisionId}",
                method, context.ChatSessionId, context.DecisionId);

            cancellationToken.ThrowIfCancellationRequested();

            var args = ParseChatArgs(context.ToolArgumentsJson);

            // SearchDocuments uses knowledge-source-ID scoping (when bound to a playbook).
            // SearchDiscovery uses parent-entity scoping for a matter/project/invoice host; SearchDocuments never does
            // (task 176 fix round 2). Both are trimmed to what the caller can read.
            IReadOnlyList<string>? knowledgeSourceIds =
                context.KnowledgeScope?.RagKnowledgeSourceIds is { Count: > 0 } ids
                    ? ids
                    : null;
            var parentEntityType = context.KnowledgeScope?.ParentEntityType;
            var parentEntityId = context.KnowledgeScope?.ParentEntityId;

            return await DispatchAsync(
                method: method,
                tenantId: context.TenantId,
                query: args.Query,
                topK: args.TopK,
                knowledgeSourceIds: knowledgeSourceIds,
                parentEntityType: parentEntityType,
                parentEntityId: parentEntityId,
                callerObjectId: context.UserId,
                tool: tool,
                emitWidget: true,
                startedAt: startedAt,
                stopwatch: stopwatch,
                correlationLogId: $"session={context.ChatSessionId},decision={context.DecisionId}",
                cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning(
                "DocumentSearchHandler chat cancelled for session {ChatSessionId}, decision {DecisionId}, method '{Method}'",
                context.ChatSessionId, context.DecisionId, method);
            return BuildCancelledResult(tool, startedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "DocumentSearchHandler chat failed for session {ChatSessionId}, decision {DecisionId}, method '{Method}': {ErrorType}",
                context.ChatSessionId, context.DecisionId, method, ex.GetType().Name);
            return BuildInternalErrorResult(tool, ex, startedAt);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Dispatcher
    // ─────────────────────────────────────────────────────────────────────────────

    private async Task<ToolResult> DispatchAsync(
        string method,
        string tenantId,
        string? query,
        int? topK,
        IReadOnlyList<string>? knowledgeSourceIds,
        string? parentEntityType,
        string? parentEntityId,
        string? callerObjectId,
        AnalysisTool tool,
        bool emitWidget,
        DateTimeOffset startedAt,
        Stopwatch stopwatch,
        string correlationLogId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            stopwatch.Stop();
            return ToolResult.Error(
                HandlerId, tool.Id, tool.Name,
                "query is required.",
                ToolErrorCodes.ValidationFailed,
                new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow });
        }

        if (string.Equals(method, MethodSearchDocuments, StringComparison.Ordinal))
        {
            return await ExecuteSearchDocumentsAsync(
                tenantId, query!, topK ?? DefaultDocumentsTopK, knowledgeSourceIds,
                callerObjectId, tool, emitWidget, startedAt, stopwatch, correlationLogId, cancellationToken);
        }

        // SearchDiscovery (the dispatcher's else branch — ValidateChat already enforced
        // the SupportedMethods constraint on the chat path; playbook path falls through to
        // discovery if the configuration discriminator is missing/unknown, matching the
        // less-destructive default convention used by KnowledgeRetrievalHandler).
        return await ExecuteSearchDiscoveryAsync(
            query!, topK ?? DefaultDiscoveryTopK, parentEntityType, parentEntityId, callerObjectId, tool,
            emitWidget, startedAt, stopwatch, correlationLogId, cancellationToken);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // SearchDocuments — targeted, knowledge-scoped
    // ─────────────────────────────────────────────────────────────────────────────

    private async Task<ToolResult> ExecuteSearchDocumentsAsync(
        string tenantId,
        string query,
        int topK,
        IReadOnlyList<string>? knowledgeSourceIds,
        string? callerObjectId,
        AnalysisTool tool,
        bool emitWidget,
        DateTimeOffset startedAt,
        Stopwatch stopwatch,
        string correlationLogId,
        CancellationToken cancellationToken)
    {
        var clampedTopK = Math.Clamp(topK, 1, MaxTopK);

        // Task 176 fix round 2 (main-session decision; supersedes POML goal 4 for SearchDocuments): NOT bound to
        // the host. The trim is the access control, and binding only cost findability: a work-assignment host found
        // nothing, and after #1517 a matter host would miss documents filed under its work assignments.
        var options = new RagSearchOptions
        {
            TenantId = tenantId,
            TopK = clampedTopK,
            KnowledgeSourceIds = knowledgeSourceIds,
            UseSemanticRanking = true,
            UseVectorSearch = true,
            UseKeywordSearch = true
        };

        var (response, trim) = await _accessTrim.SearchReadableAsync(
            _ragService, query, options, callerObjectId, cancellationToken);

        stopwatch.Stop();

        if (trim.Withheld)
        {
            return BuildWithheldResult(
                MethodSearchDocuments, query, emitWidget, trim.Outcome, trim.WithheldMessage, tool, startedAt, correlationLogId, stopwatch);
        }

        if (response.Results.Count == 0)
        {
            _logger.LogInformation(
                "DocumentSearchHandler ({Correlation}) SearchDocuments empty in {Duration}ms",
                correlationLogId, stopwatch.ElapsedMilliseconds);

            var emptyResult = ToolResult.Ok(
                HandlerId, tool.Id, tool.Name,
                data: new DocumentSearchPayload
                {
                    Method = MethodSearchDocuments,
                    Message = "No relevant documents found for the given query.",
                    ResultCount = 0
                },
                summary: "No relevant documents found.",
                confidence: 0.0,
                execution: new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow });

            // Emit the widget with no rows too, so the Search Results tab replaces the previous search's hits with its empty state.
            return emitWidget
                ? emptyResult with
                {
                    Metadata = new Dictionary<string, object?>
                    {
                        [ToolResultMetadataKeys.Widget] = new ToolResultWidget(
                            PaneType: "output_pane",
                            WidgetType: "SearchResults",
                            Data: new { query, results = Array.Empty<object>() })
                    }
                }
                : emptyResult;
        }

        var formatted = FormatSearchDocumentsText(query, response);

        var citations = response.Results.Select(r => new ToolResultCitation(
            ChunkId: r.Id,
            SourceName: ModelFileName.IfNamed(r.DocumentName),
            PageNumber: null, // page number not available in knowledge index
            Excerpt: r.Content)).ToArray();

        var metadata = new Dictionary<string, object?>
        {
            [ToolResultMetadataKeys.Citations] = citations
        };

        if (emitWidget)
        {
            // Build widget items (preserves the pre-R6 SearchResults widget shape used by the
            // frontend; output_pane → adapter SSE emission).
            var widgetItems = response.Results.Select((r, i) => (object)new
            {
                id = r.Id,
                title = ModelFileName.IfNamed(r.DocumentName),
                chunkId = r.Id,
                documentId = r.DocumentId,
                documentName = ModelFileName.IfNamed(r.DocumentName),
                knowledgeSourceName = ModelFileName.IfNamed(r.KnowledgeSourceName),
                score = RagRelevance.Of(r),
                chunkIndex = r.ChunkIndex,
                chunkCount = r.ChunkCount,
                excerpt = r.Content.Length > DocumentsExcerptCap
                    ? r.Content[..DocumentsExcerptCap] + "…"
                    : r.Content,
                citationMarker = $"[{i + 1}]"
            }).ToArray();

            metadata[ToolResultMetadataKeys.Widget] = new ToolResultWidget(
                PaneType: "output_pane",
                WidgetType: "SearchResults",
                Data: new { query, results = widgetItems });
        }

        // ADR-015: count + outcome + duration only. Never query content, never excerpts at Info.
        _logger.LogInformation(
            "DocumentSearchHandler ({Correlation}) SearchDocuments ok resultCount={ResultCount} in {Duration}ms",
            correlationLogId, response.Results.Count, stopwatch.ElapsedMilliseconds);

        // ADR-015: query text MAY appear at Debug level only.
        _logger.LogDebug(
            "DocumentSearchHandler ({Correlation}) SearchDocuments queryLen={QueryLen}",
            correlationLogId, query.Length);

        return ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: new DocumentSearchPayload
            {
                Method = MethodSearchDocuments,
                Content = formatted,
                ResultCount = response.Results.Count,
                TotalCount = response.TotalCount
            },
            summary: $"Found {response.Results.Count} relevant document(s).",
            confidence: 1.0,
            execution: new ToolExecutionMetadata
            {
                StartedAt = startedAt,
                CompletedAt = DateTimeOffset.UtcNow,
                ModelCalls = 0
            }) with
        {
            Metadata = metadata
        };
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // SearchDiscovery — broad, tenant-wide (or parent-entity scoped), as the caller
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// SearchDiscovery through the component Copilot's <c>spaarke_search_documents</c> uses (consolidation-r1 task 050, FR-23, #3664;
    /// CAPABILITY-INDEX row 43): <see cref="SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync(HttpContext?, SemanticSearchRequest?, CancellationToken)"/>
    /// with the request's own <see cref="HttpContext"/>. The method makes the whole access decision (tenant, caller, token, the host's
    /// Read for <c>scope=entity</c>, the per-row parent check for <c>scope=all</c>, the readable-document trim, pointer stripping) and
    /// fails closed; this handler copies none of it and only maps the answer (ADR-028). The declared caller must still be the request's
    /// principal (<see cref="IRetrievalAccessTrim.CanEvaluate"/>), as before: a run without one gets the withheld result and no search.
    /// </summary>
    private async Task<ToolResult> ExecuteSearchDiscoveryAsync(
        string query,
        int topK,
        string? parentEntityType,
        string? parentEntityId,
        string? callerObjectId,
        AnalysisTool tool,
        bool emitWidget,
        DateTimeOffset startedAt,
        Stopwatch stopwatch,
        string correlationLogId,
        CancellationToken cancellationToken)
    {
        var text = query.Trim();
        if (text.Length > MaxDiscoveryQueryLength)
        {
            stopwatch.Stop();
            return ToolResult.Error(
                HandlerId, tool.Id, tool.Name,
                $"query is too long: send at most {MaxDiscoveryQueryLength} characters.",
                ToolErrorCodes.ValidationFailed,
                new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow });
        }

        // The declared caller (the chat user, or the playbook's run principal) must be the principal on this request: the shared
        // method runs as that principal, so a run with no caller, or another one, is withheld here exactly as the trim withheld it.
        if (!_accessTrim.CanEvaluate(callerObjectId))
        {
            var noCaller = await _accessTrim.TrimAsync(
                Array.Empty<SearchResult>(), r => r.DocumentId, callerObjectId, cancellationToken);
            stopwatch.Stop();
            return BuildWithheldResult(
                MethodSearchDiscovery, text, emitWidget, noCaller.Outcome, noCaller.WithheldMessage, tool, startedAt, correlationLogId, stopwatch);
        }

        // matter / project / invoice host → scope=entity (the host's Read is checked first); any other host, or none → scope=all.
        var (scopeType, scopeId) = CanonicalParentScope(parentEntityType, parentEntityId);
        var request = new SemanticSearchRequest
        {
            Query = text,
            Scope = scopeType is null ? SearchScope.All : SearchScope.Entity,
            EntityType = scopeType,
            EntityId = scopeId,
            Options = new SearchOptions { Limit = Math.Clamp(topK, 1, MaxTopK) },
        };

        var access = await SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync(
            _httpContextAccessor.HttpContext, request, cancellationToken);

        stopwatch.Stop();

        if (access.Outcome == SemanticSearchAccessOutcome.AccessCheckUnavailable)
        {
            return BuildWithheldResult(
                MethodSearchDiscovery, text, emitWidget, RetrievalTrimOutcome.CheckFailed, CheckFailedMessage, tool, startedAt, correlationLogId, stopwatch);
        }

        if (access is not { Outcome: SemanticSearchAccessOutcome.Allowed, Response: { } response })
        {
            // ADR-015: the outcome and the reason code only.
            _logger.LogWarning(
                "DocumentSearchHandler ({Correlation}) SearchDiscovery refused: {Outcome} {ReasonCode} in {Duration}ms",
                correlationLogId, access.Outcome, access.ReasonCode, stopwatch.ElapsedMilliseconds);

            return ToolResult.Error(
                HandlerId, tool.Id, tool.Name,
                access.Detail ?? "Document discovery was refused.",
                access.ReasonCode,
                new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow });
        }

        // GitHub #3496: rows withheld because document access could not be checked are never reported as "nothing matched".
        if (response.Metadata.Warnings?.Any(w => w.Code == SearchWarningCode.AccessCheckUnavailable) == true)
        {
            return BuildWithheldResult(
                MethodSearchDiscovery, text, emitWidget, RetrievalTrimOutcome.CheckFailed, CheckFailedMessage, tool, startedAt, correlationLogId, stopwatch);
        }

        var warnings = response.Metadata.Warnings?.Select(w => w.Code).Distinct(StringComparer.Ordinal).ToArray();
        var partial = warnings?.Contains(SearchWarningCode.PartialResults) == true;
        var results = response.Results;

        if (results.Count == 0)
        {
            _logger.LogInformation(
                "DocumentSearchHandler ({Correlation}) SearchDiscovery empty partial={Partial} in {Duration}ms",
                correlationLogId, partial, stopwatch.ElapsedMilliseconds);

            var emptyResult = ToolResult.Ok(
                HandlerId, tool.Id, tool.Name,
                data: new DocumentSearchPayload
                {
                    Method = MethodSearchDiscovery,
                    Message = partial
                        ? "No documents you can open were discovered for the given query. " + PartialResultsNote
                        : "No documents discovered matching the given query.",
                    ResultCount = 0
                },
                summary: "No documents discovered.",
                confidence: 0.0,
                execution: new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow });

            // Emit the widget with no rows too (same shape as the non-empty path), so the Search Results tab shows its empty state.
            return emitWidget
                ? emptyResult with
                {
                    Metadata = new Dictionary<string, object?>
                    {
                        [ToolResultMetadataKeys.Widget] = new ToolResultWidget(
                            PaneType: "output_pane",
                            WidgetType: "SearchResults",
                            Data: warnings is { Length: > 0 }
                                ? new { query = text, results = Array.Empty<object>(), isDiscovery = true, warnings }
                                : new { query = text, results = Array.Empty<object>(), isDiscovery = true })
                    }
                }
                : emptyResult;
        }

        var previews = results.Select(DiscoveryPreview).ToArray();
        var formatted = FormatSearchDiscoveryText(text, results, previews, partial);

        // One citation per document: the hit is a document (not a chunk), so its id is the citation's key.
        var citations = results.Select((r, i) => new ToolResultCitation(
            ChunkId: r.DocumentId ?? string.Empty,
            SourceName: ModelFileName.IfNamed(r.Name) ?? string.Empty,
            PageNumber: null,
            Excerpt: previews[i])).ToArray();

        var metadata = new Dictionary<string, object?>
        {
            [ToolResultMetadataKeys.Citations] = citations
        };

        if (emitWidget)
        {
            var widgetItems = results.Select((r, i) => (object)new
            {
                id = r.DocumentId,
                title = ModelFileName.IfNamed(r.Name),
                documentId = r.DocumentId,
                documentName = ModelFileName.IfNamed(r.Name),
                parentEntityType = r.ParentEntityType,
                parentEntityName = r.ParentEntityName,
                score = r.CombinedScore,
                excerpt = previews[i],
                citationMarker = $"[{i + 1}]"
            }).ToArray();

            metadata[ToolResultMetadataKeys.Widget] = new ToolResultWidget(
                PaneType: "output_pane",
                WidgetType: "SearchResults",
                Data: warnings is { Length: > 0 }
                    ? new { query = text, results = widgetItems, isDiscovery = true, warnings }
                    : new { query = text, results = widgetItems, isDiscovery = true });
        }

        _logger.LogInformation(
            "DocumentSearchHandler ({Correlation}) SearchDiscovery ok resultCount={ResultCount} partial={Partial} in {Duration}ms",
            correlationLogId, results.Count, partial, stopwatch.ElapsedMilliseconds);

        _logger.LogDebug(
            "DocumentSearchHandler ({Correlation}) SearchDiscovery queryLen={QueryLen}",
            correlationLogId, text.Length);

        // No index total: inside a readable parent it still counts documents the caller cannot open (#1533), so the count is the rows shown.
        return ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: new DocumentSearchPayload
            {
                Method = MethodSearchDiscovery,
                Content = formatted,
                ResultCount = results.Count,
                TotalCount = results.Count
            },
            summary: $"Discovery search found {results.Count} document(s).",
            confidence: 1.0,
            execution: new ToolExecutionMetadata
            {
                StartedAt = startedAt,
                CompletedAt = DateTimeOffset.UtcNow,
                ModelCalls = 0
            }) with
        {
            Metadata = metadata
        };
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Argument parsing
    // ─────────────────────────────────────────────────────────────────────────────

    private static (string? Query, int? TopK) ParseChatArgs(string? toolArgumentsJson)
    {
        if (string.IsNullOrWhiteSpace(toolArgumentsJson))
            return (null, null);

        try
        {
            using var doc = JsonDocument.Parse(toolArgumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return (null, null);

            var query = doc.RootElement.TryGetProperty("query", out var queryProp)
                && queryProp.ValueKind == JsonValueKind.String
                ? queryProp.GetString()
                : null;

            int? topK = null;
            if (doc.RootElement.TryGetProperty("topK", out var topKProp)
                && topKProp.ValueKind == JsonValueKind.Number
                && topKProp.TryGetInt32(out var topKVal))
            {
                topK = topKVal;
            }

            return (query, topK);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    /// <summary>
    /// Read the <c>method</c> discriminator from the tool's configuration JSON. Defaults to
    /// <see cref="MethodSearchDocuments"/> when missing (the narrower, knowledge-scoped
    /// method); ValidateChat surfaces unsupported methods with a clear error.
    /// </summary>
    private static string ResolveMethod(string? configurationJson)
    {
        if (string.IsNullOrWhiteSpace(configurationJson))
            return MethodSearchDocuments;

        try
        {
            using var doc = JsonDocument.Parse(configurationJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return MethodSearchDocuments;

            if (doc.RootElement.TryGetProperty("method", out var methodProp)
                && methodProp.ValueKind == JsonValueKind.String)
            {
                var v = methodProp.GetString();
                if (!string.IsNullOrWhiteSpace(v))
                    return v!;
            }
        }
        catch (JsonException)
        {
            // Fall through to default
        }

        return MethodSearchDocuments;
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Formatting (preserved from legacy DocumentSearch chat-tools so chat output is
    // unchanged for end users)
    // ─────────────────────────────────────────────────────────────────────────────

    private static string FormatSearchDocumentsText(string query, RagSearchResponse response)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Found {response.Results.Count} relevant document(s) for query: \"{query}\"");
        sb.AppendLine();

        for (var i = 0; i < response.Results.Count; i++)
        {
            var r = response.Results[i];
            var marker = $"[{i + 1}]";
            sb.AppendLine($"Source {marker}: {ModelFileName.Of(r.DocumentName)} (Relevance: {RagRelevance.Of(r):P0})");
            if (!string.IsNullOrWhiteSpace(r.KnowledgeSourceName))
            {
                sb.AppendLine($"    Knowledge Source: {ModelFileName.Of(r.KnowledgeSourceName)}");
            }
            sb.AppendLine($"    Chunk: {r.ChunkIndex + 1}/{r.ChunkCount}, ID: {r.Id}");
            sb.AppendLine($"    {r.Content}");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    private static string FormatSearchDiscoveryText(
        string query, IReadOnlyList<SearchResult> results, IReadOnlyList<string> previews, bool partial)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Discovery search found {results.Count} document(s) for: \"{query}\"");
        if (partial)
        {
            sb.AppendLine(PartialResultsNote);
        }

        sb.AppendLine();

        for (var i = 0; i < results.Count; i++)
        {
            var r = results[i];
            var marker = $"[{i + 1}]";
            sb.AppendLine($"Source {marker}: {ModelFileName.Of(r.Name)} (Score: {r.CombinedScore:F2})");
            if (!string.IsNullOrWhiteSpace(r.ParentEntityName))
            {
                sb.AppendLine($"    Filed under: {r.ParentEntityType} {ModelFileName.IfNamed(r.ParentEntityName)}");
            }
            sb.AppendLine($"    Document ID: {r.DocumentId}");
            if (previews[i].Length > 0)
            {
                sb.AppendLine($"    {previews[i]}");
            }
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// A discovery hit's preview: the index's first highlight (markup removed), else the document's TL;DR, else its summary;
    /// at most <see cref="DiscoveryExcerptCap"/> characters.
    /// </summary>
    private static string DiscoveryPreview(SearchResult result)
    {
        var text = result.Highlights?.FirstOrDefault(h => !string.IsNullOrWhiteSpace(h)) is { } highlight
            ? HighlightMarkup.Replace(highlight, string.Empty)
            : result.Tldr ?? result.Summary ?? string.Empty;
        text = text.Trim();
        return text.Length > DiscoveryExcerptCap ? text[..DiscoveryExcerptCap] + "..." : text;
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Access-trim helpers (task 176)
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The host types SearchDiscovery binds to: the parent types the document index holds TODAY (matter, project,
    /// invoice; task 176 fix round 2, main-session decision). <c>workassignment</c> is excluded until existing chunks
    /// are backfilled with it (task 177 writes it only for new indexing). A host of any other type (a work assignment,
    /// a document, an analysis output, an event, …) gets the trimmed tenant search instead of an always-empty one.
    /// </summary>
    private static readonly HashSet<string> IndexedParentTypes = new(StringComparer.Ordinal)
    {
        ParentEntityContext.EntityTypes.Matter,
        ParentEntityContext.EntityTypes.Project,
        ParentEntityContext.EntityTypes.Invoice,
    };

    /// <summary>
    /// The SearchDiscovery parent scope: both values or neither. The host type is normalized to the index's form
    /// (<c>sprk_matter</c> → <c>matter</c>) and the scope is applied ONLY for a type in <see cref="IndexedParentTypes"/>
    /// with a GUID id; otherwise the search is the trimmed tenant search, the same as a dropped host. A GUID id is
    /// written bare and lowercase (ADR-044).
    /// </summary>
    internal static (string? Type, string? Id) CanonicalParentScope(string? parentEntityType, string? parentEntityId)
    {
        if (string.IsNullOrWhiteSpace(parentEntityType)
            || string.IsNullOrWhiteSpace(parentEntityId)
            || !Guid.TryParse(parentEntityId.Trim(), out var parsed)
            || parsed == Guid.Empty)
        {
            return (null, null);
        }

        var type = parentEntityType.Trim().ToLowerInvariant();
        if (type.StartsWith("sprk_", StringComparison.Ordinal))
        {
            type = type[5..];
        }

        return IndexedParentTypes.Contains(type) ? (type, parsed.ToString("D")) : (null, null);
    }

    /// <summary>
    /// The result when the access check could not run (no verified caller, or the check failed): no rows, no citations,
    /// and a message that says why. When the check failed on the chat path, the Search Results widget is also attached,
    /// with no rows and the <c>ACCESS_CHECK_UNAVAILABLE</c> warning, so the tab says "could not confirm access" instead
    /// of showing nothing. With no verified caller there is no widget. ADR-015: the log line carries the outcome only.
    /// </summary>
    private ToolResult BuildWithheldResult(
        string method,
        string query,
        bool emitWidget,
        RetrievalTrimOutcome outcome,
        string? withheldMessage,
        AnalysisTool tool,
        DateTimeOffset startedAt,
        string correlationLogId,
        Stopwatch stopwatch)
    {
        _logger.LogWarning(
            "DocumentSearchHandler ({Correlation}) {Method} withheld all rows: {Outcome} in {Duration}ms",
            correlationLogId, method, outcome, stopwatch.ElapsedMilliseconds);

        var result = ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: new DocumentSearchPayload
            {
                Method = method,
                Message = withheldMessage,
                ResultCount = 0
            },
            summary: withheldMessage,
            confidence: 0.0,
            execution: new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow });

        if (!emitWidget || outcome != RetrievalTrimOutcome.CheckFailed)
        {
            return result;
        }

        var warnings = new[] { SearchWarningCode.AccessCheckUnavailable };
        object widgetData = string.Equals(method, MethodSearchDiscovery, StringComparison.Ordinal)
            ? new { query, results = Array.Empty<object>(), warnings, isDiscovery = true }
            : new { query, results = Array.Empty<object>(), warnings };

        return result with
        {
            Metadata = new Dictionary<string, object?>
            {
                [ToolResultMetadataKeys.Widget] = new ToolResultWidget(
                    PaneType: "output_pane",
                    WidgetType: "SearchResults",
                    Data: widgetData)
            }
        };
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Error-result builders
    // ─────────────────────────────────────────────────────────────────────────────

    private ToolResult BuildCancelledResult(AnalysisTool tool, DateTimeOffset startedAt) =>
        ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            "Document search was cancelled.",
            ToolErrorCodes.Cancelled,
            new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow });

    private ToolResult BuildInternalErrorResult(AnalysisTool tool, Exception ex, DateTimeOffset startedAt) =>
        ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            $"Document search failed: {ex.Message}",
            ToolErrorCodes.InternalError,
            new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow });

    // ─────────────────────────────────────────────────────────────────────────────
    // DTOs
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Structured output payload returned in <see cref="ToolResult.Data"/>. Carries the
    /// method discriminator + the formatted text content the chat agent renders.
    /// </summary>
    public sealed class DocumentSearchPayload
    {
        /// <summary>Method that produced this payload — echo of the row's discriminator.</summary>
        [JsonPropertyName("method")]
        public string Method { get; set; } = MethodSearchDocuments;

        /// <summary>Formatted text content (markdown-style) when results were returned.</summary>
        [JsonPropertyName("content")]
        public string? Content { get; set; }

        /// <summary>Human-readable status message — populated when no results found.</summary>
        [JsonPropertyName("message")]
        public string? Message { get; set; }

        /// <summary>Number of results returned (≤ <see cref="TotalCount"/>).</summary>
        [JsonPropertyName("resultCount")]
        public int ResultCount { get; set; }

        /// <summary>Total matching results before per-call top-K limit.</summary>
        [JsonPropertyName("totalCount")]
        public long TotalCount { get; set; }
    }
}
