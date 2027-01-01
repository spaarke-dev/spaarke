using System.Text.Encodings.Web;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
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

    /// <summary>The Return and Record stages moved the request to Returned, and the run finished without documents by an administrator's
    /// decision (<see cref="IntakeRunState.WithoutDocuments"/>). The email says so instead of the stage's ordinary sentence.</summary>
    public const string ReturnWithoutDocuments = "return-without-documents";

    /// <summary>The Return and Record stages moved the request to Returned, and the run had nothing to return
    /// (<see cref="IntakePersistedOutputs.NothingToReturn"/>). The email says so, in every channel: no door sends a message of its own.
    /// A Front Door or email requester gets it without the opt-in (<see cref="IntakeStatusNotifier"/>).</summary>
    public const string ReturnNothing = "return-nothing";

    /// <summary>A rejection moved the request back to In review. A run is rejected at most once (the rejection ends it), so the run id is the cycle.</summary>
    public const string Reject = "reject";
}

/// <summary>One stage change of a request, after it was written: ids and a name only.</summary>
public sealed record IntakeStageChange(Guid RequestId, Guid RunId, int Stage, string CycleKey);

/// <summary>What <see cref="IntakeStatusNotifier.OnStageChangedAsync"/> did.</summary>
public enum IntakeStatusEmailOutcome
{
    /// <summary>Nothing to send: the kill switch is off, the request has not opted in (and the email needs it), or the stage has no email.</summary>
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

    /// <summary>
    /// The email could not be sent because of a fault before the send: this try sent nothing, and another try may send it. Given only at those
    /// places, never derived from the failure's code (<see cref="IntakeStatusNotifier.Codes.Unavailable"/> also stands for a missing mailbox).
    /// </summary>
    FailedBeforeSend = 4,
}

