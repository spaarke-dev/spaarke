using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Rules;

// =====================================================================================================================
// spaarke-rules-engine-r1 task 604 (FR-38): what the three read-only rules tools share.
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). Thin MCP adapters inside the BFF over the services the
// /api/rules read routes already call (InteractiveRulesService.PreviewAsync, task 408; ProvenanceService.GetAsync, task 419), on the existing
// /mcp/legal-operations host: no package, no DI registration (the catalog finds each tool by [McpArea]), no background work, no AI-internal type
// (ADR-013). ADR-052: a synchronous read inside a request; nothing to place elsewhere.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: the routes' own decisions, reused unchanged: the internal-caller filter's decision (RulesEndpoints.DecideInternalCallerAsync, the
//     same CallerExternality definition and reduction as RequireInternalCallerAsync) and the record-route decision
//     (RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync, the one the route filters run); DocumentToolSupport's argument and error
//     helpers; DecisionToolCall's success result and telemetry line; WorklistItemSummary.Clip.
//   Extension: none of those can be called by an MCP tool in one step with the routes' order (internal caller, then the record, then the
//     service built after the decision); this class is that order, written once for the three tools, plus the mapping of the services' refusals
//     to isError results with the routes' codes and fixed text, and the bounds that keep a result under 64 KiB.
//   Cost of doing nothing: each tool would carry its own copy of the gate and the mapping, and a copy could drift from the route (a second
//     authorization path, which uac-r2 forbids).
// =====================================================================================================================

/// <summary>
/// What <see cref="ComputeDeadlinesTool"/>, <see cref="ListApplicableRulesTool"/> and <see cref="ExplainDeadlineTool"/> share (spaarke-rules-engine-r1
/// task 604, FR-38). Every tool is read-only and runs as the caller with exactly the decisions of the REST route it mirrors, in the route's order.
/// </summary>
internal static class RulesToolSupport
{
    /// <summary><c>sprk_event</c>'s entity SET: an Action and a Task are both rows of it (the routes' own constant).</summary>
    internal const string EventEntitySet = RulesEndpoints.ActionEntitySet;

    /// <summary>The operation the preview route asks on the Action (<c>RulesInteractiveEndpoints.cs</c>: Write).</summary>
    internal const string PreviewOperation = "write";

    /// <summary>The operation the provenance route asks on the Task (<c>RulesProvenanceEndpoints.cs</c>: Read).</summary>
    internal const string ProvenanceOperation = "read";

    /// <summary>Every result stays under 64 KiB (the MCP host's limit).</summary>
    internal const int ResultLimitBytes = 64 * 1024;

    /// <summary>What the rows of one result may cost together (escaped JSON bytes, structured and text), leaving room for the rest of the body.</summary>
    internal const int RowBudgetBytes = 40 * 1024;

    /// <summary>The longest explanation one planned item carries, as JSON bytes.</summary>
    internal const int IntentExplanationBytes = 1_500;

    /// <summary>The most diagnostics a result carries.</summary>
    internal const int MaxDiagnostics = 40;

    /// <summary>What the diagnostics of one result may cost together (escaped JSON bytes).</summary>
    internal const int DiagnosticBudgetBytes = 12 * 1024;

    /// <summary>The most missing-fact names one diagnostic carries.</summary>
    internal const int MaxMissingFacts = 10;

    /// <summary>The longest short value (a code, a key, a fact name), as JSON bytes.</summary>
    internal const int ShortTextBytes = 200;

    /// <summary>Argument names of the two Action tools.</summary>
    internal const string ActionIdArgument = "actionId";

    internal const string RightIdArgument = "rightId";

    internal const string FamilyIdArgument = "familyId";

    internal const string AsOfDateArgument = "asOfDate";

    /// <summary>
    /// THE not-found of the rules tools: the REST uniform 404's <c>reasonCode</c>, message and status (<see cref="ProblemDetailsHelper.UniformRecordNotFound"/>),
    /// for a record that does not exist and one the caller may not read, so nothing here tells them apart (uac-r2). It names no id.
    /// </summary>
    internal static McpToolError NotFound { get; } =
        new(ProblemDetailsHelper.RecordUnavailableReasonCode, DocumentToolSupport.NotFoundMessage, StatusCodes.Status404NotFound);

