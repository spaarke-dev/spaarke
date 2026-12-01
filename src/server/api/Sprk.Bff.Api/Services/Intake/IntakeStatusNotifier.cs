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
/// context; never <c>SendMode.User</c>, never Graph directly. To is the requester alone (the request's <c>sprk_requestedby</c> contact, else
/// the creator's user); no Cc or Bcc. The email is a reply under the request's EARLIEST communication (its originating mail, or else the
/// first status email, both regarding the request), so every status email of a request lands in one thread.</para>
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

    private const string CreatedByPerson = "sprk_createdbyperson";
    private const string ContactEntity = "contact";
    private const string UserEntity = "systemuser";
    private const string CommunicationEntity = "sprk_communication";
    private const string CommunicationRegardingRequest = "sprk_regardingservicerequest";

    /// <summary>Why an email could not be sent: stable codes for the run's admin-attention text. Closed set.</summary>
    public static class Codes
    {
        public const string NoRecipient = "intake.status_email_no_recipient";
        public const string Unavailable = "intake.status_email_unavailable";
        public const string SendFailed = "intake.status_email_send_failed";
    }

    private readonly IGenericEntityService _entities;
    private readonly CommunicationService _communications;
    private readonly IScheduledJobLease _markers;
    private readonly IOptionsMonitor<IntakePipelineOptions> _options;
    private readonly ILogger<IntakeStatusNotifier> _logger;

    public IntakeStatusNotifier(
        IGenericEntityService entities,
        CommunicationService communications,
        IScheduledJobLease markers,
        IOptionsMonitor<IntakePipelineOptions> options,
        ILogger<IntakeStatusNotifier> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _communications = communications ?? throw new ArgumentNullException(nameof(communications));
        _markers = markers ?? throw new ArgumentNullException(nameof(markers));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The value of "send email updates" a new request takes from its door (FR-12 d; spec Assumptions): ON for the Email channel, OFF for
    /// Front Door, Console and Copilot (the Copilot default is an open owner question: it stays OFF until the owner decides). A door sets
    /// the column from this at create; the column's own default never decides.
    /// </summary>
    public static bool DefaultSendEmailUpdates(int? channel) => channel == IntakeChannels.Email;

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
                [RequestSendEmailUpdates, IntakeRunStore.RequestChannel, RequestRequestedBy, CreatedByPerson, RequestNumber, RequestCorrelation],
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
        string? parent;
        try
        {
            recipient = await ResolveRecipientAsync(request, ct).ConfigureAwait(false);
            parent = recipient is null ? null : await ResolveThreadParentAsync(change.RequestId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Fail(change, Codes.Unavailable, "the recipient or thread could not be read", ex);
        }

        if (recipient is null)
        {
            return Fail(change, Codes.NoRecipient, "the request has no requester address", null);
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

    /// <summary>The marker of one transition: <c>intake-status:{runId}:{stage}:{cycleKey}</c> (task 020).</summary>
    internal static string MarkerKey(IntakeStageChange change) => $"intake-status:{change.RunId:N}:{change.Stage}:{change.CycleKey}";

    private (IntakeStatusEmailOutcome, string?) Fail(IntakeStageChange change, string code, string what, Exception? ex)
    {
        // Ids and codes only (ADR-015): the exception type, never its message (it can quote a row or an address).
        _logger.LogWarning(
            "Intake status email: request {RequestId} run {RunId} stage {Stage}: {What} ({ReasonCode}, {ExceptionType})",
            change.RequestId, change.RunId, change.Stage, what, code, ex?.GetType().Name ?? "none");
        return (IntakeStatusEmailOutcome.Failed, code);
    }

    /// <summary>The requester's address: the <c>sprk_requestedby</c> contact's, else the creating user's. Null when neither has a usable address.</summary>
    private async Task<string?> ResolveRecipientAsync(Entity request, CancellationToken ct)
    {
        if (request.GetAttributeValue<EntityReference>(RequestRequestedBy) is { Id: var contactId } && contactId != Guid.Empty)
        {
            var contact = await _entities.RetrieveAsync(ContactEntity, contactId, ["emailaddress1"], ct).ConfigureAwait(false);
            if (Usable(contact.GetAttributeValue<string>("emailaddress1")) is { } address)
            {
                return address;
            }
        }

        if (request.GetAttributeValue<EntityReference>(CreatedByPerson) is { Id: var userId } && userId != Guid.Empty)
        {
            var user = await _entities.RetrieveAsync(UserEntity, userId, ["internalemailaddress"], ct).ConfigureAwait(false);
            return Usable(user.GetAttributeValue<string>("internalemailaddress"));
        }

        return null;
    }

    private static string? Usable(string? address) =>
        !string.IsNullOrWhiteSpace(address) && MailAddress.TryCreate(address.Trim(), out var parsed) && parsed.Address == address.Trim()
            ? parsed.Address
            : null;

    /// <summary>
    /// The message the status email replies to: the earliest communication regarding the request (its originating mail for the email door,
    /// otherwise the first status email), as its Internet-Message-Id, else its Graph id. Null when there is none (the first email starts the thread).
    /// </summary>
    private async Task<string?> ResolveThreadParentAsync(Guid requestId, CancellationToken ct)
    {
        var query = new QueryExpression(CommunicationEntity)
        {
            ColumnSet = new ColumnSet("sprk_internetmessageid", "sprk_graphmessageid"),
            TopCount = 1,
        };
        query.Criteria.AddCondition(CommunicationRegardingRequest, ConditionOperator.Equal, requestId);
        query.Orders.Add(new OrderExpression("createdon", OrderType.Ascending));
        var found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var first = found.Entities.FirstOrDefault();
        if (first is null)
        {
            return null;
        }

        var internetId = first.GetAttributeValue<string>("sprk_internetmessageid");
        return !string.IsNullOrWhiteSpace(internetId) ? internetId : NullIfBlank(first.GetAttributeValue<string>("sprk_graphmessageid"));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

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
