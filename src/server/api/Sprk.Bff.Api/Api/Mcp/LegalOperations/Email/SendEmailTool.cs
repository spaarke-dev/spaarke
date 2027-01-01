using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Channels;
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
//     (the retry key every MCP write uses, atomic since #3231, fail-closed for this tool, D-040-1); IDocumentDataverseService.GetDocumentAsync
//     (the same-matter check's source: the document's own DocumentEntity.MatterId, decision D7, #3206); DraftedEmailHtml.Reduce (the one
//     helper that limits a drafted email's formatting to text).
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
/// or invalid regarding matter, or any other wrong argument, is a 400 before anything is read. 2a. The body (<see cref="TryLimitBody"/>): an
/// HTML body is limited to text formatting (<see cref="DraftedEmailHtml.Reduce(string)"/>) and every step after it, the fingerprint
/// included, has the helper's output, never the body as it came in. 2b. A retry of a FINISHED attempt by this
/// caller (a signed-in user: never an app token or a principal with no oid) with this key and payload (a send, or an outcome-unknown attempt) replays its result here, before steps 3 and 4
/// (<see cref="McpIdempotency.TryReplayFinishedAsync{TEntry}"/>, #3534): a fault in the authorization, or access lost since the send,
/// must not hide that the email already went. No entry, a pending one, another payload or a read fault go on to step 3 unchanged. 3.
/// <see cref="CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync"/> with the exact request that will be sent: it refuses an
/// app token (<c>idtyp=app</c>) and more than <see cref="CommunicationRecordAuthorizationFilter.MaxAttachmentCount"/> attachments before
/// any query, then proves the caller can read every attachment (the download decision and the internal-plane narrowing) and AppendTo the
/// matter. Its refusal is returned with REST's reasonCode and status; the tool copies no check (ADR-045, spec MUST NOT). 4. The
/// same-matter check (decision D7, #3206), only after step 3 has allowed the caller, so it never tells them anything about a document
/// they cannot read: each attachment id is read (<see cref="IDocumentDataverseService.GetDocumentAsync"/>, at most 8 at a time) and its
/// own <see cref="DocumentEntity.MatterId"/> must be the regarding matter. A missing document, one with no matter and one of another
/// matter are ONE neutral refusal (<see cref="AttachmentNotInMatterReasonCode"/>) that never says which; a read that throws is the
/// uniform fault (<see cref="DocumentToolSupport.Unavailable"/>) and nothing is sent. The matter's document list is not the source: it
/// holds only the matter's newest 50 (#3206), so an older document of the matter would be wrongly refused. 5. The retry key
/// (<see cref="McpIdempotency"/>, fail CLOSED: a cache fault sends nothing, 503), then <see cref="CommunicationService.SendAsync"/> with
/// the matter association, <c>ArchiveToSpe</c> on, the shared mailbox, the attachment ids and the request's correlation id: the shape the
/// Console send uses (040 Step 1).</para>
/// <para><b>The body (step 2a).</b> A body something was left out of, one that is too long or cannot be read, and one with a link whose words
/// are not its address and that the person has not been shown yet are each refused with a 400 and their own reason code; nothing is sent and
/// nothing is kept under the key. What the person must look at (the reduced body, the links) is in <c>structuredContent.review</c>
/// (<see cref="ReviewNeeded"/>): the result of an app-only tool goes to the widget that called it, never to the model, and the text content
/// stays one fixed sentence. The widget puts the reduced body into its editor; only the person sends again.</para>
/// <para><b>Retry key (D-040-2).</b> Bound to a fingerprint of the payload (recipients sorted, subject, a hash of the body, format,
/// matter, attachments sorted). A PENDING entry is stored before the send (<see cref="RetryEntry.PendingOf"/>; McpIdempotency "Pending
/// entry"), and replaced by: a send (its communication id); an OUTCOME-UNKNOWN attempt (the email may have gone out: a failure whose
/// <c>sendOutcome</c> is <c>Unknown</c>, a 408 included, or a 5xx without it); or nothing, removed, for a definite 4xx refusal or a
/// failure that provably sent nothing (<c>sendOutcome</c> <c>NotSent</c>, or an exception from before the send), so the user can correct
/// and send again with the same key (<see cref="ClassifyFailure"/>). A replay of a send returns the first result; a replay of an
/// outcome-unknown attempt, or of a pending entry whose send is gone (the process died), returns the same isError ("may have been
/// sent"), never a second send. The same key with a different payload is <c>mcp.idempotency_key_reused</c> (409).</para>
/// <para><b>Time limit and lock (#3231).</b> The send runs under <see cref="SendTimeLimit"/> (the service has none of its own). A send it
/// stops during the Graph call is an outcome-unknown attempt (the email sender reports <c>Unknown</c>: Graph may already have accepted
/// it); one it stops before the send is not sent. The retry key's in-flight lock lasts <see cref="SendLockDuration"/>, longer than that
/// limit plus the steps after the send, so while the first send is still running a retry is refused in progress (409).</para>
/// <para><b>Logs (NFR-05).</b> Tool name, latency, recipient count, attachment count, outcome or reasonCode, how many of each kind were left
/// out of a body, and correlation id; never an address, a link, the subject, the body, the key or the token.</para>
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
    internal const string AcknowledgedLinksArgument = "acknowledgedLinks";
    private const string LinkTextProperty = "text";
    private const string LinkTargetProperty = "target";

    /// <summary>The one regarding record type v1 sends for (owner 2026-11-25: regarding a matter, required).</summary>
    internal const string MatterEntityType = ListDocumentsTool.MatterEntityType;

    /// <summary>The longest retry key accepted, in characters.</summary>
    internal const int IdempotencyKeyMaxLength = 200;

    internal const string RetryResource = "mcp-send-email";

    internal const string LockResource = "mcp-send-email-lock";

    /// <summary>
    /// How long one send may run. <see cref="CommunicationService.SendAsync"/> has no overall limit: its steps before the Graph send
    /// (up to 150 attachment reads) honour the token it is given, and the steps after it run on <see cref="CancellationToken.None"/>.
    /// The work handed to the service gets a token that is cancelled after this long (and when the caller goes away).
    /// </summary>
    internal static readonly TimeSpan SendTimeLimit = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long the in-flight lock of a send lives. It must outlast the send, or a retry with the same key passes the lock while the
    /// first send is still running and sends a second email: <see cref="SendTimeLimit"/>, plus the steps after a successful Graph send
    /// that the limit does not cover (inline Dataverse writes, each bounded by its own client timeout), plus margin.
    /// </summary>
    internal static readonly TimeSpan SendLockDuration = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The <c>reasonCode</c> of a send with an attachment that is not a document of the regarding matter (its own <c>MatterId</c> is another
    /// matter, none, or the document is missing): this host's own, one code for all, never naming which id.
    /// </summary>
    internal const string AttachmentNotInMatterReasonCode = "mcp.email_attachment_not_in_matter";

    /// <summary>The <c>reasonCode</c> of a send whose outcome is unknown: the email may have gone out (<see cref="ClassifyFailure"/>).</summary>
    internal const string OutcomeUnknownReasonCode = "mcp.email_outcome_unknown";

    /// <summary>The fixed text of an outcome-unknown result (and of its replay).</summary>
    internal const string OutcomeUnknownMessage = "The email may have been sent. Check Sent Items before sending again.";

    /// <summary>
    /// The <c>reasonCode</c> of a send that failed before the email left (not a refusal with its own code): this host's own. Nothing is
    /// kept under the key, so the same key may be sent again.
    /// </summary>
    internal const string NotSentReasonCode = "mcp.email_not_sent";

    /// <summary>The status of a send that was provably not sent (and had no refusal status of its own): try again.</summary>
    internal const int NotSentStatus = StatusCodes.Status503ServiceUnavailable;

    internal static McpToolError NotSent { get; } = new(
        NotSentReasonCode,
        $"The email was not sent. Try again with the same {IdempotencyKeyArgument}.",
        NotSentStatus);

    /// <summary>
    /// The longest body sent, in characters, in both formats: the length of the <c>sprk_communication.sprk_body</c> column. It is measured
    /// on the body as it is stored. The tracking footer needs no room: <see cref="CommunicationService"/> adds it to the sent copy only and
    /// stores the body without it.
    /// </summary>
    internal const int MaxBodyLength = DraftedEmailHtml.MaxHtmlLength;

    /// <summary>The <c>reasonCode</c> of a body something was left out of; the reduced body is in <c>review</c>.</summary>
    internal const string BodyReducedReasonCode = "mcp.email_body_reduced";

    /// <summary>The <c>reasonCode</c> of a body with links the person has not been shown; the links are in <c>review</c>.</summary>
    internal const string LinksNotAcknowledgedReasonCode = "mcp.email_links_not_acknowledged";

    /// <summary>
    /// The <c>reasonCode</c> of an HTML body past a limit of <see cref="DraftedEmailHtml"/>, or whose review does not fit in one result.
    /// </summary>
    internal const string BodyTooLargeReasonCode = "mcp.email_body_too_large";

    /// <summary>The <c>reasonCode</c> of an HTML body <see cref="DraftedEmailHtml"/> cannot read.</summary>
    internal const string BodyUnreadableReasonCode = "mcp.email_body_unreadable";

    /// <summary>The <c>reasonCode</c> of a plain-text body longer than <see cref="MaxBodyLength"/>.</summary>
    internal const string BodyTooLongReasonCode = "mcp.email_body_too_long";

    internal static McpToolError BodyReduced { get; } = new(
        BodyReducedReasonCode,
        "The email was not sent: a drafted email's formatting is limited to text, and some of it was left out. Check the email and send it again.",
        StatusCodes.Status400BadRequest);

    internal static McpToolError LinksNotAcknowledged { get; } = new(
        LinksNotAcknowledgedReasonCode,
        $"The email was not sent: it has links whose words are not their address. Show them to the person and send again with them in {AcknowledgedLinksArgument}.",
        StatusCodes.Status400BadRequest);

    internal static McpToolError BodyTooLarge { get; } = new(
        BodyTooLargeReasonCode, "The email was not sent: its body is too long or too complex. Shorten it and send again.", StatusCodes.Status400BadRequest);

    internal static McpToolError BodyUnreadable { get; } = new(
        BodyUnreadableReasonCode, "The email was not sent: its HTML body could not be read. Send it as plain text.", StatusCodes.Status400BadRequest);

    internal static McpToolError BodyTooLong { get; } = new(
        BodyTooLongReasonCode, "The email was not sent: its body is too long. Shorten it and send again.", StatusCodes.Status400BadRequest);

    /// <summary>The fixed text of a send (ADR-015: never the body, the subject or an address).</summary>
    internal const string SentText = "Email sent.";

    /// <summary>Added to a sent or replayed answer when the email went out but was not fully filed (fixed text; it claims no failure, because a sender account can have archiving switched off).</summary>
    internal const string FilingIncompleteText = "Its copy or its attachments were not fully saved under the matter.";

    /// <summary>The fixed text of a replayed send.</summary>
    internal const string ReplayedText = "Email already sent with this key; returning the first result.";

    private static readonly McpIdempotencyScope Scope = new(ToolName, RetryResource, LockResource);

    private static readonly string[] Arguments =
    [
        ToArgument, CcArgument, SubjectArgument, BodyArgument, BodyFormatArgument, RegardingEntityTypeArgument, RegardingIdArgument,
        AttachmentDocumentIdsArgument, IdempotencyKeyArgument, AcknowledgedLinksArgument,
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
            [AcknowledgedLinksArgument] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        [LinkTextProperty] = new JsonObject { ["type"] = "string" },
                        [LinkTargetProperty] = new JsonObject { ["type"] = "string" },
                    },
                    ["required"] = new JsonArray(LinkTextProperty, LinkTargetProperty),
                    ["additionalProperties"] = false,
                },
                ["description"] = "Optional: the links the person was shown after an earlier refusal, as that refusal listed them.",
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
        TimeProvider time,
        ILogger<SendEmailTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, cache, communications.SendAsync, documents, logger, cancellationToken, time),
            result => result.IsError == true ? 0 : 1);

    /// <summary>
    /// One call (see the class remarks for the order). <paramref name="send"/> is <see cref="CommunicationService.SendAsync"/>; it is
    /// the only way out (ADR-045). <paramref name="time"/> drives <see cref="SendTimeLimit"/> (default: the system clock).
    /// </summary>
    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments,
        HttpContext? http,
        ITenantCache cache,
        Func<SendCommunicationRequest, HttpContext?, CancellationToken, Task<SendCommunicationResponse>> send,
        IDocumentDataverseService documents,
        ILogger logger,
        CancellationToken cancellationToken,
        TimeProvider? time = null)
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
            result = await SendCheckedAsync(input, http!, cache, send, documents, logger, cancellationToken, time ?? TimeProvider.System);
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
        ILogger logger,
        CancellationToken cancellationToken,
        TimeProvider time)
    {
        // 2a. The body first: from here on `input` has the body that is hashed, authorized, sent and stored.
        if (!TryLimitBody(input, http, logger, out input, out var bodyRefusal))
        {
            return bodyRefusal!;
        }

        // 2b. A retry of a send this caller already finished with this key and payload replays its result BEFORE the checks below (#3534):
        //     the email has gone (or may have), so a transient fault in the authorization, or access lost since, must not answer 503/403
        //     instead of "already sent". Only a finished entry with the same fingerprint; anything else (none, pending, another payload, a
        //     read fault) goes down the full path unchanged, where RunOnceAsync reads again and fails closed. Only for a principal the shared
        //     method takes as a signed-in user (its principal-only preconditions, no I/O): an app token or one with no oid is never
        //     answered from the cache, and goes on to step 3, which refuses it as before.
        var fingerprint = FingerprintOf(input);
        if (IsSignedInUser(http))
        {
            var replayed = await McpIdempotency.TryReplayFinishedAsync<RetryEntry>(
                Scope, cache, http, input.IdempotencyKey, fingerprint, earlier => Replay(earlier, http), logger, cancellationToken);
            if (replayed is not null)
            {
                return replayed;
            }
        }

        // 3. THE send authorization of POST /api/communications/send, with the exact request that will be sent. It refuses an app token
        //    and more than MaxAttachmentCount attachments before any query, proves the caller can read every attachment and AppendTo
        //    the matter, and so runs before anything is read about a document.
        var request = RequestOf(input, http);
        var access = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(http, request, cancellationToken);
        if (!access.IsAllowed)
        {
            return DocumentToolSupport.Failure(ErrorOf(access), http);
        }

        // 4. The same-matter check (task 011 D4; decision D7, #3206): every attachment is a document whose own matter is the regarding
        //    matter. Only now, so it never tells the caller anything about a document they cannot read.
        if (input.AttachmentIds.Length > 0)
        {
            var check = await AttachmentsBelongToMatterAsync(input.AttachmentIds, input.MatterId, documents, cancellationToken);
            if (check.Fault is not null)
            {
                return DocumentToolSupport.Fault(check.Fault, ToolName, "the attachment matter check", http, logger);
            }

            if (!check.AllInMatter)
            {
                return DocumentToolSupport.Failure(AttachmentNotInMatter, http);
            }
        }

        // 5. The retry key, fail closed (D-040-1), then the one send. The PENDING entry is stored before the send, so a process that
        //    dies after Graph accepted the email (or a remember that faults) leaves the key answering "may have been sent".
        return await McpIdempotency.RunOnceAsync<RetryEntry>(
            Scope, cache, http, input.IdempotencyKey, fingerprint,
            replay: earlier => Replay(earlier, http),
            run: async () =>
            {
                // The service has no limit of its own: this one bounds the run (the caller going away cancels it too). How a failure is
                // kept depends on whether the email may have gone out (ClassifyFailure), never on which token was cancelled.
                using var limit = new CancellationTokenSource(SendTimeLimit, time);
                using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
                try
                {
                    // The caller went away before anything was handed to the service: nothing started (kept as not sent, below).
                    cancellationToken.ThrowIfCancellationRequested();
                    var sent = await send(request, http, bounded.Token);
                    // The service sends first and files after, best-effort: what it could not file must reach the user (FR-12), and a replay says it too.
                    var filingIncomplete = !string.IsNullOrWhiteSpace(sent.ArchivalWarning) || !string.IsNullOrWhiteSpace(sent.AttachmentRecordWarning);
                    return (
                        SentResult(sent.CommunicationId, filingIncomplete, replayed: false),
                        new RetryEntry(fingerprint, sent.CommunicationId, false, 0, FilingIncomplete: filingIncomplete));
                }
                catch (Exception ex)
                {
                    return ClassifyFailure(ex, fingerprint, http, logger);
                }
            },
            logger, cancellationToken, failClosed: true, lockDuration: SendLockDuration,
            pendingEntry: () => RetryEntry.PendingOf(fingerprint));
    }

    /// <summary>
    /// Step 2a. An HTML body is replaced with <see cref="DraftedEmailHtml.Reduce(string)"/>'s output, also when nothing was left out; one
    /// that shows no text becomes the empty body the service judges, as over REST. False with the refusal when the body may not go out as it
    /// is. A plain-text body is only measured.
    /// </summary>
    private static bool TryLimitBody(SendInput input, HttpContext http, ILogger logger, out SendInput limited, out CallToolResult? refusal)
    {
        limited = input;
        refusal = null;
        if (input.BodyFormat == BodyFormat.PlainText)
        {
            refusal = input.Body.Length > MaxBodyLength ? DocumentToolSupport.Failure(BodyTooLong, http) : null;
            return refusal is null;
        }

        var reduced = DraftedEmailHtml.Reduce(input.Body);
        if (reduced.Html is null)
        {
            refusal = DocumentToolSupport.Failure(reduced.Outcome == DraftedEmailHtmlOutcome.TooLarge ? BodyTooLarge : BodyUnreadable, http);
            return false;
        }

        if (reduced.HasRemovals)
        {
            logger.LogInformation(
                "MCP tool {ToolName}: left out of the body {RemovedCounts}. CorrelationId={CorrelationId}",
                ToolName, string.Join(", ", reduced.Removed.OrderBy(part => part.Key).Select(part => $"{part.Key}={part.Value}")),
                http.TraceIdentifier);
            refusal = ReviewNeeded(BodyReduced, reduced.Html, reduced.DifferingLinks, http);
            return false;
        }

        // The links are this call's own; the argument only says which of them the person has been shown.
        if (reduced.HasText && reduced.DifferingLinks.Except(input.AcknowledgedLinks).Any())
        {
            refusal = ReviewNeeded(LinksNotAcknowledged, null, reduced.DifferingLinks, http);
            return false;
        }

        limited = input with { Body = reduced.HasText ? reduced.Html : string.Empty };
        return true;
    }

    /// <summary>
    /// An error with <c>review</c> in its <c>structuredContent</c>, for the widget to show. The model never reads it: the tool is app-only,
    /// so its result goes to the widget alone. NFR-02: a review that would take the whole result to 64 KiB as the wire writes it is
    /// <see cref="BodyTooLarge"/> without one, never a cut one: the person must see all of the body and of its links, or none of them.
    /// </summary>
    private static CallToolResult ReviewNeeded(McpToolError error, string? reducedBody, IReadOnlyList<DraftedEmailLink> links, HttpContext http)
    {
        var result = DocumentToolSupport.Failure(error, http);
        var body = JsonObject.Create(result.StructuredContent!.Value)!;
        body["review"] = JsonSerializer.SerializeToNode(new BodyReview(reducedBody, links), DecisionToolCall.Json);
        result.StructuredContent = JsonSerializer.SerializeToElement(body);
        return ComposeEmailTool.WireBytes(result) < DocumentToolSupport.ResultLimitBytes
            ? result
            : DocumentToolSupport.Failure(BodyTooLarge, http);
    }

    /// <summary>
    /// What the person must look at before sending again: the body as it can be sent (absent when it is the one that came in) and every link
    /// in it whose words are not its address.
    /// </summary>
    internal sealed record BodyReview(string? ReducedBody, IReadOnlyList<DraftedEmailLink> Links);

    /// <summary>
    /// What a failed send keeps under its key (D-040-2), from what is KNOWN about whether the email went out:
    /// <list type="bullet">
    /// <item>an <see cref="SdapProblemException"/> whose <see cref="EmailChannelSender.SendOutcomeExtension"/> is
    /// <see cref="EmailChannelSender.SendOutcomeUnknown"/> (Graph got the request and did not settle a refusal: a 5xx, a 408, a timeout or
    /// a transport fault after it left), whatever its status, or a 5xx without that extension: OUTCOME UNKNOWN, kept, never resent;</item>
    /// <item>a 4xx without "Unknown" (the service's own refusal, or Graph's settled refusal): the definite refusal, nothing kept;</item>
    /// <item>"NotSent" with any other status (the send failed before the request left: no token, an open circuit, a refused connect):
    /// not sent, nothing kept;</item>
    /// <item>any other exception: not sent, nothing kept. <see cref="CommunicationService.SendAsync"/> turns every exception from its
    /// tracking-footer step onward (the Graph send and every step after it) into an <see cref="SdapProblemException"/>
    /// (<c>GRAPH_SEND_FAILED</c>), so an exception that is not one escaped from a step before the send (validation, the attachment
    /// downloads, the record preparation), including a cancellation by the time limit or the caller.</item>
    /// </list>
    /// </summary>
    private static (CallToolResult Result, RetryEntry? Kept) ClassifyFailure(Exception ex, string fingerprint, HttpContext http, ILogger logger)
    {
        if (ex is SdapProblemException problem)
        {
            var outcome = SendOutcomeOf(problem);
            var refusalStatus = problem.StatusCode is >= 400 and <= 499;
            if (outcome == EmailChannelSender.SendOutcomeUnknown || (outcome != EmailChannelSender.SendOutcomeNotSent && !refusalStatus))
            {
                // May have sent: kept as outcome-unknown, so a retry never sends a second email.
                var status = problem.StatusCode is >= 500 and <= 599 ? problem.StatusCode : StatusCodes.Status500InternalServerError;
                logger.LogWarning(
                    "MCP tool {ToolName}: the send failed with an unknown outcome ({ExceptionType}, {Status}). CorrelationId={CorrelationId}",
                    ToolName, ex.GetType().Name, status, http.TraceIdentifier);
                return (DocumentToolSupport.Failure(OutcomeUnknown(status), http), new RetryEntry(fingerprint, null, true, status));
            }

            if (refusalStatus)
            {
                // A definite refusal: nothing kept, so the same key may be used again.
                return (DocumentToolSupport.Failure(RefusalOf(problem), http), null);
            }
        }

        // Provably not sent: nothing kept, so the same key may be used again. The fault's type only (its text can name an address).
        logger.LogWarning(
            "MCP tool {ToolName}: the send failed before the email left ({ExceptionType}); nothing was sent. CorrelationId={CorrelationId}",
            ToolName, ex.GetType().Name, http.TraceIdentifier);
        return (DocumentToolSupport.Failure(NotSent, http), null);
    }

    /// <summary>
    /// The <see cref="EmailChannelSender.SendOutcomeExtension"/> of a send failure, or <c>null</c> when it has none. The sender stores a
    /// string; a JSON string (an extension that went through serialization) is read the same way.
    /// </summary>
    internal static string? SendOutcomeOf(SdapProblemException problem) =>
        problem.Extensions is { } extensions && extensions.TryGetValue(EmailChannelSender.SendOutcomeExtension, out var value)
            ? value switch
            {
                string text => text,
                JsonElement { ValueKind: JsonValueKind.String } json => json.GetString(),
                _ => null,
            }
            : null;

    /// <summary>The most attachment documents read at once by the same-matter check.</summary>
    private const int MatterCheckParallelism = 8;

    /// <summary>
    /// Reads each attachment document (<see cref="IDocumentDataverseService.GetDocumentAsync"/>, at most
    /// <see cref="MatterCheckParallelism"/> at a time) and checks that its own <see cref="DocumentEntity.MatterId"/> is
    /// <paramref name="matterId"/>. A missing document, a document with no matter or another matter is one mismatch (the first stops the
    /// rest); a mismatch wins over a fault found at the same time (both send nothing). A read that throws is a fault, not a mismatch;
    /// only the caller's own cancellation propagates.
    /// </summary>
    private static async Task<(bool AllInMatter, Exception? Fault)> AttachmentsBelongToMatterAsync(
        Guid[] attachmentIds, Guid matterId, IDocumentDataverseService documents, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var mismatch = 0;
        Exception? fault = null;
        try
        {
            await Parallel.ForEachAsync(
                attachmentIds,
                new ParallelOptions { MaxDegreeOfParallelism = MatterCheckParallelism, CancellationToken = stop.Token },
                async (id, token) =>
                {
                    var document = await documents.GetDocumentAsync(id.ToString("D"), token);
                    if (document is null || !Guid.TryParse(document.MatterId, out var of) || of != matterId)
                    {
                        Interlocked.Exchange(ref mismatch, 1);
                        await stop.CancelAsync();
                    }
                });
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            fault = ex;
        }

        return Volatile.Read(ref mismatch) == 1 ? (false, null) : (fault is null, fault);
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

    /// <summary>
    /// Whether <see cref="CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync"/>'s principal-only preconditions pass: not an
    /// application token (<see cref="CallerIdentity"/>) and an authenticated caller with an <c>oid</c>
    /// (<see cref="CommunicationAuthorizationFilter.CheckCallerIdentity"/>). Gates the early replay only; the refusal stays the shared method's.
    /// </summary>
    private static bool IsSignedInUser(HttpContext http) =>
        !CallerIdentity.FromPrincipal(http.User).IsApplication && CommunicationAuthorizationFilter.CheckCallerIdentity(http.User) is null;

    /// <summary>The answer to a retry of an earlier attempt: its send's result, or "may have been sent" for an outcome-unknown or pending one.</summary>
    private static CallToolResult Replay(RetryEntry earlier, HttpContext http) =>
        earlier.OutcomeUnknown
            ? DocumentToolSupport.Failure(OutcomeUnknown(earlier.Status), http)
            : SentResult(earlier.CommunicationId, earlier.FilingIncomplete, replayed: true);

    private static CallToolResult SentResult(Guid? communicationId, bool filingIncomplete, bool replayed)
    {
        var text = replayed ? ReplayedText : SentText;
        return DecisionToolCall.Success(
            filingIncomplete ? $"{text} {FilingIncompleteText}" : text,
            new SentBody(communicationId?.ToString("D"), filingIncomplete ? true : null));
    }

    /// <summary>
    /// <c>structuredContent</c> of a send: the communication id (absent when the service could not record one), and
    /// <paramref name="FilingIncomplete"/> = <c>true</c> when the email went out but its copy or its attachment records were not fully
    /// saved under the matter (absent otherwise). A flag, never the service's own warning text, which names a server log reference.
    /// </summary>
    internal sealed record SentBody(string? CommunicationId, bool? FilingIncomplete);

    /// <summary>
    /// What the retry key keeps (no key, no address, no text): the payload's fingerprint, the communication id of a send, and whether the
    /// attempt's outcome is unknown (with the status it answered). <see cref="IsPending"/>: the entry stored before the send
    /// (<see cref="PendingOf"/>); it is outcome-unknown, so a call that finds it after its writer is gone answers "may have been sent".
    /// <see cref="FilingIncomplete"/>: the send's <see cref="SentBody"/> flag (an entry stored before it existed reads <c>false</c>).
    /// </summary>
    internal sealed record RetryEntry(string Fingerprint, Guid? CommunicationId, bool OutcomeUnknown, int Status, bool IsPending = false, bool FilingIncomplete = false) : IMcpRetryEntry
    {
        /// <summary>The pending entry of a send with <paramref name="fingerprint"/>: outcome unknown (500) until the send's own entry replaces it.</summary>
        internal static RetryEntry PendingOf(string fingerprint) =>
            new(fingerprint, null, OutcomeUnknown: true, StatusCodes.Status500InternalServerError, IsPending: true);
    }

    internal sealed record SendInput(
        string[] To,
        string[] Cc,
        string Subject,
        string Body,
        BodyFormat BodyFormat,
        Guid MatterId,
        Guid[] AttachmentIds,
        string IdempotencyKey,
        DraftedEmailLink[] AcknowledgedLinks);

    /// <summary>
    /// The inputs a retry must repeat: recipients sorted, subject, a hash of the body, format, matter and attachments sorted. The acknowledged
    /// links are not one: they say what the person was shown, not what is sent.
    /// </summary>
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
    /// refused here, before anything is read); <c>attachmentDocumentIds</c> an optional array of GUIDs; <c>idempotencyKey</c> required;
    /// <c>acknowledgedLinks</c> an optional array of <c>{ text, target }</c>.
    /// Any other argument is refused with the fix, never ignored.
    /// </summary>
    internal static bool TryReadArguments(
        IDictionary<string, JsonElement>? arguments, HttpContext? http, out SendInput input, out CallToolResult? error)
    {
        input = null!;
        error = null;
        var fix = $"{ToolName} takes {ToArgument} (a list of addresses), {SubjectArgument}, {BodyArgument}, {RegardingEntityTypeArgument} "
                  + $"('{MatterEntityType}'), {RegardingIdArgument} and {IdempotencyKeyArgument}, and optionally {CcArgument}, "
                  + $"{BodyFormatArgument} ('HTML' or 'PlainText'), {AttachmentDocumentIdsArgument} and {AcknowledgedLinksArgument}. Send the call again with just those.";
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
            || !TryReadStrings(arguments, AttachmentDocumentIdsArgument, required: false, out var attachmentTexts)
            || !TryReadLinks(arguments, AcknowledgedLinksArgument, out var acknowledgedLinks))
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

        input = new SendInput(to, cc, subject, body, bodyFormat, matterId, attachmentIds.Distinct().ToArray(), key, acknowledgedLinks);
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

    /// <summary>An optional array of <c>{ text, target }</c> objects, both strings as sent; absent or JSON null is empty.</summary>
    private static bool TryReadLinks(IDictionary<string, JsonElement> arguments, string name, out DraftedEmailLink[] links)
    {
        links = [];
        if (!arguments.TryGetValue(name, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var read = new List<DraftedEmailLink>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || item.EnumerateObject().Count() != 2
                || !item.TryGetProperty(LinkTextProperty, out var text) || text.ValueKind != JsonValueKind.String
                || !item.TryGetProperty(LinkTargetProperty, out var target) || target.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            read.Add(new DraftedEmailLink(text.GetString()!, target.GetString()!));
        }

        links = read.ToArray();
        return true;
    }
}
