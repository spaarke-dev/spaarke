using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Configuration;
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
// =====================================================================================================================

/// <summary>
/// <c>spaarke_get_matter_summary</c> (FR-10): the AI summary of one matter, the value the matter card shows. Model-visible, no widget.
/// </summary>
/// <remarks>
/// <para><b>Part a (this file's first half of the story).</b> The tool reads the persisted summary as the caller through
/// <see cref="IInsightsAi.ReadRecordTopicAsCallerAsync"/> and answers by state: Fresh gives <c>{ summary, tldr, generatedOn }</c> and starts
/// nothing; NotFound (a matter that does not exist and one the caller may not read, one answer) gives
/// <see cref="NotFoundReasonCode"/>; no caller gives <c>UserContextRequired</c>; Stale, Missing or no Write give the stale summary if there
/// is one, flagged <c>stale: true</c>, plus <c>state: "not-generated"</c> and a <c>reason</c>. Starting the generation run is part c (032c);
/// until it lands the start branch answers not-generated and starts nothing.</para>
/// <para><b>Hints.</b> <c>readOnlyHint</c> is TRUE for now: part a never writes, and startup (<see cref="McpToolAuthorization.ValidateTool"/>)
/// refuses a tool that is not read-only, not app-only and not a named reversible write. Part c, which can start a run, flips it to false and
/// then meets NFR-06 (the <c>idempotencyKey</c> argument and a <see cref="McpToolAuthorization.ModelCallableWrites"/> entry), or the owner
/// settles another way.</para>
/// <para><b>ADR-015.</b> Model-visible: the summary (at most 2,000 characters), at most three TL;DR points and the generated date. No id and
/// no secured matter field is read or returned. Logs carry the tool, the outcome (cached, stale, not-generated, not-found), timing and the
/// correlation id: no id, no text.</para>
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

    /// <summary>
    /// 032c: PLACEHOLDER reason of "no current summary and the caller may generate one" until the detached start lands. 032c replaces that
    /// branch with the started or in-flight result and deletes this code.
    /// </summary>
    internal const string StartPendingReasonCode = "matter-summary.start-pending";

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
        "Use for: the AI summary of one matter in Spaarke: a short TL;DR, a longer summary and the date it was generated, the same summary "
        + "the matter card shows. Needs the matter's id. A summary past its freshness window is returned flagged stale; when none has been "
        + "generated, or the user may not generate one, the result says so with a reason. "
        + "Not for: a matter's finance position (use spaarke_get_matter_finance); matter health or risk; summarizing a document; searching "
        + "for matters; changing a matter. A matter that does not exist and one the user may not read return the same not-found answer.";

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
        },
        ["required"] = new JsonArray(MatterIdArgument),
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
                Title = "Get a matter's AI summary",
                Description = Description,
                // True until 032c: this part never writes (class remarks).
                ReadOnly = true,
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
    /// not-found, or an error's reason code), rows (1 when a summary was returned), timing and correlation id. Nothing else.
    /// </summary>
    internal static async Task<CallToolResult> GetAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        IInsightsAi insights,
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
            var run = await RunAsync(request.Params?.Arguments, http, insights, logger, cancellationToken);
            outcome = run.Outcome;
            rows = run.Result.IsError == true || run.Outcome == OutcomeNotGenerated ? 0 : 1;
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
        IInsightsAi insights,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read. Checked before anything else.
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return Error(DocumentToolSupport.UserContextRequired, http);
        }

        if (!DocumentToolSupport.TryReadStringArguments(arguments, ToolName, [MatterIdArgument], http, out var values, out var argumentError))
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

        RecordTopicReadResult read;
        try
        {
            read = await insights.ReadRecordTopicAsCallerAsync(http!, TopicName, matterId, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            return Error(DocumentToolSupport.UserContextRequired, http);
        }
        catch (FeatureDisabledException)
        {
            // AI is switched off (ADR-032): the facade's null object says so. Fixed text; nothing of the exception.
            return Error(Unavailable, http);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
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
            _ => ResultOfNotGenerated(read), // Stale and Missing
        };
    }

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
    /// 032c: THIS is the start branch. When the caller may generate (<see cref="RecordTopicReadResult.CanGenerate"/>), 032c starts the
    /// matter-summary run (IPlaybookRunAi.StartBindingRunAsCallerAsync) and returns the started or in-flight result here instead of the
    /// placeholder <see cref="StartPendingReasonCode"/>; the stale summary stays alongside it. A caller without Write never starts a run: that
    /// answer, <see cref="WriteRequiredReasonCode"/>, is final.
    /// </remarks>
    internal static (CallToolResult Result, string Outcome) ResultOfNotGenerated(RecordTopicReadResult read)
    {
        var hasSummary = read.Summary is not null || read.Tldr.Length > 0;
        var reason = read.CanGenerate ? StartPendingReasonCode : WriteRequiredReasonCode;
        var message = read.CanGenerate
            ? "No current summary exists for this matter, and generating one is not available yet."
            : "No current summary exists for this matter, and you need permission to edit the matter to generate one.";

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
