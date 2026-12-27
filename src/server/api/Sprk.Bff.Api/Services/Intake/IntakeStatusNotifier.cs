using System.Net.Mail;
using System.Text.Encodings.Web;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The names that tell one entry of a request into a stage from another within a run (task 020). Part of the status email's marker key
/// (<c>intake-status:{runId}:{stage}:{cycleKey}</c>): the same transition redelivered or resumed carries the same key, and a run that
/// genuinely enters a stage again carries another. The orchestrator's own writes happen at most once per run (each is guarded by the run's
/// stored state), so the run id with the transition's name is the cycle; the two writes made outside the orchestrator carry the id that
/// already separates their cycles (the triage review's key, and the one rejection a run can have).
/// </summary>
public static class IntakeStatusCycles
{
    /// <summary>Receive moved the request to In review.</summary>
    public const string Receive = "receive";

    /// <summary>The triage step (or the engine-fail path) moved the request to Needs triage.</summary>
    public const string Triage = "triage";

    /// <summary>The Approve slot moved the request to Awaiting approval.</summary>
    public const string Approve = "approve";

    /// <summary>The Return and Record stages moved the request to Returned.</summary>
    public const string Return = "return";

    /// <summary>A rejection moved the request back to In review. A run is rejected at most once (the rejection ends it), so the run id is the cycle.</summary>
    public const string Reject = "reject";
}

/// <summary>One stage change of a request, after it was written: ids and a name only.</summary>
public sealed record IntakeStageChange(Guid RequestId, Guid RunId, int Stage, string CycleKey);

/// <summary>What <see cref="IntakeStatusNotifier.OnStageChangedAsync"/> did.</summary>
public enum IntakeStatusEmailOutcome
{
    /// <summary>Nothing to send: the kill switch is off, the request has not opted in, or the stage has no email.</summary>
    NotSent = 0,

    /// <summary>One email was handed to the shared-mailbox send.</summary>
    Sent = 1,

    /// <summary>The marker of this transition was already claimed: nothing was sent (a redelivery).</summary>
    AlreadySent = 2,

    /// <summary>
    /// The email could not be sent. <see cref="IntakeStatusNotifier.OnStageChangedAsync"/> never throws for it: the caller records admin
    /// attention. After the marker was claimed the email is never sent again for the same transition.
    /// </summary>
    Failed = 3,
}

/// <summary>
/// The requester's status email (spaarke-intake-pipeline-r1 task 020, FR-12): ONE email per stage transition, from the shared legal
/// mailbox, app-only, threaded, and only when the request's "send email updates" is on and the kill switch is on.
/// </summary>
/// <remarks>
/// <para><b>Who calls it.</b> Only <see cref="IntakeRunStore"/>, from ONE private helper after each successful request-stage write (the
/// store is the single owner of the stage, ADR-002). It is never called inside a transaction. A source-scan test pins this.</para>
/// <para><b>Marker before send (ADR-004).</b> The marker <c>intake-status:{runId}:{stage}:{cycleKey}</c> is claimed atomically BEFORE the
/// send (<see cref="IScheduledJobLease"/>: Redis <c>SET NX PX</c>, never check-then-set), and kept for <see cref="MarkerRetention"/>. A
/// held marker sends nothing. A send that fails after the marker never sends again for that transition (at-most-once; the caller
/// records admin attention). A store that cannot be reached fails closed: nothing is sent.</para>
/// <para><b>Send path (ADR-045).</b> <see cref="CommunicationService.SendAsync"/> with <see cref="SendMode.SharedMailbox"/> and no HTTP
/// context; never <c>SendMode.User</c>, never Graph directly. To is the requester alone (the request's <c>sprk_requestedby</c> contact; no
/// address means no send); no Cc or Bcc. The email is a reply under the request's EARLIEST usable communication (its originating mail, or
/// else the first status email, both regarding the request and held by the sending mailbox), so every status email of a request lands in
/// one thread; with no usable parent it is sent unthreaded.</para>
/// <para><b>Content (ADR-015).</b> The subject and body are built only from fixed text per stage, the request number and a link. No
/// request, run or document text can reach them: the builder takes no free text. Logs carry ids and codes only.</para>
/// <para>§11: <i>Existing</i> - <see cref="CommunicationService"/> (the send) and <see cref="IScheduledJobLease"/> (the atomic claim).
/// <i>Extension</i> - neither knows when an intake request should be told or what it is told; the send is composed unchanged.
/// <i>Cost of doing nothing</i> - opted-in requesters get no update when their request moves (FR-12).</para>
/// </remarks>
public class IntakeStatusNotifier
{
    /// <summary>How long a transition's marker is kept: past any redelivery or re-drive window of a run.</summary>
    internal static readonly TimeSpan MarkerRetention = TimeSpan.FromDays(30);

