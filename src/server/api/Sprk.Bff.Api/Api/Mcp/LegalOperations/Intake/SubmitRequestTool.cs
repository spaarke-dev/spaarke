using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Intake;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;

// =====================================================================================================================
// spaarke-intake-pipeline-r1 task 044, submit half (spec FR-21 a; NFR-02).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). A thin, read-only MCP adapter inside the BFF over
// IntakeDocumentSubmit (the Copilot door's service), on the /mcp/legal-operations host: no package, no DI registration (found by [McpArea]),
// no background work, no AI-internal type, no write.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: IntakeDocumentSubmit (the door's switch, the person's read and the submit); spaarke_get_document returns a document's facts and
//     opens no card.
//   Extension: this IS the extension: the switch and the read are the service's; the tool adds the file name, a new card key and the card.
//   Cost of doing nothing: a Copilot user cannot open the card that submits a stored document (FR-21).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_submit_request</c> (FR-21): opens the card on which the signed-in person submits one stored document as an intake request.
/// Read-only and model-visible; it sends nothing. The card's Submit is <see cref="CommitRequestSubmitTool"/>.
/// </summary>
/// <remarks>
/// <para><b>As the caller.</b> No caller is <c>UserContextRequired</c> before anything is read. Then the arguments, the door's switch
/// (<see cref="IntakeDocumentSubmit.IsOn"/>) and the person's read (<see cref="IntakeDocumentSubmit.MayReadAsync"/>), in that order. The file
/// name is read only after that read is allowed. A document that is refused, hidden or unknown is one <see cref="NotFound"/>; a read that
/// could not be told is 503, never the not-found.</para>
/// <para><b>Result (ADR-015).</b> The document's id and file name, the request types and a new card key. Everything is asked again when the
/// person presses Submit. Logs: ids, outcome and exception type.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class SubmitRequestTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_submit_request";

    internal const string DocumentIdArgument = "documentId";
    internal const string RequestTypeArgument = "requestType";

    /// <summary>The one request type that can be asked for (<see cref="FrontDoorIntake.NdaRequestType"/>); none lets the run classify.</summary>
    internal const string NdaType = "nda";

    /// <summary>THE not-found of both submit tools: one code, message and status for a document that is refused, hidden or unknown.</summary>
    internal static McpToolError NotFound { get; } =
        new(IntakeSubmitEndpoints.DocumentNotFoundCode, "The document was not found.", StatusCodes.Status404NotFound);

    /// <summary>The Copilot door is off, for both submit tools.</summary>
    internal static McpToolError Disabled { get; } =
        new(IntakeSubmitEndpoints.DisabledCode, "Submitting a request from Copilot is not available.", StatusCodes.Status503ServiceUnavailable);

    private static readonly McpToolError Unavailable =
        new(IntakeSubmitEndpoints.UnavailableCode, "The document could not be read right now. Try again.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: opening a card on which the signed-in user can send one document that is already stored in Spaarke to the legal team as a new "
        + "intake request, for example an NDA for review. documentId is the document's id (GUID), from spaarke_list_documents or a search "
        + "result. requestType is nda for an NDA review; without it the user chooses on the card. The tool sends nothing: the user sends the "
        + "document by pressing Submit on the card. Not for: a file attached in the chat; an email; more than one document; the status of a "
        + "request (use spaarke_get_request_status); approving or rejecting a request. A document that does not exist and one the user may "
        + "not read return the same not-found answer.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [DocumentIdArgument] = DocumentIdSchema(),
            [RequestTypeArgument] = RequestTypeSchema(),
        },
        ["required"] = new JsonArray(DocumentIdArgument),
        ["additionalProperties"] = false,
    });

    internal static JsonObject DocumentIdSchema() => new()
    {
        ["type"] = "string",
        ["description"] = "The id (GUID) of the document in Spaarke.",
    };

    internal static JsonObject RequestTypeSchema() => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(NdaType),
        ["description"] = "nda = NDA review. Leave it out when the type is not known.",
    };

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            OpenAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Submit a document as a request",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
                Meta = new JsonObject
                {
                    ["ui"] = new JsonObject { ["resourceUri"] = SubmitRequestWidgetResource.Uri, ["visibility"] = new JsonArray("model", "app") },
                },
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (rows = 1 when the card opened).</summary>
    internal static Task<CallToolResult> OpenAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        IntakeDocumentSubmit submit,
        IGenericEntityService entities,
        TimeProvider time,
        ILogger<SubmitRequestTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, submit, entities, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        IntakeDocumentSubmit submit,
        IGenericEntityService entities,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read.
        if (!TryGetPerson(http, out var person, out var token))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!TryReadArguments(arguments, ToolName, cardKeyName: null, http!, out var input, out var argumentError))
        {
            return argumentError!;
        }

        try
        {
            if (!submit.IsOn)
            {
                return DocumentToolSupport.Failure(Disabled, http);
            }
        }
        catch (OptionsValidationException)
        {
            logger.LogError("MCP tool {ToolName}: the intake options are not valid", ToolName);
            return DocumentToolSupport.Failure(Unavailable, http);
        }

        switch (await submit.MayReadAsync(http!, person, token, input.DocumentId, cancellationToken))
        {
            case IntakeDocumentRead.Allowed:
                break;
            case IntakeDocumentRead.NotFound:
                return DocumentToolSupport.Failure(NotFound, http);
            default:
                return DocumentToolSupport.Failure(Unavailable, http);
        }

        string? fileName;
        try
        {
            // The name the request is made from, by the submit's own rule. Null (no name) still opens the card.
            var row = await entities.RetrieveAsync(
                IntakeRunStore.DocumentEntity, input.DocumentId, SubmitAsRequestAccept.DocumentColumns, cancellationToken);
            fileName = SubmitAsRequestAccept.UsableFileNameOf(row);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // ADR-015: the id and the exception type only. A caller who has gone away rethrows.
            logger.LogWarning(
                "MCP tool {ToolName}: the document's name could not be read ({ExceptionType}). DocumentId={DocumentId}",
                ToolName, ex.GetType().Name, input.DocumentId);
            return DocumentToolSupport.Failure(Unavailable, http);
        }

        return ResultOf(input.DocumentId, fileName, input.RequestType, Guid.NewGuid());
    }

    /// <summary>The success result: what the card shows and its new key; the text states facts only (#4894). Pure.</summary>
    internal static CallToolResult ResultOf(Guid documentId, string? fileName, string? requestType, Guid cardKey) =>
        DecisionToolCall.Success(
            "The submit card is open for " + (fileName is null ? "one document" : $"the document \"{McpText.SingleLine(fileName)}\"")
            + ". Nothing has been sent. The user sends the document by pressing Submit on the card.",
            new OpenBody(documentId.ToString("D"), fileName, [NdaType], requestType, cardKey.ToString("D")));

    // ---- shared with CommitRequestSubmitTool ---------------------------------------------------------------------------------------

    /// <summary>The signed-in person and their own token; false when any of them is missing (nothing falls back to app-only).</summary>
    internal static bool TryGetPerson(HttpContext? http, out IntakeSubmitCaller person, out string token)
    {
        var oid = http is null ? null : CallerResolution.ResolveObjectId(http.User);
        var tenant = http is null ? null : TenantResolution.ResolveTenantId(http.User);
        var bearer = http is null ? null : TokenHelper.ExtractBearerTokenOrNull(http);
        person = new IntakeSubmitCaller(oid ?? string.Empty, tenant ?? string.Empty);
        token = bearer ?? string.Empty;
        return PlanAndLookupToolSupport.HasCaller(http)
               && !string.IsNullOrWhiteSpace(oid) && !string.IsNullOrWhiteSpace(tenant) && !string.IsNullOrWhiteSpace(bearer);
    }

    /// <summary>
    /// The document, the optional type and, when <paramref name="cardKeyName"/> names one, the card key; or an error when the call carries any
    /// other argument or a value outside the schema. The error names arguments only, never a value.
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, string toolName, string? cardKeyName, HttpContext http, out SubmitInput input, out CallToolResult? error)
    {
        input = default;
        error = null;
        string[] allowed = cardKeyName is null ? [DocumentIdArgument, RequestTypeArgument] : [DocumentIdArgument, RequestTypeArgument, cardKeyName];
        if (arguments is null || arguments.Keys.Any(k => !allowed.Contains(k, StringComparer.Ordinal)))
        {
            error = DocumentToolSupport.InvalidArgument($"{toolName} takes only these arguments: {string.Join(", ", allowed)}.", http);
            return false;
        }

        if (!TryReadGuid(arguments, DocumentIdArgument, out var documentId))
        {
            error = DocumentToolSupport.InvalidArgument($"'{DocumentIdArgument}' must be the document's id (a GUID).", http);
            return false;
        }

        string? requestType = null;
        if (arguments.TryGetValue(RequestTypeArgument, out var type) && type.ValueKind != JsonValueKind.Null)
        {
            if (type.ValueKind != JsonValueKind.String || type.GetString() != NdaType)
            {
                error = DocumentToolSupport.InvalidArgument($"'{RequestTypeArgument}' must be '{NdaType}', or left out.", http);
                return false;
            }

            requestType = NdaType;
        }

        var cardKey = Guid.Empty;
        if (cardKeyName is not null && !TryReadGuid(arguments, cardKeyName, out cardKey))
        {
            error = DocumentToolSupport.InvalidArgument($"'{cardKeyName}' must be the card's key (a GUID).", http);
            return false;
        }

        input = new SubmitInput(documentId, requestType, cardKey);
        return true;
    }

    private static bool TryReadGuid(IDictionary<string, JsonElement> arguments, string name, out Guid value)
    {
        value = Guid.Empty;
        return arguments.TryGetValue(name, out var element) && element.ValueKind == JsonValueKind.String
               && Guid.TryParse(element.GetString(), out value) && value != Guid.Empty;
    }

    /// <summary>The checked arguments; <see cref="CardKey"/> is empty for the opening tool.</summary>
    internal readonly record struct SubmitInput(Guid DocumentId, string? RequestType, Guid CardKey);

    /// <summary><c>structuredContent</c> of <c>spaarke_submit_request</c>, read by the card.</summary>
    internal sealed record OpenBody(string DocumentId, string? FileName, IReadOnlyList<string> RequestTypes, string? RequestType, string CardKey);
}