    /// <summary>The route filter's 403 for a contact, a flagged external or an unresolvable caller (the same code and text).</summary>
    internal static McpToolError InternalCallersOnly { get; } =
        new(RulesEndpoints.InternalCallersOnlyReasonCode, RulesEndpoints.InternalCallersOnlyDetail, StatusCodes.Status403Forbidden);

    /// <summary>The route filter's 403 when the caller's externality cannot be read (the same code and text).</summary>
    internal static McpToolError InternalCallerUnverified { get; } =
        new(AuthorizationResult.SystemFailureReasonCode, RulesEndpoints.InternalCallerUnverifiedDetail, StatusCodes.Status403Forbidden);

    /// <summary>The record-route filter's 403 for Read without the operation's rights (the same code and text).</summary>
    internal static McpToolError InsufficientRights { get; } =
        new(RecordRouteAccessAuthorizationFilter.InsufficientRightsReasonCode, RecordRouteAccessAuthorizationFilter.InsufficientRightsDetail,
            StatusCodes.Status403Forbidden);

    /// <summary>The preview route's 503 when the engine's services cannot be built here (the same code and text).</summary>
    internal static McpToolError NotConfigured { get; } =
        new(InteractiveCodes.NotConfigured, "The rules engine is not configured in this environment.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>The constant caveat every Action tool result carries, whatever the caller can see (uac-r2 no-signal rule): the preview's own notice.</summary>
    internal static Caveat CallerScopedFacts { get; } = new(InteractiveCodes.CallerScopedFacts, InteractiveCodes.CallerScopedFactsMessage);

    /// <summary>An <c>isError</c> result for <paramref name="error"/>, with the request's correlation id.</summary>
    internal static CallToolResult Failure(McpToolError error, HttpContext? http) => DocumentToolSupport.Failure(error, http);

    /// <summary>
    /// The string arguments of a call: every one of <paramref name="required"/> (a non-empty string) and any of <paramref name="optional"/> (a
    /// non-empty string, absent or JSON null). Any other argument, a missing required one or a value of another kind is an error that says how to
    /// fix the call (names and kinds only, never a value). The schema says <c>additionalProperties: false</c>; this is what makes it true.
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, string toolName, string[] required, string[] optional, HttpContext? http,
        out Dictionary<string, string> values, out CallToolResult? error)
    {
        values = new Dictionary<string, string>(StringComparer.Ordinal);
        error = null;
        var fix = optional.Length == 0
            ? $"{toolName} takes exactly these arguments, all text: {string.Join(", ", required)}. Send the call again with just those."
            : $"{toolName} takes these arguments, all text: {string.Join(", ", required)} (required) and {string.Join(", ", optional)} (optional). "
              + "Send the call again with just those.";
        if (arguments is null || arguments.Keys.Any(k => !required.Contains(k, StringComparer.Ordinal) && !optional.Contains(k, StringComparer.Ordinal)))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        foreach (var name in required.Concat(optional))
        {
            var isRequired = required.Contains(name, StringComparer.Ordinal);
            if (!arguments.TryGetValue(name, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                if (isRequired)
                {
                    error = DocumentToolSupport.InvalidArgument(fix, http);
                    return false;
                }

                continue;
            }

            if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
            {
                error = DocumentToolSupport.InvalidArgument(fix, http);
                return false;
            }

            values[name] = element.GetString()!.Trim();
        }

        return true;
    }

    /// <summary>The id in <paramref name="values"/>[<paramref name="name"/>], or an error naming the argument (never its value).</summary>
    internal static bool TryReadId(
        Dictionary<string, string> values, string name, HttpContext? http, out Guid? id, out CallToolResult? error)
    {
        id = null;
        error = null;
        if (!values.TryGetValue(name, out var text))
        {
            return true;
        }

        if (!Guid.TryParse(text, out var parsed))
        {
            error = Failure(new McpToolError(DocumentToolSupport.InvalidIdReasonCode, $"'{name}' must be an id (a GUID).", StatusCodes.Status400BadRequest), http);
            return false;
        }

        id = parsed;
        return true;
    }

    /// <summary>
    /// The arguments of the two Action tools (<see cref="ComputeDeadlinesTool"/>, <see cref="ListApplicableRulesTool"/>): the Action, the right, an
    /// optional family and an optional as-of date. The ids are checked for shape here; the as-of date and every other request rule are the
    /// service's, judged AFTER authorization (as the route does), so a refusal of the shape never tells a caller about a record they cannot see.
    /// </summary>
    internal static bool TryReadActionArguments(
        IDictionary<string, JsonElement>? arguments, string toolName, HttpContext? http, out Guid actionId, out InteractivePreviewRequest request,
        out CallToolResult? error)
    {
        actionId = Guid.Empty;
        request = null!;
        if (!TryReadArguments(arguments, toolName, [ActionIdArgument, RightIdArgument], [FamilyIdArgument, AsOfDateArgument], http, out var values, out error)
            || !TryReadId(values, ActionIdArgument, http, out var action, out error)
            || !TryReadId(values, RightIdArgument, http, out var right, out error)
            || !TryReadId(values, FamilyIdArgument, http, out var family, out error))
        {
            return false;
        }

        actionId = action!.Value;
        request = new InteractivePreviewRequest(right!.Value, family, values.GetValueOrDefault(AsOfDateArgument));
        return true;
    }

    /// <summary>The input schema of the two Action tools (closed: <c>additionalProperties: false</c>).</summary>
    internal static JsonElement ActionInputSchema() => JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [ActionIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The id (GUID) of the Action (the recorded event, such as an office action received)." },
            [RightIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The id (GUID) of the right (patent, trademark or design) the Action is about." },
            [FamilyIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "Optional: the id (GUID) of the family the Action is recorded in." },
            [AsOfDateArgument] = new JsonObject { ["type"] = "string", ["description"] = "Optional: the date to compute as of, yyyy-MM-dd. Default: today (UTC)." },
        },
        ["required"] = new JsonArray(ActionIdArgument, RightIdArgument),
        ["additionalProperties"] = false,
    });