    /// <summary>The request's column for the requester's choice (task 010).</summary>
    internal const string RequestSendEmailUpdates = "sprk_sendemailupdates";

    internal const string RequestRequestedBy = "sprk_requestedby";
    internal const string RequestNumber = "sprk_servicerequestnumber";
    internal const string RequestCorrelation = "sprk_correlationid";

    private const string ContactEntity = "contact";
    private const string CommunicationEntity = "sprk_communication";
    private const string CommunicationRegardingRequest = "sprk_regardingservicerequest";

    /// <summary>The most communications of one request read to find its thread parent (a request has a handful).</summary>
    private const int MaxParentCandidates = 50;

    /// <summary>Why an email could not be sent: stable codes for the run's admin-attention text. Closed set.</summary>
    public static class Codes
    {
        public const string NoRecipient = "intake.status_email_no_recipient";
        public const string Unavailable = "intake.status_email_unavailable";
        public const string SendFailed = "intake.status_email_send_failed";
    }

    private readonly IGenericEntityService _entities;
    private readonly CommunicationService _communications;
    private readonly ApprovedSenderValidator _senders;
    private readonly IScheduledJobLease _markers;
    private readonly IOptionsMonitor<IntakePipelineOptions> _options;
    private readonly ILogger<IntakeStatusNotifier> _logger;

