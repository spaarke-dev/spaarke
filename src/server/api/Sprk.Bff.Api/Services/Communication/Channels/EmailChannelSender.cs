using Microsoft.Graph;
using Microsoft.Graph.Models;
using Microsoft.Graph.Models.ODataErrors;
using Microsoft.Kiota.Abstractions;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Infrastructure.Http;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Communication.Channels;

/// <summary>
/// Email implementation of <see cref="ICommunicationChannelSender"/> (ADR-045 rule 4). The ONLY R4
/// channel sender. Owns every Microsoft-Graph-specific concern of an email send — building the Graph
/// <see cref="Message"/>, resolving the app-only vs OBO client, calling <c>sendMail</c>, mapping Graph
/// errors to <see cref="SdapProblemException"/>, and best-effort capture of the sent message's
/// Internet-Message-Id — so <see cref="CommunicationService"/> is free of provider types (NFR-04).
///
/// This is a thin relocation of the send path that previously lived inline in
/// <see cref="CommunicationService"/>; email behavior is unchanged.
/// </summary>
public sealed class EmailChannelSender : ICommunicationChannelSender
{
    private readonly IGraphClientFactory _graphClientFactory;
    private readonly ILogger<EmailChannelSender> _logger;
    private readonly TimeProvider _timeProvider;

