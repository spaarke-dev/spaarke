using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Ai.Telemetry;

namespace Sprk.Bff.Api.Services.Ai.Handlers;

/// <summary>
/// chat-routing-redesign-r1 task 085 — the LOAD-BEARING T2+T5 recall tool exposed to the LLM
/// as <c>recall_session_file(fileId | allFiles, purpose, query, scope, maxTokens?, requireCitations?)</c>.
/// Returns citation-bearing content from one session-uploaded file, or from every file of the session
/// (<c>allFiles</c>, see <c>RecallSessionFileHandler.AllFiles.cs</c>), gated on the architecture's
/// "precomputed summary is NOT authoritative" trust frame (architecture §2 P3, §8.3).
/// </summary>
/// <remarks>
/// <para>
/// <strong>Architecture binding</strong>:
/// </para>
/// <list type="bullet">
/// <item><strong>§5.2.1 — MUST use the session-files Azure AI Search index</strong>
/// (NEVER the Insights index family). Routing is enforced by setting
/// <see cref="RagSearchOptions.SessionId"/> on every retrieval call — the underlying
/// <see cref="IRagService.SearchAsync(string, RagSearchOptions, CancellationToken)"/>
/// session-scoped branch resolves the session-files SearchClient directly
/// (see <c>RagService.SearchAsync</c> lines 218-224) and ANDs the tenant filter with a
/// <c>sessionId eq '...'</c> clause (ADR-014 isolation invariant).</item>
/// <item><strong>§6.3 mode dispatch</strong>: <c>summary</c> reads
/// <see cref="ChatSessionFile.SummaryText"/> directly (hot 5ms path; no RagService call);
/// <c>relevant_sections</c> / <c>tables</c> / <c>citations</c> issue a session-scoped RAG
/// search; <c>full_text</c> concats top results within an 8K-token budget else returns
/// summary + first 2K chars + <c>truncation_reason: "exceeded_8K"</c>.</item>
/// <item><strong>§8.3 citation enforcement</strong>: <c>requireCitations</c> default is
/// <c>true</c>. When the recall returns zero citations AND scope != "summary" AND
/// <c>requireCitations</c> is true, the handler returns a structured tool error
/// (<see cref="ErrorNoCitationsAvailable"/>) so the orchestrator can prompt the agent to
/// retry with a different scope. NEVER quote precomputed summaries as if they were the
/// source.</item>
/// <item><strong>§9.2 graceful errors</strong>: <c>fileId</c> not in the session manifest
/// returns a structured payload with <c>scope_truncated: true</c> +
/// <c>truncation_reason: "not_found"</c>. NEVER throws.</item>
/// </list>
///
/// <para>
/// <strong>Per-purpose retrieval semantics (FR-31)</strong>: each <c>purpose</c> value
/// biases the search shape. Minimal first-cut semantics — sophisticated NLP per purpose is
/// deferred (task 091+ MVP scope). Documented in code via the <c>HandleRagSearchAsync</c>
/// switch.
/// </para>
///
/// <para>
/// <strong>One handler, no method dispatch</strong>: a single LLM-facing function. Auto-
/// discovered via <c>ToolFrameworkExtensions.AddToolHandlersFromAssembly</c> per ADR-010;
/// ZERO new manual DI line.
/// </para>
///
/// <para>
/// <strong>Invocation contexts</strong>: <see cref="InvocationContextKind.Chat"/> only.
/// Recall has no playbook-side analogue; the chat session is the authority for session
/// files.
/// </para>
///
/// <para>
/// <strong>ADR compliance</strong>:
/// </para>
/// <list type="bullet">
/// <item><strong>ADR-010</strong>: auto-discovered via assembly scan; ZERO manual DI line.</item>
/// <item><strong>ADR-013</strong>: lives under <c>Services/Ai/Handlers/</c>; injects
/// <see cref="IRagService"/> and <see cref="ChatSessionManager"/> directly — both
/// BFF-internal AI plumbing per the 2026-05-20 refined ADR-013 boundary rule
/// (no PublicContracts facade required for BFF-internal chat handlers).</item>
/// <item><strong>ADR-014</strong>: tenantId + sessionId forwarded into every retrieval
/// call; cross-session reads are structurally impossible.</item>
/// <item><strong>ADR-015 (BINDING)</strong>: telemetry payload carries handler name +
/// decision IDs + sessionId + tenantId + outcome enum + durationMs ONLY. NEVER content
/// text, citation excerpts, summary text, query strings, or any recall body. Query
/// length (numeric) and result count (numeric) may appear; the query text and file names
/// are never logged.</item>
/// <item><strong>ADR-029</strong>: BCL-only implementation; per-handler publish-size
/// delta target ≤+0.1 MB.</item>
/// <item><strong>ADR-033</strong>: SINGLE <see cref="ToolResult"/> return; no streaming
/// side-channel. Memory tools are non-streaming.</item>
/// </list>
/// </remarks>
public sealed partial class RecallSessionFileHandler : IToolHandler
{
    private const string HandlerIdValue = nameof(RecallSessionFileHandler);

    // ────────────────────────────────────────────────────────────────────────
    // Closed enums (architecture §8.1 verbatim)
    // ────────────────────────────────────────────────────────────────────────

    /// <summary>Purpose enum: standard semantic question-answering retrieval.</summary>
    internal const string PurposeAnswerQuestion = "answer_question";

    /// <summary>Purpose enum: surface exact-phrase matching results suitable for quoting.</summary>
    internal const string PurposeQuote = "quote";

    /// <summary>Purpose enum: surface candidates for cross-document comparison.</summary>
    internal const string PurposeCompare = "compare";

    /// <summary>Purpose enum: produce a summary view (use precomputed when scope=summary; else top-K concat).</summary>
    internal const string PurposeSummarize = "summarize";

    /// <summary>Purpose enum: post-process results to extract ISO-style date tokens.</summary>
    internal const string PurposeExtractDates = "extract_dates";

    /// <summary>Purpose enum: broader top-K (5) with citation markers explicit, for verification answers.</summary>
    internal const string PurposeVerify = "verify";

    internal static readonly HashSet<string> SupportedPurposes = new(StringComparer.Ordinal)
    {
        PurposeAnswerQuestion,
        PurposeQuote,
        PurposeCompare,
        PurposeSummarize,
        PurposeExtractDates,
        PurposeVerify
    };

    /// <summary>Scope enum: read precomputed <see cref="ChatSessionFile.SummaryText"/>.</summary>
    internal const string ScopeSummary = "summary";

    /// <summary>Scope enum: session-scoped semantic search; default scope.</summary>
    internal const string ScopeRelevantSections = "relevant_sections";

    /// <summary>Scope enum: concat top-K chunks ≤8K tokens; else summary + first 2K chars + truncation.</summary>
    internal const string ScopeFullText = "full_text";

    /// <summary>Scope enum: session-scoped search filtered to table-bearing chunks.</summary>
    internal const string ScopeTables = "tables";

    /// <summary>Scope enum: session-scoped search returning citation-bearing chunks.</summary>
    internal const string ScopeCitations = "citations";

    internal static readonly HashSet<string> SupportedScopes = new(StringComparer.Ordinal)
    {
        ScopeSummary,
        ScopeRelevantSections,
        ScopeFullText,
        ScopeTables,
        ScopeCitations
    };

    // ────────────────────────────────────────────────────────────────────────
    // Truncation / error discriminators (architecture §9.2 + §8.3)
    // ────────────────────────────────────────────────────────────────────────

    /// <summary>truncation_reason: the requested fileId is not in the chat session manifest (§9.2).</summary>
    internal const string TruncationReasonNotFound = "not_found";

    /// <summary>truncation_reason: more than one file of the session has the given name (#470). The agent asks which one, or uses an id.</summary>
    internal const string TruncationReasonSharedName = "several_files_have_this_name";