    public IntakeStatusNotifier(
        IGenericEntityService entities,
        CommunicationService communications,
        ApprovedSenderValidator senders,
        IScheduledJobLease markers,
        IOptionsMonitor<IntakePipelineOptions> options,
        ILogger<IntakeStatusNotifier> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _communications = communications ?? throw new ArgumentNullException(nameof(communications));
        _senders = senders ?? throw new ArgumentNullException(nameof(senders));
        _markers = markers ?? throw new ArgumentNullException(nameof(markers));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The fixed status sentence of a stage, or null when the stage has no status email. The ONLY text of the body besides the number and link.</summary>
    internal static string? StatusText(int stage) => stage switch
    {
        IntakeRequestStages.InReview => "Your request is now in review.",
        IntakeRequestStages.NeedsTriage => "Your request is waiting for the legal team to look at it.",
        IntakeRequestStages.AwaitingApproval => "Your request is waiting for attorney approval.",
        IntakeRequestStages.Returned => "Your request has been completed and returned to you.",
        IntakeRequestStages.Closed => "Your request has been closed.",
        _ => null,
    };

    /// <summary>
    /// Tells the requester about one stage change that was just written. Never throws (except for the caller's own cancellation): a
    /// failure is the <see cref="IntakeStatusEmailOutcome.Failed"/> outcome with a code in <paramref name="failureCode"/>.
    /// </summary>
    public virtual async Task<(IntakeStatusEmailOutcome Outcome, string? FailureCode)> OnStageChangedAsync(IntakeStageChange change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        var settings = _options.CurrentValue.StatusEmails;
        if (!settings.Enabled || StatusText(change.Stage) is not { } statusText)
        {
            return (IntakeStatusEmailOutcome.NotSent, null);
        }

        // Everything that can fail before the marker is read first, so a request that cannot be told never burns its marker.
        Entity request;
        try
        {
            request = await _entities.RetrieveAsync(
                IntakeRunStore.RequestEntity, change.RequestId,
                [RequestSendEmailUpdates, IntakeRunStore.RequestChannel, RequestRequestedBy, RequestNumber, RequestCorrelation,
                    IntakeRequestSubmitService.RequestCommunication],
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Fail(change, Codes.Unavailable, "the request could not be read", ex);
        }

        if (request.GetAttributeValue<bool?>(RequestSendEmailUpdates) != true)
        {
            return (IntakeStatusEmailOutcome.NotSent, null);
        }

        string? recipient;
        string? parent = null;
        string? mailbox = null;
        try
        {
            recipient = await ResolveRecipientAsync(request, ct).ConfigureAwait(false);
            if (recipient is not null)
            {
                // The mailbox the email goes out from, resolved the way the send resolves it (the default approved sender), so the thread
                // parent is judged against the same mailbox the email is sent as.
                var sender = _senders.Resolve(null);
                mailbox = sender.IsValid ? sender.Email : null;
                parent = mailbox is null ? null : await ResolveThreadParentAsync(
                    change.RequestId, request.GetAttributeValue<EntityReference>(IntakeRequestSubmitService.RequestCommunication)?.Id, mailbox, recipient, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Fail(change, Codes.Unavailable, "the recipient or thread could not be read", ex);
        }

        if (recipient is null)
        {
            return Fail(change, Codes.NoRecipient, "the request has no requester address", null);
        }

        if (mailbox is null)
        {
            return Fail(change, Codes.Unavailable, "no approved sender mailbox is configured", null);
        }

        // The marker, BEFORE the send, atomic (SET NX): a held marker is a redelivery and sends nothing; an unreachable store sends nothing.
        var markerKey = MarkerKey(change);
        try
        {
            var grant = await _markers.TryAcquireAsync(markerKey, occurrenceUtc: null, MarkerRetention, ct).ConfigureAwait(false);
            if (grant.Status != ScheduledJobLeaseStatus.Granted)
            {
                _logger.LogInformation(
                    "Intake status email: request {RequestId} run {RunId} stage {Stage}: already claimed; nothing is sent",
                    change.RequestId, change.RunId, change.Stage);
                return (IntakeStatusEmailOutcome.AlreadySent, null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Fail(change, Codes.Unavailable, "the marker could not be claimed; nothing was sent", ex);
        }

        var number = request.GetAttributeValue<string>(RequestNumber);
        var reference = string.IsNullOrWhiteSpace(number) ? change.RequestId.ToString("N")[..8] : number.Trim();
        var link = BuildLink(settings, request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel)?.Value, change.RequestId);
        try
        {
            await _communications.SendAsync(
                new SendCommunicationRequest
                {
                    To = [recipient],
                    Subject = $"Request {reference}: status update",
                    Body = BuildBody(statusText, reference, link),
                    BodyFormat = BodyFormat.HTML,
                    SendMode = SendMode.SharedMailbox,
                    FromMailbox = mailbox,
                    CommunicationType = CommunicationType.Email,
                    CorrelationId = request.GetAttributeValue<string>(RequestCorrelation),
                    Associations = [new CommunicationAssociation { EntityType = IntakeRunStore.RequestEntity, EntityId = change.RequestId }],
                    InReplyToMessageId = parent,
                    ReplyParentSetByServer = parent is not null,
                },
                httpContext: null,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The marker is claimed and the outcome may be ambiguous: this transition is never sent again (at-most-once).
            return Fail(change, Codes.SendFailed, "the email was not sent after its marker was claimed", ex);
        }

        _logger.LogInformation(
            "Intake status email: request {RequestId} run {RunId} stage {Stage}: sent ({Threaded})",
            change.RequestId, change.RunId, change.Stage, parent is null ? "new thread" : "threaded");
        return (IntakeStatusEmailOutcome.Sent, null);
    }

    /// <summary>
    /// Claims the marker of a transition WITHOUT sending: used when a write left the request's stage unchanged (a new run's Receive writing
    /// In review over the In review a rejection already told the requester about). The requester was told once for that stage already, so
    /// neither the write nor its redelivery may email. Never throws; an unreachable marker store is logged (the worst case is the one
    /// repeat email this call exists to avoid, never a lost one).
    /// </summary>
    public virtual async Task SuppressAsync(IntakeStageChange change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        try
        {
            await _markers.TryAcquireAsync(MarkerKey(change), occurrenceUtc: null, MarkerRetention, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Intake status email: request {RequestId} run {RunId} stage {Stage}: the marker of an unchanged stage could not be claimed ({ExceptionType})",
                change.RequestId, change.RunId, change.Stage, ex.GetType().Name);
        }
    }

    /// <summary>The marker of one transition:<c>intake-status:{runId}:{stage}:{cycleKey}</c> (task 020).</summary>
    internal static string MarkerKey(IntakeStageChange change) => $"intake-status:{change.RunId:N}:{change.Stage}:{change.CycleKey}";

    private (IntakeStatusEmailOutcome, string?) Fail(IntakeStageChange change, string code, string what, Exception? ex)
    {
        // Ids and codes only (ADR-015): the exception type, never its message (it can quote a row or an address).
        _logger.LogWarning(
            "Intake status email: request {RequestId} run {RunId} stage {Stage}: {What} ({ReasonCode}, {ExceptionType})",
            change.RequestId, change.RunId, change.Stage, what, code, ex?.GetType().Name ?? "none");
        return (IntakeStatusEmailOutcome.Failed, code);
    }

    /// <summary>
    /// The requester's address: the <c>sprk_requestedby</c> contact's <c>emailaddress1</c>. Null when the request has no such contact or it
    /// has no usable address (no send then, and no marker is used). <c>sprk_servicerequest</c> has no creator-person column, so there is no
    /// second source.
    /// </summary>
    private async Task<string?> ResolveRecipientAsync(Entity request, CancellationToken ct)
    {
        if (request.GetAttributeValue<EntityReference>(RequestRequestedBy) is { Id: var contactId } && contactId != Guid.Empty)
        {
            var contact = await _entities.RetrieveAsync(ContactEntity, contactId, ["emailaddress1"], ct).ConfigureAwait(false);
            return Usable(contact.GetAttributeValue<string>("emailaddress1"));
        }

        return null;
    }

    private static string? Usable(string? address) =>
        !string.IsNullOrWhiteSpace(address) && MailAddress.TryCreate(address.Trim(), out var parsed) && parsed.Address == address.Trim()
            ? parsed.Address
            : null;

    /// <summary>
    /// The message the status email replies to: the Internet-Message-Id of the earliest communication regarding the request that is a USABLE
    /// parent, else null (the email is then sent unthreaded). Usable means all of: an Email; explicitly not internal-only (a reply quotes its
    /// parent to the requester, so a parent that is internal-only, or whose flag is unknown, is never one); sent or received by
    /// <paramref name="mailbox"/> (the shared mailbox the status email goes out from, so the reply is a message that mailbox holds); the
    /// requester (<paramref name="recipient"/>) sent it or received it (From, To or Cc), so the requester already holds the conversation the
    /// reply joins and its topic (an email between the mailbox and a third party is never a parent: the status email would thread under it
    /// and carry its conversation topic to the requester; an earlier status email qualifies, since it went To the requester); and it has
    /// an Internet-Message-Id. The Graph id is never used: a BFF send stores its correlation id there, not a message id.
    /// </summary>
    private async Task<string?> ResolveThreadParentAsync(
        Guid requestId, Guid? cameInBy, string mailbox, string recipient, CancellationToken ct)
    {
        string[] columns =
        [
            "sprk_internetmessageid", "sprk_communicationtype", "sprk_isinternalonly", "sprk_direction", "sprk_from", "sprk_to",
            "sprk_cc", "sprk_deliveredmailboxes", "createdon",
        ];
        var query = new QueryExpression(CommunicationEntity)
        {
            ColumnSet = new ColumnSet(columns),
            TopCount = MaxParentCandidates,
        };
        query.Criteria.AddCondition(CommunicationRegardingRequest, ConditionOperator.Equal, requestId);
        query.Orders.Add(new OrderExpression("createdon", OrderType.Ascending));
        var found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var candidates = found.Entities.ToList();
        if (cameInBy is { } email && candidates.All(row => row.Id != email))
        {
            // Task 040: an email that started its request is not filed on it; the request names it. The same rules decide whether it may
            // be the parent. Asked first: it is the oldest message of the conversation.
            // Read by query: an email deleted since is no candidate, not a fault that stops the status email.
            var origin = new QueryExpression(CommunicationEntity) { ColumnSet = new ColumnSet(columns), TopCount = 1 };
            origin.Criteria.AddCondition("sprk_communicationid", ConditionOperator.Equal, email);
            candidates.InsertRange(0, (await _entities.RetrieveMultipleAsync(origin, ct).ConfigureAwait(false)).Entities);
        }

        foreach (var row in candidates)
        {
            if (row.GetAttributeValue<OptionSetValue>("sprk_communicationtype")?.Value == (int)CommunicationType.Email
                && row.GetAttributeValue<bool?>("sprk_isinternalonly") == false
                && !string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("sprk_internetmessageid"))
                && IsOfMailbox(row, mailbox)
                && InvolvesRequester(row, recipient))
            {
                return row.GetAttributeValue<string>("sprk_internetmessageid")!.Trim();
            }
        }

        return null;
    }

    private static IEnumerable<string> Addresses(string? list) =>
        (list ?? string.Empty).Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>True when the row was sent by <paramref name="mailbox"/>, or sent to it, or delivered to it (a received copy).</summary>
    private static bool IsOfMailbox(Entity row, string mailbox)
    {
        bool Is(string address) => string.Equals(address, mailbox, StringComparison.OrdinalIgnoreCase);
        return Addresses(row.GetAttributeValue<string>("sprk_from")).Any(Is)
            || Addresses(row.GetAttributeValue<string>("sprk_to")).Any(Is)
            || Addresses(row.GetAttributeValue<string>("sprk_deliveredmailboxes")).Any(Is);
    }

    /// <summary>True when <paramref name="requester"/> sent the row or received it openly (From, To or Cc).</summary>
    private static bool InvolvesRequester(Entity row, string requester)
    {
        bool Is(string address) => string.Equals(address, requester, StringComparison.OrdinalIgnoreCase);
        return Addresses(row.GetAttributeValue<string>("sprk_from")).Any(Is)
            || Addresses(row.GetAttributeValue<string>("sprk_to")).Any(Is)
            || Addresses(row.GetAttributeValue<string>("sprk_cc")).Any(Is);
    }

    private static string? BuildLink(IntakeStatusEmailOptions settings, int? channel, Guid requestId)
    {
        var template = channel == IntakeChannels.FrontDoor ? settings.FrontDoorRequestUrlTemplate : settings.ConsoleRequestUrlTemplate;
        if (string.IsNullOrWhiteSpace(template))
        {
            return null;
        }

        var url = template.Replace("{requestId}", requestId.ToString("D"), StringComparison.OrdinalIgnoreCase);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : null;
    }

    /// <summary>The body: the fixed stage sentence, the request number and a link. The only inputs are those three; each is encoded.</summary>
    internal static string BuildBody(string statusText, string reference, string? link)
    {
        var encoder = HtmlEncoder.Default;
        var text = $"<p>{encoder.Encode(statusText)}</p><p>Request: {encoder.Encode(reference)}</p>";
        return link is null ? text : $"{text}<p><a href=\"{encoder.Encode(link)}\">View your request</a></p>";
    }
}