    /// <param name="timeProvider">Paces the Sent Items lookup's retry wait (DI supplies <see cref="TimeProvider.System"/>, which the
    /// Communication module already registers; tests supply a fake clock). Null means the system clock.</param>
    public EmailChannelSender(
        IGraphClientFactory graphClientFactory,
        ILogger<EmailChannelSender> logger,
        TimeProvider? timeProvider = null)
    {
        _graphClientFactory = graphClientFactory;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Ontology task 191 (D-223, #2779): the <c>GRAPH_SEND_FAILED</c> extension that says what is known about a failed send:
    /// <see cref="SendOutcomeNotSent"/> or <see cref="SendOutcomeUnknown"/>.
    /// </summary>
    internal const string SendOutcomeExtension = "sendOutcome";

    /// <summary>The email provably did not go out: the failure came before the request left (no token, an open circuit, a
    /// refused connect), or the last attempt got a settled refusal (a 4xx other than 408, a 429 included: Graph did not
    /// process it).</summary>
    internal const string SendOutcomeNotSent = "NotSent";

    /// <summary>The email may have gone out: the request left and got no answer (a timeout, a transport fault, a cancellation)
    /// or an answer Graph may send after accepting it (a 5xx, a 408).</summary>
    internal const string SendOutcomeUnknown = "Unknown";

    public CommunicationType SupportedType => CommunicationType.Email;

    /// <summary>
    /// Spaarke-intake-pipeline-r1 task 006 (design §10.1 item 7): the problem code (404) of a send that carries
    /// <c>InReplyToMessageId</c> whose parent message is not in the sending mailbox. Nothing is created or sent: a reply that cannot
    /// be threaded is never sent as a new, unthreaded message.
    /// </summary>
    public const string ReplyParentNotFoundCode = "sdap.communication.reply_parent_not_found";

    /// <summary>The problem code (413) of a threaded reply with an attachment above <see cref="MaxReplyAttachmentBytes"/>. Nothing is created or sent.</summary>
    public const string ReplyAttachmentTooLargeCode = "sdap.communication.reply_attachment_too_large";

    /// <summary>The problem code (400) of a system-mail send that is also a reply: a draft's <c>send</c> always saves to Sent Items, so the no-copy rule of system mail cannot hold. Nothing is created or sent.</summary>
    public const string ReplySystemMailUnsupportedCode = "sdap.communication.reply_system_mail_unsupported";

    /// <summary>
    /// Graph adds a file to a draft with a single request only below 3 MB (larger files need an upload session, which the reply
    /// branch does not use). A larger attachment fails the reply up front with <see cref="ReplyAttachmentTooLargeCode"/>.
    /// </summary>
    internal const int MaxReplyAttachmentBytes = 3 * 1024 * 1024;

    public async Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
    {
        // Task 006 (§10.1 item 7): a send that names its parent message goes out as a threaded reply (createReply on the parent, so
        // Exchange sets In-Reply-To and References). Every other send takes the path below, unchanged.
        if (!string.IsNullOrWhiteSpace(request.Communication.InReplyToMessageId))
        {
            return await SendReplyAsync(request, cancellationToken);
        }

        // Ontology task 243 (D-239): a send that is saved to Sent Items carries a one-use tag, so its Sent Items row is found by the tag and
        // never by its subject. A system-mail send keeps no copy there, does no lookup and carries no tag.
        var saveToSentItems = request.Communication.SystemMail is null;
        var sendTag = saveToSentItems ? NewSendTag() : null;
        var message = BuildSendMailMessage(request, sendTag);

        // Task 185 (owner round 98 Q4): a system-mail send (an invite link with its one-time code) keeps no copy in the
        // sending mailbox's Sent Items. Every other send is unchanged (true); see saveToSentItems above.

        // Ontology task 191 (D-223, #2779): sendMail is not idempotent, so the Graph handler must not send it again after a 5xx,
        // a 408 or a transport fault (Graph may already have delivered it): only after a 429, which Graph did not process. The
        // handler records on the option whether an attempt left and what it got, which is how a failure is classified below
        // (the container create's pattern, ContainerOperations.CreateContainerAsync).
        var sendOption = new NoTransientRetryOption();

        GraphServiceClient graphClient;
        try
        {
            try
            {
                graphClient = await PostSendMailAsync(request, message, saveToSentItems, sendOption, cancellationToken);
            }
            catch (ODataError refused) when (sendTag is not null && IsTagRefusal(sendOption, refused))
            {
                // Ontology task 243, fix round 4: Graph settled the send as a 400 (nothing delivered) while the one-use tag was on it. The
                // tag only serves the Sent Items read-back, so it must never cost the email: one retry without it, on a fresh option
                // (the first is closed). If this attempt fails too, its failure is classified and thrown below exactly as without a tag.
                LogTagRefused(request, refused);
                sendTag = null;
                message = BuildSendMailMessage(request, null);
                sendOption = new NoTransientRetryOption();
                graphClient = await PostSendMailAsync(request, message, saveToSentItems, sendOption, cancellationToken);
            }

            _logger.LogInformation(
                "Communication sent successfully | CorrelationId: {CorrelationId}, From: {From}, To: {RecipientCount}, UserMode: {UserMode}",
                request.CorrelationId,
                request.FromAddress,
                request.Communication.To.Length,
                request.UserMode);
        }
        catch (ODataError ex)
        {
            var outcome = OutcomeOf(sendOption, ex);
            _logger.LogError(
                ex,
                "Graph sendMail failed | CorrelationId: {CorrelationId}, StatusCode: {StatusCode}, ErrorCode: {ErrorCode}, UserMode: {UserMode}, SendOutcome: {SendOutcome}",
                request.CorrelationId,
                ex.ResponseStatusCode,
                ex.Error?.Code,
                request.UserMode,
                outcome);

            throw MapGraphFailure(request, ex, outcome);

        }
        catch (Exception ex) when (ex is not SdapProblemException)
        {
            var outcome = OutcomeOf(sendOption, ex);
            _logger.LogError(
                ex,
                "Unexpected error sending communication | CorrelationId: {CorrelationId}, UserMode: {UserMode}, SendOutcome: {SendOutcome}",
                request.CorrelationId,
                request.UserMode,
                outcome);

            throw MapGraphFailure(request, ex, outcome);

        }

        // Best-effort capture of the just-sent message's real RFC-2822 Internet-Message-Id (FR-06 —
        // feeds the W1 thread rung). MUST NOT fail the send (NFR-06); returns null on any error.
        // A message that was not saved to Sent Items cannot be found there, so a system-mail send skips the lookup (no
        // Sent Items read, no "not found" warning on every invite).
        var internetMessageId = sendTag is not null
            ? await TryCaptureInternetMessageIdAsync(
                graphClient, request.UserMode, request.FromAddress, sendTag, request.CorrelationId, cancellationToken)
            : null;

        return new ChannelSendResult
        {
            FromAddress = request.FromAddress,
            ProviderMessageId = internetMessageId
        };
    }

    /// <summary>The Graph message of a sendMail: <see cref="BuildGraphMessage"/> plus its attachments, carrying <paramref name="sendTag"/> when given.</summary>
    private static Message BuildSendMailMessage(ChannelSendRequest request, string? sendTag)
    {
        var message = BuildGraphMessage(request, sendTag);

        if (request.Attachments is { Count: > 0 })
        {
            message.Attachments = request.Attachments
                .Select(a => (Attachment)new FileAttachment
                {
                    OdataType = "#microsoft.graph.fileAttachment",
                    Name = a.Name,
                    ContentType = a.ContentType,
                    ContentBytes = a.Content
                })
                .ToList();
        }

        return message;
    }

    /// <summary>One sendMail POST, in the caller's mailbox (<c>/me</c>, OBO) or the sender's (<c>/users/{from}</c>); returns the client it used.</summary>
    private async Task<GraphServiceClient> PostSendMailAsync(
        ChannelSendRequest request, Message message, bool saveToSentItems, NoTransientRetryOption sendOption, CancellationToken cancellationToken)
    {
        if (request.UserMode)
        {
            var userClient = await _graphClientFactory.ForUserAsync(request.HttpContext!, cancellationToken);
            await userClient.Me.SendMail.PostAsync(
                new Microsoft.Graph.Me.SendMail.SendMailPostRequestBody
                {
                    Message = message,
                    SaveToSentItems = saveToSentItems
                },
                rc => rc.Options.Add(sendOption),
                cancellationToken);
            return userClient;
        }

        var appClient = _graphClientFactory.ForApp();
        await appClient.Users[request.FromAddress].SendMail.PostAsync(
            new Microsoft.Graph.Users.Item.SendMail.SendMailPostRequestBody
            {
                Message = message,
                SaveToSentItems = saveToSentItems
            },
            rc => rc.Options.Add(sendOption),
            cancellationToken);
        return appClient;
    }

    /// <summary>
    /// Ontology task 243, fix round 4: a 400 that Graph settled (task 191's classification: <see cref="SendOutcomeNotSent"/>, so nothing was
    /// delivered). Only that is retried without the tag; a 401, 403 or 429, a 5xx, a 408 and any unknown outcome are not. Reading the
    /// outcome closes <paramref name="option"/>, which the retry replaces.
    /// </summary>
    private static bool IsTagRefusal(NoTransientRetryOption option, ODataError ex) =>
        ex.ResponseStatusCode == 400 && OutcomeOf(option, ex) == SendOutcomeNotSent;

    /// <summary>The one warning of a refused tag: the correlation id and Graph's error code, no address or other id.</summary>
    private void LogTagRefused(ChannelSendRequest request, ODataError ex) =>
        _logger.LogWarning(
            "Graph refused the send tag (400); retrying the send once without it, so the Internet-Message-Id cannot be captured | CorrelationId: {CorrelationId}, ErrorCode: {ErrorCode}, UserMode: {UserMode}",
            request.CorrelationId, ex.Error?.Code, request.UserMode);

    /// <summary>
    /// Ontology task 191 (D-223, #2779): <see cref="SendOutcomeUnknown"/> when an attempt left and its answer did not settle that
    /// Graph refused it (the handler's record on <paramref name="option"/>), or when the exception itself carries a 5xx or a 408
    /// (an answer proves the request was sent, even through a client built without the Graph handler); otherwise
    /// <see cref="SendOutcomeNotSent"/>. Reading the option closes it, so an attempt not yet sent cannot overtake the answer.
    /// </summary>
    private static string OutcomeOf(NoTransientRetryOption option, Exception ex) =>
        option.CloseAndReadOutcomeUnknown() || ex is ApiException { ResponseStatusCode: >= 500 or 408 }
            ? SendOutcomeUnknown
            : SendOutcomeNotSent;

    /// <summary>
    /// Task 006 (§10.1 item 7): the threaded-reply send. Graph rejects a custom <c>internetMessageHeaders</c> entry that does not
    /// start with <c>x-</c>, so <c>In-Reply-To</c> and <c>References</c> cannot be set on a new message; Exchange sets them when the
    /// message is created as a reply. The sequence: find the parent in the sending mailbox, <c>createReply</c> on it (a draft), set the
    /// draft's subject, body, recipients and sender to the request's values and add its attachments, then <c>send</c> the draft.
    /// <list type="bullet">
    /// <item>The parent is looked up by its RFC-2822 Internet-Message-Id (the value of <c>InReplyToMessageId</c> for email); a value
    /// that is not in angle brackets is read as a Graph message id. A parent that is not found fails the send with
    /// <see cref="ReplyParentNotFoundCode"/>; it is never sent as a new, unthreaded message.</item>
    /// <item>The server-send marker is a custom header, and Graph does not list <c>internetMessageHeaders</c> among a draft's
    /// updatable properties, so the marker rides on the <c>createReply</c> request's <c>message</c> parameter instead.</item>
    /// <item>Every step before <c>send</c> leaves nothing sent, so a failure there is <see cref="SendOutcomeNotSent"/> and the draft
    /// is deleted (best-effort). A failure of the <c>send</c> itself is classified like <c>sendMail</c>'s, and its draft is kept
    /// when the outcome is <see cref="SendOutcomeUnknown"/>.</item>
    /// </list>
    /// A draft's <c>send</c> always saves the message to Sent Items, which is also where the Internet-Message-Id read-back looks.
    /// </summary>
    private async Task<ChannelSendResult> SendReplyAsync(ChannelSendRequest request, CancellationToken cancellationToken)
    {
        var parentReference = request.Communication.InReplyToMessageId!.Trim();

        if (request.Communication.SystemMail is not null)
        {
            throw new SdapProblemException(
                code: ReplySystemMailUnsupportedCode,
                title: "Reply Not Supported For System Mail",
                detail: "A system-mail send keeps no copy in Sent Items, and a threaded reply is always saved there.",
                statusCode: 400,
                extensions: new Dictionary<string, object> { ["correlationId"] = request.CorrelationId });
        }

        // Validate before anything is created in the mailbox.
        if (request.Attachments?.FirstOrDefault(a => a.Content.Length > MaxReplyAttachmentBytes) is { } tooLarge)
        {
            throw new SdapProblemException(
                code: ReplyAttachmentTooLargeCode,
                title: "Reply Attachment Too Large",
                detail: $"A threaded reply carries attachments up to {MaxReplyAttachmentBytes / (1024 * 1024)} MB each; '{tooLarge.Name}' is larger.",
                statusCode: 413,
                extensions: new Dictionary<string, object> { ["correlationId"] = request.CorrelationId });
        }

        // Task 006 (uac-r2): an app-only reply goes ahead only on a parent the caller can read (or one set by server code). Otherwise
        // it gets the same answer as a parent missing from the mailbox, at the point of the mailbox lookup, before any Graph call.
        if (!request.UserMode && !request.ReplyParentAuthorized)
        {
            _logger.LogWarning(
                "Reply parent message not readable by the caller; nothing sent | CorrelationId: {CorrelationId}, From: {From}, UserMode: {UserMode}",
                request.CorrelationId, request.FromAddress, request.UserMode);
            throw ReplyParentNotFound(request.CorrelationId);
        }

        var sendOption = new NoTransientRetryOption();
        string? sendTag = NewSendTag();
        var sendAttempted = false;
        ReplyMailbox? mailbox = null;
        string? draftId = null;
        GraphServiceClient graphClient;

        try
        {
            if (request.UserMode)
            {
                graphClient = await _graphClientFactory.ForUserAsync(request.HttpContext!, cancellationToken);
                mailbox = new MeReplyMailbox(graphClient);
            }
            else
            {
                graphClient = _graphClientFactory.ForApp();
                mailbox = new UserReplyMailbox(graphClient, request.FromAddress);
            }

            var parentId = await mailbox.FindMessageIdAsync(parentReference, cancellationToken);
            if (parentId is null)
            {
                _logger.LogWarning(
                    "Reply parent message not found in the sending mailbox; nothing sent | CorrelationId: {CorrelationId}, From: {From}, UserMode: {UserMode}",
                    request.CorrelationId, request.FromAddress, request.UserMode);
                throw ReplyParentNotFound(request.CorrelationId);
            }

            // The update carries everything BuildGraphMessage sets except the marker (not patchable; see the summary), including the
            // send tag (task 243, D-239): an extended property on a draft is a documented PATCH. The marker property is left unset, not
            // set to null: an explicit null would be sent as "internetMessageHeaders": null.
            var update = BuildGraphMessage(request, sendTag, carryServerSendMarker: false);
            var markerHeaders = request.ServerSendMarker is { Length: > 0 } marker
                ? new List<InternetMessageHeader> { new() { Name = ServerSendMarker.HeaderName, Value = marker } }
                : null;

            draftId = await mailbox.CreateReplyAsync(parentId, markerHeaders, cancellationToken);
            try
            {
                await mailbox.UpdateDraftAsync(draftId, update, cancellationToken);
            }
            catch (ODataError refused) when (refused.ResponseStatusCode == 400)
            {
                // Task 243, fix round 4: nothing has been sent yet, so a 400 on the draft update may be the tag. The update is made
                // once more without it (the draft is kept); if that fails too, the failure is classified below as before.
                LogTagRefused(request, refused);
                sendTag = null;
                await mailbox.UpdateDraftAsync(draftId, BuildGraphMessage(request, null, carryServerSendMarker: false), cancellationToken);
            }


            foreach (var attachment in request.Attachments ?? [])
            {
                await mailbox.AddAttachmentAsync(
                    draftId,
                    new FileAttachment
                    {
                        OdataType = "#microsoft.graph.fileAttachment",
                        Name = attachment.Name,
                        ContentType = attachment.ContentType,
                        ContentBytes = attachment.Content
                    },
                    cancellationToken);
            }

            sendAttempted = true;
            await mailbox.SendDraftAsync(draftId, sendOption, cancellationToken);

            _logger.LogInformation(
                "Communication reply sent successfully | CorrelationId: {CorrelationId}, From: {From}, To: {RecipientCount}, UserMode: {UserMode}, ParentMessageId: {ParentMessageId}, DraftId: {DraftId}",
                request.CorrelationId,
                request.FromAddress,
                request.Communication.To.Length,
                request.UserMode,
                parentId,
                draftId);
        }
        catch (SdapProblemException)
        {
            await TryDeleteReplyDraftAsync(mailbox, draftId, request.CorrelationId);
            throw;
        }
        catch (Exception ex)
        {
            // A failure before the send attempt left nothing sent; the send's own failure is classified like sendMail's.
            var outcome = sendAttempted ? OutcomeOf(sendOption, ex) : SendOutcomeNotSent;
            if (outcome == SendOutcomeNotSent)
            {
                await TryDeleteReplyDraftAsync(mailbox, draftId, request.CorrelationId);
            }

            _logger.LogError(
                ex,
                "Graph reply send failed | CorrelationId: {CorrelationId}, StatusCode: {StatusCode}, ErrorCode: {ErrorCode}, GraphRequestId: {GraphRequestId}, DraftCreated: {DraftCreated}, UserMode: {UserMode}, SendOutcome: {SendOutcome}",
                request.CorrelationId,
                (ex as ApiException)?.ResponseStatusCode,
                (ex as ODataError)?.Error?.Code,
                (ex as ODataError)?.Error?.InnerError?.RequestId,
                draftId is not null,
                request.UserMode,
                outcome);
            throw MapGraphFailure(request, ex, outcome);
        }

        // A refused tag left nothing to find: no lookup, no id.
        var internetMessageId = sendTag is not null
            ? await TryCaptureInternetMessageIdAsync(
                graphClient, request.UserMode, request.FromAddress, sendTag, request.CorrelationId, cancellationToken)
            : null;

        return new ChannelSendResult
        {
            FromAddress = request.FromAddress,
            ProviderMessageId = internetMessageId
        };
    }

    /// <summary>
    /// The one <see cref="ReplyParentNotFoundCode"/> problem (404), for a parent missing from the sending mailbox and for an app-only reply
    /// whose parent the caller cannot be shown to read: the two answers are the same.
    /// </summary>
    internal static SdapProblemException ReplyParentNotFound(string correlationId) =>
        new(
            code: ReplyParentNotFoundCode,
            title: "Reply Parent Not Found",
            detail: "The message this email replies to was not found in the sending mailbox, so the reply cannot be threaded. Nothing was sent.",
            statusCode: 404,
            extensions: new Dictionary<string, object> { ["correlationId"] = correlationId });

    /// <summary>Best-effort removal of a reply draft that will never be sent; a failure is logged and swallowed.</summary>
    private async Task TryDeleteReplyDraftAsync(ReplyMailbox? mailbox, string? draftId, string correlationId)
    {
        if (mailbox is null || draftId is null)
            return;

        try
        {
            await mailbox.DeleteDraftAsync(draftId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Reply draft cleanup failed (non-fatal); the unsent draft remains in Drafts | CorrelationId: {CorrelationId}, DraftId: {DraftId}",
                correlationId, draftId);
        }
    }

    /// <summary>The <c>GRAPH_SEND_FAILED</c> problem for a Graph or unexpected failure of a send, with its <c>sendOutcome</c>.</summary>
    private static SdapProblemException MapGraphFailure(ChannelSendRequest request, Exception ex, string outcome)
    {
        var extensions = new Dictionary<string, object>
        {
            ["correlationId"] = request.CorrelationId,
            [SendOutcomeExtension] = outcome
        };
        if (request.UserMode) extensions["sendMode"] = "User";
        // Whatever failed, an attempt whose answer never settled it may have been delivered: never say it was not sent.
        var unconfirmed = outcome == SendOutcomeNotSent
            ? null
            : $"The mail service did not confirm that the email was sent. Reference: {request.CorrelationId}";

        if (ex is ODataError odata)
        {
            extensions["graphErrorCode"] = odata.Error?.Code ?? "unknown";
            return new SdapProblemException(
                code: "GRAPH_SEND_FAILED",
                title: "Email Send Failed",
                // #4505: Graph's own text stays in the log (it can name addresses and tenant detail); graphErrorCode says which error.
                detail: unconfirmed ?? $"The email was not sent: the mail service refused it. Reference: {request.CorrelationId}",
                statusCode: odata.ResponseStatusCode > 0 ? odata.ResponseStatusCode : 502,
                extensions: extensions);
        }

        // #3903: never the exception text (it can carry configuration, upstream or internal detail); the caller logged ex
        // with the correlation id, which the response carries.
        return new SdapProblemException(
            code: "GRAPH_SEND_FAILED",
            title: "Email Send Failed",
            detail: unconfirmed ?? $"The email could not be sent because of an unexpected error. Reference: {request.CorrelationId}",
            statusCode: 500,
            extensions: extensions);
    }

    /// <summary>
    /// The Graph calls of the reply branch against one mailbox: the signed-in user's (<c>/me</c>, OBO) or a named one
    /// (<c>/users/{address}</c>, app-only). Kiota gives the two their own request-builder types, so each call is written twice here
    /// and nowhere else.
    /// </summary>
    private abstract class ReplyMailbox
    {
        /// <summary>The Graph id of the message a reply is to, or null when it is not in the mailbox.</summary>
        internal abstract Task<string?> FindMessageIdAsync(string parentReference, CancellationToken ct);

        /// <summary>Creates the reply draft and returns its id. <paramref name="headers"/> go in the <c>message</c> parameter (null: no body).</summary>
        internal abstract Task<string> CreateReplyAsync(string parentId, List<InternetMessageHeader>? headers, CancellationToken ct);

        internal abstract Task UpdateDraftAsync(string draftId, Message update, CancellationToken ct);
        internal abstract Task AddAttachmentAsync(string draftId, FileAttachment attachment, CancellationToken ct);
        internal abstract Task SendDraftAsync(string draftId, NoTransientRetryOption option, CancellationToken ct);
        internal abstract Task DeleteDraftAsync(string draftId, CancellationToken ct);

        /// <summary>An RFC-2822 Internet-Message-Id is in angle brackets; anything else is read as a Graph message id.</summary>
        protected static bool IsInternetMessageId(string parentReference) => parentReference.StartsWith('<');

        /// <summary>The <c>$filter</c> for an Internet-Message-Id (the quote is doubled, OData escaping).</summary>
        protected static string InternetMessageIdFilter(string parentReference) =>
            $"internetMessageId eq '{parentReference.Replace("'", "''")}'";

        protected static string DraftIdOf(Message? draft) =>
            string.IsNullOrWhiteSpace(draft?.Id)
                ? throw new InvalidOperationException("Graph createReply returned no draft id.")
                : draft.Id;

        /// <summary>The <c>message</c> parameter of createReply: only the marker header, or none (an empty body).</summary>
        protected static Message? MessageWith(List<InternetMessageHeader>? headers) =>
            headers is { Count: > 0 } ? new Message { InternetMessageHeaders = headers } : null;

        protected static bool IsNotFound(ODataError ex) => ex.ResponseStatusCode == 404;
    }

    private sealed class MeReplyMailbox(GraphServiceClient client) : ReplyMailbox
    {
        internal override async Task<string?> FindMessageIdAsync(string parentReference, CancellationToken ct)
        {
            if (IsInternetMessageId(parentReference))
            {
                var page = await client.Me.Messages.GetAsync(rc =>
                {
                    rc.QueryParameters.Filter = InternetMessageIdFilter(parentReference);
                    rc.QueryParameters.Select = new[] { "id" };
                    rc.QueryParameters.Top = 1;
                }, ct);
                return page?.Value?.FirstOrDefault()?.Id;
            }

            try
            {
                return (await client.Me.Messages[parentReference].GetAsync(rc => rc.QueryParameters.Select = new[] { "id" }, ct))?.Id;
            }
            catch (ODataError ex) when (IsNotFound(ex))
            {
                return null;
            }
        }

        internal override async Task<string> CreateReplyAsync(string parentId, List<InternetMessageHeader>? headers, CancellationToken ct)
        {
            var body = new Microsoft.Graph.Me.Messages.Item.CreateReply.CreateReplyPostRequestBody { Message = MessageWith(headers) };
            return DraftIdOf(await client.Me.Messages[parentId].CreateReply.PostAsync(body, cancellationToken: ct));
        }

        internal override Task UpdateDraftAsync(string draftId, Message update, CancellationToken ct) =>
            client.Me.Messages[draftId].PatchAsync(update, cancellationToken: ct);

        internal override Task AddAttachmentAsync(string draftId, FileAttachment attachment, CancellationToken ct) =>
            client.Me.Messages[draftId].Attachments.PostAsync(attachment, cancellationToken: ct);

        internal override Task SendDraftAsync(string draftId, NoTransientRetryOption option, CancellationToken ct) =>
            client.Me.Messages[draftId].Send.PostAsync(rc => rc.Options.Add(option), ct);

        internal override Task DeleteDraftAsync(string draftId, CancellationToken ct) =>
            client.Me.Messages[draftId].DeleteAsync(cancellationToken: ct);
    }

    private sealed class UserReplyMailbox(GraphServiceClient client, string address) : ReplyMailbox
    {
        internal override async Task<string?> FindMessageIdAsync(string parentReference, CancellationToken ct)
        {
            if (IsInternetMessageId(parentReference))
            {
                var page = await client.Users[address].Messages.GetAsync(rc =>
                {
                    rc.QueryParameters.Filter = InternetMessageIdFilter(parentReference);
                    rc.QueryParameters.Select = new[] { "id" };
                    rc.QueryParameters.Top = 1;
                }, ct);
                return page?.Value?.FirstOrDefault()?.Id;
            }

            try
            {
                return (await client.Users[address].Messages[parentReference].GetAsync(rc => rc.QueryParameters.Select = new[] { "id" }, ct))?.Id;
            }
            catch (ODataError ex) when (IsNotFound(ex))
            {
                return null;
            }
        }

        internal override async Task<string> CreateReplyAsync(string parentId, List<InternetMessageHeader>? headers, CancellationToken ct)
        {
            var body = new Microsoft.Graph.Users.Item.Messages.Item.CreateReply.CreateReplyPostRequestBody { Message = MessageWith(headers) };
            return DraftIdOf(await client.Users[address].Messages[parentId].CreateReply.PostAsync(body, cancellationToken: ct));
        }

        internal override Task UpdateDraftAsync(string draftId, Message update, CancellationToken ct) =>
            client.Users[address].Messages[draftId].PatchAsync(update, cancellationToken: ct);

        internal override Task AddAttachmentAsync(string draftId, FileAttachment attachment, CancellationToken ct) =>
            client.Users[address].Messages[draftId].Attachments.PostAsync(attachment, cancellationToken: ct);

        internal override Task SendDraftAsync(string draftId, NoTransientRetryOption option, CancellationToken ct) =>
            client.Users[address].Messages[draftId].Send.PostAsync(rc => rc.Options.Add(option), ct);

        internal override Task DeleteDraftAsync(string draftId, CancellationToken ct) =>
            client.Users[address].Messages[draftId].DeleteAsync(cancellationToken: ct);
    }

    private static Message BuildGraphMessage(ChannelSendRequest request, string? sendTag, bool carryServerSendMarker = true)
    {
        var req = request.Communication;
        var message = new Message
        {
            Subject = req.Subject,
            Body = new ItemBody
            {
                ContentType = req.BodyFormat == BodyFormat.PlainText ? BodyType.Text : BodyType.Html,
                Content = req.Body
            },
            ToRecipients = req.To.Select(email => new Recipient
            {
                EmailAddress = new EmailAddress { Address = email }
            }).ToList(),
            CcRecipients = (req.Cc ?? Array.Empty<string>()).Select(email => new Recipient
            {
                EmailAddress = new EmailAddress { Address = email }
            }).ToList(),
            BccRecipients = (req.Bcc ?? Array.Empty<string>()).Select(email => new Recipient
            {
                EmailAddress = new EmailAddress { Address = email }
            }).ToList()
        };

        // DI-195 (#3617): Reply-To only when a server caller set it; every other message keeps its shape (ReplyTo stays null). This is the one
        // builder of the message a send, a threaded reply's draft update and a Sent-Items retry all use.
        if (req.ReplyTo is { Count: > 0 } replyTo && replyTo.Where(a => !string.IsNullOrWhiteSpace(a)).ToList() is { Count: > 0 } replyAddresses)
        {
            message.ReplyTo = replyAddresses.Select(email => new Recipient
            {
                EmailAddress = new EmailAddress { Address = email.Trim() }
            }).ToList();
        }

        // Ontology task 243 (D-239): exactly one single-value extended property, holding only the random per-send tag.
        if (sendTag is not null)
        {
            message.SingleValueExtendedProperties =
            [
                new SingleValueLegacyExtendedProperty { Id = SendTagPropertyId, Value = sendTag },
            ];
        }

        // Ebilling-r1 task 151c-1a: a server-only send carries its signed marker, so the inbound path does not file its attachments again.
        if (carryServerSendMarker && request.ServerSendMarker is { Length: > 0 } marker)
        {
            message.InternetMessageHeaders =
            [
                new InternetMessageHeader { Name = ServerSendMarker.HeaderName, Value = marker },
            ];
        }

        // Shared-mailbox mode addresses the send from the approved sender; user (OBO) mode sends as
        // the authenticated user via /me and MUST NOT set an explicit From (preserves prior behavior).
        if (!request.UserMode)
        {
            message.From = new Recipient
            {
                EmailAddress = new EmailAddress
                {
                    Address = request.FromAddress,
                    Name = request.FromDisplayName
                }
            };
        }

        return message;
    }

    /// <summary>
    /// Ontology task 243 (D-239): the one single-value extended property every Sent-Items-saved send carries, <c>String {GUID} Name
    /// SpaarkeSendTag</c> (Microsoft Learn, "singleValueLegacyExtendedProperty": the id of a string property in a named-property
    /// namespace is <c>String {namespace GUID} Name {name}</c>). The GUID is a namespace chosen once for Spaarke and is not a secret.
    /// </summary>
    internal const string SendTagPropertyId = "String {b73a9cb9-6354-40d9-87e7-71ae88fcae81} Name SpaarkeSendTag";

    /// <summary>
    /// A fresh tag for one send: a random Guid and nothing else (no record id, user, address or correlation id), so what Graph and
    /// Exchange store is meaningless outside this one lookup.
    /// </summary>
    internal static string NewSendTag() => Guid.NewGuid().ToString("D");

    /// <summary>
    /// The Sent Items <c>$filter</c> for one send's tag, in the form Microsoft Learn documents for a single-value extended property
    /// ("Get singleValueLegacyExtendedProperty": <c>singleValueExtendedProperties/Any(ep: ep/id eq '{id}' and ep/value eq '{value}')</c>).
    /// A quote in either operand is doubled (OData escaping), though neither holds one today.
    /// </summary>
    internal static string BuildSendTagFilter(string sendTag) =>
        $"singleValueExtendedProperties/Any(ep: ep/id eq '{SendTagPropertyId.Replace("'", "''")}' and ep/value eq '{sendTag.Replace("'", "''")}')";

    /// <summary>
    /// Ontology task 243 (DI-184, #3414): the waits between the Sent Items lookup's attempts, used only while it misses. Graph
    /// answers a send with 202 once the message is a draft; it reaches Sent Items after transport takes it (Microsoft Learn,
    /// "Overview of the Microsoft Graph send mail process", steps 1 and 4), which a lookup 0.2 s after the 202 does not wait for.
    /// Three attempts, 2.5 s of waiting at most.
    /// </summary>
    internal static readonly TimeSpan[] SentItemsRetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1.5)];

