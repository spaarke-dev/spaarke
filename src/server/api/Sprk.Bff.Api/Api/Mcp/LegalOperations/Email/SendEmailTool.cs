using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2 task 040 (spec FR-12, NFR-05, NFR-06; ADR-015, ADR-028, ADR-045).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin MCP
// adapter inside the BFF over CommunicationService.SendAsync (the communication core, ADR-045) and THE send authorization of
// POST /api/communications/send (CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync), on the /mcp/legal-operations host:
// no package, no DI registration (found by [McpArea]), no background work, no AI-internal type.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: POST /api/communications/send (its filters' checks, now one shared method) and CommunicationService.SendAsync; McpIdempotency
//     (the retry key every MCP write uses, atomic since #3231, fail-closed for this tool, D-040-1); ListDocumentsTool's matter-document read
//     (the same-matter check's source).
//   Extension: all are reused unchanged; this tool adds only the closed argument check, the same-matter check over that read (task 011 D4:
//     the picker is not the control that keeps an attachment inside the matter) and the retry entry's shape.
//   Cost of doing nothing: the Copilot email widget cannot send (FR-12), and a retry after a timeout would send the email twice.
// =====================================================================================================================

/// <summary>
/// <c>spaarke_send_email</c> (FR-12, NFR-06): sends one email regarding one matter, as the signed-in caller, from the email compose
/// widget's Send. App-only: the model never sees it (<c>_meta.ui.visibility</c> exactly <c>["app"]</c>); the model drafts with
/// <see cref="ComposeEmailTool"/> and only the user sends. Contract: <c>notes/040-decisions.md</c> "Tool contract" and task 011 D4.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> 1. A signed-in caller (else <c>UserContextRequired</c>; no app-only fallback). 2. The closed argument set: a missing
/// or invalid regarding matter, or any other wrong argument, is a 400 before anything is read. 3. The same-matter check: every attachment
/// id must be a document of the regarding matter as the caller sees it (<see cref="ListDocumentsTool.ReadMatterDocumentsAsCallerAsync"/>,
/// the source of <c>spaarke_list_documents</c>); a foreign, unknown, hidden or unreadable-matter id is ONE neutral refusal
/// (<see cref="AttachmentNotInMatterReasonCode"/>) that never says which. More than
/// <see cref="CommunicationRecordAuthorizationFilter.MaxAttachmentCount"/> attachments skip this step so the shared method answers REST's
/// <c>ATTACHMENT_LIMIT_EXCEEDED</c> 400. 4. <see cref="CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync"/> with the
/// exact request that will be sent: its refusal is returned with REST's reasonCode and status; the tool copies no check (ADR-045,
/// spec MUST NOT). 5. The retry key (<see cref="McpIdempotency"/>, fail CLOSED: a cache fault sends nothing, 503), then
/// <see cref="CommunicationService.SendAsync"/> with the matter association, <c>ArchiveToSpe</c> on, the shared mailbox, the attachment
/// ids and the request's correlation id: the shape the Console send uses (040 Step 1).</para>
/// <para><b>Retry key (D-040-2).</b> Bound to a fingerprint of the payload (recipients sorted, subject, a hash of the body, format,
/// matter, attachments sorted). Stored: a send (its communication id) and an OUTCOME-UNKNOWN attempt (any failure that is not a definite
/// 4xx refusal: a 5xx, a Graph or transport fault, a timeout). A definite 4xx refusal stores nothing, so the user can correct and send
/// again with the same key. A replay of a send returns the first result; a replay of an outcome-unknown attempt returns the same isError
/// ("may have been sent"), never a second send. The same key with a different payload is <c>mcp.idempotency_key_reused</c> (409).</para>
/// <para><b>Logs (NFR-05).</b> Tool name, latency, recipient count, attachment count, outcome or reasonCode and correlation id; never
/// an address, the subject, the body, the key or the token.</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class SendEmailTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_send_email";

    internal const string ToArgument = "to";
    internal const string CcArgument = "cc";
    internal const string SubjectArgument = "subject";
    internal const string BodyArgument = "body";
    internal const string BodyFormatArgument = "bodyFormat";
    internal const string RegardingEntityTypeArgument = "regardingEntityType";
    internal const string RegardingIdArgument = "regardingId";
    internal const string AttachmentDocumentIdsArgument = "attachmentDocumentIds";
    internal const string IdempotencyKeyArgument = McpToolAuthorization.IdempotencyKeyArgument;

    /// <summary>The one regarding record type v1 sends for (owner 2026-11-25: regarding a matter, required).</summary>
    internal const string MatterEntityType = ListDocumentsTool.MatterEntityType;

    /// <summary>The longest retry key accepted, in characters.</summary>
    internal const int IdempotencyKeyMaxLength = 200;

    internal const string RetryResource = "mcp-send-email";

    internal const string LockResource = "mcp-send-email-lock";

    /// <summary>
    /// The <c>reasonCode</c> of a send with an attachment that is not a document of the regarding matter as the caller sees it (another
    /// matter's, unknown, hidden, or the matter itself unreadable): this host's own, one code for all, never naming which id.
    /// </summary>
    internal const string AttachmentNotInMatterReasonCode = "mcp.email_attachment_not_in_matter";

    /// <summary>The <c>reasonCode</c> of a send whose outcome is unknown (a 5xx or a fault after the request was handed to the service).</summary>
    internal const string OutcomeUnknownReasonCode = "mcp.email_outcome_unknown";

    /// <summary>The fixed text of an outcome-unknown result (and of its replay).</summary>
    internal const string OutcomeUnknownMessage = "The email may have been sent. Check Sent Items before sending again.";

    /// <summary>The fixed text of a send (ADR-015: never the body, the subject or an address).</summary>
    internal const string SentText = "Email sent.";

    /// <summary>The fixed text of a replayed send.</summary>
    internal const string ReplayedText = "Email already sent with this key; returning the first result.";

    private static readonly McpIdempotencyScope Scope = new(ToolName, RetryResource, LockResource);

    private static readonly string[] Arguments =
    [
        ToArgument, CcArgument, SubjectArgument, BodyArgument, BodyFormatArgument, RegardingEntityTypeArgument, RegardingIdArgument,
        AttachmentDocumentIdsArgument, IdempotencyKeyArgument,
    ];

    internal static McpToolError AttachmentNotInMatter { get; } = new(
        AttachmentNotInMatterReasonCode,
        "One or more attachments are not documents of the regarding matter that can be attached. Choose attachments from this matter's documents and send again.",
        StatusCodes.Status400BadRequest);

    /// <summary>
    /// The description (at most 1,024 characters). The model never reads it (the tool is app-only); it says so, for a host that lists it.
    /// </summary>
    internal const string Description =
        "Use for: sending the email the user wrote in the Spaarke email compose widget, when the user presses Send there (sent by the "
        + "widget only; never call it yourself). It sends one email from the firm's shared mailbox regarding one matter, with the matter's "
        + "documents as attachments, and files it to the matter. Needs an idempotencyKey made once per compose and sent again unchanged on a "
        + "retry, so a retry never sends twice. Not for: drafting an email (use spaarke_compose_email, which opens the widget for the user "
        + "to review and send); sending without the user's Send; Bcc, internal-only or send-as-user email.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [ToArgument] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "string" },
                ["description"] = "The recipients' email addresses.",
            },
            [CcArgument] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "string" },
                ["description"] = "Optional: the Cc recipients' email addresses.",
            },
            [SubjectArgument] = new JsonObject { ["type"] = "string", ["description"] = "The subject line." },
            [BodyArgument] = new JsonObject { ["type"] = "string", ["description"] = "The body, in bodyFormat." },
            [BodyFormatArgument] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(JsonValue.Create("HTML"), JsonValue.Create("PlainText")),
                ["description"] = "Optional: 'HTML' (the default) or 'PlainText'.",
            },
            [RegardingEntityTypeArgument] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(JsonValue.Create(MatterEntityType)),
                ["description"] = "The kind of record the email is regarding. Only 'sprk_matter' (a matter).",
            },
            [RegardingIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The id (GUID) of the matter." },
            [AttachmentDocumentIdsArgument] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "string" },
                ["description"] = "Optional: ids (GUIDs) of the matter's documents to attach.",
            },
            [IdempotencyKeyArgument] = new JsonObject
            {
                ["type"] = "string",
                ["maxLength"] = IdempotencyKeyMaxLength,
                ["description"] = "A value made once per compose (for example a GUID) and sent again unchanged on a retry.",
            },
        },
        ["required"] = new JsonArray(
            ToArgument, SubjectArgument, BodyArgument, RegardingEntityTypeArgument, RegardingIdArgument, IdempotencyKeyArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            SendAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Send email",
                Description = Description,
                ReadOnly = false,
                // An email cannot be unsent.
                Destructive = true,
                // The retry key: the same key and payload never send twice.
                Idempotent = true,
                OpenWorld = true,
                // MCP Apps visibility: listed to the widget (app), never to the model (NFR-06).
                Meta = new JsonObject { ["ui"] = new JsonObject { ["visibility"] = new JsonArray(JsonValue.Create("app")) } },
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = 1 when sent).</summary>
    internal static Task<CallToolResult> SendAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        ITenantCache cache,
        CommunicationService communications,
        IDocumentDataverseService documents,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger<SendEmailTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, cache, communications.SendAsync, documents, probe, logger, cancellationToken),
            result => result.IsError == true ? 0 : 1);

    /// <summary>
    /// One call (see the class remarks for the order). <paramref name="send"/> is <see cref="CommunicationService.SendAsync"/>; it is
    /// the only way out (ADR-045).
    /// </summary>
    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        ITenantCache cache,
        Func<SendCommunicationRequest, HttpContext?, CancellationToken, Task<SendCommunicationResponse>> send,
        IDocumentDataverseService documents,
        CallerRecordAccessProbe probe,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // ADR-028 A10: no caller, no send. Checked before anything else; the shared method checks it again.
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!TryReadArguments(arguments, http, out var input, out var argumentError))
        {
            return argumentError!;
        }

        CallToolResult? result = null;
        try
        {
            result = await SendCheckedAsync(input, http!, cache, send, documents, probe, logger, cancellationToken);
            return result;
        }
        finally
        {
            // Counts only (NFR-05): never an address, the subject, the body or the key.
            logger.LogInformation(
                "MCP tool {ToolName}: {RecipientCount} recipient(s), {AttachmentCount} attachment(s), outcome {Outcome}, correlation {CorrelationId}.",
                ToolName, input.To.Length + input.Cc.Length, input.AttachmentIds.Length,
                result is null ? DecisionToolCall.Exception : DecisionToolCall.OutcomeOf(result), http!.TraceIdentifier);
        }
    }

    private static async Task<CallToolResult> SendCheckedAsync(
        SendInput input,
        HttpContext http,
        ITenantCache cache,
        Func<SendCommunicationRequest, HttpContext?, CancellationToken, Task<SendCommunicationResponse>> send,
        IDocumentDataverseService documents,
        CallerRecordAccessProbe probe,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // 3. The same-matter check (task 011 D4), over spaarke_list_documents' source. Above the attachment limit the shared method
        //    answers first (REST's ATTACHMENT_LIMIT_EXCEEDED, before any query).
        if (input.AttachmentIds.Length is > 0 and <= CommunicationRecordAuthorizationFilter.MaxAttachmentCount)
        {
            var read = await ListDocumentsTool.ReadMatterDocumentsAsCallerAsync(
                http, documents, probe, input.MatterId, "mcp-email-send", logger, cancellationToken);
            if (read.Outcome == MatterDocumentsOutcome.Fault)
            {
                return DocumentToolSupport.Fault(read.Fault!, ToolName, "the matter document read", http, logger);
            }

            var inMatter = read.Shown
                .Select(d => Guid.TryParse(d.Id, out var id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty)
                .ToHashSet();
            if (read.Outcome != MatterDocumentsOutcome.Listed || input.AttachmentIds.Any(id => !inMatter.Contains(id)))
            {
                return DocumentToolSupport.Failure(AttachmentNotInMatter, http);
            }
        }

        // 4. THE send authorization of POST /api/communications/send, with the exact request that will be sent.
        var request = RequestOf(input, http);
        var access = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(http, request, cancellationToken);
        if (!access.IsAllowed)
        {
            return DocumentToolSupport.Failure(ErrorOf(access), http);
        }

        // 5. The retry key, fail closed (D-040-1), then the one send.
        var fingerprint = FingerprintOf(input);
        return await McpIdempotency.RunOnceAsync<RetryEntry>(
            Scope, cache, http, input.IdempotencyKey, fingerprint,
            replay: earlier => earlier.OutcomeUnknown
                ? DocumentToolSupport.Failure(OutcomeUnknown(earlier.Status), http)
                : SentResult(earlier.CommunicationId, replayed: true),
            run: async () =>
            {
                // The caller went away before anything was handed to the service: nothing started, nothing is kept.
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var sent = await send(request, http, cancellationToken);
                    return (SentResult(sent.CommunicationId, replayed: false), new RetryEntry(fingerprint, sent.CommunicationId, false, 0));
                }
                catch (SdapProblemException refused) when (refused.StatusCode is >= 400 and <= 499)
                {
                    // A definite refusal (the service refuses before it sends): nothing kept, so the same key may be used again.
                    return (DocumentToolSupport.Failure(RefusalOf(refused), http), null);
                }
                catch (Exception ex)
                {
                    // Anything else may have sent: kept as outcome-unknown, so a retry never sends a second email.
                    var status = ex is SdapProblemException { StatusCode: >= 500 and <= 599 } problem
                        ? problem.StatusCode
                        : StatusCodes.Status500InternalServerError;
                    logger.LogWarning(
                        "MCP tool {ToolName}: the send failed with an unknown outcome ({ExceptionType}, {Status}). CorrelationId={CorrelationId}",
                        ToolName, ex.GetType().Name, status, http.TraceIdentifier);
                    return (DocumentToolSupport.Failure(OutcomeUnknown(status), http), new RetryEntry(fingerprint, null, true, status));
                }
            },
            logger, cancellationToken, failClosed: true);
    }

    /// <summary>The request the shared method checks and the service sends: the Console send's shape (040 Step 1).</summary>
    internal static SendCommunicationRequest RequestOf(SendInput input, HttpContext http) =>
        new()
        {
            To = input.To,
            Cc = input.Cc.Length == 0 ? null : input.Cc,
            Subject = input.Subject,
            Body = input.Body,
            BodyFormat = input.BodyFormat,
            CommunicationType = CommunicationType.Email,
            // The matter's display name is not read here (the document source carries none, D-023-names); the service fills its own.
            Associations = [new CommunicationAssociation { EntityType = MatterEntityType, EntityId = input.MatterId }],
            SendMode = SendMode.SharedMailbox,
            ArchiveToSpe = true,
            AttachmentDocumentIds = input.AttachmentIds.Length == 0 ? null : input.AttachmentIds.Select(id => id.ToString("D")).ToArray(),
            CorrelationId = http.TraceIdentifier,
        };

    /// <summary>
    /// A refusal of the shared send authorization: its <see cref="CommunicationSendAccess.ReasonCode"/> and
    /// <see cref="CommunicationSendAccess.Status"/> (REST's for the same input; kept to 400-599) and its detail as the message.
    /// </summary>
    internal static McpToolError ErrorOf(CommunicationSendAccess access) =>
        new(
            access.ReasonCode ?? CommunicationRecordAuthorizationFilter.SendDenyReasonCode,
            string.IsNullOrWhiteSpace(access.Detail) ? "The email was not sent: access denied." : access.Detail,
            ClampStatus(access.Status));

    /// <summary>A definite 4xx refusal of the service: its code, detail and status (the same the REST route answers).</summary>
    private static McpToolError RefusalOf(SdapProblemException refused) =>
        new(refused.Code, string.IsNullOrWhiteSpace(refused.Detail) ? refused.Title : refused.Detail, ClampStatus(refused.StatusCode));

    private static McpToolError OutcomeUnknown(int status) => new(OutcomeUnknownReasonCode, OutcomeUnknownMessage, ClampStatus(status));

    /// <summary>The status of an error result: always an integer 400-599 (the client host does not clamp it).</summary>
    internal static int ClampStatus(int status) => status is >= 400 and <= 599 ? status : StatusCodes.Status500InternalServerError;

    private static CallToolResult SentResult(Guid? communicationId, bool replayed) =>
        DecisionToolCall.Success(replayed ? ReplayedText : SentText, new SentBody(communicationId?.ToString("D")));

    /// <summary><c>structuredContent</c> of a send: the communication id (absent when the service could not record one).</summary>
    internal sealed record SentBody(string? CommunicationId);

    /// <summary>
    /// What the retry key keeps (no key, no address, no text): the payload's fingerprint, the communication id of a send, and whether the
    /// attempt's outcome is unknown (with the status it answered).
    /// </summary>
    internal sealed record RetryEntry(string Fingerprint, Guid? CommunicationId, bool OutcomeUnknown, int Status) : IMcpRetryEntry;

    internal sealed record SendInput(
        string[] To,
        string[] Cc,
        string Subject,
        string Body,
        BodyFormat BodyFormat,
        Guid MatterId,
        Guid[] AttachmentIds,
        string IdempotencyKey);

    /// <summary>The inputs a retry must repeat: recipients sorted, subject, a hash of the body, format, matter and attachments sorted.</summary>
    internal static string FingerprintOf(SendInput input) =>
        McpIdempotency.FingerprintOf(
            JsonSerializer.Serialize(Sorted(input.To)),
            JsonSerializer.Serialize(Sorted(input.Cc)),
            input.Subject,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.Body))),
            input.BodyFormat.ToString(),
            input.MatterId.ToString("D"),
            JsonSerializer.Serialize(input.AttachmentIds.Select(id => id.ToString("D")).Order(StringComparer.Ordinal).ToArray()));

    private static string[] Sorted(string[] addresses) =>
        addresses.Select(a => a.ToLowerInvariant()).Order(StringComparer.Ordinal).ToArray();

    // ---- arguments ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The closed argument set (the tool contract): <c>to</c> an array of strings; <c>cc</c> an optional array of strings; <c>subject</c>
    /// and <c>body</c> strings (their content is the service's to judge, as over REST); <c>bodyFormat</c> optional <c>HTML</c> or
    /// <c>PlainText</c>; <c>regardingEntityType</c> <c>sprk_matter</c> and <c>regardingId</c> a GUID (required: a send without a matter is
    /// refused here, before anything is read); <c>attachmentDocumentIds</c> an optional array of GUIDs; <c>idempotencyKey</c> required.
    /// Any other argument is refused with the fix, never ignored.
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, HttpContext? http, out SendInput input, out CallToolResult? error)
    {
        input = null!;
        error = null;
        var fix = $"{ToolName} takes {ToArgument} (a list of addresses), {SubjectArgument}, {BodyArgument}, {RegardingEntityTypeArgument} "
                  + $"('{MatterEntityType}'), {RegardingIdArgument} and {IdempotencyKeyArgument}, and optionally {CcArgument}, "
                  + $"{BodyFormatArgument} ('HTML' or 'PlainText') and {AttachmentDocumentIdsArgument}. Send the call again with just those.";
        if (arguments is null || arguments.Keys.Any(k => !Arguments.Contains(k, StringComparer.Ordinal)))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        // The regarding matter first: a send without one is refused before anything else is judged.
        if (!TryReadString(arguments, RegardingEntityTypeArgument, out var regardingType)
            || !string.Equals(regardingType, MatterEntityType, StringComparison.OrdinalIgnoreCase))
        {
            error = DocumentToolSupport.InvalidArgument(
                $"'{RegardingEntityTypeArgument}' must be '{MatterEntityType}': an email is sent regarding a matter. Send the call again with that value.", http);
            return false;
        }

        if (!TryReadString(arguments, RegardingIdArgument, out var regardingText)
            || !Guid.TryParse(regardingText, out var matterId) || matterId == Guid.Empty)
        {
            error = DocumentToolSupport.Failure(new McpToolError(
                DocumentToolSupport.InvalidIdReasonCode, $"'{RegardingIdArgument}' must be the matter's id (a GUID).", StatusCodes.Status400BadRequest), http);
            return false;
        }

        if (!TryReadStrings(arguments, ToArgument, required: true, out var to)
            || !TryReadStrings(arguments, CcArgument, required: false, out var cc)
            || !TryReadRawString(arguments, SubjectArgument, out var subject)
            || !TryReadRawString(arguments, BodyArgument, out var body)
            || !TryReadString(arguments, IdempotencyKeyArgument, out var key)
            || !TryReadStrings(arguments, AttachmentDocumentIdsArgument, required: false, out var attachmentTexts))
        {
            error = DocumentToolSupport.InvalidArgument(fix, http);
            return false;
        }

        if (key.Length > IdempotencyKeyMaxLength)
        {
            error = DocumentToolSupport.InvalidArgument($"'{IdempotencyKeyArgument}' must be at most {IdempotencyKeyMaxLength} characters.", http);
            return false;
        }

        var bodyFormat = BodyFormat.HTML;
        if (arguments.TryGetValue(BodyFormatArgument, out var format) && format.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            var text = format.ValueKind == JsonValueKind.String ? format.GetString() : null;
            if (string.Equals(text, "HTML", StringComparison.OrdinalIgnoreCase))
            {
                bodyFormat = BodyFormat.HTML;
            }
            else if (string.Equals(text, "PlainText", StringComparison.OrdinalIgnoreCase))
            {
                bodyFormat = BodyFormat.PlainText;
            }
            else
            {
                error = DocumentToolSupport.InvalidArgument($"'{BodyFormatArgument}' must be 'HTML' or 'PlainText', or left out.", http);
                return false;
            }
        }

        var attachmentIds = new List<Guid>(attachmentTexts.Length);
        foreach (var text in attachmentTexts)
        {
            if (!Guid.TryParse(text, out var id) || id == Guid.Empty)
            {
                error = DocumentToolSupport.Failure(new McpToolError(
                    DocumentToolSupport.InvalidIdReasonCode, $"Each '{AttachmentDocumentIdsArgument}' entry must be a document id (a GUID).", StatusCodes.Status400BadRequest), http);
                return false;
            }

            attachmentIds.Add(id);
        }

        input = new SendInput(to, cc, subject, body, bodyFormat, matterId, attachmentIds.Distinct().ToArray(), key);
        return true;
    }

    /// <summary>A required non-blank string, trimmed.</summary>
    private static bool TryReadString(IDictionary<string, JsonElement> arguments, string name, out string value)
    {
        value = string.Empty;
        if (!arguments.TryGetValue(name, out var element) || element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
        {
            return false;
        }

        value = element.GetString()!.Trim();
        return true;
    }

    /// <summary>A required string, as sent (it may be empty: the service judges subject and body, as over REST).</summary>
    private static bool TryReadRawString(IDictionary<string, JsonElement> arguments, string name, out string value)
    {
        value = string.Empty;
        if (!arguments.TryGetValue(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString()!;
        return true;
    }

    /// <summary>An array of strings (each trimmed, blanks refused); absent or JSON null is empty when not required.</summary>
    private static bool TryReadStrings(IDictionary<string, JsonElement> arguments, string name, bool required, out string[] values)
    {
        values = [];
        if (!arguments.TryGetValue(name, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return !required;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var read = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            {
                return false;
            }

            read.Add(item.GetString()!.Trim());
        }

        values = read.ToArray();
        return true;
    }
}