    /// <summary>
    /// The decisions of a rules route, in the route's order, for a tool (which carries no endpoint filter): (1) internal callers only
    /// (<see cref="RulesEndpoints.DecideInternalCallerAsync"/>, the filter's own decision); (2) <paramref name="operation"/> on
    /// <c>sprk_events(<paramref name="recordId"/>)</c> as the caller (<see cref="RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync"/>, the
    /// route filter's own decision): no Read, an absent row and a probe fault are the uniform not-found; Read without the operation's rights is the 403.
    /// Null when the caller is admitted. Nothing about the record is read before (1) admits the caller.
    /// </summary>
    internal static async Task<McpToolError?> AuthorizeAsync(
        HttpContext http, CallerRecordAccessProbe probe, string operation, Guid recordId, ILogger logger, CancellationToken ct)
    {
        switch (await RulesEndpoints.DecideInternalCallerAsync(http, ct))
        {
            case RulesEndpoints.InternalCallerAccess.Internal:
                break;
            case RulesEndpoints.InternalCallerAccess.NotInternal:
                return InternalCallersOnly;
            default:
                return InternalCallerUnverified;
        }

        var decision = await RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync(http, probe, operation, EventEntitySet, recordId, logger, ct);
        return decision.Access switch
        {
            RecordRouteAccessAuthorizationFilter.RouteRecordAccess.Allowed => null,
            RecordRouteAccessAuthorizationFilter.RouteRecordAccess.InsufficientRights => InsufficientRights,
            _ => NotFound, // NoRead, and any answer not known to allow (fail closed)
        };
    }

    /// <summary>
    /// The preview route (<c>POST /api/rules/actions/{actionId}/preview</c>) for a tool: its decisions (<see cref="AuthorizeAsync"/> with Write on the
    /// Action), then the service built from the request's services AFTER them (as <c>TryResolveInteractive</c> does: an environment that cannot build
    /// it answers <see cref="NotConfigured"/> to an admitted caller and never masks a refusal), then <see cref="InteractiveRulesService.PreviewAsync"/>,
    /// which reads the right's facts as the caller and writes nothing. The only tool path to the preview (the 408 K2 guard allows this method).
    /// </summary>
    internal static async Task<(InteractivePreviewResponse? Preview, McpToolError? Error)> PreviewAsCallerAsync(
        HttpContext http, CallerRecordAccessProbe probe, Guid actionId, InteractivePreviewRequest request, ILogger logger, CancellationToken ct)
    {
        if (await AuthorizeAsync(http, probe, PreviewOperation, actionId, logger, ct) is { } refused)
        {
            return (null, refused);
        }

        InteractiveRulesService service;
        try
        {
            service = http.RequestServices.GetRequiredService<InteractiveRulesService>();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError("[RULES-MCP] the interactive rules service cannot be built here ({ExceptionType}). CorrelationId={CorrelationId}",
                ex.GetType().Name, http.TraceIdentifier);
            return (null, NotConfigured);
        }

        var result = await service.PreviewAsync(actionId, request, http.User, ct);
        return result.Value is { } preview ? (preview, null) : (null, ErrorOf(result.Refusal!));
    }