    /// <summary>truncation_reason: no passage has the words of the quote query as a phrase; the content is the file's closest passages (#470).</summary>
    internal const string TruncationReasonNoExactMatch = "no_exact_match";

    /// <summary>truncation_reason: full_text scope produced >8K tokens; truncated to summary + first 2K chars (§9.2).</summary>
    internal const string TruncationReasonExceeded8K = "exceeded_8K";

    /// <summary>
    /// truncation_reason (spaarkeai-compose-r8 FR-B02): this file's hot-index chunks had been evicted and
    /// have just been REBUILT from the durable byte copy, but Azure AI Search has not made them queryable
    /// yet. The content exists and the next recall will find it.
    /// </summary>
    /// <remarks>
    /// This exists so the transient state is DISTINGUISHABLE from <see cref="TruncationReasonNotFound"/>.
    /// Collapsing them would tell the agent (and through it the user) that a file it still holds is gone,
    /// which is the "no longer available" defect this track exists to remove — arriving by a new route.
    /// </remarks>
    internal const string TruncationReasonRehydrating = "content_rehydrating";

    /// <summary>
    /// ErrorCode emitted when requireCitations=true and the recall produced zero citations
    /// AND scope != "summary" — architecture §8.3 trust-frame enforcement; the agent should
    /// retry with a different scope.
    /// </summary>
    internal const string ErrorNoCitationsAvailable = "NO_CITATIONS_AVAILABLE";

    // ────────────────────────────────────────────────────────────────────────
    // Outcome discriminators (ADR-015 tier-1 safe telemetry vocabulary)
    // ────────────────────────────────────────────────────────────────────────

    internal const string OutcomeOk = "ok";

    /// <summary>The assistant does not use the content of the file (<see cref="SessionFileUse.Refused"/>).</summary>
    internal const string ReasonNotUsable = "content_not_usable";

    /// <summary>The text of the file could not be checked in full (<see cref="SessionFileUse.NotInFull"/>).</summary>
    internal const string ReasonNotInFull = "content_not_checked_in_full";

    /// <summary>This read did not reach the file (<see cref="ChatSessionFile.IsNotReached"/>).</summary>
    internal const string ReasonNotReached = "not_read_this_time";
    internal const string OutcomeNotFound = "not_found";
    internal const string OutcomeExceeded8K = "exceeded_8K";
    internal const string OutcomeNoCitations = "no_citations";
    internal const string OutcomeValidationFailed = "validation_failed";
    internal const string OutcomeCancelled = "cancelled";
    internal const string OutcomeException = "exception";
    internal const string OutcomeSearchUnavailable = "search_unavailable";

    /// <summary>Outcome discriminator for the FR-B02 rebuild-in-progress state.</summary>
    internal const string OutcomeRehydrating = "rehydrating";

    // ────────────────────────────────────────────────────────────────────────
    // Tunables
    // ────────────────────────────────────────────────────────────────────────

    /// <summary>Default top-K for relevant_sections / tables / citations scopes (architecture §6.3).</summary>
    internal const int DefaultSectionsTopK = 3;

    /// <summary>verify-purpose top-K override (broader net for verification).</summary>
    internal const int VerifyPurposeTopK = 5;

    /// <summary>summarize-purpose top-K override (more chunks to compose summary view).</summary>
    internal const int SummarizePurposeTopK = 5;

    /// <summary>8K-token cap on full_text scope output (rough char approximation: 4 chars/token = 32K chars).</summary>
    internal const int FullTextMaxChars = 32_000;

    /// <summary>Passages asked for by full_text. More than the 8K-token cap has room for, so the cut answer of a file with up to this many passages has its start. They come in file order, so a longer file has its start too.</summary>
    internal const int FullTextTopK = 100;

    /// <summary>Char count returned alongside summary when full_text truncates (architecture §9.2).</summary>
    internal const int TruncationFallbackChars = 2_000;

    /// <summary>Default MinScore for session-scoped semantic search (RagSearchOptions.MinScore default is 0.7; we relax for recall).</summary>
    internal const float SessionSearchMinScore = 0.5f;

    /// <summary>Maximum number of citation entries of a one-file recall. A recall over all files is limited by its text size.</summary>
    internal const int MaxCitationsPerRecall = 10;

    private static readonly Regex Iso8601DateRegex = new(
        @"\b\d{4}-\d{2}-\d{2}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // ────────────────────────────────────────────────────────────────────────
    // Dependencies
    // ────────────────────────────────────────────────────────────────────────

    private readonly IRagService _ragService;
    private readonly ChatSessionManager _sessionManager;
    private readonly SessionFileTextCheck _textCheck;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RecallSessionFileHandler> _logger;
    private readonly IContextEventEmitter? _contextEventEmitter;

    // task 091 (MVP) — canonical IRecentlyDiscussedTracker landed in
    // Services/Ai/Memory/IRecentlyDiscussedTracker.cs with a Redis-backed implementation
    // registered as Singleton in AiModule.cs. The dependency remains OPTIONAL so unit tests
    // can construct the handler without supplying a tracker (DI supplies a real instance in
    // production; tests can also inject Mock<IRecentlyDiscussedTracker> explicitly).
    private readonly IRecentlyDiscussedTracker? _recentlyDiscussedTracker;

    // spaarkeai-compose-r8 FR-B02 (task 061) — lazy re-index from the durable byte copy when the hot
    // index has been evicted. OPTIONAL for the same reason as the two dependencies above: the unit
    // suite constructs this handler directly. DI registers SessionFileRehydrationService
    // unconditionally (AiPersistenceModule), so production always supplies a real instance; a null
    // here simply means "no lazy re-index", i.e. exactly the pre-task-061 behaviour.
    private readonly SessionFileRehydrationService? _sessionFileRehydration;

    public RecallSessionFileHandler(
        IRagService ragService,
        ChatSessionManager sessionManager,
        SessionFileTextCheck textCheck,
        TimeProvider timeProvider,
        ILogger<RecallSessionFileHandler> logger,
        IContextEventEmitter? contextEventEmitter = null,
        IRecentlyDiscussedTracker? recentlyDiscussedTracker = null,
        SessionFileRehydrationService? sessionFileRehydration = null)
    {
        _ragService = ragService ?? throw new ArgumentNullException(nameof(ragService));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _textCheck = textCheck ?? throw new ArgumentNullException(nameof(textCheck));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _contextEventEmitter = contextEventEmitter;
        _recentlyDiscussedTracker = recentlyDiscussedTracker;
        _sessionFileRehydration = sessionFileRehydration;
    }

    // ────────────────────────────────────────────────────────────────────────
    // IToolHandler surface
    // ────────────────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public string HandlerId => HandlerIdValue;

    /// <inheritdoc />
    public ToolHandlerMetadata Metadata { get; } = new(
        Name: "Recall Session File",
        // FR-A-01 (AIR2-020): mirror of the authored sprk_description in infra/dataverse/sprk_analysistool-recall-session-file-row.json — keep byte-equal; edit the JSON, not this literal.
        Description: @"Recall content from the files uploaded to this chat by scope + purpose; returns citation-bearing content. Give fileId to read one file. To find which file holds something, call once with allFiles=true and no fileId: every file is searched on its own and the result gives a state per file (found, no_match, not_read). Say that no file has it only when the result says that none of the files has a matching passage; when files were not read, name them and say that you cannot tell what they hold. With purpose 'quote' the files are compared with the exact wording only: when none has it, search again with purpose 'answer_question' before you say that no file covers it. Use this tool for ANY legally-precise question (specific clauses, exact wording, dates, parties, dollar amounts). The file's precomputed summary is NOT authoritative — DO NOT quote it as if it were the source. Call this tool with requireCitations=true (the default) for any answer that uses recalled content, and cite the returned citations explicitly. Scope choices: 'summary' for high-level framing only (NEVER cite); 'relevant_sections' for targeted semantic search (default); 'full_text' for the whole document of one file (needs no query; auto-truncates at 8K tokens to summary + first 2K chars); 'tables' for tabular data; 'citations' for already-cited material. Purpose biases retrieval semantics: 'answer_question' (default semantic), 'quote' (exact-phrase substring filter), 'compare' (passages to compare), 'summarize' (broader top-K), 'extract_dates' (date-token post-processing), 'verify' (broader top-K with citation markers). Architecture §8.1.",
        Version: "1.0.0",
        SupportedInputTypes: new[] { "text/plain" },
        Parameters: new[]
        {
            new ToolParameterDefinition(
                "fileId",
                "Stable session-scoped file identifier produced at upload time. Required unless 'allFiles' is true; never both.",
                ToolParameterType.String,
                Required: false),
            new ToolParameterDefinition(
                "allFiles",
                "True searches every file of the chat, each on its own, and returns a state per file. Not with 'fileId', " +
                "and not with scope 'summary' or 'full_text'. Defaults to false.",
                ToolParameterType.Boolean,
                Required: false,
                DefaultValue: false),
            new ToolParameterDefinition(
                "purpose",
                "Closed enum: 'answer_question' | 'quote' | 'compare' | 'summarize' | " +
                "'extract_dates' | 'verify'. Biases retrieval semantics. Required.",
                ToolParameterType.String,
                Required: true),
            new ToolParameterDefinition(
                "query",
                "Search query text. Required, except with scope 'full_text', which returns the file without searching.",
                ToolParameterType.String,
                Required: false),
            new ToolParameterDefinition(
                "scope",
                "Closed enum: 'summary' | 'relevant_sections' | 'full_text' | 'tables' | " +
                "'citations'. Defaults to 'relevant_sections'. Use 'summary' only for high-level " +
                "framing — NEVER quote it as authoritative.",
                ToolParameterType.String,
                Required: false,
                DefaultValue: ScopeRelevantSections),
            new ToolParameterDefinition(
                "maxTokens",
                "Optional cap on returned content size. Defaults to 8K when omitted.",
                ToolParameterType.Integer,
                Required: false),
            new ToolParameterDefinition(
                "requireCitations",
                "Whether the recall must include citations. DEFAULT TRUE. The trust frame " +
                "(architecture §8.3) requires this be true for any legally-precise answer.",
                ToolParameterType.Boolean,
                Required: false,
                DefaultValue: true)
        });

    /// <inheritdoc />
    public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

    /// <inheritdoc />
    public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Chat;

    /// <inheritdoc />
    /// <remarks>
    /// Playbook-context invocation rejected — session files only exist in chat context.
    /// </remarks>
    public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) =>
        ToolValidationResult.Failure(
            "RecallSessionFileHandler is chat-context-only. Playbook-context invocation is unsupported.");

