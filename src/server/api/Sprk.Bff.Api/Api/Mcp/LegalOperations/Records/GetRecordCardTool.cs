using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Records;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 012 (spec FR-08, NFR-02, NFR-05, NFR-06, NFR-07, NFR-08; ADR-015, ADR-028 A10, ADR-044).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin,
// read-only, app-only MCP adapter inside the BFF over the caller's own Dataverse read (RecordToolSupport) on the /mcp/legal-operations
// host: no package, no DI registration (found by [McpArea]), no background work, no AI-internal type, no write.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: RecordToolSupport (task 012's resolver and card read), RecordFieldSets (task 010), SendEmailTool's app-only metadata.
//   Extension: nothing to extend: the card's data source did not exist; this tool adds only the closed argument check, the Read decision
//     for the id the widget sends, and the result shape.
//   Cost of doing nothing: the record card widget (task 013) has no data, and the update tool (task 042) has no row version.
// =====================================================================================================================

/// <summary>
/// <c>spaarke_get_record_card</c> (FR-08): the values, row version and Open in Spaarke link of one matter or project, read as the caller,
/// for the record card widget. App-only (<c>_meta.ui.visibility = ["app"]</c>): the host keeps it out of the model's tool set, so the
/// description, assigned-to and other values never reach the model. Read-only.
/// </summary>
/// <remarks>
/// <para><b>Only the field set.</b> The fields are those of <see cref="RecordFieldSets"/> for the record type, in its order, each with its
/// label and whether Copilot may change it. A field the caller cannot read under field-level security is omitted, never returned empty
/// (NFR-07; the rule is in <see cref="RecordToolSupport.ReadCardAsync"/>).</para>
/// <para><b>As the caller.</b> The id is decided by the caller's own Read right on the record
/// (<see cref="RecordToolSupport.ResolveAsync"/>); a record the caller may not read is the same <see cref="RecordToolSupport.NotFoundReasonCode"/>
/// as one that does not exist, and the title never appears in the result. The values come from the caller's own Dataverse read. No caller is
/// <c>UserContextRequired</c>; nothing falls back to app-only.</para>
/// <para><b>Result.</b> <c>{ recordType, recordId, rowVersion, consoleLink, fields[{ key, label, editable, value?, id?, truncated? }] }</c>:
/// ids are bare lowercase GUIDs (ADR-044); <c>rowVersion</c> is the row's <c>versionnumber</c> as text, the value the versioned save sends back. A long
/// value is cut at a byte budget and flagged <c>truncated</c>, so the result stays under 64 KiB (NFR-02). Logs carry the tool, outcome, latency, the
/// field count and the correlation id; never a value (NFR-05).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class GetRecordCardTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_get_record_card";

    /// <summary>The description (at most 1,024 characters, "use for / not for"). The host does not list this tool to the model.</summary>
    internal const string Description =
        "Use for: the Spaarke record card widget only. It reads one matter or project as the signed-in user and returns the card's fields "
        + "(number, title, description, type, practice area, assigned to), the row version and a link to open the record in Spaarke. "
        + "recordType is matter or project; recordId is the record's id. A field the user may not read is left out. Not for: the model; "
        + "finding or opening a record by name or number (use spaarke_show_record); changing a record.";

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
            [RecordToolSupport.RecordIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The record's id (GUID)." },
        },
        ["required"] = new JsonArray(RecordToolSupport.RecordTypeArgument, RecordToolSupport.RecordIdArgument),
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
                Title = "Read a record card",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
                // MCP Apps visibility: listed to the widget (app), never to the model.
                Meta = PlanAndLookupToolSupport.AppOnlyMeta(),
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = fields returned).</summary>
    internal static Task<CallToolResult> GetAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        CallerRecordAccessProbe probe,
        IDataverseUserClient user,
        IOptions<DataverseOptions> dataverse,
        TimeProvider time,
        ILogger<GetRecordCardTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, probe, user, dataverse.Value.EnvironmentUrl, logger, cancellationToken),
            FieldCount);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        CallerRecordAccessProbe probe,
        IDataverseUserClient user,
        string? environmentUrl,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read.
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!RecordToolSupport.TryReadArguments(arguments, ToolName, RecordToolSupport.RecordIdArgument, http, out var set, out var recordId, out var argumentError))
        {
            return argumentError!;
        }

        if (RecordToolSupport.TryReadId(recordId) is null)
        {
            return DocumentToolSupport.InvalidArgument($"'{RecordToolSupport.RecordIdArgument}' must be the record's id (a GUID).", http);
        }

        // Read on the record as the caller, whatever the widget was opened with (it is the same decision a record route makes).
        var resolution = await RecordToolSupport.ResolveAsync(http!, probe, user, set, recordId, logger, cancellationToken);
        if (!resolution.Resolved)
        {
            return RecordToolSupport.ResolutionFailure(resolution, ToolName, http, logger);
        }

        var read = await RecordToolSupport.ReadCardAsync(user, set, resolution.RecordId, keys: null, logger, cancellationToken);
        if (read.Outcome != RecordToolSupport.CardReadOutcome.Read)
        {
            return RecordToolSupport.ReadFailure(read.Outcome, http);
        }

        var body = new CardBody(
            set.RecordType,
            resolution.RecordId.ToString("D"),
            read.RowVersion,
            RecordToolSupport.OpenLink(environmentUrl, set, resolution.RecordId),
            read.Fields);
        var result = DecisionToolCall.Success($"Read the {set.RecordType} card as the signed-in user.", body);

        // NFR-02: every value is clipped to a byte budget, so the result is bounded; this is the check that says so.
        return RecordToolSupport.WireBytes(result) < RecordToolSupport.ResultLimitBytes
            ? result
            : DocumentToolSupport.Failure(RecordToolSupport.Unavailable, http);
    }

    private static int FieldCount(CallToolResult result) =>
        result.IsError != true
        && result.StructuredContent is { ValueKind: JsonValueKind.Object } body
        && body.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array
            ? fields.GetArrayLength()
            : 0;

    /// <summary><c>structuredContent</c> of <c>spaarke_get_record_card</c>.</summary>
    internal sealed record CardBody(
        string RecordType, string RecordId, string? RowVersion, string? ConsoleLink, IReadOnlyList<RecordToolSupport.CardField> Fields);
}
