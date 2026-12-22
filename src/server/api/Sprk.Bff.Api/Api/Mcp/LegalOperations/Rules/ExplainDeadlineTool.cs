using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Rules;

// spaarke-rules-engine-r1 task 604 (FR-38). Placement and component justification: RulesToolSupport.cs.

/// <summary>
/// <c>spaarke_explain_deadline</c> (FR-38): where one Task came from. For a Task the rules engine created: the rule key, version and release that
/// created it, the rule in controlled English, the authorities it cites, its assurance tier (always "draft - not counsel-verified" in R1) and the
/// dates the rule version applies from and to (<c>yyyy-MM-dd</c>). For any other Task: its origin only. Read-only, model-visible, no widget.
/// </summary>
/// <remarks>
/// <para><b>One decision, one answer.</b> The provenance route's decisions in its order (<see cref="RulesToolSupport.AuthorizeAsync"/>): internal
/// callers only, then Read on the Task as the caller (no Read, an absent Task and a probe fault are the one uniform not-found), then
/// <see cref="ProvenanceService.GetAsync"/>, as <c>GET /api/rules/tasks/{id}/provenance</c> calls it. A refusal carries the route's code and fixed
/// text. Nothing is written.</para>
/// <para><b>Result.</b> <c>structuredContent</c>: <c>{ taskId, source, stamp?, assuranceTier?, assuranceLabel?, effectiveFrom?, effectiveTo?,
/// sources[], sourceCount, explanation? }</c>, bounded under 64 KiB (the explanation and each source's quote are cut; sources past
/// <see cref="MaxSources"/> are counted). Logs: tool, outcome, time and correlation id only.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class ExplainDeadlineTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_explain_deadline";

    internal const string TaskIdArgument = "taskId";

    /// <summary>
    /// The answer when the provenance read faults (the Task row or the store; uac-r2 pass 1 K4): a neutral, constant "temporarily unavailable" that
    /// names no record, no release and no cause, so it says nothing about what the fault was.
    /// </summary>
    internal static McpToolError Unavailable { get; } =
        new(UnavailableReasonCode, UnavailableMessage, StatusCodes.Status503ServiceUnavailable);

    /// <summary>The reason code of <see cref="Unavailable"/>.</summary>
    internal const string UnavailableReasonCode = "rules.provenance.unavailable";

    /// <summary>The fixed text of <see cref="Unavailable"/>.</summary>
    internal const string UnavailableMessage = "This is temporarily unavailable. Try again shortly.";

    /// <summary>The most authorities a result carries.</summary>
    internal const int MaxSources = 20;

    /// <summary>The longest explanation a result carries, as JSON bytes.</summary>
    internal const int ExplanationBytes = 16_000;

    /// <summary>The longest quote of one authority, as JSON bytes.</summary>
    internal const int QuoteBytes = 800;

    /// <summary>The longest URL of one authority, as JSON bytes.</summary>
    internal const int UrlBytes = 400;

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for"; no record content).</summary>
    internal const string Description =
        "Use for: explaining where one Spaarke Task (a docket deadline) came from. For a Task the rules engine created: the rule key, version and "
        + "release that created it, the rule in plain controlled English (how the date is derived), the authorities it cites, its assurance tier "
        + "(drafts are not counsel-verified) and the dates the rule version applies from and to (yyyy-MM-dd). For a Task a person or another "
        + "system created: its origin only. Needs the Task's id. Available to internal Spaarke users who can read the Task. Nothing is changed. "
        + "Not for: computing new deadlines (use spaarke_compute_deadlines); listing Tasks (use spaarke_list_tasks); changing, confirming or "
        + "closing a Task.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [TaskIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The id (GUID) of the Task." },
        },
        ["required"] = new JsonArray(TaskIdArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            ExplainAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Explain where a deadline came from",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
            });

        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (rows = 1 when a provenance was returned).</summary>
    internal static Task<CallToolResult> ExplainAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        CallerRecordAccessProbe probe,
        ProvenanceService provenance,
        TimeProvider time,
        ILogger<ExplainDeadlineTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, probe, provenance, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        CallerRecordAccessProbe probe,
        ProvenanceService provenance,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return RulesToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!RulesToolSupport.TryReadArguments(arguments, ToolName, [TaskIdArgument], [], http, out var values, out var argumentError)
            || !RulesToolSupport.TryReadId(values, TaskIdArgument, http, out var id, out argumentError))
        {
            return argumentError!;
        }

        var taskId = id!.Value;
        if (await RulesToolSupport.AuthorizeAsync(http!, probe, RulesToolSupport.ProvenanceOperation, taskId, logger, cancellationToken) is { } refused)
        {
            return RulesToolSupport.Failure(refused, http);
        }

        ProvenanceResult result;
        try
        {
            result = await provenance.GetAsync(taskId, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The exception type only (ADR-015). REST lets the fault escape as a 500; a tool answers it as "could not answer, retry".
            logger.LogError("MCP tool {ToolName}: the provenance read failed ({ExceptionType}). CorrelationId={CorrelationId}",
                ToolName, ex.GetType().Name, http!.TraceIdentifier);
            return RulesToolSupport.Failure(Unavailable, http);
        }

        return result is { Outcome: ProvenanceOutcome.Found, Provenance: { } found }
            ? ResultOf(found)
            : RulesToolSupport.Failure(RulesToolSupport.ErrorOf(result), http);
    }

    /// <summary>The success result for a provenance: the bounded body and a short text. Pure.</summary>
    internal static CallToolResult ResultOf(TaskProvenanceResponse provenance)
    {
        var sources = provenance.Sources.Take(MaxSources)
            .Select(s => new SourceRow(
                RulesToolSupport.Short(s.AuthorityCode)!, RulesToolSupport.Short(s.Edition), RulesToolSupport.Short(s.Locator)!,
                WorklistItemSummary.Clip(s.Quote, QuoteBytes), WorklistItemSummary.Clip(s.Url, UrlBytes)))
            .ToList();
        var stamp = provenance.Stamp is { } s0
            ? new StampRow(RulesToolSupport.Short(s0.RuleKey)!, s0.RuleVersion, RulesToolSupport.Short(s0.ReleaseId)!, s0.ContentHash,
                RulesToolSupport.Short(s0.EngineVersion), RulesToolSupport.Short(s0.CalendarVersion), s0.SourceActionId, RulesToolSupport.Short(s0.RunId))
            : null;
        var body = new ExplainBody(
            provenance.TaskId, provenance.Source, stamp, provenance.AssuranceTier, provenance.AssuranceLabel, provenance.EffectiveFrom,
            provenance.EffectiveTo, sources, provenance.Sources.Count, WorklistItemSummary.Clip(provenance.Explanation, ExplanationBytes));

        var inv = CultureInfo.InvariantCulture;
        var text = new List<string>();
        if (stamp is null)
        {
            text.Add($"This Task was not created by the rules engine (origin: {McpText.SingleLine(provenance.Source)}). There is no rule to explain.");
        }
        else
        {
            text.Add($"Created by the rules engine: rule {McpText.SingleLine(stamp.RuleKey)} v{stamp.RuleVersion.ToString(inv)}, release {McpText.SingleLine(stamp.ReleaseId)}.");
            if (provenance.AssuranceLabel is not null)
            {
                text.Add($"Assurance: {McpText.SingleLine(provenance.AssuranceLabel)}.");
            }

            if (provenance.EffectiveFrom is not null)
            {
                text.Add(provenance.EffectiveTo is null
                    ? $"The rule version applies from {provenance.EffectiveFrom}."
                    : $"The rule version applies from {provenance.EffectiveFrom} to {provenance.EffectiveTo}.");
            }

            text.Add($"It cites {provenance.Sources.Count.ToString(inv)} authority(ies). The rule in controlled English is in the explanation.");
        }

        return DecisionToolCall.Success(string.Join("\n", text), body);
    }

    /// <summary>The provenance stamp: ids, versions and hashes only.</summary>
    internal sealed record StampRow(
        string RuleKey, int RuleVersion, string ReleaseId, string ContentHash, string? EngineVersion, string? CalendarVersion, Guid? SourceActionId,
        string? RunId);

    /// <summary>One authority the rule cites (quote and URL cut).</summary>
    internal sealed record SourceRow(string AuthorityCode, string? Edition, string Locator, string? Quote, string? Url);

    /// <summary><c>structuredContent</c> of <c>spaarke_explain_deadline</c>.</summary>
    internal sealed record ExplainBody(
        Guid TaskId, string Source, StampRow? Stamp, string? AssuranceTier, string? AssuranceLabel, string? EffectiveFrom, string? EffectiveTo,
        IReadOnlyList<SourceRow> Sources, int SourceCount, string? Explanation);
}
