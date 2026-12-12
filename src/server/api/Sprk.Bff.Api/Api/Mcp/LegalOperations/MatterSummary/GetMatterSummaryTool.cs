using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.MatterSummary;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2 task 032a (spec FR-10, amended 2026-11-30; notes/032-design.md items 5 and 6; ADR-013, ADR-015, ADR-028 A10).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin MCP
// adapter inside the BFF over the AI facade IInsightsAi (PublicContracts) on the existing /mcp/legal-operations host: no package, no DI
// registration (the catalog finds the class by [McpArea]), no background work, no Services/Ai type (ADR-013). The facade member it calls,
// IInsightsAi.ReadRecordTopicAsCallerAsync, is its own justified addition (RecordTopicReader).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: the matter-summary Insights topic (sprk_aitopicregistry row matter-summary/single, TTL 60 min; the column
//     sprk_matter.sprk_recordsummary the matter card reads) and the work-product envelope the matter-summary Binding persists into it.
//   Extension: the topic is reused unchanged; the facade gains one read member. The tool's own logic is the argument read, the mapping of
//     the facade's states to results, the fixed text, and the logging.
//   Cost of doing nothing: Copilot users cannot get a matter's AI summary (FR-10 fails).
//
// Task 032c (the start branch). Existing: IPlaybookRunAi (task 030's detached caller run, its run table, cap and run record), the
//   matter-summary Binding (chat-summarize / matter-summary, SUM-MATTER@v1, MatterSummaryWorkflow), McpLongRunning and McpIdempotency.
//   Extension: IPlaybookRunAi gains StartBindingRunAsCallerAsync (ADR-052 amendment row 1b); this tool calls it and maps its outcomes. No
//   new type, registration or store. Cost of doing nothing: a missing or stale summary can never be regenerated from Copilot (FR-10).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_get_matter_summary</c> (FR-10): the AI summary of one matter, the value the matter card shows. Model-visible, no widget.
/// </summary>
/// <remarks>
/// <para><b>The read (032a).</b> The tool reads the persisted summary as the caller through
/// <see cref="IInsightsAi.ReadRecordTopicAsCallerAsync"/> and answers by state: Fresh gives <c>{ summary, tldr, generatedOn }</c> and starts
/// nothing; NotFound (a matter that does not exist and one the caller may not read, one answer) gives
/// <see cref="NotFoundReasonCode"/>; no caller gives <c>UserContextRequired</c>; Stale or Missing without Write give the stale summary if
/// there is one, flagged <c>stale: true</c>, plus <c>state: "not-generated"</c> and <see cref="WriteRequiredReasonCode"/>, and start
/// nothing.</para>
/// <para><b>The start (032c).</b> Stale or Missing with Write starts the matter-summary Binding run through
/// <see cref="IPlaybookRunAi.StartBindingRunAsCallerAsync"/> (it authorizes again: Read and Write on the matter, as the caller) and answers
/// with the run (<see cref="McpLongRunning.Started"/>); a run of the same matter by the same caller already running answers that run
/// (<see cref="McpLongRunning.Status"/>, the same runId). The stale summary, when there is one, rides alongside (<c>stale: true</c>). A start
/// that does not start (AI off, the run cap, no delegated access, a Binding that is not set up) is the not-generated answer with the start's
/// own reason code.</para>
/// <para><b>Hints (NFR-06).</b> <c>readOnlyHint</c> is false: a call can start a run that writes the summary onto the matter. It is a
/// reversible write named in <see cref="McpToolAuthorization.ModelCallableWrites"/>, idempotent and not destructive, with a required
/// <c>idempotencyKey</c> (per caller, <see cref="McpIdempotency"/>): the same key and matter replay the run it started.</para>
/// <para><b>ADR-015.</b> Model-visible: the summary (at most 2,000 characters), at most three TL;DR points, the generated date and a run's
/// id and state. No secured matter field is read or returned. Logs carry the tool, the outcome (cached, stale, not-generated, not-found,
/// started, in-flight), timing and the correlation id: no matter id, no text.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class GetMatterSummaryTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_get_matter_summary";

    internal const string MatterIdArgument = "matterId";

    /// <summary>The registry topic the summary is persisted under (<c>sprk_aitopicregistry.sprk_topicname</c>).</summary>
    internal const string TopicName = "matter-summary";

    /// <summary><c>reasonCode</c> of a matter that does not exist or that the caller may not read: one answer for both (ADR-028 A10).</summary>
    internal const string NotFoundReasonCode = "matter-summary.not_found";

    /// <summary><c>reasonCode</c> of a read that needs Write on the matter to generate a summary and the caller has Read only.</summary>
    internal const string WriteRequiredReasonCode = "matter-summary.write-required";

    /// <summary>The retry key argument (NFR-06): made up once per call by the model, sent again unchanged on a retry.</summary>
    internal const string IdempotencyKeyArgument = McpToolAuthorization.IdempotencyKeyArgument;

    internal const int IdempotencyKeyMaxLength = 200;

    internal const string RetryResource = "mcp-matter-summary";

    internal const string LockResource = "mcp-matter-summary-lock";

    private static readonly McpIdempotencyScope Scope = new(ToolName, RetryResource, LockResource);

    /// <summary>The matter-summary Binding (<c>sprk_playbookconsumer</c>): consumer type and code.</summary>
    internal const string BindingConsumerType = "chat-summarize";

    internal const string BindingConsumerCode = TopicName;

    /// <summary>The matter's table, the run's record.</summary>
    internal const string MatterEntity = "sprk_matter";

    /// <summary><c>reasonCode</c> when the matter-summary Binding is not set up (missing, disabled, not a coded work product).</summary>
    internal const string GenerationUnavailableReasonCode = "matter-summary.generation-unavailable";

    /// <summary><c>reasonCode</c> when the start faulted or ended in a way that has no reason of its own.</summary>
    internal const string StartFailedReasonCode = "matter-summary.start-failed";

    /// <summary>
    /// <c>reasonCode</c> when the caller has no Spaarke (Dataverse) user in this environment, so a run cannot be recorded as theirs
    /// (<see cref="PlaybookRunAuthorizationOutcome.RunUserUnresolved"/>). Not a retry: only an administrator can add the user.
    /// </summary>
    internal const string NoSpaarkeUserReasonCode = "matter-summary.no-spaarke-user";

    /// <summary>The <c>outcome</c> logged when a generation run was started.</summary>
    internal const string OutcomeStarted = "started";

    /// <summary>The <c>outcome</c> logged when the caller's run of this matter was already running (or the key replayed it).</summary>
    internal const string OutcomeInFlight = "in-flight";

    /// <summary><c>reasonCode</c> of a read that could not be answered (AI off, a registry or Dataverse fault): this host's own.</summary>
    internal const string UnavailableReasonCode = "matter-summary.unavailable";

    /// <summary>The <c>state</c> of a result that carries no current summary.</summary>
    internal const string NotGeneratedState = "not-generated";

    /// <summary>The <c>outcome</c> logged for a Fresh summary.</summary>
    internal const string OutcomeCached = "cached";

    /// <summary>The <c>outcome</c> logged for a Stale summary returned with the not-generated state.</summary>
    internal const string OutcomeStale = "stale";

    /// <summary>The <c>outcome</c> logged when there is no summary to return.</summary>
    internal const string OutcomeNotGenerated = "not-generated";

    /// <summary>The <c>outcome</c> logged for the uniform not-found.</summary>
    internal const string OutcomeNotFound = "not-found";

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: summarising one Spaarke matter. Call it when the user asks to summarise a matter, brief them on it, give an overview "
        + "or the TL;DR, or say where it stands; for a matter named by number or name, get its id from spaarke_find_records first. It "
        + "answers the matter's AI summary (a TL;DR and a longer summary), as the matter card shows it. Needs the matter's id and an "
        + "idempotencyKey you make up once per call and send again unchanged on a retry. When the summary is missing or out of date and "
        + "the user may edit the matter, it starts generating a new one (any out-of-date summary is returned flagged stale) and answers "
        + "with a runId: call spaarke_get_playbook_run with it to follow the run, then call this tool again. If the user may not "
        + "generate one, the result says why. "
        + "Not for: a matter's finances (use spaarke_get_matter_finance); matter health or risk; summarizing a document; finding "
        + "matters; changing a matter. A matter that does not exist and one the user may not read return the same not-found answer.";

    private static readonly McpToolError NotFound = new(
        NotFoundReasonCode, DocumentToolSupport.NotFoundMessage, StatusCodes.Status404NotFound);

    private static readonly McpToolError Unavailable = new(
        UnavailableReasonCode, "The matter summary could not be read right now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [MatterIdArgument] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The id (GUID) of the matter.",
            },
            [IdempotencyKeyArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = IdempotencyKeyMaxLength,
                ["description"] = "A value you make up once for this call (for example a GUID) and send again unchanged on a retry.",
            },
        },
        ["required"] = new JsonArray(MatterIdArgument, IdempotencyKeyArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            GetAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Summarise a matter (Spaarke AI summary)",
                Description = Description,
                // 032c (NFR-06): a call can start a run that writes the summary onto the matter; a named reversible write (class remarks).
                ReadOnly = false,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>
    /// The handler the SDK binds: <see cref="RunAsync"/>, then the one telemetry line (NFR-05): tool, outcome (cached, stale, not-generated,
    /// not-found, started, in-flight, or an error's reason code), rows (1 when a summary was returned), timing and correlation id. Nothing
    /// else.
    /// </summary>
    internal static async Task<CallToolResult> GetAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        IInsightsAi insights,
        IPlaybookRunAi runs,
        TimeProvider time,
        ILogger<GetMatterSummaryTool> logger,
        CancellationToken cancellationToken)
    {
        var http = accessor.HttpContext;
        var started = time.GetTimestamp();
        var outcome = DecisionToolCall.Exception;
        var rows = 0;
        try
        {
            var run = await RunAsync(request.Params?.Arguments, http, cache, insights, runs, logger, cancellationToken);
            outcome = run.Outcome;
            rows = run.Result.IsError != true && HasSummary(run.Result) ? 1 : 0;
            return run.Result;
        }
        finally
        {
            DecisionToolCall.LogCompleted(logger, ToolName, outcome, rows, time.GetElapsedTime(started), http?.TraceIdentifier);
        }
    }

    internal static async Task<(CallToolResult Result, string Outcome)> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        ITenantCache cache,
        IInsightsAi insights,
        IPlaybookRunAi runs,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read. Checked before anything else.
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return Error(DocumentToolSupport.UserContextRequired, http);
        }

        if (!DocumentToolSupport.TryReadStringArguments(
                arguments, ToolName, [MatterIdArgument, IdempotencyKeyArgument], http, out var values, out var argumentError))
        {
            return (argumentError!, DocumentToolSupport.InvalidArgumentReasonCode);
        }

        // Only a value that is not a GUID is refused here; the empty GUID is a matter that does not exist (the facade answers NotFound).
        if (!Guid.TryParse(values[0], out var matterId))
        {
            return Error(
                new McpToolError(DocumentToolSupport.InvalidIdReasonCode, $"'{MatterIdArgument}' must be the matter's id (a GUID).", StatusCodes.Status400BadRequest),
                http);
        }

        var idempotencyKey = values[1];
        if (idempotencyKey.Length > IdempotencyKeyMaxLength)
        {
            return (DocumentToolSupport.InvalidArgument($"'{IdempotencyKeyArgument}' must be at most {IdempotencyKeyMaxLength} characters.", http),
                DocumentToolSupport.InvalidArgumentReasonCode);
        }

        RecordTopicReadResult read;
        try
        {
            read = await insights.ReadRecordTopicAsCallerAsync(http!, TopicName, MatterEntity, matterId, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return Error(DocumentToolSupport.UserContextRequired, http);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Any other failure, AI switched off included (the facade null object throws FeatureDisabledException; naming it here would trip the ADR-013 name guard).
            // ADR-015: the exception type only (a Dataverse message can carry ids and record text). A caller who has gone away rethrows.
            logger.LogError(
                "MCP tool {ToolName}: the summary read failed ({ExceptionType}). CorrelationId={CorrelationId}",
                ToolName, ex.GetType().Name, http!.TraceIdentifier);
            return Error(Unavailable, http);
        }

        return read.State switch
        {
            RecordTopicReadState.NotFound => (DocumentToolSupport.Failure(NotFound, http), OutcomeNotFound),
            RecordTopicReadState.Fresh => (ResultOfFresh(read), OutcomeCached),
            _ when !read.CanGenerate => ResultOfNotGenerated(read, WriteRequiredReasonCode), // Stale and Missing, Read only: no run, final
            _ => await StartAsync(read, matterId, idempotencyKey, http!, cache, runs, logger, cancellationToken), // Stale and Missing
        };
    }

    /// <summary>
    /// 032c, the start branch: starts the matter-summary Binding run as the caller (once per idempotency key, per caller), or answers the
    /// caller's run of this matter that is already running. The stale summary, when there is one, rides alongside.
    /// </summary>
    private static async Task<(CallToolResult Result, string Outcome)> StartAsync(
        RecordTopicReadResult read,
        Guid matterId,
        string idempotencyKey,
        HttpContext http,
        ITenantCache cache,
        IPlaybookRunAi runs,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var fingerprint = FingerprintOf(matterId);
        var outcome = OutcomeStarted;
        RetryEntry? replayed = null;
        var result = await McpIdempotency.RunOnceAsync<RetryEntry>(
            Scope, cache, http, idempotencyKey, fingerprint,
            replay: earlier =>
            {
                replayed = earlier;
                return ReplayMarker;
            },
            run: async () =>
            {
                PlaybookRunStartResult started;
                try
                {
                    started = await runs.StartBindingRunAsCallerAsync(
                        http, BindingConsumerType, BindingConsumerCode, MatterEntity, matterId, arguments: null, cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // ADR-015: the exception type only.
                    logger.LogWarning("MCP tool {ToolName}: the start faulted ({ExceptionType}).", ToolName, ex.GetType().Name);
                    var failed = ResultOfNotGenerated(read, StartFailedReasonCode);
                    outcome = failed.Outcome;
                    return (failed.Result, null);
                }

                switch (started)
                {
                    case { Outcome: PlaybookRunStartOutcome.Started or PlaybookRunStartOutcome.AlreadyRunning, Run: { } run }:
                        // The run is live: its retry entry is always returned, so a retry with this key answers this run.
                        var inFlight = started.Outcome == PlaybookRunStartOutcome.AlreadyRunning;
                        outcome = inFlight ? OutcomeInFlight : OutcomeStarted;
                        return (RunResult(read, run, runs.RunConsoleLink(http, null), inFlight), new RetryEntry(run.RunId, fingerprint));
                    case { Outcome: PlaybookRunStartOutcome.Refused, Authorization.Outcome: PlaybookRunAuthorizationOutcome.UserContextRequired }:
                        var refused = Error(DocumentToolSupport.UserContextRequired, http);
                        outcome = refused.Outcome;
                        return (refused.Result, null);
                    default:
                        var notStarted = ResultOfNotGenerated(read, ReasonOf(started));
                        outcome = notStarted.Outcome;
                        return (notStarted.Result, null);
                }
            },
            logger, cancellationToken);

        if (!ReferenceEquals(result, ReplayMarker) || replayed is null)
        {
            return (result, result.IsError == true ? DecisionToolCall.OutcomeOf(result) : outcome);
        }

        // The same key and matter again: the run it started, as it is now; nothing new is started.
        PlaybookRunView? now = null;
        try
        {
            now = await runs.ReadAsCallerAsync(http, replayed.RunId, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("MCP tool {ToolName}: the replay read faulted ({ExceptionType}).", ToolName, ex.GetType().Name);
        }

        var replay = now is null
            ? WithStaleSummary(McpLongRunning.Status(replayed.RunId.ToString("D"), McpRunState.Running, summary: InFlightLine(replayed.RunId)), read)
            : RunResult(read, now, consoleLink: null, inFlight: true);
        return (replay, OutcomeInFlight);
    }

    private static readonly CallToolResult ReplayMarker = new();

    /// <summary>
    /// A run's answer: a run this call started is <see cref="McpLongRunning.Started"/> (with the Console link); a run that was already running,
    /// or one this host has no link for, is <see cref="McpLongRunning.Status"/> with the same runId. A stale summary rides alongside.
    /// </summary>
    internal static CallToolResult RunResult(RecordTopicReadResult read, PlaybookRunView run, string? consoleLink, bool inFlight)
    {
        var runId = run.RunId.ToString("D");
        var result = run.Phase == PlaybookRunPhase.Running && !inFlight && consoleLink is not null
            ? McpLongRunning.Started(runId, McpRunState.Running, consoleLink, StartedLine(run.RunId))
            : McpLongRunning.Status(
                runId,
                run.Phase switch
                {
                    PlaybookRunPhase.Running => McpRunState.Running,
                    PlaybookRunPhase.Completed => McpRunState.Completed,
                    _ => McpRunState.Failed,
                },
                run.Phase == PlaybookRunPhase.Running ? run.Progress : null,
                summary: run.Phase == PlaybookRunPhase.Running ? InFlightLine(run.RunId) : FinishedLine(run.RunId));
        return WithStaleSummary(result, read);
    }

    private static string StartedLine(Guid runId) =>
        $"Started generating a new matter summary (run {runId:D}). It continues in Spaarke after this reply; call "
        + $"{GetPlaybookRunTool.ToolName} with this runId to see its progress, then call {ToolName} again for the summary.";

    private static string InFlightLine(Guid runId) =>
        $"A new matter summary is already being generated (run {runId:D}). Nothing new was started. Call {GetPlaybookRunTool.ToolName} "
        + $"with this runId to see its progress, then call {ToolName} again for the summary.";

    private static string FinishedLine(Guid runId) =>
        $"The matter summary run {runId:D} has finished. Call {GetPlaybookRunTool.ToolName} with this runId for its outcome.";

    /// <summary>
    /// Adds the stale summary, when there is one, to a run result: <c>summary</c>, <c>tldr</c>, <c>generatedOn</c> and <c>stale: true</c> in
    /// <c>structuredContent</c>, and the summary's text before the run's line.
    /// </summary>
    private static CallToolResult WithStaleSummary(CallToolResult result, RecordTopicReadResult read)
    {
        if ((read.Summary is null && read.Tldr.Length == 0) || result.StructuredContent is not { } structured
            || JsonNode.Parse(structured.GetRawText()) is not JsonObject body)
        {
            return result;
        }

        if (read.Summary is not null)
        {
            body["summary"] = read.Summary;
        }

        body["tldr"] = new JsonArray([.. read.Tldr.Select(point => (JsonNode?)JsonValue.Create(point))]);
        if (DateOf(read.GeneratedAt) is { } generatedOn)
        {
            body["generatedOn"] = generatedOn;
        }

        body["stale"] = true;
        var line = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
        result.StructuredContent = JsonSerializer.SerializeToElement(body);
        result.Content = [new TextContentBlock { Text = BuildText(read, stale: true) + (line is null ? string.Empty : "\n" + line) }];
        return result;
    }

    /// <summary>The reason a start that did not start gives (the not-generated answer's <c>reason</c>).</summary>
    internal static string ReasonOf(PlaybookRunStartResult started) =>
        started.Outcome switch
        {
            PlaybookRunStartOutcome.Refused => started.Authorization?.Outcome switch
            {
                PlaybookRunAuthorizationOutcome.RecordAccessDenied => WriteRequiredReasonCode,
                PlaybookRunAuthorizationOutcome.PlaybookUnavailable => GenerationUnavailableReasonCode,
                PlaybookRunAuthorizationOutcome.RunUserUnresolved => NoSpaarkeUserReasonCode,
                _ => StartFailedReasonCode,
            },
            PlaybookRunStartOutcome.Unavailable => PlaybookRunReasonCodes.Unavailable,
            PlaybookRunStartOutcome.RunLimit => PlaybookRunReasonCodes.RunLimit,
            PlaybookRunStartOutcome.AuthUnavailable => PlaybookRunReasonCodes.AuthUnavailable,
            _ => StartFailedReasonCode,
        };

    internal static string FingerprintOf(Guid matterId) => McpIdempotency.FingerprintOf([matterId.ToString("D")]);

    internal sealed record RetryEntry(Guid RunId, string Fingerprint) : IMcpRetryEntry;

    private static bool HasSummary(CallToolResult result) =>
        result.StructuredContent is { ValueKind: JsonValueKind.Object } body
        && (body.TryGetProperty("summary", out _) || body.TryGetProperty("tldr", out _));

    /// <summary>A Fresh summary: <c>{ summary, tldr, generatedOn }</c> and the text of the same. Starts nothing.</summary>
    internal static CallToolResult ResultOfFresh(RecordTopicReadResult read)
    {
        var body = new SummaryBody(read.Summary, read.Tldr, DateOf(read.GeneratedAt));
        return DecisionToolCall.Success(BuildText(read, stale: false), body);
    }

    /// <summary>
    /// A Stale or Missing summary: the stale summary if there is one, flagged <c>stale: true</c>, plus <c>state: "not-generated"</c> and why.
    /// </summary>
    /// <remarks>
    /// <paramref name="reason"/> is <see cref="WriteRequiredReasonCode"/> for a caller without Write (final: no run is ever started for them),
    /// or the reason of a start that did not start (<see cref="ReasonOf"/>).
    /// </remarks>
    internal static (CallToolResult Result, string Outcome) ResultOfNotGenerated(RecordTopicReadResult read, string reason)
    {
        var hasSummary = read.Summary is not null || read.Tldr.Length > 0;
        var message = reason switch
        {
            WriteRequiredReasonCode => "No current summary exists for this matter, and you need permission to edit the matter to generate one.",
            GenerationUnavailableReasonCode => "No current summary exists for this matter, and generating one is not set up in Spaarke.",
            NoSpaarkeUserReasonCode => "No current summary exists for this matter, and one cannot be generated for this user: they have no "
                                       + "Spaarke user in this environment. Contact the Spaarke administrator to be added.",
            PlaybookRunReasonCodes.Unavailable => "No current summary exists for this matter, and generating one is not available right now. Try again later.",
            PlaybookRunReasonCodes.RunLimit => "No current summary exists for this matter, and the user already has the most runs running at once. "
                                               + "Nothing new was started; try again when one finishes.",
            PlaybookRunReasonCodes.AuthUnavailable => "No current summary exists for this matter, and Spaarke could not get access on the user's "
                                                      + "behalf to generate one. Try again shortly; if it keeps failing, sign in again.",
            _ => "No current summary exists for this matter, and generating one could not be started. Try again shortly.",
        };

        var body = new SummaryBody(
            hasSummary ? read.Summary : null,
            hasSummary ? read.Tldr : null,
            DateOf(read.GeneratedAt),
            Stale: hasSummary ? true : null,
            State: NotGeneratedState,
            Reason: reason,
            Message: message);

        var text = hasSummary
            ? BuildText(read, stale: true) + "\n" + message
            : message;
        return (DecisionToolCall.Success(text, body), hasSummary ? OutcomeStale : OutcomeNotGenerated);
    }

    /// <summary>
    /// The model-visible text: the TL;DR points then the summary, each on one line (user-influenced text must not start a line of its own),
    /// with the generated date; a stale summary says so. At most about 3.5 KB (a summary of 2,000 characters and three points of 500).
    /// </summary>
    internal static string BuildText(RecordTopicReadResult read, bool stale)
    {
        var text = new StringBuilder();
        var date = DateOf(read.GeneratedAt);
        text.Append(stale
            ? date is null
                ? "Matter summary (out of date; its date is unknown):"
                : string.Create(CultureInfo.InvariantCulture, $"Matter summary (out of date; generated {date[..10]}):")
            : string.Create(CultureInfo.InvariantCulture, $"Matter summary (generated {date?[..10]}):"));

        foreach (var point in read.Tldr)
        {
            text.Append("\n- ").Append(McpText.SingleLine(point).Trim());
        }

        if (read.Summary is not null)
        {
            text.Append('\n').Append(McpText.SingleLine(read.Summary).Trim());
        }

        return text.ToString();
    }

    private static (CallToolResult Result, string Outcome) Error(McpToolError error, HttpContext? http) =>
        (DocumentToolSupport.Failure(error, http), error.ReasonCode);

    // Dataverse and envelope dates are instants; the model reads them in UTC, never shifted by the server's zone.
    private static string? DateOf(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>
    /// <c>structuredContent</c> of <c>spaarke_get_matter_summary</c>: Fresh is <c>{ summary, tldr, generatedOn }</c>; the not-generated
    /// states add <c>stale</c> (when a stale summary is returned), <c>state</c>, <c>reason</c> and <c>message</c>. Null members are not written.
    /// </summary>
    internal sealed record SummaryBody(
        string? Summary,
        string[]? Tldr,
        string? GeneratedOn,
        bool? Stale = null,
        string? State = null,
        string? Reason = null,
        string? Message = null);
}