    /// <summary>
    /// The capture's time budget, measured from its first lookup: a repeat starts only if its wait still ends inside the budget, so
    /// slow lookups cannot stretch the request past it (the decision commit route's latency is tracked, ISS-010 #3184).
    /// </summary>
    internal static readonly TimeSpan SentItemsCaptureBudget = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Locates the just-sent message in Sent Items by the one-use tag it was sent with and returns its Internet-Message-Id.
    /// Task 243 (D-239): the tag, not the subject, picks the message, so two same-subject sends each find their own id. FAIL SAFE: if
    /// Graph or Exchange drops the tag, nothing matches and the result is null with one warning; there is no subject fallback, so
    /// another message's id is never returned. Best-effort — any failure is logged and swallowed, returning null.
    /// Task 243 (DI-184, #3414): the message reaches Sent Items after Graph's 202, so a lookup that finds nothing is repeated, after
    /// each of <see cref="SentItemsRetryDelays"/>, while the wait still ends inside <see cref="SentItemsCaptureBudget"/> counted
    /// from the first lookup. A Graph error is not a miss: it ends the capture at once, with no wait. A capture that finds nothing
    /// logs one warning, not one per attempt.
    /// (Relocated from CommunicationService.TryStampInternetMessageIdAsync and since changed: task 214 fixed its query, task 243 made it
    /// retry and match on a per-send tag. The Dataverse stamp itself remains in CommunicationService as channel-agnostic persistence.)
    /// </summary>
    private async Task<string?> TryCaptureInternetMessageIdAsync(
        GraphServiceClient graphClient,
        bool userMode,
        string senderEmail,
        string sendTag,
        string correlationId,
        CancellationToken ct)
    {
        try
        {
            var filter = BuildSendTagFilter(sendTag);
            var captureStarted = _timeProvider.GetTimestamp();

            for (var attempt = 0; ; attempt++)
            {
                var internetMessageId = await LookupSentItemsAsync(graphClient, userMode, senderEmail, filter, ct);
                if (!string.IsNullOrWhiteSpace(internetMessageId))
                {
                    if (attempt > 0)
                    {
                        _logger.LogInformation(
                            "Internet-Message-Id found in Sent Items after {Attempts} lookups | CorrelationId: {CorrelationId}",
                            attempt + 1, correlationId);
                    }

                    return internetMessageId;
                }

                if (attempt >= SentItemsRetryDelays.Length)
                    break;

                var delay = SentItemsRetryDelays[attempt];
                if (_timeProvider.GetElapsedTime(captureStarted) + delay > SentItemsCaptureBudget)
                    break;

                await Task.Delay(delay, _timeProvider, ct);
            }

            _logger.LogWarning(
                "Internet-Message-Id not found in Sent Items (send tag); reply-thread closure may be impaired | CorrelationId: {CorrelationId}",
                correlationId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Internet-Message-Id capture failed (non-fatal) | CorrelationId: {CorrelationId}",
                correlationId);
            return null;
        }
    }

    /// <summary>
    /// One Sent Items read for the just-sent message: its Internet-Message-Id, or null when no row carries the tag. The filter stands
    /// alone, as in every Learn example; there is no <c>$orderby</c> (one tag matches one message) and <c>$top</c> is 1.
    /// </summary>
    private static async Task<string?> LookupSentItemsAsync(
        GraphServiceClient graphClient,
        bool userMode,
        string senderEmail,
        string filter,
        CancellationToken ct)
    {
        List<Message>? messages;
        if (userMode)
        {
            var page = await graphClient.Me.MailFolders["sentitems"].Messages.GetAsync(rc =>
            {
                rc.QueryParameters.Filter = filter;
                rc.QueryParameters.Select = new[] { "internetMessageId" };
                rc.QueryParameters.Top = 1;
            }, ct);
            messages = page?.Value;
        }
        else
        {
            var page = await graphClient.Users[senderEmail].MailFolders["sentitems"].Messages.GetAsync(rc =>
            {
                rc.QueryParameters.Filter = filter;
                rc.QueryParameters.Select = new[] { "internetMessageId" };
                rc.QueryParameters.Top = 1;
            }, ct);
            messages = page?.Value;
        }

        return messages?.FirstOrDefault()?.InternetMessageId;
    }
}