    /// <inheritdoc />
    public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool)
    {
        if (string.IsNullOrWhiteSpace(context.TenantId))
            return ToolValidationResult.Failure("TenantId is required.");

        if (string.IsNullOrWhiteSpace(context.ToolArgumentsJson))
            return ToolValidationResult.Failure("Tool arguments JSON is required for chat invocation.");

        try
        {
            using var doc = JsonDocument.Parse(context.ToolArgumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return ToolValidationResult.Failure("Tool arguments must be a JSON object.");

            if (!TryReadTarget(doc.RootElement, out _, out var allFiles, out var targetError))
            {
                return ToolValidationResult.Failure(targetError);
            }

            if (!doc.RootElement.TryGetProperty("purpose", out var purposeProp) ||
                purposeProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(purposeProp.GetString()))
            {
                return ToolValidationResult.Failure(
                    "Tool arguments must include a non-empty 'purpose' string field " +
                    $"(one of: {string.Join(", ", SupportedPurposes)}).");
            }
            var purpose = purposeProp.GetString()!;
            if (!SupportedPurposes.Contains(purpose))
            {
                return ToolValidationResult.Failure(
                    $"'purpose' must be one of: {string.Join(", ", SupportedPurposes)}. " +
                    $"Received: '{purpose}'.");
            }

            if (!TryReadQuery(doc.RootElement, out _, out var queryError))
            {
                return ToolValidationResult.Failure(queryError);
            }

            if (doc.RootElement.TryGetProperty("scope", out var scopeProp) &&
                scopeProp.ValueKind == JsonValueKind.String &&
                scopeProp.GetString() is { } scopeValue &&
                !SupportedScopes.Contains(scopeValue))
            {
                return ToolValidationResult.Failure(
                    $"'scope' must be one of: {string.Join(", ", SupportedScopes)}. " +
                    $"Received: '{scopeValue}'.");
            }

            if (allFiles && ReadScope(doc.RootElement) is { } allFilesScope && !AllFilesScopes.Contains(allFilesScope))
            {
                return ToolValidationResult.Failure(AllFilesScopeError);
            }
        }
        catch (JsonException ex)
        {
            return ToolValidationResult.Failure($"Tool arguments JSON is malformed: {ex.Message}");
        }

        return ToolValidationResult.Success();
    }

    /// <inheritdoc />
    public Task<ToolResult> ExecuteAsync(
        ToolExecutionContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken) =>
        Task.FromResult(ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            "RecallSessionFileHandler is chat-context-only. Playbook-context invocation is unsupported.",
            ToolErrorCodes.ValidationFailed,
            new ToolExecutionMetadata { StartedAt = DateTimeOffset.UtcNow, CompletedAt = DateTimeOffset.UtcNow }));

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteChatAsync(
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var startedAt = _timeProvider.GetUtcNow();
        var correlationLogId = $"session={context.ChatSessionId},decision={context.DecisionId}";
        var sessionIdString = context.ChatSessionId.ToString("N");

        if (string.IsNullOrWhiteSpace(context.TenantId))
        {
            stopwatch.Stop();
            EmitCompleted(tool.Name, context, OutcomeValidationFailed, stopwatch.ElapsedMilliseconds);
            return ToolResult.Error(
                HandlerId, tool.Id, tool.Name,
                "TenantId is required.",
                ToolErrorCodes.ValidationFailed,
                new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = _timeProvider.GetUtcNow() });
        }

        if (!TryParseArgs(context.ToolArgumentsJson, out var args, out var parseError))
        {
            stopwatch.Stop();
            // ADR-015: log structural error only — NEVER the raw arguments JSON.
            _logger.LogWarning(
                "RecallSessionFileHandler ({Correlation}) argument parse failed: {Error}",
                correlationLogId, parseError);
            EmitCompleted(tool.Name, context, OutcomeValidationFailed, stopwatch.ElapsedMilliseconds);
            return ToolResult.Error(
                HandlerId, tool.Id, tool.Name,
                parseError ?? "Tool arguments could not be parsed.",
                ToolErrorCodes.ValidationFailed,
                new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = _timeProvider.GetUtcNow() });
        }

        // ADR-015: log handler + correlation + scope/purpose enums + tenantId + numeric query
        // length ONLY. NEVER the query text, nor the fileId argument: the model can put a file name in it (#470).
        // The id of the file that was found is logged with the outcome.
        _logger.LogInformation(
            "RecallSessionFileHandler ({Correlation}) start purpose={Purpose} scope={Scope} allFiles={AllFiles} requireCitations={RequireCitations} queryLen={QueryLen}",
            correlationLogId, args.Purpose, args.Scope, args.AllFiles, args.RequireCitations, args.Query.Length);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Load session manifest — architecture §6.3 hot-path requires
            // ChatSession.UploadedFiles[fileId] lookup. ChatInvocationContext does NOT
            // carry the manifest directly (mirrors §11 wire-not-build pattern); fetch via
            // ChatSessionManager which serves from Redis (hot) → Cosmos → Dataverse fallback.
            var session = await _sessionManager
                .GetSessionAsync(context.TenantId, sessionIdString, cancellationToken)
                .ConfigureAwait(false);

            if (args.AllFiles && session?.UploadedFiles is { Count: > 0 } files)
            {
                var (allFilesPayload, allFilesOutcome) = await HandleAllFilesAsync(context, files, args, cancellationToken)
                    .ConfigureAwait(false);

                stopwatch.Stop();
                _logger.LogInformation(
                    "RecallSessionFileHandler ({Correlation}) ok allFiles fileCount={FileCount} notReadCount={NotReadCount} purpose={Purpose} resultCount={ResultCount} truncationReason={TruncationReason} in {Duration}ms",
                    correlationLogId, files.Count, allFilesPayload.Files!.Count(f => f.State == FileStateNotRead), args.Purpose,
                    allFilesPayload.Citations.Count, allFilesPayload.TruncationReason ?? "(none)", stopwatch.ElapsedMilliseconds);
                EmitCompleted(tool.Name, context, allFilesOutcome, stopwatch.ElapsedMilliseconds);

                return BuildOkResult(
                    tool, startedAt,
                    payload: allFilesPayload,
                    summary: $"Searched the files of this conversation ({files.Count} file(s), {allFilesPayload.Citations.Count} citation(s)).",
                    confidence: allFilesPayload.TruncationReason is null ? 1.0 : 0.5);
            }

            // allFiles in a session without files names no file, so it gets the not-found answer below.
            var (file, sharedName) = FindFile(session?.UploadedFiles, args.FileId);

            if (file is null)
            {
                stopwatch.Stop();
                _logger.LogInformation(
                    "RecallSessionFileHandler ({Correlation}) not_found sharedName={SharedName} in {Duration}ms",
                    correlationLogId, sharedName, stopwatch.ElapsedMilliseconds);
                EmitCompleted(tool.Name, context, OutcomeNotFound, stopwatch.ElapsedMilliseconds);
                return BuildOkResult(
                    tool, startedAt,
                    payload: new RecallSessionFilePayload
                    {
                        Content = string.Empty,
                        Citations = Array.Empty<RecallCitation>(),
                        ScopeTruncated = true,
                        TruncationReason = sharedName ? TruncationReasonSharedName : TruncationReasonNotFound
                    },
                    summary: sharedName ? "Several files in this conversation have this name." : "The file was not found in this conversation.",
                    confidence: 0.0);
            }

            file = (await _textCheck.EnsureCheckedAsync(context.TenantId, sessionIdString, [file], cancellationToken)
                .ConfigureAwait(false))[0];

            // Mode dispatch (architecture §6.3)
            var (payload, outcome) = args.Scope switch
            {
                _ when SessionFileTextCheck.UseOf(file) is var use and not SessionFileUse.Allowed =>
                    (LeftOutPayload(file, ReasonOf(use)), ReasonOf(use)),
                ScopeSummary => HandleSummary(file),
                ScopeFullText => await HandleFullTextAsync(context, file, args, cancellationToken)
                    .ConfigureAwait(false),
                ScopeRelevantSections or ScopeTables or ScopeCitations => await HandleRagSearchAsync(
                    context, file, args, cancellationToken).ConfigureAwait(false),
                _ => (BuildNotFoundPayload(), OutcomeValidationFailed) // unreachable — ValidateChat enforces
            };

            // §8.3 requireCitations enforcement — when true (default), zero citations + scope
            // != summary returns a structured tool error so the orchestrator can retry with a
            // different scope. The trust frame requires citation-bearing answers.
            if (args.RequireCitations
                && args.Scope != ScopeSummary
                && payload.Citations.Count == 0
                && payload.TruncationReason is null)
            {
                stopwatch.Stop();
                _logger.LogInformation(
                    "RecallSessionFileHandler ({Correlation}) no_citations_available scope={Scope} in {Duration}ms",
                    correlationLogId, args.Scope, stopwatch.ElapsedMilliseconds);
                EmitCompleted(tool.Name, context, OutcomeNoCitations, stopwatch.ElapsedMilliseconds);
                return ToolResult.Error(
                    HandlerId, tool.Id, tool.Name,
                    "Recall produced no citations and requireCitations=true. Retry with a different scope " +
                    "or set requireCitations=false explicitly if the answer does not need source attribution.",
                    ErrorNoCitationsAvailable,
                    new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = _timeProvider.GetUtcNow() });
            }

            // Mark recently-discussed on any successful recall except not_found. The tracker
            // dependency is OPTIONAL on the constructor (so unit tests can omit it). In
            // production AiModule.cs unconditionally registers IRecentlyDiscussedTracker as
            // Singleton, so DI always supplies a real instance. Per task 091 (MVP), the
            // canonical interface is async (MarkAsync) — we await here. The tracker swallows
            // Redis transients internally, so this await NEVER throws back into the recall
            // pipeline (architecture §6.3 / §11.1 UX-cue layer).
            if (_recentlyDiscussedTracker is not null
                && payload.TruncationReason != TruncationReasonNotFound)
            {
                await _recentlyDiscussedTracker
                    .MarkAsync(context.TenantId, sessionIdString, file.FileId, cancellationToken)
                    .ConfigureAwait(false);
            }

            stopwatch.Stop();
            _logger.LogInformation(
                "RecallSessionFileHandler ({Correlation}) ok fileId={FileId} scope={Scope} purpose={Purpose} resultCount={ResultCount} truncationReason={TruncationReason} in {Duration}ms",
                correlationLogId, file.FileId, args.Scope, args.Purpose, payload.Citations.Count,
                payload.TruncationReason ?? "(none)", stopwatch.ElapsedMilliseconds);
            EmitCompleted(tool.Name, context, outcome, stopwatch.ElapsedMilliseconds);

            return BuildOkResult(
                tool, startedAt,
                payload: payload,
                summary: $"Recalled {args.Scope} from file '{ModelFileName.Of(file.FileName)}' ({payload.Citations.Count} citation(s)).",
                confidence: payload.TruncationReason is null ? 1.0 : 0.5);
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            _logger.LogInformation(
                "RecallSessionFileHandler ({Correlation}) cancelled scope={Scope}",
                correlationLogId, args.Scope);
            EmitCompleted(tool.Name, context, OutcomeCancelled, stopwatch.ElapsedMilliseconds);
            return ToolResult.Error(
                HandlerId, tool.Id, tool.Name,
                "Recall was cancelled.",
                ToolErrorCodes.Cancelled,
                new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = _timeProvider.GetUtcNow() });
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            // ADR-015: log exception TYPE only, never the message body which may carry
            // search-side content fragments.
            _logger.LogError(ex,
                "RecallSessionFileHandler ({Correlation}) failed scope={Scope} purpose={Purpose}: {ErrorType}",
                correlationLogId, args.Scope, args.Purpose, ex.GetType().Name);
            EmitCompleted(tool.Name, context, OutcomeException, stopwatch.ElapsedMilliseconds);
            return ToolResult.Error(
                HandlerId, tool.Id, tool.Name,
                "Recall failed.",
                ToolErrorCodes.InternalError,
                new ToolExecutionMetadata { StartedAt = startedAt, CompletedAt = _timeProvider.GetUtcNow() });
        }
    }

    // ────────────────────────────────────────────────────────────────────────
    // Mode handlers (architecture §6.3)
    // ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// scope=summary: hot 5ms path — read <see cref="ChatSessionFile.SummaryText"/>
    /// directly with NO RagService call. NEVER returns citations — the summary is not
    /// authoritative per architecture §2 P3 / §8.3.
    /// </summary>
    private static (RecallSessionFilePayload, string) HandleSummary(ChatSessionFile file)
    {
        var payload = new RecallSessionFilePayload
        {
            // SummaryText is null until enrichment completes (task 071). When absent return an
            // empty body — callers should fall back to a section-scoped recall.
            Content = file.SummaryText ?? string.Empty,
            Citations = Array.Empty<RecallCitation>(),
            ScopeTruncated = false,
            TruncationReason = null
        };
        return (payload, OutcomeOk);
    }

    /// <summary>
    /// scope=relevant_sections / tables / citations: session-scoped RAG search against the
    /// session-files Azure AI Search index. The index routing is via
    /// <see cref="RagSearchOptions.SessionId"/> (RagService session-scoped branch) — NEVER
    /// via <see cref="RagSearchOptions.SearchIndexName"/> set to anything else, and NEVER
    /// against the Insights index family.
    /// </summary>
    private async Task<(RecallSessionFilePayload, string)> HandleRagSearchAsync(
        ChatInvocationContext context,
        ChatSessionFile file,
        ParsedArgs args,
        CancellationToken cancellationToken)
    {
        var sessionIdString = context.ChatSessionId.ToString("N");
        var options = SectionSearchOptions(
            context.TenantId!, sessionIdString, file.FileId, TopKFor(args.Purpose), SessionSearchMinScore);

        // The search is limited to the file (SessionFileIds, #470). The results are also checked against the manifest's
        // chunk ids (SearchDocumentIdsCsv), so a chunk the manifest does not list is never returned.
        //
        // FR-B02: SearchSessionFileAsync also performs the lazy re-index when the manifest names
        // chunks the hot index no longer holds (the 24h-eviction state).
        var search = await SearchSessionFileAsync(
            context.TenantId!, sessionIdString, file, args.Query, options, cancellationToken)
            .ConfigureAwait(false);

        if (search.IsLeftOut)
        {
            return (LeftOutPayload(file, search.NotReadReason!), search.NotReadReason!);
        }

        if (search.SearchUnavailable)
        {
            return (new RecallSessionFilePayload
            {
                Content = string.Empty,
                Citations = Array.Empty<RecallCitation>(),
                ScopeTruncated = true,
                TruncationReason = OutcomeSearchUnavailable
            }, OutcomeSearchUnavailable);
        }

        if (search.Rehydrating)
        {
            return (new RecallSessionFilePayload
            {
                Content = string.Empty,
                Citations = Array.Empty<RecallCitation>(),
                ScopeTruncated = true,
                TruncationReason = TruncationReasonRehydrating
            }, OutcomeRehydrating);
        }

        var fileScopedResults = search.Results.ToList();
        var noExactMatch = false;

        // Per-purpose post-processing (FR-31 — minimal first-cut semantics; rich NLP deferred)
        if (string.Equals(args.Purpose, PurposeQuote, StringComparison.Ordinal))
        {
            // quote purpose: when passages contain the query as a phrase, only those. Otherwise the file's closest passages stay (#470):
            // the query often describes what to quote. The answer then says no_exact_match, so the words of the query are not taken for the file's.
            var exact = fileScopedResults.Where(r => ContainsText(r, args.Query)).ToList();
            noExactMatch = exact.Count == 0 && fileScopedResults.Count > 0;
            if (!noExactMatch)
            {
                fileScopedResults = exact;
            }
        }

        // Compose content + citations payload
        var contentBuilder = new StringBuilder();
        var citations = new List<RecallCitation>();
        var citationCap = Math.Min(fileScopedResults.Count, MaxCitationsPerRecall);
        for (var i = 0; i < citationCap; i++)
        {
            var r = fileScopedResults[i];
            contentBuilder.AppendLine(r.Content ?? string.Empty);
            contentBuilder.AppendLine();
            citations.Add(new RecallCitation(
                Page: r.ChunkIndex + 1, // 1-based; chunkIndex is 0-based on KnowledgeDocument
                Paragraph: null,
                Section: r.KnowledgeSourceName is { } source ? ModelFileName.Of(source) : null,
                Text: r.Content ?? string.Empty));
        }

        var content = contentBuilder.ToString().TrimEnd();

        // extract_dates purpose: post-process the recalled content for ISO-8601 date tokens
        // and append them as a structured suffix. (Sophisticated multi-format date parsing
        // deferred per the POML "implement minimally; defer fancy" guidance.)
        if (string.Equals(args.Purpose, PurposeExtractDates, StringComparison.Ordinal))
        {
            content = WithExtractedDates(content);
        }

        return (new RecallSessionFilePayload
        {
            Content = content,
            Citations = citations,
            ScopeTruncated = false,
            TruncationReason = noExactMatch ? TruncationReasonNoExactMatch : null
        }, OutcomeOk);
    }

    private static string ReasonOf(SessionFileUse use) => use switch
    {
        SessionFileUse.NotReached => ReasonNotReached,
        SessionFileUse.NotInFull => ReasonNotInFull,
        _ => ReasonNotUsable,
    };

    private static RecallSessionFilePayload LeftOutPayload(ChatSessionFile file, string reason) => new()
    {
        Content = reason switch
        {
            ReasonNotReached => SessionFileTextCheck.NotReachedNote(file.FileName),
            ReasonNotInFull => SessionFileTextCheck.NotInFullNote(file.FileName),
            _ => SessionFileTextCheck.RefusedNote(file.FileName),
        },
        Citations = [],
        ScopeTruncated = true,
        TruncationReason = reason
    };

    /// <summary>Per-purpose top-K bias (FR-31 — minimal first-cut semantics).</summary>
    private static int TopKFor(string purpose) => purpose switch
    {
        PurposeVerify => VerifyPurposeTopK,
        PurposeSummarize => SummarizePurposeTopK,
        _ => DefaultSectionsTopK
    };

    /// <summary>The search for the passages of ONE file: tenant, session and that file's id are all in the filter.</summary>
    private static RagSearchOptions SectionSearchOptions(string tenantId, string sessionId, string fileId, int topK, float minScore) =>
        new()
        {
            TenantId = tenantId,
            // SessionId → session-scoped routing — RagService picks the spaarke-session-files
            // index directly (see RagService.SearchAsync lines 218-224) and ANDs the tenant
            // filter with sessionId. Architecture §5.2.1 binding.
            SessionId = sessionId,
            SessionFileIds = [fileId],
            TopK = topK,
            MinScore = minScore,
            UseSemanticRanking = true,
            UseVectorSearch = true,
            UseKeywordSearch = true,
            // ADR-014: caller principal is forwarded for privilege filtering when applicable.
            // The session-files index does not carry privilege_group_ids columns; this is a
            // forward-compat detail (the session-scoped branch in BuildSearchOptions ignores
            // CallerPrincipal — sessionId itself is the authorization).
        };

    private static bool ContainsText(RagSearchResult passage, string text) => ContainsText(passage.Content ?? string.Empty, text);

    /// <summary>
    /// Whether the content has the text. Case, line breaks, and the shape of quotation marks, dashes and ligatures do not
    /// count: a document has the typographic ones where a question has the plain ones.
    /// </summary>
    private static bool ContainsText(string content, string text) =>
        PlainText(content).Contains(PlainText(text), StringComparison.OrdinalIgnoreCase);

    private static string PlainText(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (plain.Length > 0 && plain[^1] != ' ')
                {
                    plain.Append(' ');
                }
                continue;
            }

            _ = c switch
            {
                '\u2018' or '\u2019' or '\u201A' or '\u201B' or '\u2032' or '\u02BC' => plain.Append('\''),
                '\u201C' or '\u201D' or '\u201E' or '\u201F' or '\u2033' => plain.Append('"'),
                >= '\u2010' and <= '\u2015' or '\u2212' => plain.Append('-'),
                '\u2026' => plain.Append("..."),
                '\uFB00' => plain.Append("ff"),
                '\uFB01' => plain.Append("fi"),
                '\uFB02' => plain.Append("fl"),
                '\uFB03' => plain.Append("ffi"),
                '\uFB04' => plain.Append("ffl"),
                '\u00AD' or '\u200B' or '\uFEFF' => plain, // soft hyphen and zero-width characters
                _ => plain.Append(c)
            };
        }
        return plain.ToString().TrimEnd();
    }

    private static string WithExtractedDates(string content)
    {
        var dates = Iso8601DateRegex.Matches(content)
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .Take(20)
            .ToList();
        return dates.Count > 0 ? $"{content}\n\nExtracted dates ({dates.Count}): {string.Join(", ", dates)}" : content;
    }

    /// <summary>
    /// scope=full_text: concat the file's chunks within an 8K-token budget. When they do not fit, or the file has
    /// more chunks than one search returns: summary + first 2K chars + truncation_reason: "exceeded_8K" (architecture §9.2).
    /// </summary>
    private async Task<(RecallSessionFilePayload, string)> HandleFullTextAsync(
        ChatInvocationContext context,
        ChatSessionFile file,
        ParsedArgs args,
        CancellationToken cancellationToken)
    {
        var sessionIdString = context.ChatSessionId.ToString("N");

        // Pull more chunks for full-text composition; the budget check below truncates.
        var options = new RagSearchOptions
        {
            TenantId = context.TenantId,
            SessionId = sessionIdString,
            SessionFileIds = [file.FileId],
            TopK = FullTextTopK,
            MinScore = 0.0f, // full text wants every chunk for this file, not just top-relevance
            UseSemanticRanking = false,
            UseVectorSearch = false,
            UseKeywordSearch = true,
            ReportEachResult = false,
            OrderByChunkIndex = true // the file's start, when it has more chunks than TopK
        };

        // File-scoped filter via SearchDocumentIdsCsv + FR-B02 lazy re-index (same as HandleRagSearchAsync).
        // Always "*": RagService runs it as a match-all over the filter, so every chunk of the file counts. The
        // caller's query would leave out the chunks that do not match it.
        var search = await SearchSessionFileAsync(
            context.TenantId!,
            sessionIdString,
            file,
            "*",
            options,
            cancellationToken).ConfigureAwait(false);

        if (search.IsLeftOut)
        {
            return (LeftOutPayload(file, search.NotReadReason!), search.NotReadReason!);
        }

        if (search.SearchUnavailable)
        {
            return (new RecallSessionFilePayload
            {
                Content = string.Empty,
                Citations = Array.Empty<RecallCitation>(),
                ScopeTruncated = true,
                TruncationReason = OutcomeSearchUnavailable
            }, OutcomeSearchUnavailable);
        }

        if (search.Rehydrating)
        {
            return (new RecallSessionFilePayload
            {
                Content = string.Empty,
                Citations = Array.Empty<RecallCitation>(),
                ScopeTruncated = true,
                TruncationReason = TruncationReasonRehydrating
            }, OutcomeRehydrating);
        }

        var fileChunks = search.Results.OrderBy(r => r.ChunkIndex).ToList();

        var sb = new StringBuilder();
        var citations = new List<RecallCitation>();
        var citationCap = MaxCitationsPerRecall;
        var bytesAdded = 0;

        // The file has more chunks than came back: the manifest says how many there are. Without chunk ids in the
        // manifest, as many as asked for counts as more. An empty result is not a truncated one.
        var manifestChunkCount = ManifestChunkIds(file).Count;
        var truncated = fileChunks.Count > 0
            && (manifestChunkCount > 0 ? fileChunks.Count < manifestChunkCount : fileChunks.Count >= FullTextTopK);
        for (var i = 0; i < fileChunks.Count; i++)
        {
            var r = fileChunks[i];
            var content = r.Content ?? string.Empty;
            if (bytesAdded + content.Length > FullTextMaxChars)
            {
                truncated = true;
                break;
            }
            sb.AppendLine(content);
            sb.AppendLine();
            bytesAdded += content.Length + 2;

            if (citations.Count < citationCap)
            {
                citations.Add(new RecallCitation(
                    Page: r.ChunkIndex + 1,
                    Paragraph: null,
                    Section: r.KnowledgeSourceName is { } source ? ModelFileName.Of(source) : null,
                    Text: content));
            }
        }

        if (truncated)
        {
            // Architecture §9.2: full_text exceeded 8K → return summary + first 2K chars
            var summaryPart = file.SummaryText ?? string.Empty;
            var firstChars = sb.ToString();
            if (firstChars.Length > TruncationFallbackChars)
                firstChars = firstChars.Substring(0, TruncationFallbackChars);

            var truncatedContent = string.IsNullOrEmpty(summaryPart)
                ? firstChars
                : $"{summaryPart}\n\n{firstChars}";

            return (new RecallSessionFilePayload
            {
                Content = truncatedContent,
                // Drop citations in the truncated payload — the agent should not cite the
                // approximation. Re-issue with scope=relevant_sections for citation-bearing answers.
                Citations = Array.Empty<RecallCitation>(),
                ScopeTruncated = true,
                TruncationReason = TruncationReasonExceeded8K
            }, OutcomeExceeded8K);
        }

        return (new RecallSessionFilePayload
        {
            Content = sb.ToString().TrimEnd(),
            Citations = citations,
            ScopeTruncated = false,
            TruncationReason = null
        }, OutcomeOk);
    }

    private static RecallSessionFilePayload BuildNotFoundPayload() =>
        new()
        {
            Content = string.Empty,
            Citations = Array.Empty<RecallCitation>(),
            ScopeTruncated = true,
            TruncationReason = TruncationReasonNotFound
        };

    // ────────────────────────────────────────────────────────────────────────
    // FR-B02 — session-scoped search with LAZY re-index from the durable copy
    // ────────────────────────────────────────────────────────────────────────

    /// <summary>Result of one session-scoped search attempt, including the FR-B02 rebuild states.</summary>
    /// <param name="Results">The file's passages.</param>
    /// <param name="Returned">How many passages the index returned, before the check against the manifest.</param>
    /// <param name="NotReadReason">
    /// Why an empty result says nothing about what the file holds, or null when the search completed. The all-files
    /// recall reports every reason; the one-file recall answers <see cref="SearchUnavailable"/> and
    /// <see cref="Rehydrating"/>, and treats the others as an empty result.
    /// </param>
    private sealed record SessionFileSearch(
        IReadOnlyList<RagSearchResult> Results,
        int Returned,
        string? NotReadReason)
    {
        internal bool SearchUnavailable => NotReadReason == OutcomeSearchUnavailable;

        internal bool Rehydrating => NotReadReason == TruncationReasonRehydrating;

        internal bool IsLeftOut => NotReadReason is ReasonNotUsable or ReasonNotInFull or ReasonNotReached;

        internal static SessionFileSearch Ok(IReadOnlyList<RagSearchResult> results, int returned)
            => new(results, returned, null);

        internal static SessionFileSearch NotRead(string reason)
            => new(Array.Empty<RagSearchResult>(), 0, reason);
    }

    /// <summary>
    /// Runs one session-scoped search, post-filters it to the manifest's chunk ids, and — when the
    /// manifest names chunks the hot index no longer holds — rebuilds them from the durable byte copy
    /// and searches once more (spaarkeai-compose-r8 FR-B02).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why "empty result" is not by itself the trigger.</b> A zero-result recall usually means the
    /// query matched nothing, and rehydrating on that would fire a Document Intelligence re-extraction
    /// on every unlucky question — a real cost regression dressed up as a fix. The eviction state is
    /// distinguished by a cheap filter-only EXISTENCE probe for THIS file: <c>SessionFilesCleanupJob</c> evicts
    /// a whole session, but a rebuild or a new upload puts back one file, so the other files of the session
    /// say nothing about this one (#470). It costs one TopK=1 filter query taken only in the already-empty branch.
    /// </para>
    /// <para>
    /// <b>Known limitation, deliberately not hidden.</b> Azure AI Search does not make a write
    /// immediately queryable, so the confirming search can still come back empty. That is reported as
    /// <see cref="TruncationReasonRehydrating"/> — NOT as <see cref="TruncationReasonNotFound"/> — and
    /// the rebuild is durable, so the next recall succeeds. A retry-sleep in a tool-call path was
    /// considered and rejected: it would trade an explainable transient state for latency plus a race
    /// it cannot actually close.
    /// </para>
    /// <para>
    /// <b>All-files recall</b> (<paramref name="allFilesRebuilds"/> given): the rebuilds of one call come from that
    /// allowance, and an empty result is probed even where nothing can be rebuilt, because "no match" and "not in the
    /// index" are different answers there.
    /// </para>
    /// </remarks>
    private async Task<SessionFileSearch> SearchSessionFileAsync(
        string tenantId,
        string sessionId,
        ChatSessionFile file,
        string query,
        RagSearchOptions options,
        CancellationToken cancellationToken,
        RebuildAllowance? allFilesRebuilds = null)
    {
        var allowedSearchIds = ManifestChunkIds(file);

        var first = await TrySearchAsync(query, options, file.FileId, cancellationToken).ConfigureAwait(false);
        if (first is null)
        {
            return SessionFileSearch.NotRead(OutcomeSearchUnavailable);
        }

        var scoped = FilterToManifest(first, allowedSearchIds);
        var rehydrationService = _sessionFileRehydration is { IsAvailable: true } ? _sessionFileRehydration : null;
        if (scoped.Count > 0
            || allowedSearchIds.Count == 0
            || (rehydrationService is null && allFilesRebuilds is null))
        {
            return SessionFileSearch.Ok(scoped, first.Results.Count);
        }

        var hasIndexedChunks = await FileHasIndexedChunksAsync(tenantId, sessionId, file.FileId, cancellationToken)
            .ConfigureAwait(false);
        if (hasIndexedChunks is null)
        {
            // A FAILED probe must not be read as "evicted" — that would trigger a re-extraction every time
            // AI Search has a bad minute.
            return SessionFileSearch.NotRead(NotReadProbeFailed);
        }

        if (hasIndexedChunks.Value)
        {
            // The index still holds this file — the query simply matched nothing. Not an eviction.
            return SessionFileSearch.Ok(scoped, first.Results.Count);
        }

        if (rehydrationService is null)
        {
            return SessionFileSearch.NotRead(NotReadRebuildFailed);
        }

        if (allFilesRebuilds is not null && !allFilesRebuilds.TryTake())
        {
            return SessionFileSearch.NotRead(NotReadRebuildLimit);
        }

        _logger.LogInformation(
            "RecallSessionFileHandler: session-files index holds no chunks for this file but the " +
            "manifest names {ManifestChunkCount} — rebuilding from the durable copy (FR-B02). " +
            "TenantId={TenantId}, SessionId={SessionId}, FileId={FileId}",
            allowedSearchIds.Count, tenantId, sessionId, file.FileId);

        SessionFileRehydrationResult rehydration;
        try
        {
            rehydration = await rehydrationService
                .RehydrateAsync(
                    tenantId, sessionId, file,
                    (text, ct) => _textCheck.MayUseAsync(tenantId, sessionId, file, text, ct),
                    _textCheck.StoredTextOf(file.FileId),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
            || (allFilesRebuilds is not null && !cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning(ex,
                "RecallSessionFileHandler: lazy re-index threw for fileId={FileId}: {ErrorType}",
                file.FileId, ex.GetType().Name);
            return SessionFileSearch.NotRead(NotReadRebuildFailed);
        }

        if (rehydration.Outcome == SessionFileRehydrationOutcome.LeftOut)
        {
            return SessionFileSearch.NotRead(ReasonOf(rehydration.Use));
        }

        if (rehydration.Outcome != SessionFileRehydrationOutcome.Reindexed)
        {
            // No durable copy (pre-FR-B01 upload), store disabled, or the rebuild failed. The honest
            // answer is the empty result the search already produced — this handler does not invent
            // content, and the rehydration service has already logged the specific cause.
            _logger.LogInformation(
                "RecallSessionFileHandler: lazy re-index did not rebuild the index. Outcome={Outcome}, FileId={FileId}",
                rehydration.Outcome, file.FileId);
            return SessionFileSearch.NotRead(NotReadRebuildFailed);
        }

        var second = await TrySearchAsync(query, options, file.FileId, cancellationToken).ConfigureAwait(false);
        if (second is null)
        {
            return SessionFileSearch.NotRead(OutcomeSearchUnavailable);
        }

        var rescoped = FilterToManifest(second, allowedSearchIds);
        return rescoped.Count > 0
            ? SessionFileSearch.Ok(rescoped, second.Results.Count)
            : SessionFileSearch.NotRead(TruncationReasonRehydrating);
    }

    /// <summary>
    /// Filter-only, TopK=1 probe answering "does the session-files index still hold ANY chunk of this
    /// file?". Vector + semantic + keyword are all off so <c>RagService</c> issues a match-all query
    /// whose only discriminator is the tenant + session + file filter. Null when the probe itself failed.
    /// </summary>
    private async Task<bool?> FileHasIndexedChunksAsync(
        string tenantId,
        string sessionId,
        string fileId,
        CancellationToken cancellationToken)
    {
        var probe = new RagSearchOptions
        {
            TenantId = tenantId,
            SessionId = sessionId,
            SessionFileIds = [fileId],
            TopK = 1,
            MinScore = 0f,
            UseSemanticRanking = false,
            UseVectorSearch = false,
            UseKeywordSearch = false,
        };

        var response = await TrySearchAsync("*", probe, fileId, cancellationToken).ConfigureAwait(false);

        return response is null ? null : response.Results.Count > 0;
    }

    private async Task<RagSearchResponse?> TrySearchAsync(
        string query,
        RagSearchOptions options,
        string fileId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _ragService.SearchAsync(query, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Architecture §9.1 T5 graceful degradation: AI Search query fails → the caller returns
            // truncation_reason: "search_unavailable" so the agent can retry or apologize.
            _logger.LogWarning(ex,
                "RecallSessionFileHandler search failed for fileId={FileId}: {ErrorType}",
                fileId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The session's file with this id. The model sometimes gives the file's name instead (#470): that is accepted when exactly one file of
    /// the session has it. Two files with the same name are not guessed between: the answer says so.
    /// </summary>
    private static (ChatSessionFile? File, bool SharedName) FindFile(IReadOnlyList<ChatSessionFile>? files, string idOrName)
    {
        if (files?.FirstOrDefault(f => string.Equals(f.FileId, idOrName, StringComparison.Ordinal)) is { } byId)
        {
            return (byId, false);
        }

        var name = idOrName.Trim();
        var named = files?.Where(f => ModelFileName.Matches(f.FileName, name)).Take(2).ToList();
        return named is { Count: 1 } ? (named[0], false) : (null, named is { Count: > 1 });
    }

    private static HashSet<string> ManifestChunkIds(ChatSessionFile file) =>
        new(
            (file.SearchDocumentIdsCsv ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.Ordinal);

    private static List<RagSearchResult> FilterToManifest(
        RagSearchResponse response,
        HashSet<string> allowedSearchIds)
        => allowedSearchIds.Count == 0
            ? response.Results.ToList()
            : response.Results.Where(r => allowedSearchIds.Contains(r.Id)).ToList();

    // ────────────────────────────────────────────────────────────────────────
    // Helpers
    // ────────────────────────────────────────────────────────────────────────

    private ToolResult BuildOkResult(
        AnalysisTool tool,
        DateTimeOffset startedAt,
        RecallSessionFilePayload payload,
        string summary,
        double confidence) =>
        ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: payload,
            summary: summary,
            confidence: confidence,
            execution: new ToolExecutionMetadata
            {
                StartedAt = startedAt,
                CompletedAt = _timeProvider.GetUtcNow(),
                ModelCalls = 0
            });

    private void EmitCompleted(
        string toolName,
        ChatInvocationContext context,
        string outcome,
        long durationMs)
    {
        // ADR-015 BINDING: tier-1 safe payload only. Tool name + decisionId + sessionId +
        // tenantId + outcome enum + durationMs. NEVER content, citation excerpts, query
        // strings, or summary text. The IContextEventEmitter signature is structurally
        // constrained — no object / JsonElement / free-form string parameters that could
        // carry recall body text.
        _contextEventEmitter?.ToolCallCompleted(
            toolName: toolName,
            decisionId: context.DecisionId,
            sessionId: context.ChatSessionId,
            tenantId: context.TenantId,
            outcome: outcome,
            durationMs: durationMs);
    }

    // ────────────────────────────────────────────────────────────────────────
    // Argument parsing
    // ────────────────────────────────────────────────────────────────────────

    private static bool TryParseArgs(
        string? toolArgumentsJson,
        out ParsedArgs args,
        out string? error)
    {
        args = default;
        error = null;

        if (string.IsNullOrWhiteSpace(toolArgumentsJson))
        {
            error = "Tool arguments JSON is required.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(toolArgumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Tool arguments must be a JSON object.";
                return false;
            }
            var root = doc.RootElement;

            if (!TryReadTarget(root, out var fileId, out var allFiles, out error))
            {
                return false;
            }

            if (!root.TryGetProperty("purpose", out var purposeProp) ||
                purposeProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(purposeProp.GetString()))
            {
                error = $"Tool arguments must include a non-empty 'purpose' string field " +
                        $"(one of: {string.Join(", ", SupportedPurposes)}).";
                return false;
            }
            var purpose = purposeProp.GetString()!;
            if (!SupportedPurposes.Contains(purpose))
            {
                error = $"'purpose' must be one of: {string.Join(", ", SupportedPurposes)}.";
                return false;
            }

            if (!TryReadQuery(root, out var query, out error))
            {
                return false;
            }

            var scope = ScopeRelevantSections;
            if (ReadScope(root) is { } scopeValue)
            {
                if (!SupportedScopes.Contains(scopeValue))
                {
                    error = $"'scope' must be one of: {string.Join(", ", SupportedScopes)}.";
                    return false;
                }
                scope = scopeValue;
            }

            if (allFiles && !AllFilesScopes.Contains(scope))
            {
                error = AllFilesScopeError;
                return false;
            }

            int? maxTokens = null;
            if (root.TryGetProperty("maxTokens", out var maxTokensProp) &&
                maxTokensProp.ValueKind == JsonValueKind.Number &&
                maxTokensProp.TryGetInt32(out var maxTokensValue))
            {
                maxTokens = maxTokensValue;
            }

            // DEFAULT TRUE (architecture §8.3 trust frame, non-negotiable)
            var requireCitations = true;
            if (root.TryGetProperty("requireCitations", out var requireProp))
            {
                requireCitations = requireProp.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => true
                };
            }

            args = new ParsedArgs
            {
                FileId = fileId,
                AllFiles = allFiles,
                Purpose = purpose,
                Query = query,
                Scope = scope,
                MaxTokens = maxTokens,
                RequireCitations = requireCitations
            };
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Tool arguments JSON is malformed: {ex.Message}";
            return false;
        }
    }

    /// <summary>What the call reads: one file (<c>fileId</c>) or every file of the session (<c>allFiles</c>). Exactly one of the two.</summary>
    private static bool TryReadTarget(JsonElement root, out string fileId, out bool allFiles, [NotNullWhen(false)] out string? error)
    {
        fileId = string.Empty;
        allFiles = false;
        error = null;

        if (root.TryGetProperty("allFiles", out var allFilesProp))
        {
            if (allFilesProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
            {
                error = "'allFiles' must be true or false.";
                return false;
            }
            allFiles = allFilesProp.ValueKind == JsonValueKind.True;
        }

        var hasFileId = root.TryGetProperty("fileId", out var fileIdProp);
        if (hasFileId && fileIdProp.ValueKind == JsonValueKind.String)
        {
            fileId = fileIdProp.GetString()!;
        }

        if (!allFiles)
        {
            error = string.IsNullOrWhiteSpace(fileId)
                ? "Tool arguments must include a non-empty 'fileId' string field, or 'allFiles': true to search every file of the chat."
                : null;
        }
        else if (!string.IsNullOrWhiteSpace(fileId)
            || (hasFileId && fileIdProp.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)))
        {
            error = "Give either 'fileId' or 'allFiles': true, not both.";
        }

        return error is null;
    }

    /// <summary>The query. Only full_text goes without one: it returns the file's passages, not the ones that match.</summary>
    private static bool TryReadQuery(JsonElement root, out string query, [NotNullWhen(false)] out string? error)
    {
        query = root.TryGetProperty("query", out var queryProp) && queryProp.ValueKind == JsonValueKind.String
            ? queryProp.GetString()!
            : string.Empty;
        error = string.IsNullOrWhiteSpace(query) && ReadScope(root) != ScopeFullText
            ? "Tool arguments must include a non-empty 'query' string field."
            : null;
        return error is null;
    }

    /// <summary>The scope as given, or null when there is none (then the default applies).</summary>
    private static string? ReadScope(JsonElement root) =>
        root.TryGetProperty("scope", out var scopeProp) &&
        scopeProp.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(scopeProp.GetString())
            ? scopeProp.GetString()
            : null;

    /// <summary>Parsed chat-call arguments.</summary>
    private readonly record struct ParsedArgs
    {
        /// <summary>The id or name of the one file, or empty with <see cref="AllFiles"/>.</summary>
        public string FileId { get; init; }
        public bool AllFiles { get; init; }
        public string Purpose { get; init; }
        public string Query { get; init; }
        public string Scope { get; init; }
        public int? MaxTokens { get; init; }
        public bool RequireCitations { get; init; }
    }

    /// <summary>
    /// Structured output payload returned in <see cref="ToolResult.Data"/>. Shape verbatim
    /// per architecture §8.1: <c>{ content, citations[{page, paragraph?, section?, text}],
    /// scope_truncated, truncation_reason? }</c>. A recall over all files adds <c>files[]</c> and <c>all_files_read</c>.
    /// </summary>
    public sealed class RecallSessionFilePayload
    {
        /// <summary>The recalled text content. Empty when truncation_reason is "not_found".</summary>
        [JsonPropertyName("content")]
        public required string Content { get; init; }

        /// <summary>Citation envelopes — page, optional paragraph, optional section, and text.</summary>
        [JsonPropertyName("citations")]
        public required IReadOnlyList<RecallCitation> Citations { get; init; }

        /// <summary>True when the scope produced a truncated payload (always-true companion to non-null truncation_reason).</summary>
        [JsonPropertyName("scope_truncated")]
        public required bool ScopeTruncated { get; init; }

        /// <summary>Truncation discriminator: "not_found" | "several_files_have_this_name" | "no_exact_match" | "exceeded_8K" | "search_unavailable" | "content_rehydrating" | "content_not_usable" | "not_read_this_time" | "files_not_read" | "answer_size_limit" | null when none.</summary>
        [JsonPropertyName("truncation_reason")]
        public string? TruncationReason { get; init; }

        /// <summary>The state of each file of the session. Only for a recall over all files; absent otherwise.</summary>
        [JsonPropertyName("files")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<RecallFileState>? Files { get; init; }

        /// <summary>False when a file of the session was not read. Only for a recall over all files; absent otherwise.</summary>
        [JsonPropertyName("all_files_read")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? AllFilesRead { get; init; }
    }

    /// <summary>
    /// Citation envelope per architecture §8.1 verbatim:
    /// <c>{ page: int, paragraph: int?, section: string?, text: string }</c>.
    /// </summary>
    /// <param name="Page">1-based page number (or chunk index + 1 when source format is not paginated).</param>
    /// <param name="Paragraph">Optional 1-based paragraph index within the page.</param>
    /// <param name="Section">Optional section name (knowledge source name on the chunk).</param>
    /// <param name="Text">The chunk content text the citation references.</param>
    public sealed record RecallCitation(
        [property: JsonPropertyName("page")] int Page,
        [property: JsonPropertyName("paragraph")] int? Paragraph,
        [property: JsonPropertyName("section")] string? Section,
        [property: JsonPropertyName("text")] string Text);
}
