using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Interactive;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Rules;

// spaarke-rules-engine-r1 task 604 (FR-38). Placement and component justification: RulesToolSupport.cs.

/// <summary>
/// <c>spaarke_list_applicable_rules</c> (FR-38): which rules of the applied release one Action triggers on one right, and whether each decided
/// anything: a rule that planned items (with its version and how many), or a rule that could not decide (its reason kind and the names of the
/// facts it lacks). Read-only, model-visible, no widget; nothing is written.
/// </summary>
/// <remarks>
/// <para><b>Source.</b> The same preview the route and <see cref="ComputeDeadlinesTool"/> run (<see cref="RulesToolSupport.PreviewAsCallerAsync"/>:
/// internal callers only, Write on the Action as the caller, the right's facts read as the caller), grouped by rule. There is no second rule
/// read: what applies is what the engine evaluated for this Action, so the list is exactly as visible as the plan.</para>
/// <para><b>No signal.</b> The constant caveat <c>rules.preview.caller_scoped_facts</c> is on every result.</para>
/// <para><b>Result.</b> <c>structuredContent</c>: <c>{ actionId, rightId, asOfDate, releaseId?, engineVersion, count, omitted, unattributedCount, rules[{ ruleKey, ruleVersion?,
/// plannedItems, decided, reasons[], missingFacts[] }], caveat }</c>; keys, codes and counts only, under 64 KiB (rules past the row budget or
/// <see cref="MaxRules"/> are counted in <c>omitted</c>; reasons that name no rule, such as a mixed hit policy in one slot, are counted in
/// <c>unattributedCount</c>, a fixed-size field outside the row budget).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class ListApplicableRulesTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_list_applicable_rules";

    /// <summary>The most rules a result lists (a release triggers far fewer for one Action).</summary>
    internal const int MaxRules = 100;

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for"; no record content).</summary>
    internal const string Description =
        "Use for: which Spaarke docketing rules apply when one recorded Action (for example an office action received) happens on one right "
        + "(a patent, trademark or design): each rule's key and version, how many docket items it plans, and, for a rule that cannot decide, why "
        + "(for example the names of missing facts). Needs the Action's id and the right's id; optionally the family id and an as-of date "
        + "(yyyy-MM-dd). Available to internal Spaarke users who may edit the Action. Computed from the records you can see; nothing is created "
        + "or changed. "
        + "Not for: the due dates themselves (use spaarke_compute_deadlines); explaining an existing Task (use spaarke_explain_deadline); "
        + "creating, changing or closing anything.";

    private static readonly JsonElement InputSchema = RulesToolSupport.ActionInputSchema();

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            ListAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "List the rules that apply to an Action",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
            });

        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (rows = the rules listed).</summary>
    internal static Task<CallToolResult> ListAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger<ListApplicableRulesTool> logger,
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

    /// <summary>
    /// The rules of a preview, grouped: one row per (rule key, version) that planned items, in plan order; then one row per rule key that only
    /// reported a diagnostic (it could not decide), with its reason kinds and missing fact names. Pure.
    /// </summary>
    internal static CallToolResult ResultOf(Guid actionId, Guid rightId, InteractivePreviewResponse preview)
    {
        var inv = CultureInfo.InvariantCulture;
        var rows = new List<RuleRow>();
        foreach (var group in preview.Intents.GroupBy(i => (i.RuleKey, i.RuleVersion)))
        {
            rows.Add(new RuleRow(RulesToolSupport.Short(group.Key.RuleKey)!, group.Key.RuleVersion, group.Count(), true, [], []));
        }

        var reasonRows = RulesToolSupport.PlanDiagnostics(preview).Select(RulesToolSupport.RowOf).ToList();

        // A reason that names no rule (a mixed or unknown hit policy across one slot; uac-r2 604 pass 2 F2) belongs to no row: it is counted, never
        // dropped, and the answer never says "no rule applies" while one exists.
        var unattributed = reasonRows.Count(d => d.RuleKey is null);
        var undecided = reasonRows
            .Where(d => d.RuleKey is not null)
            .GroupBy(d => d.RuleKey!, StringComparer.Ordinal);
        foreach (var group in undecided)
        {
            var reasons = group.Select(d => d.Kind).Distinct(StringComparer.Ordinal).Take(RulesToolSupport.MaxMissingFacts).ToList();
            var missing = group.SelectMany(d => d.MissingFacts).Distinct(StringComparer.Ordinal).Take(RulesToolSupport.MaxMissingFacts).ToList();
            var decided = rows.FindIndex(r => string.Equals(r.RuleKey, group.Key, StringComparison.Ordinal));
            if (decided >= 0)
            {
                // A rule that planned items AND reported a diagnostic (one member decided, another lacked a fact): one row with both.
                rows[decided] = rows[decided] with { Reasons = reasons, MissingFacts = missing };
            }
            else
            {
                rows.Add(new RuleRow(group.Key, null, 0, false, reasons, missing));
            }
        }

        // Bounded: at most MaxRules rows, together at most the row budget (structured and text); the rest are counted, never dropped silently.
        var listed = new List<RuleRow>();
        var lines = new List<string>();
        var spent = 0;
        foreach (var row in rows.Take(MaxRules))
        {
            var line = LineOf(row);
            var cost = RulesToolSupport.CostOf(row) + RulesToolSupport.TextCostOf(line);
            if (spent + cost > RulesToolSupport.RowBudgetBytes)
            {
                break;
            }

            spent += cost;
            listed.Add(row);
            lines.Add(line);
        }

        var omitted = rows.Count - listed.Count;
        var body = new ListBody(
            actionId, rightId, preview.AsOfDate, RulesToolSupport.Short(preview.ReleaseId), RulesToolSupport.Short(preview.EngineVersion)!,
            listed.Count, omitted, unattributed, listed, RulesToolSupport.CallerScopedFacts);

        var text = new List<string>
        {
            rows.Count > 0
                ? $"{rows.Count.ToString(inv)} rule(s) apply to this Action as of {preview.AsOfDate}:"
                : unattributed > 0
                    ? $"The rules engine could not decide which rules apply to this Action as of {preview.AsOfDate}."
                    : $"No rule applies to this Action as of {preview.AsOfDate}.",
        };
        text.AddRange(lines.Select(l => "- " + l));
        if (omitted > 0)
        {
            text.Add($"{omitted.ToString(inv)} more rule(s) are not listed here.");
        }

        if (unattributed > 0)
        {
            text.Add($"{unattributed.ToString(inv)} reason(s) the engine could not decide that are not tied to one rule.");
        }

        text.Add(RulesToolSupport.CallerScopedFacts.Message);
        return DecisionToolCall.Success(string.Join("\n", text), body);
    }

    /// <summary>One rule on one line: key, version, planned items or why it did not decide (keys, codes and fact names only).</summary>
    internal static string LineOf(RuleRow row)
    {
        var inv = CultureInfo.InvariantCulture;
        var name = row.RuleVersion is { } version ? $"{McpText.SingleLine(row.RuleKey)} v{version.ToString(inv)}" : McpText.SingleLine(row.RuleKey);
        var parts = new List<string>();
        if (row.Decided)
        {
            parts.Add($"plans {row.PlannedItems.ToString(inv)} item(s)");
        }

        if (row.Reasons.Count > 0)
        {
            parts.Add((row.Decided ? "also " : "could not decide: ") + string.Join(", ", row.Reasons.Select(McpText.SingleLine)));
        }

        if (row.MissingFacts.Count > 0)
        {
            parts.Add("missing " + string.Join(", ", row.MissingFacts.Select(McpText.SingleLine)));
        }

        return parts.Count == 0 ? name : $"{name}: {string.Join("; ", parts)}";
    }

    /// <summary>One applicable rule: its key, its version (when it planned items), what it planned and why it did not decide.</summary>
    internal sealed record RuleRow(
        string RuleKey, int? RuleVersion, int PlannedItems, bool Decided, IReadOnlyList<string> Reasons, IReadOnlyList<string> MissingFacts);

    /// <summary><c>structuredContent</c> of <c>spaarke_list_applicable_rules</c>.</summary>
    internal sealed record ListBody(
        Guid ActionId, Guid RightId, string AsOfDate, string? ReleaseId, string EngineVersion, int Count, int Omitted, int UnattributedCount,
        IReadOnlyList<RuleRow> Rules,
        RulesToolSupport.Caveat Caveat);
}