    /// <summary>The tool error for a preview refusal: the route's <c>errorCode</c> as the <c>reasonCode</c>, its fixed detail and status; the uniform not-found as <see cref="NotFound"/>.</summary>
    internal static McpToolError ErrorOf(InteractiveRefusal refusal) =>
        refusal.UniformNotFound ? NotFound : new McpToolError(refusal.ErrorCode, refusal.Detail, refusal.Status);

    /// <summary>The tool error for a provenance lookup that found nothing to show: the route's code, fixed text and status (<c>GetTaskProvenance</c>).</summary>
    internal static McpToolError ErrorOf(ProvenanceResult result) => result.Outcome switch
    {
        ProvenanceOutcome.NotFound => NotFound,
        ProvenanceOutcome.Unavailable => new McpToolError(
            result.ErrorCode ?? ProvenanceErrors.ReleaseUnavailable, "The rule's release cannot be read now. Try again.", StatusCodes.Status503ServiceUnavailable),
        _ => new McpToolError(
            result.ErrorCode ?? ProvenanceErrors.ExplanationFailed, "The rule that created this Task cannot be shown.", StatusCodes.Status500InternalServerError),
    };

    /// <summary>The non-notice diagnostics of a preview: the plan's diagnostics without the constant notice (carried as <see cref="CallerScopedFacts"/>).</summary>
    internal static IEnumerable<InteractiveDiagnosticView> PlanDiagnostics(InteractivePreviewResponse preview) =>
        preview.Diagnostics.Where(d => !string.Equals(d.Code, InteractiveCodes.CallerScopedFacts, StringComparison.Ordinal));

    /// <summary>One diagnostic as a row: codes, keys and fact names, each cut (at most <see cref="MaxMissingFacts"/> fact names).</summary>
    internal static DiagnosticRow RowOf(InteractiveDiagnosticView d) =>
        new(Short(d.Kind)!, Short(d.RuleKey), Short(d.MemberKey), d.MissingFacts.Take(MaxMissingFacts).Select(f => Short(f)!).ToList());

    /// <summary>
    /// The diagnostics a result carries: at most <see cref="MaxDiagnostics"/>, together at most <see cref="DiagnosticBudgetBytes"/>. The result
    /// carries the full count beside them, so a cut list is never read as the whole.
    /// </summary>
    internal static IReadOnlyList<DiagnosticRow> DiagnosticsOf(InteractivePreviewResponse preview)
    {
        var rows = new List<DiagnosticRow>();
        var spent = 0;
        foreach (var row in PlanDiagnostics(preview).Take(MaxDiagnostics).Select(RowOf))
        {
            var cost = CostOf(row);
            if (spent + cost > DiagnosticBudgetBytes)
            {
                break;
            }

            spent += cost;
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>A short value cut to <see cref="ShortTextBytes"/> JSON bytes; null stays null.</summary>
    internal static string? Short(string? value) => WorklistItemSummary.Clip(value, ShortTextBytes);

    /// <summary>The cost of <paramref name="value"/> in a result: its JSON as escaped bytes.</summary>
    internal static int CostOf(object value) => JsonSerializer.SerializeToUtf8Bytes(value, DecisionToolCall.Json).Length;

    /// <summary>The cost of a text line in <c>content</c>, as escaped JSON bytes.</summary>
    internal static int TextCostOf(string line) => JsonEncodedText.Encode(line + "\n").EncodedUtf8Bytes.Length;

    /// <summary>The integer value of <c>count</c> in a success result, for the telemetry line (a count only, never the rows).</summary>
    internal static int RowsOf(CallToolResult result) =>
        result.IsError != true && result.StructuredContent is { ValueKind: JsonValueKind.Object } body
        && body.TryGetProperty("count", out var count) && count.TryGetInt32(out var n)
            ? n
            : 0;

    /// <summary>The constant caveat: its stable code and fixed text.</summary>
    internal sealed record Caveat(string Code, string Message);

    /// <summary>A reason the plan decided less: kind, rule, family member and the names of missing facts (codes and names only, no message).</summary>
    internal sealed record DiagnosticRow(string Kind, string? RuleKey, string? MemberKey, IReadOnlyList<string> MissingFacts);
}
