using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 024 (spec FR-01, FR-03 a, FR-15, NFR-02, NFR-05, NFR-06; ADR-009, ADR-015, ADR-028 A10, ADR-044).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin,
// read-only, app-only MCP adapter inside the BFF over the draft store (task 011) on the /mcp/legal-operations host: no package, no DI
// registration (found by [McpArea]), no background work, no AI-internal type, no write.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: RecordDraftStore.GetAsync (the caller-keyed read), GetRecordCardTool's app-only shape.
//   Extension: the store is reused unchanged; this tool adds only the argument check and the widget's view of the draft.
//   Cost of doing nothing: the create widget (task 029) cannot read the hints, the staged files or the pre-fill stage and result, so the
//     form cannot be seeded or show progress (FR-03 a, FR-04).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_get_record_draft</c>: one create draft of the signed-in caller, for the record create widget: its record type, the hints, the
/// staged files' names and sizes, and the pre-fill stage and result. App-only (<c>_meta.ui.visibility = ["app"]</c>): file names and values
/// never reach the model. Read-only.
/// </summary>
/// <remarks>
/// <para><b>As the caller (ADR-009, ADR-028 A10).</b> The draft is read under the caller's <c>tid</c> + <c>oid</c> + draft id
/// (<see cref="RecordDraftStore.GetAsync"/>): another caller's draft, another tenant's, an expired one and an unknown id are one
/// <see cref="RecordDraftStore.NotFoundReasonCode"/>. No caller is <c>UserContextRequired</c>. No authorization decision is in the draft:
/// the commit decides again.</para>
/// <para><b>Result.</b> <c>{ draftId, recordType, hints, files[{ fileId, name, contentType, sizeBytes }], preFill{ stage, reasonCode?, fields? }?, expiresAt }</c>;
/// stages are <c>queued, reading, extracting, done, nothing_found, not_configured, failed</c>. Each value is cut to a byte budget, so the result
/// stays under 64 KiB (NFR-02). Logs carry the tool, outcome, latency, the file count and the correlation id; never a value (NFR-05).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class GetRecordDraftTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_get_record_draft";

    internal const string DraftIdArgument = "draftId";

    /// <summary>The longest pre-fill description returned, as JSON bytes (a description can be long; the widget's form holds it).</summary>
    internal const int PrefillDescriptionBytes = 8_000;

    /// <summary>The longest other pre-fill value returned, as JSON bytes (names and display names).</summary>
    internal const int PrefillValueBytes = RecordToolSupport.ValueBytes;

    /// <summary>The longest pre-fill field name returned, as JSON bytes.</summary>
    private const int PrefillKeyBytes = 100;

    /// <summary>An unknown, expired, another caller's or another tenant's draft: one answer.</summary>
    internal static McpToolError NotFound { get; } = new(
        RecordDraftStore.NotFoundReasonCode,
        "No draft with that id was found for the signed-in user. Drafts last 4 hours; start the create again.",
        StatusCodes.Status404NotFound);

    /// <summary>The draft store could not be read (the cache faulted).</summary>
    internal static McpToolError Unavailable { get; } = new(
        RecordDraftStore.UnavailableReasonCode, "The draft could not be read just now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>
    /// A view that came out over the result limit (NFR-02). Unreachable while the intake bounds hold (<c>CreateRecordTool.HintsMaxJsonBytes</c>,
    /// the file and pre-fill clips); kept as the last check, and answered as a fault, not a retry: reading it again gives the same answer.
    /// </summary>
    internal static McpToolError TooLargeToShow { get; } = new(
        RecordDraftStore.UnavailableReasonCode,
        "This draft is too large to show in the create window. Start the create again with fewer or shorter hints.",
        StatusCodes.Status500InternalServerError);

    /// <summary>The description (at most 1,024 characters, "use for / not for"). The host does not list this tool to the model.</summary>
    internal const string Description =
        "Use for: the Spaarke record create widget only. It reads one matter or project create draft of the signed-in user by its "
        + "draftId and returns the user's hints, the staged files' names and sizes, and the pre-fill stage and result. Not for: the "
        + "model; starting a create (use spaarke_create_record); creating the record.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [DraftIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The draft's id (GUID), as spaarke_create_record returned it." },
        },
        ["required"] = new JsonArray(DraftIdArgument),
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
                Title = "Read a record draft",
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

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = staged files).</summary>
    internal static Task<CallToolResult> GetAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        RecordDraftStore drafts,
        TimeProvider time,
        ILogger<GetRecordDraftTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, drafts, cancellationToken),
            FileCount);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments, HttpContext? http, RecordDraftStore drafts, CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read. The draft is keyed by the caller's tid and oid.
        if (!PlanAndLookupToolSupport.HasCaller(http) || CreateRecordTool.OwnerOf(http!) is not { } owner)
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!DocumentToolSupport.TryReadStringArguments(arguments, ToolName, [DraftIdArgument], http, out var values, out var argumentError))
        {
            return argumentError!;
        }

        // ADR-044: the wire id is a GUID; the store keys it as 32 hex digits. Anything that is not a GUID cannot name a draft.
        if (!Guid.TryParse(values[0].Trim(), out var id) || id == Guid.Empty)
        {
            return DocumentToolSupport.Failure(NotFound, http);
        }

        var read = await drafts.GetAsync(owner, id.ToString("N"), cancellationToken);
        if (read.Outcome == RecordDraftOutcome.Unavailable)
        {
            return DocumentToolSupport.Failure(Unavailable, http);
        }

        // Only a create draft is this tool's: an update draft's proposal is the update tools' (tasks 042, 043).
        if (read.Value is not { Kind: RecordDraftKind.Create } draft)
        {
            return DocumentToolSupport.Failure(NotFound, http);
        }

        var result = DecisionToolCall.Success($"Read the {draft.RecordType} draft as the signed-in user.", BodyOf(draft));

        // NFR-02: hints, names and values are bounded above; this is the check that says so.
        return RecordToolSupport.WireBytes(result) < RecordToolSupport.ResultLimitBytes
            ? result
            : DocumentToolSupport.Failure(TooLargeToShow, http);
    }

    /// <summary>The widget's view of a draft. Pure.</summary>
    internal static DraftBody BodyOf(RecordDraft draft) =>
        new(
            CreateRecordTool.WireIdOf(draft.DraftId),
            draft.RecordType,
            draft.Hints,
            [.. draft.Files.Select(f => new DraftFile(CreateRecordTool.WireIdOf(f.FileId), f.Name, f.ContentType, f.SizeBytes))],
            draft.PreFill is { } preFill
                ? new DraftPreFill(
                    StageText(preFill.Stage),
                    preFill.ReasonCode,
                    preFill.Fields?
                        .Where(f => f.Value is not null)
                        .ToDictionary(f => WorklistItemSummary.Clip(f.Key, PrefillKeyBytes) ?? string.Empty, f => WorklistItemSummary.Clip(
                            f.Value,
                            f.Key.Contains("description", StringComparison.OrdinalIgnoreCase) ? PrefillDescriptionBytes : PrefillValueBytes)))
                : null,
            draft.ExpiresAtUtc);

    /// <summary>The wire spelling of a pre-fill stage (FR-03).</summary>
    internal static string StageText(RecordPreFillStage stage) => stage switch
    {
        RecordPreFillStage.Queued => "queued",
        RecordPreFillStage.Reading => "reading",
        RecordPreFillStage.Extracting => "extracting",
        RecordPreFillStage.Done => "done",
        RecordPreFillStage.NothingFound => "nothing_found",
        RecordPreFillStage.NotConfigured => "not_configured",
        _ => "failed",
    };

    private static int FileCount(CallToolResult result) =>
        result.IsError != true
        && result.StructuredContent is { ValueKind: JsonValueKind.Object } body
        && body.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array
            ? files.GetArrayLength()
            : 0;

    /// <summary><c>structuredContent</c> of <c>spaarke_get_record_draft</c>.</summary>
    internal sealed record DraftBody(
        string DraftId,
        string RecordType,
        IReadOnlyDictionary<string, string> Hints,
        IReadOnlyList<DraftFile> Files,
        DraftPreFill? PreFill,
        DateTimeOffset ExpiresAt);

    /// <summary>One staged file: its id in the draft, its name, content type and decoded size.</summary>
    internal sealed record DraftFile(string FileId, string Name, string ContentType, long SizeBytes);

    /// <summary>The pre-fill's stage, its reason when not done, and the extracted values by field name once there are any.</summary>
    internal sealed record DraftPreFill(string Stage, string? ReasonCode, IReadOnlyDictionary<string, string?>? Fields);
}
