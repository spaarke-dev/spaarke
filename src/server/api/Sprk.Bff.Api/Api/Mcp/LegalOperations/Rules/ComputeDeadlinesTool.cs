using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Rules;

// spaarke-rules-engine-r1 task 604 (FR-38). Placement and component justification: RulesToolSupport.cs.

/// <summary>
/// <c>spaarke_compute_deadlines</c> (FR-38): what the rules engine would plan for one Action on one right, computed now and written nowhere: each
/// planned item with its due date (canonical <c>yyyy-MM-dd</c>), the rule and version that produced it and its explanation. Read-only,
/// model-visible, no widget. There is no commit through MCP.
/// </summary>
/// <remarks>
/// <para><b>One decision, one answer.</b> The tool runs the preview route's decisions in its order (<see cref="RulesToolSupport.PreviewAsCallerAsync"/>):
/// internal callers only, then Write on the Action as the caller, then <see cref="InteractiveRulesService.PreviewAsync"/>, which reads the right's
/// facts as the caller (a right the caller cannot read is the uniform not-found, the same answer as an Action they cannot read or that does not
/// exist) and writes nothing. A refusal carries the route's code and fixed text.</para>
/// <para><b>No signal.</b> The plan is computed from the facts the caller can see, so every result carries the same constant caveat
/// (<c>rules.preview.caller_scoped_facts</c>), whatever is hidden.</para>
/// <para><b>Result.</b> <c>structuredContent</c>: <c>{ actionId, rightId, asOfDate, releaseId?, engineVersion, count, omitted, intents[{ intentId,
/// kind, gate, ruleKey, ruleVersion, typeCode?, memberKey?, dueDate?, finalDueDate?, explanation }], diagnosticCount, diagnostics[], caveat }</c>,
/// under 64 KiB (explanations and keys are cut; rows past the budget are counted in <c>omitted</c>, diagnostics past theirs in
/// <c>diagnosticCount</c>). Logs: tool, outcome, row count, time and correlation id only.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class ComputeDeadlinesTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_compute_deadlines";

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for"; no record content).</summary>
    internal const string Description =
        "Use for: the deadlines the Spaarke rules engine computes for one recorded Action (for example an office action received) on one right "
        + "(a patent, trademark or design): each planned docket item with its due date and final due date (yyyy-MM-dd), the rule and version that "
        + "produced it and an explanation of how the date was derived. Computed now as a dry run: nothing is created or changed. Needs the Action's "
        + "id and the right's id; optionally the family id and an as-of date (yyyy-MM-dd). Available to internal Spaarke users who may edit the "
        + "Action. Quote dates exactly as returned; the answer is computed from the records you can see, and the docket itself is set by the "
        + "background run. "
        + "Not for: creating, changing, confirming or closing docket items or Tasks; explaining an existing Task (use spaarke_explain_deadline); "
        + "only the list of rules that apply (use spaarke_list_applicable_rules).";

    /// <summary>Said on the line of each side of a renewal period the client does not renew: both are listed, one execution creates one side at most, and a later one may create the other.</summary>
    internal const string AlternativeText = "one of two possibilities for this period (one execution creates at most one; a later one may create the other)";

    private static readonly JsonElement InputSchema = RulesToolSupport.ActionInputSchema();

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            ComputeAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Compute the deadlines for an Action",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (rows = the planned items returned).</summary>
    internal static Task<CallToolResult> ComputeAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger<ComputeDeadlinesTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, probe, logger, cancellationToken),
            RulesToolSupport.RowsOf);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        CallerRecordAccessProbe probe,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read. Nothing falls back to an app-only client.
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return RulesToolSupport.Failure(Documents.DocumentToolSupport.UserContextRequired, http);
        }

        if (!RulesToolSupport.TryReadActionArguments(arguments, ToolName, http, out var actionId, out var request, out var argumentError))
        {
            return argumentError!;
        }

        var (preview, error) = await RulesToolSupport.PreviewAsCallerAsync(http!, probe, actionId, request, logger, cancellationToken);
        return error is not null
            ? RulesToolSupport.Failure(error, http)
            : ResultOf(actionId, request.RightId, preview!);
    }

    /// <summary>The success result for a preview: the bounded body and a short text of the planned items and their dates. Pure.</summary>
    internal static CallToolResult ResultOf(Guid actionId, Guid rightId, InteractivePreviewResponse preview)
    {
        var inv = CultureInfo.InvariantCulture;
        var rows = new List<IntentRow>(preview.Intents.Count);
        var lines = new List<string>(preview.Intents.Count);
        var spent = 0;
        foreach (var intent in preview.Intents)
        {
            var row = new IntentRow(
                RulesToolSupport.Short(intent.IntentId)!, RulesToolSupport.Short(intent.Kind)!, RulesToolSupport.Short(intent.Gate)!,
                RulesToolSupport.Short(intent.RuleKey)!, intent.RuleVersion,
                RulesToolSupport.Short(intent.TypeCode), RulesToolSupport.Short(intent.MemberKey), intent.DueDate, intent.FinalDueDate,
                WorklistItemSummary.Clip(intent.Explanation, RulesToolSupport.IntentExplanationBytes) ?? string.Empty);
            var line = LineOf(row, intent.Alternative is not null);
            var cost = RulesToolSupport.CostOf(row) + RulesToolSupport.TextCostOf(line);
            if (spent + cost > RulesToolSupport.RowBudgetBytes)
            {
                break;
            }

            spent += cost;
            rows.Add(row);
            lines.Add(line);
        }

        var omitted = preview.Intents.Count - rows.Count;
        var diagnostics = RulesToolSupport.DiagnosticsOf(preview);
        var diagnosticCount = RulesToolSupport.PlanDiagnostics(preview).Count();
        var body = new ComputeBody(
            actionId, rightId, preview.AsOfDate, RulesToolSupport.Short(preview.ReleaseId), RulesToolSupport.Short(preview.EngineVersion)!,
            rows.Count, omitted, rows, diagnosticCount, diagnostics, RulesToolSupport.CallerScopedFacts);

        var text = new List<string>
        {
            rows.Count == 0
                ? $"The rules engine plans nothing for this Action as of {preview.AsOfDate}. Nothing was created or changed."
                : $"The rules engine would plan {preview.Intents.Count.ToString(inv)} item(s) for this Action as of {preview.AsOfDate}. Nothing was created or changed.",
        };
        text.AddRange(lines.Select(l => "- " + l));
        if (omitted > 0)
        {
            text.Add($"{omitted.ToString(inv)} more item(s) are not listed here.");
        }

        if (diagnosticCount > 0)
        {
            text.Add($"{diagnosticCount.ToString(inv)} reason(s) why rules could not decide everything (see diagnostics).");
        }

        text.Add(RulesToolSupport.CallerScopedFacts.Message);
        return DecisionToolCall.Success(string.Join("\n", text), body);
    }

    /// <summary>
    /// One planned item on one line: kind, type, due dates, rule and gate, and for a side of a period the client does not renew that it is one of
    /// two possibilities (task 405c). Codes, keys, dates and that fixed text only (single-lined).
    /// </summary>
    internal static string LineOf(IntentRow row, bool alternative)
    {
        var parts = new List<string> { McpText.SingleLine(row.Kind) };
        if (row.TypeCode is not null)
        {
            parts.Add(McpText.SingleLine(row.TypeCode));
        }

        if (row.DueDate is not null)
        {
            parts.Add($"due {row.DueDate}");
        }

        if (row.FinalDueDate is not null)
        {
            parts.Add($"final due {row.FinalDueDate}");
        }

        parts.Add($"rule {McpText.SingleLine(row.RuleKey)} v{row.RuleVersion.ToString(CultureInfo.InvariantCulture)}");
        parts.Add($"gate {McpText.SingleLine(row.Gate)}");
        if (alternative)
        {
            parts.Add(AlternativeText);
        }

        return string.Join(", ", parts);
    }

    /// <summary>One planned item: ids, codes, ISO dates and the explanation (cut to <see cref="RulesToolSupport.IntentExplanationBytes"/>).</summary>
    internal sealed record IntentRow(
        string IntentId, string Kind, string Gate, string RuleKey, int RuleVersion, string? TypeCode, string? MemberKey, string? DueDate,
        string? FinalDueDate, string Explanation);

    /// <summary><c>structuredContent</c> of <c>spaarke_compute_deadlines</c>.</summary>
    internal sealed record ComputeBody(
        Guid ActionId, Guid RightId, string AsOfDate, string? ReleaseId, string EngineVersion, int Count, int Omitted,
        IReadOnlyList<IntentRow> Intents, int DiagnosticCount, IReadOnlyList<RulesToolSupport.DiagnosticRow> Diagnostics, RulesToolSupport.Caveat Caveat);
}