/// <summary>
/// The requester's status email (spaarke-intake-pipeline-r1 task 020, FR-12): ONE email per stage transition, from the shared legal
/// mailbox, app-only, threaded, and only when the kill switch is on and the request's "send email updates" is on (with the one exception below).
/// </summary>
/// <remarks>
/// <para><b>The one email without the opt-in (owner 2026-12-31).</b> A Front Door or email request whose run had nothing to return
/// (<see cref="IntakeStatusCycles.ReturnNothing"/>) is always answered: no other message tells that requester their report was processed.
/// The kill switch, the recipient, the marker and the fixed text apply to it as to every other.</para>
/// <para><b>Who calls it.</b> Only <see cref="IntakeRunStore"/>, from ONE private helper after each successful request-stage write (the
/// store is the single owner of the stage, ADR-002). It is never called inside a transaction. A source-scan test pins this.</para>
/// <para><b>Marker before send (ADR-004).</b> The marker <c>intake-status:{runId}:{stage}:{cycleKey}</c> is claimed atomically BEFORE the
/// send (<see cref="IScheduledJobLease"/>: Redis <c>SET NX PX</c>, never check-then-set), and kept for <see cref="MarkerRetention"/>. A
/// held marker sends nothing. After the marker at most one email goes out for that transition: the one resend is of a reply that provably
/// did not go out (the caller records admin attention for a send that fails). A store that cannot be reached fails closed: nothing is sent.</para>
/// <para><b>Send path (ADR-045).</b> <see cref="CommunicationService.SendAsync"/> with <see cref="SendMode.SharedMailbox"/> and no HTTP
/// context; never <c>SendMode.User</c>, never Graph directly. To is the requester alone (the request's <c>sprk_requestedby</c> contact; no
/// address means no send); no Cc or Bcc. The email is a reply under the request's EARLIEST usable communication (its originating mail, or
/// else the first status email, both regarding the request and held by the sending mailbox), so every status email of a request lands in
/// one thread; with no usable parent it is sent unthreaded. A reply that provably did not go out (Graph refused or failed before the send,
/// or the mailbox no longer holds the parent) is sent once more as a new message, stored in the parent's Spaarke thread as the reply would
/// have been, after the opt-in and the address were read again. A reply whose outcome is unknown is never followed by a second email.</para>
/// <para><b>Content (ADR-015).</b> The subject and body are built only from fixed text per stage change, the request number and a link. No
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

    internal const string RequestRequestedBy = IntakeRequesterThread.RequestedByColumn;
    internal const string RequestNumber = IntakeRequesterThread.RequestNumberColumn;
    internal const string RequestCorrelation = "sprk_correlationid";

    /// <summary>Why an email could not be sent: stable codes for the run's admin-attention text. Closed set.</summary>
    public static class Codes
    {
        public const string NoRecipient = "intake.status_email_no_recipient";
        public const string Unavailable = IntakeRunCodes.StatusEmailUnavailable;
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

    /// <summary>The fixed status sentence of a stage change: the stage's own, or the one of a run that returned no documents.</summary>
    private static string? StatusText(IntakeStageChange change) => change switch
    {
        { Stage: IntakeRequestStages.Returned, CycleKey: IntakeStatusCycles.ReturnWithoutDocuments } => IntakeDoorReturnBase.WithoutDocumentsText,
        { Stage: IntakeRequestStages.Returned, CycleKey: IntakeStatusCycles.ReturnNothing } => IntakeDoorReturnBase.NothingToReturnText,
        _ => StatusText(change.Stage),
    };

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
    /// failure is the <see cref="IntakeStatusEmailOutcome.Failed"/> or <see cref="IntakeStatusEmailOutcome.FailedBeforeSend"/> outcome with a
    /// code. Every call reads the switch, the opt-in and the recipient anew.
    /// </summary>
    public virtual async Task<(IntakeStatusEmailOutcome Outcome, string? FailureCode)> OnStageChangedAsync(IntakeStageChange change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        var settings = _options.CurrentValue.StatusEmails;
        if (!settings.Enabled || StatusText(change) is not { } statusText)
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
            return FailBeforeSend(change, "the request could not be read", ex);
        }

        if (!MayEmail(request, change))
        {
            return (IntakeStatusEmailOutcome.NotSent, null);
        }

        // The email door's Return replies to the requester with the documents (task 043): that email says the request was returned.
        // A run with nothing to return has no such reply, so this email is the one that tells them.
        if (change.Stage == IntakeRequestStages.Returned
            && change.CycleKey != IntakeStatusCycles.ReturnNothing
            && request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel)?.Value == IntakeChannels.Email)
        {
            return (IntakeStatusEmailOutcome.NotSent, null);
        }

        string? recipient;
        IntakeRequesterThread.Parent? parent = null;
        string? mailbox = null;
        try
        {
            recipient = await IntakeRequesterThread.ResolveRecipientAsync(_entities, request, ct).ConfigureAwait(false);
            if (recipient is not null)
            {
                // The mailbox the email goes out from, resolved the way the send resolves it (the default approved sender), so the thread
                // parent is judged against the same mailbox the email is sent as.
                mailbox = IntakeRequesterThread.ResolveMailbox(_senders);
                parent = mailbox is null ? null : await IntakeRequesterThread.ResolveThreadParentAsync(
                    _entities, change.RequestId, request.GetAttributeValue<EntityReference>(IntakeRequestSubmitService.RequestCommunication)?.Id, mailbox, recipient, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return FailBeforeSend(change, "the recipient or thread could not be read", ex);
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
            return FailBeforeSend(change, "the marker could not be claimed; nothing was sent", ex);
        }

        var reference = IntakeRequesterThread.Reference(request.GetAttributeValue<string>(RequestNumber), change.RequestId);
        var link = BuildLink(settings, request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel)?.Value, change.RequestId);
        var email = new SendCommunicationRequest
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
            InReplyToMessageId = parent?.MessageId,
            ReplyParentSetByServer = parent is not null,
        };
        try
        {
            try
            {
                await _communications.SendAsync(email, httpContext: null, ct).ConfigureAwait(false);
            }
            catch (SdapProblemException problem) when (parent is not null && EmailReturn.SendProvablyDidNotGoOut(problem))
            {
                // The failed reply can take half a minute, so the opt-in and the address are read again: no email that needs the opt-in when
                // updates were turned off meanwhile, and none to an address that is no longer the one read before.
                var now = await _entities.RetrieveAsync(
                    IntakeRunStore.RequestEntity, change.RequestId, [RequestSendEmailUpdates, IntakeRunStore.RequestChannel, RequestRequestedBy], ct).ConfigureAwait(false);
                if (!MayEmail(now, change))
                {
                    return (IntakeStatusEmailOutcome.NotSent, null);
                }

                if (!string.Equals(recipient, await IntakeRequesterThread.ResolveRecipientAsync(_entities, now, ct).ConfigureAwait(false), StringComparison.OrdinalIgnoreCase))
                {
                    return Fail(change, Codes.SendFailed, "the reply was not sent and the requester's address changed meanwhile", null);
                }

                // Nothing went out, so the marker's one email is still owed: sent once, as a new message with the same content. It names the
                // parent's thread, so its row takes that thread and the thread's rules, as the reply's row would have.
                _logger.LogWarning(
                    "Intake status email: request {RequestId} run {RunId} stage {Stage}: the threaded reply was not sent ({ProblemCode}); sending it unthreaded",
                    change.RequestId, change.RunId, change.Stage, problem.Code);
                var threadId = parent.ThreadId;
                parent = null;
                await _communications.SendAsync(
                    email with { InReplyToMessageId = null, ReplyParentSetByServer = false, ThreadId = threadId }, httpContext: null, ct)
                    .ConfigureAwait(false);
            }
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

    /// <summary>Whether this change is emailed: the requester opted in, or it is the answer a Front Door or email requester always gets.</summary>
    private static bool MayEmail(Entity request, IntakeStageChange change) =>
        request.GetAttributeValue<bool?>(RequestSendEmailUpdates) == true
        || (change is { Stage: IntakeRequestStages.Returned, CycleKey: IntakeStatusCycles.ReturnNothing }
            && request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel)?.Value is IntakeChannels.FrontDoor or IntakeChannels.Email);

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

    private (IntakeStatusEmailOutcome, string?) FailBeforeSend(IntakeStageChange change, string what, Exception ex) =>
        (IntakeStatusEmailOutcome.FailedBeforeSend, Fail(change, Codes.Unavailable, what, ex).Item2);

    private (IntakeStatusEmailOutcome, string?) Fail(IntakeStageChange change, string code, string what, Exception? ex)
    {
        // Ids and codes only (ADR-015): the exception type, never its message (it can quote a row or an address).
        _logger.LogWarning(
            "Intake status email: request {RequestId} run {RunId} stage {Stage}: {What} ({ReasonCode}, {ExceptionType})",
            change.RequestId, change.RunId, change.Stage, what, code, ex?.GetType().Name ?? "none");
        return (IntakeStatusEmailOutcome.Failed, code);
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
