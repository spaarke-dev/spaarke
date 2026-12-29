using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Records;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 012 (spec FR-07, NFR-02, NFR-05, NFR-06, NFR-07, NFR-08; ADR-015, ADR-028 A10, ADR-044).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin,
// read-only MCP adapter inside the BFF over the caller record search and the caller's own Dataverse read (RecordToolSupport) on the
// /mcp/legal-operations host: no package, no DI registration (found by [McpArea]), no background work, no AI-internal type, no write.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: spaarke_find_records' caller search path and the record routes' Read decision (both reused by RecordToolSupport);
//     ComposeEmailTool's shape (a model-visible tool whose _meta.ui.resourceUri opens a widget).
//   Extension: spaarke_find_records returns ranked search rows, not one resolved record opened as a card, so it cannot be extended to
//     this; this tool adds only the closed argument check, the slim model-visible text and the widget descriptor.
//   Cost of doing nothing: "show matter X" has no tool, so Copilot cannot open the summary card (FR-07, success criterion 4).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_show_record</c> (FR-07): resolves one matter or project by id, number or exact title and opens the record card in summary
/// mode. Model-visible and read-only; the card's values reach the widget through the app-only <see cref="GetRecordCardTool"/>.
/// </summary>
/// <remarks>
/// <para><b>As the caller.</b> <see cref="RecordToolSupport.ResolveAsync"/> decides what the words name with the caller's own access
/// (the record routes' Read decision for an id; the caller record search for a number or title). A record the caller may not read and one
/// that does not exist are one <see cref="RecordToolSupport.NotFoundReasonCode"/>. No match or more than one is an <c>isError</c> with no
/// card; more than one lists at most five candidates by number and title. No caller is <c>UserContextRequired</c>; nothing falls back to
/// app-only.</para>
/// <para><b>Model-visible text (ADR-015, FR-07b).</b> Number, title, type and practice area only. Description and Assigned To are never
/// selected here: they go to the widget through <see cref="GetRecordCardTool"/>. <c>structuredContent</c> is
/// <c>{ recordType, recordId, mode }</c>. Logs (NFR-05): tool name, outcome or reason code, latency, count, correlation id; never a value.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class ShowRecordTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_show_record";

    /// <summary>The card mode the tool opens (the widget's other mode, confirm, is opened by the update tool).</summary>
    internal const string SummaryMode = "summary";

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: opening one Spaarke matter or project as a card the user can read, when they ask to show, open, view or pull up a "
        + "matter or project by its id, its number or its exact title (for example \"show matter 2026-0142\"). It finds the one record the "
        + "signed-in user may read and opens its summary card in the Spaarke record window; the card's details are not returned here. "
        + "recordType is matter or project; record is the id, the number or the exact title. When nothing matches, or more than one record "
        + "does, it says so and lists up to 5 candidates by number and title; ask the user which, then call it again with the number. "
        + "Not for: summarising, briefing or giving the status of a matter (use spaarke_get_matter_summary); finding or listing records by "
        + "name, party or topic (use spaarke_find_records); changing a record.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [RecordToolSupport.RecordTypeArgument] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(JsonValue.Create(RecordFieldSets.Matter), JsonValue.Create(RecordFieldSets.Project)),
                ["description"] = "The kind of record: matter or project.",
            },
            [RecordToolSupport.RecordArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = RecordToolSupport.MaxRecordTextLength,
                ["description"] = "The record's id (GUID), its number, or its exact title.",
            },
        },
        ["required"] = new JsonArray(RecordToolSupport.RecordTypeArgument, RecordToolSupport.RecordArgument),
        ["additionalProperties"] = false,
    });

    /// <summary>The header fields the model-visible text may name (FR-07b).</summary>
    private static readonly string[] TextKeys = ["number", "title", "type", "practiceArea"];

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            ShowAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Show a matter or project",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
                // MCP Apps: the record card widget (RecordCardWidgetResource.Uri) renders the record; the model sees the tool.
                Meta = new JsonObject
                {
                    ["ui"] = new JsonObject { ["resourceUri"] = RecordCardWidgetResource.Uri, ["visibility"] = new JsonArray("model", "app") },
                },
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = 1 when opened).</summary>
    internal static Task<CallToolResult> ShowAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        CallerRecordAccessProbe probe,
        IDataverseUserClient user,
        TimeProvider time,
        ILogger<ShowRecordTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, probe, user, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        CallerRecordAccessProbe probe,
        IDataverseUserClient user,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read. Checked before anything else with the test every tool applies.
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!RecordToolSupport.TryReadArguments(arguments, ToolName, RecordToolSupport.RecordArgument, http, out var set, out var record, out var argumentError))
        {
            return argumentError!;
        }

        var resolution = await RecordToolSupport.ResolveAsync(http!, probe, user, set, record, logger, cancellationToken);
        if (!resolution.Resolved)
        {
            return RecordToolSupport.ResolutionFailure(resolution, ToolName, http, logger);
        }

        // The model-visible header only: number, title, type and practice area (FR-07b). Nothing else is selected.
        var read = await RecordToolSupport.ReadCardAsync(user, set, resolution.RecordId, TextKeys, logger, cancellationToken);
        if (read.Outcome != RecordToolSupport.CardReadOutcome.Read)
        {
            return RecordToolSupport.ReadFailure(read.Outcome, http);
        }

        return DecisionToolCall.Success(
            TextOf(set, read.Fields),
            new ShowBody(set.RecordType, resolution.RecordId.ToString("D"), SummaryMode));
    }

    /// <summary>The model-visible text: that the card is open, and the header fields the caller can read (each on one line). Pure.</summary>
    internal static string TextOf(RecordFieldSet set, IReadOnlyList<RecordToolSupport.CardField> fields)
    {
        string? Value(string key) => fields.FirstOrDefault(f => f.Key == key)?.Value is { Length: > 0 } v ? McpText.SingleLine(v) : null;

        var heading = new StringBuilder($"Opened the {set.RecordType} card in the Spaarke record window.");
        foreach (var (key, label) in new[] { ("number", "Number"), ("title", "Title"), ("type", fieldLabel("type")), ("practiceArea", "Practice Area") })
        {
            if (Value(key) is { } value)
            {
                heading.Append('\n').Append(label).Append(": ").Append(value);
            }
        }

        return heading.ToString();

        string fieldLabel(string key) => set.Fields.First(f => f.Key == key).Label;
    }

    /// <summary><c>structuredContent</c> of <c>spaarke_show_record</c>: which record the widget opens, and in which mode.</summary>
    internal sealed record ShowBody(string RecordType, string RecordId, string Mode);
}
