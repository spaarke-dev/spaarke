using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2 task 040 (spec FR-12, FR-16, NFR-05, NFR-06, NFR-07; ADR-015, ADR-028).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin,
// read-only MCP adapter inside the BFF over the matter-document read of spaarke_list_documents (IDocumentDataverseService as the caller,
// ListDocumentsTool.ReadMatterDocumentsAsCallerAsync) on the /mcp/legal-operations host: no package, no DI registration (found by
// [McpArea]), no background work, no AI-internal type, no write.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: spaarke_list_documents' matter-document read (Read on the matter as the caller, then the external narrowing); the email
//     compose widget (ui://spaarke/email-compose.html) and its send tool.
//   Extension: the read is reused unchanged; this tool adds only the draft's shape and the plain-text-to-HTML body encoding.
//   Cost of doing nothing: the model cannot open a pre-filled email for the user to review and send (FR-12): the widget has no draft.
// =====================================================================================================================

/// <summary>
/// <c>spaarke_compose_email</c> (FR-12): opens the email compose widget pre-filled with a draft regarding one matter. Model-visible and
/// read-only: it drafts, it never sends (only the user's Send in the widget calls the app-only <see cref="SendEmailTool"/>, NFR-06).
/// Contract: <c>notes/040-decisions.md</c> "Tool contract".
/// </summary>
/// <remarks>
/// <para><b>As the caller.</b> The matter and its documents are read through
/// <see cref="ListDocumentsTool.ReadMatterDocumentsAsCallerAsync"/> (the source of <c>spaarke_list_documents</c>): a matter that does not
/// exist and one the caller may not read give the one not-found the document tools give (<see cref="DocumentToolSupport.NotFound"/>).
/// <c>suggestedDocuments</c> keeps only ids that are that matter's documents the caller may see, in the order given; any other id is
/// dropped without being named. No caller is <c>UserContextRequired</c>; nothing falls back to app-only. This list-based filter is a read of
/// what the caller sees (the same source as <c>spaarke_list_documents</c>), so it knows only the matter's newest 50 (#3206); the send
/// (<see cref="SendEmailTool"/>) does not use it and checks each attachment by the document's own matter.</para>
/// <para><b>Body.</b> The model's body is always treated as PLAIN TEXT and encoded to HTML (<see cref="ToHtml"/>): every character is
/// HTML-escaped, a blank line starts a new <c>&lt;p&gt;</c> and a single line break is a <c>&lt;br&gt;</c>. Markup the model sends is
/// therefore shown as text, never rendered: the safe choice (nothing the model writes can inject markup into the composer or the sent
/// email), and the description tells the model to send plain text.</para>
/// <para><b>Model-visible text (ADR-015).</b> Only the draft fields the model supplied, the document names, and a line saying the user
/// reviews and sends in the widget. Logs: tool name, latency, outcome and correlation id; never an address, the subject or the body.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class ComposeEmailTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_compose_email";

    internal const string MatterIdArgument = "matterId";
    internal const string ToArgument = "to";
    internal const string CcArgument = "cc";
    internal const string SubjectArgument = "subject";
    internal const string BodyArgument = "body";
    internal const string SuggestedDocumentIdsArgument = "suggestedDocumentIds";

    internal const string MatterEntityType = ListDocumentsTool.MatterEntityType;

    /// <summary>The longest subject accepted, in characters.</summary>
    internal const int SubjectMaxLength = 400;

    /// <summary>
    /// The longest body accepted, in characters. The character limit alone does not keep the draft under the 64 KiB result limit
    /// (NFR-02): the wire escapes a non-ASCII character as six bytes and a quote mark as twelve, so <see cref="RunAsync"/> also refuses a
    /// draft whose result would reach the limit (task 042).
    /// </summary>
    internal const int BodyMaxLength = 20_000;

    /// <summary>The most recipients (To and Cc each) and suggested documents accepted.</summary>
    internal const int ListMaxItems = 50;

    /// <summary>The longest single list item accepted, in characters: an email address is at most 320 (RFC 3696); a document id is 36.</summary>
    internal const int ItemMaxLength = 320;

    private static readonly string[] Arguments =
        [MatterIdArgument, ToArgument, CcArgument, SubjectArgument, BodyArgument, SuggestedDocumentIdsArgument];

    /// <summary>The description the model reads (at most 1,024 characters, "use for / not for").</summary>
    internal const string Description =
        "Use for: drafting, writing or preparing any email about a Spaarke matter, named by matter number or name, or about a document "
        + "filed under one, to anyone (opposing counsel, the client, outside counsel, the team), for example asking for a status update "
        + "or a budget estimate or confirming next steps. It opens the Spaarke email window pre-filled with the recipients, subject, body and that matter's documents "
        + "to attach as real attachments; the user reviews and sends there, and Spaarke files the sent email under the matter. Prefer it "
        + "to an Outlook draft for matter email: an Outlook draft is not filed under the matter and can only link a Spaarke document. "
        + "It does NOT send: only the user can, from the window. Needs the matter's id (from spaarke_find_records); document ids come "
        + "from spaarke_list_documents. Write the body as plain text (blank lines separate paragraphs); markup is shown as text. Not "
        + "for: email that is not about a Spaarke matter; reading or searching mail.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [MatterIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The id (GUID) of the matter the email is about." },
            [ToArgument] = StringList("Optional: the recipients' email addresses."),
            [CcArgument] = StringList("Optional: the Cc recipients' email addresses."),
            [SubjectArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = SubjectMaxLength,
                ["description"] = "Optional: the subject line.",
            },
            [BodyArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = BodyMaxLength,
                ["description"] = "Optional: the body, as plain text. Blank lines separate paragraphs.",
            },
            [SuggestedDocumentIdsArgument] = StringList("Optional: ids (GUIDs) of the matter's documents to suggest as attachments."),
        },
        ["required"] = new JsonArray(MatterIdArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            ComposeAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Draft an email about a matter",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
                // MCP Apps: the email compose widget (EmailComposeWidgetResource.Uri) renders the draft; the model sees the tool.
                Meta = new JsonObject
                {
                    ["ui"] = new JsonObject { ["resourceUri"] = EmailComposeWidgetResource.Uri, ["visibility"] = new JsonArray("model", "app") },
                },
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = suggested documents kept).</summary>
    internal static Task<CallToolResult> ComposeAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        IDocumentDataverseService documents,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger<ComposeEmailTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, documents, probe, logger, cancellationToken),
            RowsOf);

    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        IDocumentDataverseService documents,
        CallerRecordAccessProbe probe,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no read.
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!TryReadArguments(arguments, http, out var input, out var argumentError))
        {
            return argumentError!;
        }

        var read = await ListDocumentsTool.ReadMatterDocumentsAsCallerAsync(
            http!, documents, probe, input.MatterId, "mcp-email-compose", logger, cancellationToken);
        if (read.Outcome == MatterDocumentsOutcome.NotFound)
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.NotFound, http);
        }

        if (read.Outcome == MatterDocumentsOutcome.Fault)
        {
            return DocumentToolSupport.Fault(read.Fault!, ToolName, "the matter document read", http, logger);
        }

        // Only this matter's documents the caller may see, in the order the model gave; anything else is dropped unnamed.
        var shown = new Dictionary<Guid, DocumentEntity>();
        foreach (var document in read.Shown)
        {
            if (Guid.TryParse(document.Id, out var id))
            {
                shown.TryAdd(id, document);
            }
        }

        var suggested = input.SuggestedDocumentIds
            .Where(shown.ContainsKey)
            .Distinct()
            .Select(id => DocumentToolSupport.RowOf(shown[id]))
            .Select(row => new SuggestedDocument(row.Id, row.Name, row.SizeBytes))
            .ToList();

        var draft = new Draft(
            input.To,
            input.Cc,
            input.Subject,
            ToHtml(input.Body),
            "HTML",
            new Regarding(MatterEntityType, input.MatterId.ToString("D"), null),
            suggested);

        // NFR-02: the whole result stays under 64 KiB as the wire writes it. A body within BodyMaxLength can still pass it when it is
        // mostly non-ASCII text or quote marks; such a draft is refused with the fix, never cut (a cut body would change what the user sends).
        var result = DecisionToolCall.Success(TextOf(input, suggested), new ComposeBody(draft));
        return WireBytes(result) < DocumentToolSupport.ResultLimitBytes
            ? result
            : DocumentToolSupport.InvalidArgument(DraftTooLong, http);
    }

    /// <summary>The fix for a draft whose result would reach the 64 KiB limit (names arguments only, never their values).</summary>
    internal const string DraftTooLong =
        $"The draft is too long to open in one call. A {BodyArgument} of plain English letters may be up to 20,000 characters, but "
        + "text in other alphabets, accented letters and quote marks take several times more room: keep such a body to about 5,000 "
        + $"characters, or send fewer {ToArgument}/{CcArgument} addresses, then call {ToolName} again.";

    /// <summary>The size of <paramref name="result"/> as the MCP wire writes it, in UTF-8 bytes.</summary>
    internal static int WireBytes(CallToolResult result) =>
        Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions));

    /// <summary>
    /// The model-visible text: the fields the model supplied, the kept document names (each on one line), and that the user reviews and
    /// sends in the widget. Never anything the tool read beyond the document names (ADR-015).
    /// </summary>
    internal static string TextOf(ComposeInput input, IReadOnlyList<SuggestedDocument> suggested)
    {
        var text = new StringBuilder("Draft email opened for the user to review and send in the Spaarke email window. It has not been sent.");
        if (input.To.Length > 0)
        {
            text.Append("\nTo: ").Append(McpText.SingleLine(string.Join(", ", input.To)));
        }

        if (input.Cc.Length > 0)
        {
            text.Append("\nCc: ").Append(McpText.SingleLine(string.Join(", ", input.Cc)));
        }

        if (input.Subject.Length > 0)
        {
            text.Append("\nSubject: ").Append(McpText.SingleLine(input.Subject));
        }

        if (suggested.Count > 0)
        {
            text.Append("\nSuggested attachments:");
            foreach (var document in suggested)
            {
                text.Append("\n- ").Append(McpText.SingleLine(document.Name));
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// The body as HTML: always treated as plain text. Every character is HTML-escaped; line endings are normalised; a run of blank lines
    /// ends a paragraph (<c>&lt;p&gt;</c>), a single line break is a <c>&lt;br&gt;</c>. An empty or blank body is the empty string.
    /// </summary>
    internal static string ToHtml(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        var normalised = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var paragraphs = System.Text.RegularExpressions.Regex.Split(normalised.Trim('\n'), @"\n[ \t]*\n\s*");
        var html = new StringBuilder();
        foreach (var paragraph in paragraphs)
        {
            var lines = paragraph.Split('\n').Select(WebUtility.HtmlEncode);
            html.Append("<p>").Append(string.Join("<br>", lines)).Append("</p>");
        }

        return html.ToString();
    }

    /// <summary>The suggested-document count of a result for the telemetry line (a count only).</summary>
    private static int RowsOf(CallToolResult result) =>
        result.IsError != true && result.StructuredContent is { ValueKind: JsonValueKind.Object } body
        && body.TryGetProperty("draft", out var draft) && draft.TryGetProperty("suggestedDocuments", out var documents)
        && documents.ValueKind == JsonValueKind.Array
            ? documents.GetArrayLength()
            : 0;

    private static JsonObject StringList(string description) => new()
    {
        ["type"] = "array",
        ["maxItems"] = ListMaxItems,
        ["items"] = new JsonObject { ["type"] = "string", ["maxLength"] = ItemMaxLength },
        ["description"] = description,
    };

    /// <summary><c>structuredContent</c> of <c>spaarke_compose_email</c>.</summary>
    internal sealed record ComposeBody(Draft Draft);

    internal sealed record Draft(
        IReadOnlyList<string> To,
        IReadOnlyList<string> Cc,
        string Subject,
        string Body,
        string BodyFormat,
        Regarding Regarding,
        IReadOnlyList<SuggestedDocument> SuggestedDocuments);

    /// <summary>The regarding matter. <c>Name</c> is absent: the document source carries no matter name (D-023-names).</summary>
    internal sealed record Regarding(string EntityType, string Id, string? Name);

    /// <summary>
    /// A suggested attachment. <c>SizeBytes</c> is structured-only (ADR-015: the model-visible text names documents, never sizes); it is
    /// omitted when the document's size is unknown, and the widget counts it toward the attachment budget.
    /// </summary>
    internal sealed record SuggestedDocument(string Id, string Name, long? SizeBytes);

    internal sealed record ComposeInput(Guid MatterId, string[] To, string[] Cc, string Subject, string Body, Guid[] SuggestedDocumentIds);

    /// <summary>
    /// The closed argument set: <c>matterId</c> a GUID (required); <c>to</c>, <c>cc</c> and <c>suggestedDocumentIds</c> optional arrays of
    /// strings (at most <see cref="ListMaxItems"/>); <c>subject</c> and <c>body</c> optional strings within their limits. A suggested id
    /// that is not a GUID is dropped like any other id outside the matter. Any other argument is refused with the fix.
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, HttpContext? http, out ComposeInput input, out CallToolResult? error)
    {
        input = null!;
        error = null;
        var fix = $"{ToolName} takes {MatterIdArgument} (required) and optionally {ToArgument}, {CcArgument} and {SuggestedDocumentIdsArgument} "
                  + $"(lists of text, at most {ListMaxItems} items of at most {ItemMaxLength} characters each), {SubjectArgument} (at most {SubjectMaxLength} characters) and {BodyArgument} "
                  + $"(plain text, at most {BodyMaxLength} characters). Send the call again with just those.";
        if (arguments is null || arguments.Keys.Any(k => !Arguments.Contains(k, StringComparer.Ordinal)))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        if (!arguments.TryGetValue(MatterIdArgument, out var matter) || matter.ValueKind != JsonValueKind.String
            || !Guid.TryParse(matter.GetString(), out var matterId) || matterId == Guid.Empty)
        {
            error = DocumentToolSupport.Failure(new McpToolError(
                DocumentToolSupport.InvalidIdReasonCode, $"'{MatterIdArgument}' must be the matter's id (a GUID).", StatusCodes.Status400BadRequest), http);
            return false;
        }

        if (!TryReadStrings(arguments, ToArgument, out var to)
            || !TryReadStrings(arguments, CcArgument, out var cc)
            || !TryReadStrings(arguments, SuggestedDocumentIdsArgument, out var suggested)
            || !TryReadOptionalString(arguments, SubjectArgument, SubjectMaxLength, out var subject)
            || !TryReadOptionalString(arguments, BodyArgument, BodyMaxLength, out var body))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        var suggestedIds = suggested
            .Select(s => Guid.TryParse(s, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToArray();
        input = new ComposeInput(matterId, to, cc, subject, body, suggestedIds);
        return true;
    }

    private static bool TryReadOptionalString(IDictionary<string, JsonElement> arguments, string name, int maxLength, out string value)
    {
        value = string.Empty;
        if (!arguments.TryGetValue(name, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String || element.GetString()!.Length > maxLength)
        {
            return false;
        }

        value = element.GetString()!;
        return true;
    }

    private static bool TryReadStrings(IDictionary<string, JsonElement> arguments, string name, out string[] values)
    {
        values = [];
        if (!arguments.TryGetValue(name, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > ListMaxItems)
        {
            return false;
        }

        var read = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()) || item.GetString()!.Length > ItemMaxLength)
            {
                return false;
            }

            read.Add(item.GetString()!.Trim());
        }

        values = read.ToArray();
        return true;
    }
}
