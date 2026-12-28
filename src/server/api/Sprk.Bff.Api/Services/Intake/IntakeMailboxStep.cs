using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>One filed email at a monitored mailbox, as the intake step needs it. The address and the files are never logged.</summary>
/// <param name="MailboxId">The <c>sprk_communicationaccount</c> the email arrived at.</param>
/// <param name="CommunicationId">The filed email.</param>
/// <param name="Sender">The From address.</param>
/// <param name="ReceivedAt">When the mailbox received it; null when the message does not say.</param>
/// <param name="AnsweredMessageIds">The message ids it answers, nearest first: In-Reply-To, then References from the newest. Empty: no reply.</param>
/// <param name="IsAutomatic">An automatic reply, a bounce or other machine mail (<see cref="IntakeMailboxStep.IsAutomatic"/>).</param>
/// <param name="BegunBefore">The door began to copy this email, or failed on it, before.</param>
/// <param name="SeenInTime">The email was handed in before it was old, so a late delivery is a resubmit, not an old Inbox.</param>
/// <param name="ReadFilesAsync">Reads the email's files that count (the inbound filter applied). Called only when a run will start.</param>
public sealed record IntakeMail(
    Guid MailboxId, Guid CommunicationId, string? Sender, DateTimeOffset? ReceivedAt, IReadOnlyList<string> AnsweredMessageIds, bool IsAutomatic,
    bool BegunBefore, bool SeenInTime,
    Func<CancellationToken, Task<IReadOnlyList<IntakeMailFile>>> ReadFilesAsync);

/// <summary>What <see cref="IntakeMailboxStep.RunAsync"/> did with one email.</summary>
public enum IntakeMailOutcome
{
    /// <summary>The email door is off, or the mailbox is not an intake mailbox. Nothing was written.</summary>
    NotIntake,

    /// <summary>An automatic email: filed, no request and no run.</summary>
    Automatic,

    /// <summary>The sender is over the daily cap: filed, no request and no run; an administrator sees the Warning and the metric.</summary>
    OverCap,

    /// <summary>Received too long ago (<see cref="IntakeMailboxStep.MaxAge"/>): filed, no request and no run.</summary>
    TooOld,

    /// <summary>One of our own emails: stored as outgoing, or sent from one of our mailboxes. Filed, no request and no run.</summary>
    OwnMail,

    /// <summary>
    /// It is, or may be, under a secure or restricted record, or its filing is not decided, so the door may not copy it. Final: a retry
    /// cannot change it, so a person must act.
    /// </summary>
    ContainerRefused,

    /// <summary>It has an attachment that is not a file (an email, a link to a file). Final: a person must act.</summary>
    AttachmentNotAFile,

    /// <summary>A reply by somebody who was not part of the email it answers. Final: a person must act.</summary>
    ReplyFromOutsider,

    /// <summary>A reply on a request that is closed, returned or inactive. The request is not reopened. Final: a person must act.</summary>
    RequestEnded,

    /// <summary>More files than <see cref="IntakeMailboxStep.MaxFiles"/>. Final: a person must act.</summary>
    TooManyFiles,

    /// <summary>The email, or the one it replies on, is a request of another door: filed, no request and no run.</summary>
    OtherDoorsRequest,

    /// <summary>A new request and its run exist.</summary>
    NewRequest,

    /// <summary>The reply's run exists on the request it answers.</summary>
    ReplyRun,
}

/// <summary>The outcome, and for a refusal the request that may already hold a part of the email: a person must withdraw it.</summary>
public sealed record IntakeMailResult(IntakeMailOutcome Outcome, Guid? LeftRequestId = null)
{
    /// <summary>The email starts nothing by itself and a person must decide what to do with it.</summary>
    public bool NeedsAPerson => Outcome is IntakeMailOutcome.ContainerRefused or IntakeMailOutcome.TooManyFiles
        or IntakeMailOutcome.AttachmentNotAFile or IntakeMailOutcome.ReplyFromOutsider or IntakeMailOutcome.RequestEnded;

    public static implicit operator IntakeMailResult(IntakeMailOutcome outcome) => new(outcome);
}

/// <summary>
/// The email door (spaarke-intake-pipeline-r1 task 040, FR-17, NFR-04): an email at an intake mailbox, from any sender, becomes one
/// Email-channel request and one run; a reply to an email of that request becomes a second run on the same request.
/// </summary>
/// <remarks>
/// <para><b>Placement (ADR-052).</b> A step of the existing <c>IncomingCommunication</c> job, after the email is filed; no new queue, timer or
/// host. It starts the ordinary intake run (ADR-004 job handler).</para>
/// <para><b>Kill switch (ADR-032).</b> <c>IntakePipeline:Doors:Email</c>, off when absent. Off, nothing is read: the mailbox's two intake
/// columns may not exist on the environment.</para>
/// <para><b>Faults throw.</b> The email is already filed. The caller lets a fault reach the job, which retries and in the end dead-letters and
/// tells the administrators; a failed read is never taken for "not an intake mailbox", which would lose a request without a trace.</para>
/// <para><b>Once per email.</b> The request id is a name-based Guid of the communication and the run's pass key names it too, so a redelivery
/// or a run resumed after a crash finds the same rows (<see cref="IntakeRequestSubmitService.SubmitMailAsync"/>).</para>
/// <para><b>ADR-015.</b> Logs and metrics carry ids, codes and a hash of the sender; never the subject, body, a file name or the address.</para>
/// <para>§11: <i>Existing</i> - <see cref="IntakeRequestSubmitService"/> (one signed-in person, one file) does the writing here too.
/// <i>Extension</i> - it cannot own the mailbox, thread and cap rules without every other door carrying them. <i>Cost of doing nothing</i> -
/// mail to an intake mailbox is filed and nobody reviews it (FR-17).</para>
/// </remarks>
public class IntakeMailboxStep
{
    /// <summary>The door's name in <see cref="IntakePipelineOptions.Doors"/>.</summary>
    public const string Door = "Email";

    internal const string MailboxEntity = "sprk_communicationaccount";
    internal const string IsIntakeMailbox = "sprk_isintakemailbox";
    internal const string DefaultRequestType = "sprk_intakedefaultrequesttype";
    internal const string CommunicationEntity = "sprk_communication";
    internal const string CommunicationMessageId = "sprk_internetmessageid";
    internal const string CommunicationRequest = "sprk_regardingservicerequest";
    internal const string CommunicationFrom = "sprk_from";
    internal const string CommunicationDirection = "sprk_direction";
    internal const string CommunicationTo = "sprk_to";
    internal const string CommunicationCc = "sprk_cc";
    internal const string MailboxAddress = "sprk_emailaddress";
    internal const string RunCorrelation = "sprk_correlationid";
    internal const string AttachmentEntity = "sprk_communicationattachment";
    internal const string AttachmentCommunication = "sprk_communication";
    internal const string AttachmentDocument = "sprk_document";
    private const int IncomingDirection = 100000000;

    /// <summary>
    /// An older email starts nothing. A mailbox that is monitored for the first time, or whose cursor was lost, hands in its whole Inbox.
    /// </summary>
    internal static readonly TimeSpan MaxAge = TimeSpan.FromDays(3);

    /// <summary>The most files one email may bring: every file can cost an AI call, and anyone can send an email.</summary>
    internal const int MaxFiles = 20;

    /// <summary>
    /// A reply waits for the request of the email it answers while that email is filed less long ago than this. Just shorter than the job's
    /// own retries take (<see cref="Jobs.JobContract.RetryWindow"/>): the answered email gets its retries, and a reply to an email that
    /// starts nothing still goes on by itself at its last delivery.
    /// </summary>
    internal static readonly TimeSpan AnsweredWait = TimeSpan.FromMinutes(14);

    /// <summary>In how many of the answered emails, nearest first, the request is looked for.</summary>
    private const int MaxAnswered = 20;

    /// <summary>The most emails of one sender (one day) that are read. A full page is treated as "over the cap".</summary>
    internal const int MaxEmailsRead = 500;

    private readonly IntakeRequestSubmitService _submit;
    private readonly IGenericEntityService _entities;
    private readonly CommunicationContainerResolver _containers;
    private readonly RecordContainerResolver _records;
    private readonly CoreAncestorResolver.EntityColumnProbe _columns;
    private readonly IOptionsMonitor<IntakePipelineOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<IntakeMailboxStep> _logger;

    public IntakeMailboxStep(
        IntakeRequestSubmitService submit,
        IGenericEntityService entities,
        CommunicationContainerResolver containers,
        RecordContainerResolver records,
        CoreAncestorResolver.EntityColumnProbe columns,
        IOptionsMonitor<IntakePipelineOptions> options,
        TimeProvider time,
        ILogger<IntakeMailboxStep> logger)
    {
        _submit = submit ?? throw new ArgumentNullException(nameof(submit));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _columns = columns ?? throw new ArgumentNullException(nameof(columns));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Whether the door is on. Asked before anything is read for it.</summary>
    public bool IsOn => IsSwitchedOn(_options);

    /// <summary>The switch alone, for a caller that must not build the step while the door is off.</summary>
    public static bool IsSwitchedOn(IOptionsMonitor<IntakePipelineOptions> options) => options.CurrentValue.IsDoorEnabled(Door);

    /// <summary>The run pass of one email: each email starts at most one run.</summary>
    internal static IntakeRunPass PassFor(Guid communicationId) => new("Email", $"email-{communicationId:N}", "email-enqueued");

    /// <summary>
    /// True for mail a machine or a list sent (RFC 3834 <c>Auto-Submitted</c> other than <c>no</c>, the older auto-reply headers, an empty
    /// <c>Return-Path</c>: a bounce; <c>Precedence</c> bulk, junk or list; <c>List-Id</c>). Without this rule our own status email and the requester's out-of-office reply would start run after run.
    /// </summary>
    public static bool IsAutomatic(IEnumerable<(string Name, string? Value)> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        foreach (var (name, raw) in headers)
        {
            var value = raw?.Trim() ?? string.Empty;
            if ((Is(name, "Auto-Submitted") && value.Length > 0 && !value.StartsWith("no", StringComparison.OrdinalIgnoreCase))
                || Is(name, "X-Autoreply") || Is(name, "X-Autorespond")
                || (Is(name, "Return-Path") && value == "<>")
                || (Is(name, "Precedence") && (Is(value, "bulk") || Is(value, "junk") || Is(value, "list")))
                || (Is(name, "List-Id") && value.Length > 0))
            {
                return true;
            }
        }

        return false;

        static bool Is(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether the mailbox is an intake mailbox. Asked only while the door is on: its column may not exist otherwise.</summary>
    public virtual async Task<bool> IsIntakeMailboxAsync(Guid mailboxId, CancellationToken ct) =>
        (await _entities.RetrieveAsync(MailboxEntity, mailboxId, [IsIntakeMailbox], ct).ConfigureAwait(false))
        .GetAttributeValue<bool?>(IsIntakeMailbox) == true;

    /// <summary>Whether an email received then is older than the door takes (<see cref="MaxAge"/>).</summary>
    public bool IsOld(DateTimeOffset? receivedAt) => receivedAt < _time.GetUtcNow() - MaxAge;

    private bool IsOld(IntakeMail mail) => !mail.BegunBefore && !mail.SeenInTime && IsOld(mail.ReceivedAt);

    /// <summary>Runs the step for one filed email.</summary>
    /// <exception cref="IntakeMailUnfinishedException">The request or its run could not be completed; the same email can be run again.</exception>
    public virtual async Task<IntakeMailResult> RunAsync(IntakeMail mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        if (!IsOn)
        {
            return IntakeMailOutcome.NotIntake;
        }

        var mailbox = await _entities.RetrieveAsync(MailboxEntity, mail.MailboxId, [IsIntakeMailbox, DefaultRequestType], ct).ConfigureAwait(false);
        if (mailbox.GetAttributeValue<bool?>(IsIntakeMailbox) != true)
        {
            return IntakeMailOutcome.NotIntake;
        }

        if (mail.IsAutomatic)
        {
            _logger.LogInformation("Email door: {CommunicationId} is an automatic email; filed, no request", mail.CommunicationId);
            return IntakeMailOutcome.Automatic;
        }

        if (await IsOurOwnAsync(mail, ct).ConfigureAwait(false))
        {
            _logger.LogInformation("Email door: {CommunicationId} is one of our own emails; filed, no request", mail.CommunicationId);
            return IntakeMailOutcome.OwnMail;
        }

        // Its own request first (a redelivery resumes it, whatever it answers), then the one it answers.
        var ownRequestId = IntakeRequestSubmitService.MailRequestIdFor(mail.CommunicationId);
        Answered? answered = null;
        var ownRequest = await _submit.FindRequestAsync(ownRequestId, ct).ConfigureAwait(false);
        if (ownRequest is { Channel: IntakeChannels.Console })
        {
            // A person accepted this email's suggestion (task 041): the request is theirs, and the email starts nothing more.
            if (ownRequest.CurrentRunId is null)
            {
                _logger.LogWarning("Email door: {CommunicationId}: a person submitted it as request {RequestId}, which has no current run; filed, no run",
                    mail.CommunicationId, ownRequestId);
            }
            else
            {
                _logger.LogInformation("Email door: {CommunicationId}: a person submitted it as request {RequestId}; filed, no run",
                    mail.CommunicationId, ownRequestId);
            }

            return IntakeMailOutcome.OtherDoorsRequest;
        }

        var hasOwnRequest = ownRequest is not null;
        var (answeredEmails, areAllRead) = await ReadAnsweredEmailsAsync(mail, ct).ConfigureAwait(false);
        if (!hasOwnRequest)
        {
            answered = await FindAnsweredRequestAsync(mail, answeredEmails, ct).ConfigureAwait(false);
            if (answered is { IsEmailRequest: false })
            {
                _logger.LogWarning(
                    "Email door: {CommunicationId} replies on request {RequestId}, which came in by another door; filed, no run",
                    mail.CommunicationId, answered.Request.Id);
                return IntakeMailOutcome.OtherDoorsRequest;
            }
        }

        var replyTo = answered?.Request.Id;

        // A repeat of an email whose run exists reads no file again, and one whose run is under way asks nothing again. Age and cap are asked
        // only before anything of the email exists.
        var (hasRun, isUnderWay) = await _submit.FindRunAsync(replyTo ?? ownRequestId, PassFor(mail.CommunicationId), ct).ConfigureAwait(false);
        if (!hasRun && !hasOwnRequest && IsOld(mail))
        {
            _logger.LogWarning("Email door: {CommunicationId} was received on {ReceivedAt:u}, more than {MaxAge} days ago; filed, no request",
                mail.CommunicationId, mail.ReceivedAt, MaxAge.TotalDays);
            return IntakeMailOutcome.TooOld;
        }

        if (!hasRun && !hasOwnRequest && await IsOverCapAsync(mail, ct).ConfigureAwait(false))
        {
            return IntakeMailOutcome.OverCap;
        }

        // An earlier attempt may have copied a part before it stopped: a refusal then names the request.
        var leftBefore = hasOwnRequest ? ownRequestId : mail.BegunBefore || hasRun ? replyTo : null;
        var refusal = isUnderWay ? null
            : ownRequest is { IsEnded: true } ? IntakeMailOutcome.RequestEnded
            : answered is null ? null : RefusedReply(mail, answered);
        if (refusal is { } refused)
        {
            _logger.LogWarning("Email door: {CommunicationId} is not taken on request {RequestId} ({Outcome}); filed, no run",
                mail.CommunicationId, replyTo ?? ownRequestId, refused);
            return await RefuseAsync(refused).ConfigureAwait(false);
        }

        // Before a file is read or a row is written, and again before each file (SubmitMailAsync): a person can file the email meanwhile.
        Guid[] emails = [mail.CommunicationId, .. answeredEmails.Select(e => e.Id)];
        bool ordinary;
        try
        {
            ordinary = isUnderWay || (areAllRead && await AreOrdinaryAsync(emails, replyTo, ct).ConfigureAwait(false));
        }
        catch (IntakeMailUnfinishedException ex) when (leftBefore is not null)
        {
            throw new IntakeMailUnfinishedException(mail.CommunicationId, ex.Outcome) { LeftRequestId = leftBefore };
        }

        if (!ordinary)
        {
            _logger.LogWarning("Email door: {CommunicationId} may not be copied from where it is filed; filed, no run", mail.CommunicationId);
            return await RefuseAsync(IntakeMailOutcome.ContainerRefused).ConfigureAwait(false);
        }

        IReadOnlyList<IntakeMailFile> files;
        try
        {
            files = hasRun ? [] : await mail.ReadFilesAsync(ct).ConfigureAwait(false);
        }
        catch (IntakeMailNotTakenException ex)
        {
            _logger.LogWarning("Email door: {CommunicationId} is not taken for its {Count} attachments ({Outcome}); filed, no run",
                mail.CommunicationId, ex.Count, ex.Outcome);
            return new(ex.Outcome, leftBefore);
        }

        var result = await _submit.SubmitMailAsync(
            new IntakeMailSubmission(
                PassFor(mail.CommunicationId),
                new IntakeMailDoor.Email(mail.MailboxId, replyTo is null ? await FindRequesterAsync(mail.Sender, ct).ConfigureAwait(false) : null),
                mail.CommunicationId, mailbox.GetAttributeValue<OptionSetValue>(DefaultRequestType)?.Value, replyTo, files,
                async (_, token) => isUnderWay || await MayStillCopyAsync(emails, replyTo, token).ConfigureAwait(false)), ct).ConfigureAwait(false);
        if (result.Outcome != IntakeSubmitOutcome.Accepted)
        {
            _logger.LogWarning("Email door: {CommunicationId} not submitted for request {RequestId} ({Outcome}, {ReasonCode})",
                mail.CommunicationId, result.RequestId, result.Outcome, result.RefusalCode);
            throw new IntakeMailUnfinishedException(mail.CommunicationId, result.Outcome)
            {
                LeftRequestId = replyTo ?? (await _submit.FindRequestAsync(ownRequestId, ct).ConfigureAwait(false) is null ? null : ownRequestId),
            };
        }

        _logger.LogInformation("Email door: {CommunicationId} started run {RunId} of request {RequestId} (reply: {IsReply})",
            mail.CommunicationId, result.RunId, result.RequestId, replyTo is not null);
        return replyTo is null ? IntakeMailOutcome.NewRequest : IntakeMailOutcome.ReplyRun;

        // A run an earlier attempt made and did not send is held, so that it can be re-driven once the reason is gone.
        async Task<IntakeMailResult> RefuseAsync(IntakeMailOutcome outcome) =>
            !hasRun || isUnderWay || await _submit.HoldRefusedRunAsync(replyTo ?? ownRequestId, PassFor(mail.CommunicationId)).ConfigureAwait(false)
                ? new(outcome, leftBefore)
                : throw new IntakeMailUnfinishedException(mail.CommunicationId, IntakeSubmitOutcome.Unavailable) { LeftRequestId = leftBefore };
    }

    /// <summary>Whether we sent the email: its row says so, or its From is a mailbox of ours (any, monitored or not).</summary>
    private async Task<bool> IsOurOwnAsync(IntakeMail mail, CancellationToken ct)
    {
        var row = await _entities.RetrieveAsync(CommunicationEntity, mail.CommunicationId, [CommunicationDirection], ct).ConfigureAwait(false);
        return row.GetAttributeValue<OptionSetValue>(CommunicationDirection) is { } direction && direction.Value != IncomingDirection
            || (!string.IsNullOrWhiteSpace(mail.Sender)
                && (await ReadAsync(MailboxEntity, [MailboxAddress], 1, ct,
                    new ConditionExpression(MailboxAddress, ConditionOperator.Equal, mail.Sender.Trim())).ConfigureAwait(false)).Count > 0);
    }

    /// <summary>
    /// Why a reply starts nothing on the request it answers, or null when it may. Its request has ended: a closed, returned or inactive
    /// request is not reopened by an email. Its sender was not From, To or Cc of the answered email.
    /// </summary>
    private static IntakeMailOutcome? RefusedReply(IntakeMail mail, Answered answered)
    {
        if (IntakeRunStore.HasEnded(answered.Request))
        {
            return IntakeMailOutcome.RequestEnded;
        }

        var wasPartOfIt = !string.IsNullOrWhiteSpace(mail.Sender)
            && new[] { CommunicationFrom, CommunicationTo, CommunicationCc }
                .SelectMany(column => (answered.Email.GetAttributeValue<string>(column) ?? string.Empty).Split([';', ',']))
                .Any(address => string.Equals(address.Trim(), mail.Sender.Trim(), StringComparison.OrdinalIgnoreCase));
        return wasPartOfIt ? null : IntakeMailOutcome.ReplyFromOutsider;
    }

    /// <summary>The email whose run this is, or null for a run of another door.</summary>
    public static Guid? EmailOfRun(Guid requestId, Guid runId, string? correlationId) =>
        Guid.TryParse(correlationId, out var email) && IntakeRunStore.RunIdFor(requestId, PassFor(email).PassKey) == runId ? email : null;

    /// <summary>
    /// Whether the waiting run of an email may be sent now: what the door asks before it copies, over the email and, for a reply, the email
    /// that started the request (an inbound email's row does not keep which emails it answers). For a request a person accepted, what that
    /// asked: the filing of the email and of each of its attachment documents (<see cref="MayBeAcceptedAsync"/>).
    /// </summary>
    public virtual async Task<bool> MayStillRunAsync(Guid communicationId, Guid requestId, CancellationToken ct)
    {
        if (await _submit.FindRequestAsync(requestId, ct).ConfigureAwait(false) is { Channel: IntakeChannels.Console })
        {
            try
            {
                return await ReadAttachmentDocumentsAsync(communicationId, ct).ConfigureAwait(false) is { } documents
                    && await MayBeAcceptedAsync(communicationId, documents, ct).ConfigureAwait(false);
            }
            catch (IntakeMailUnfinishedException)
            {
                return false; // the administrator asks again
            }
        }

        var emails = await EmailsOfRunAsync(communicationId, requestId, ct).ConfigureAwait(false);
        Guid? replyTo = requestId == IntakeRequestSubmitService.MailRequestIdFor(communicationId) ? null : requestId;
        return await MayStillCopyAsync(emails, replyTo, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The documents of the email's stored attachments, each once; null when an attachment has none. More than <see cref="MaxFiles"/> are
    /// returned as they are: the caller decides.
    /// </summary>
    public virtual async Task<IReadOnlyList<Guid>?> ReadAttachmentDocumentsAsync(Guid communicationId, CancellationToken ct)
    {
        var rows = await ReadAsync(AttachmentEntity, [AttachmentDocument], MaxEmailsRead, ct,
            new ConditionExpression(AttachmentCommunication, ConditionOperator.Equal, communicationId)).ConfigureAwait(false);
        var documents = rows.Select(r => r.GetAttributeValue<EntityReference>(AttachmentDocument)?.Id ?? Guid.Empty).ToList();
        return documents.Contains(Guid.Empty) ? null : [.. documents.Distinct()];
    }

    /// <summary>
    /// Whether a person may turn the email, with these of its attachment documents, into an ordinary request (task 041): what the door asks of
    /// the email (<see cref="AreOrdinaryAsync"/>), and the same of each document as it is filed now. A request that has ended takes nothing more.
    /// </summary>
    /// <exception cref="IntakeMailUnfinishedException">It cannot be told now. Any other fault means the same.</exception>
    public virtual async Task<bool> MayBeAcceptedAsync(Guid communicationId, IReadOnlyCollection<Guid> documents, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var request = await _submit.FindRequestAsync(IntakeRequestSubmitService.MailRequestIdFor(communicationId), ct).ConfigureAwait(false);
        if (request is { IsEnded: true } || !await AreOrdinaryAsync([communicationId], replyTo: null, ct).ConfigureAwait(false))
        {
            return false;
        }

        foreach (var document in documents)
        {
            if (!await IsOrdinaryDocumentAsync(communicationId, document, ct).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Which lookups of a document name a record it belongs to, and that record's table: the links the container rules read.</summary>
    private static readonly (string Column, string Table)[] DocumentLinks = LinksOf(RecordContainerResolver.ChildAncestorLinks.For(IntakeRunStore.DocumentEntity)!);

    private static (string Column, string Table)[] LinksOf(RecordContainerResolver.ChildAncestorLinks links) =>
        [.. links.FollowedLinks.Select(l => (l.LinkColumn, l.Target)), .. links.IntermediateColumns, .. links.CarrierColumns];

    /// <summary>Whether the document is under no secure record, and neither it nor any record it is filed under, at any depth, is Restricted.</summary>
    /// <remarks>The container rules place no document that names an email, so each record the document names is asked itself: this email was asked
    /// already, another email by <see cref="AreOrdinaryAsync"/>, a document by its own links, every other record by the container rules.</remarks>
    private async Task<bool> IsOrdinaryDocumentAsync(Guid communicationId, Guid documentId, CancellationToken ct)
    {
        var seen = new HashSet<(string Table, Guid Id)> { (IntakeRunStore.DocumentEntity, documentId), (CommunicationEntity, communicationId) };
        var toRead = new Queue<Guid>([documentId]);
        for (var read = 0; toRead.TryDequeue(out var current); read++)
        {
            if (read > ParentLineageWalk.MaxDepth)
            {
                throw Unfinished(current, "too_many_documents");
            }

            if (await ReadUnrestrictedFilingAsync(communicationId, (IntakeRunStore.DocumentEntity, current), ct).ConfigureAwait(false) is null)
            {
                return false;
            }

            var row = await _entities.RetrieveAsync(
                IntakeRunStore.DocumentEntity, current,
                [.. DocumentLinks.Select(l => l.Column), CoreAncestorResolver.RegardingRecordIdColumn], ct).ConfigureAwait(false);
            var named = DocumentLinks
                .Select(l => (l.Table, Id: row.GetAttributeValue<EntityReference>(l.Column)?.Id ?? Guid.Empty))
                .Where(r => r.Id != Guid.Empty).ToList();
            if (row.GetAttributeValue<string>(CoreAncestorResolver.RegardingRecordIdColumn) is { } pair && !string.IsNullOrWhiteSpace(pair)
                && !(Guid.TryParse(pair.Trim(), out var paired) && named.Any(r => r.Id == paired)))
            {
                throw Unfinished(current, "pair_unknown"); // a document's pair has no type: alone it does not say what it names
            }

            foreach (var record in named.Where(seen.Add))
            {
                if (record.Table == IntakeRunStore.DocumentEntity)
                {
                    toRead.Enqueue(record.Id);
                }
                else if (!await IsOrdinaryRecordAsync(record).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }

        return true;

        async Task<bool> IsOrdinaryRecordAsync((string Table, Guid Id) record)
        {
            if (record.Table == CommunicationEntity)
            {
                return await AreOrdinaryAsync([record.Id], replyTo: null, ct).ConfigureAwait(false);
            }

            if (RecordContainerResolver.ChildAncestorLinks.KindOf(record.Table) != RecordContainerResolver.ChildAncestorLinks.RecordKind.Root
                && RecordContainerResolver.ChildAncestorLinks.For(record.Table) is null)
            {
                throw Unfinished(documentId, "table_unknown"); // the container rules do not know where such a record is filed
            }

            try
            {
                if ((await _records.ResolveForRecordWithFixedFallbackAsync(record.Table, record.Id, Ordinary, ct).ConfigureAwait(false)).Outcome
                    != ContainerDecisionOutcome.ResolvedFallback)
                {
                    return false;
                }
            }
            catch (SdapProblemException problem) when (problem.StatusCode < 500)
            {
                throw Unfinished(documentId, problem.Code);
            }

            // The lineage map leaves a document's request out, so its filing is read here; the walk above has read every other record's.
            return record.Table != IntakeRunStore.RequestEntity
                || await ReadUnrestrictedFilingAsync(communicationId, record, ct).ConfigureAwait(false) is not null;
        }

        IntakeMailUnfinishedException Unfinished(Guid document, string reason)
        {
            _logger.LogWarning(
                "Email door: {CommunicationId}: whether document {DocumentId} is under a secure record is not known ({Reason})", communicationId, document, reason);
            return new IntakeMailUnfinishedException(communicationId, IntakeSubmitOutcome.ContainerRefused);
        }
    }

    /// <summary>The email that started a run, then, for a reply's run, the email that started the request.</summary>
    private async Task<IReadOnlyList<Guid>> EmailsOfRunAsync(Guid communicationId, Guid requestId, CancellationToken ct)
    {
        if (requestId == IntakeRequestSubmitService.MailRequestIdFor(communicationId))
        {
            return [communicationId];
        }

        var request = await _entities.RetrieveAsync(
            IntakeRunStore.RequestEntity, requestId, [IntakeRequestSubmitService.RequestCommunication], ct).ConfigureAwait(false);
        var first = request.GetAttributeValue<EntityReference>(IntakeRequestSubmitService.RequestCommunication)?.Id;
        return first is { } id ? [communicationId, id] : [communicationId];
    }

    /// <summary>
    /// The filing asked again before a run's documents are returned (task 043): what the door asks before it copies, over the emails of the
    /// run, and the same question over the request as it is filed now. Null when one of them is under a secure record, or is restricted
    /// itself or through a record above it; otherwise the records the request is filed under, at any depth.
    /// </summary>
    /// <remarks>Whether the request has ended is not asked here: it is not about the filing, and the door asks it itself. An
    /// email filed on exactly this request is ordinary by that link, because the request is asked itself.</remarks>
    /// <exception cref="IntakeMailUnfinishedException">It cannot be told now. Any other fault means the same.</exception>
    public virtual async Task<IReadOnlyList<(string Table, Guid Id)>?> ReadOrdinaryFilingAsync(Guid communicationId, Guid requestId, CancellationToken ct)
    {
        var emails = await EmailsOfRunAsync(communicationId, requestId, ct).ConfigureAwait(false);
        if (!await AreOrdinaryAsync(emails, requestId, ct).ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            if ((await _records.ResolveForRecordWithFixedFallbackAsync(IntakeRunStore.RequestEntity, requestId, Ordinary, ct).ConfigureAwait(false)).Outcome
                != ContainerDecisionOutcome.ResolvedFallback)
            {
                return null;
            }
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            _logger.LogWarning("Email door: request {RequestId}: its container was refused ({Code})", requestId, problem.Code);
            throw new IntakeMailUnfinishedException(communicationId, IntakeSubmitOutcome.ContainerRefused);
        }

        return await ReadUnrestrictedFilingAsync(communicationId, (IntakeRunStore.RequestEntity, requestId), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Which lookups file a record under another for <see cref="ReadUnrestrictedFilingAsync"/>: the one lineage map, and the two kinds of
    /// record it leaves out, a request (the links the container rules follow) and a project or work assignment (their own filing lookups).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> RequestFiling =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(ParentLineage.ChildFiling, StringComparer.OrdinalIgnoreCase)
        {
            [IntakeRunStore.RequestEntity] = RecordContainerResolver.ChildAncestorLinks.For(IntakeRunStore.RequestEntity)!.FollowedLinks
                .ToDictionary(l => l.LinkColumn, l => l.Target, StringComparer.OrdinalIgnoreCase),
            [SecureRootInheritance.WorkAssignment] = SecureRootInheritance.TypedLookupsOf(SecureRootInheritance.WorkAssignment)
                .ToDictionary(l => l.Column, l => l.Table, StringComparer.OrdinalIgnoreCase),
        };

    /// <summary>
    /// The records the row is filed under, at any depth; null when the row or one of them is Restricted. The walk of
    /// <see cref="IsRestrictedAsync"/>, but the stored level of every record on the way is ranked, an inherited one too, and each is named to the caller.
    /// </summary>
    private async Task<IReadOnlyList<(string Table, Guid Id)>?> ReadUnrestrictedFilingAsync(
        Guid communicationId, (string Table, Guid Id) self, CancellationToken ct)
    {
        var walk = new ParentLineageWalk(_entities, _columns,
            [InheritedAccessPermission.Column, CoreAncestorResolver.RegardingRecordIdColumn, CoreAncestorResolver.RegardingRecordTypeColumn], RequestFiling);
        var seen = new HashSet<(string Table, Guid Id)> { self };
        IReadOnlyList<(string Table, Guid Id)> level = [self];
        for (var depth = 0; level.Count > 0; depth++)
        {
            if (depth > ParentLineageWalk.MaxDepth)
            {
                throw Unfinished("too_deep");
            }

            var next = new List<(string Table, Guid Id)>();
            foreach (var (table, id) in level)
            {
                if ((await walk.RowsAsync(table, [id], ct).ConfigureAwait(false)).FirstOrDefault() is not { } row)
                {
                    throw Unfinished("record_missing");
                }

                if (InheritedAccessPermission.RanksAsRestricted(row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value))
                {
                    return null;
                }

                var parents = await walk.ParentsOfAsync(row, ct).ConfigureAwait(false);
                next.AddRange(parents.Where(seen.Add));
                var (paired, isUnknown) = await PairParentOfAsync(row, parents, ct).ConfigureAwait(false);
                if (isUnknown)
                {
                    throw Unfinished("pair_unknown");
                }

                if (paired is { } parent && seen.Add(parent))
                {
                    next.Add(parent);
                }
            }

            level = next;
        }

        seen.Remove(self);
        return [.. seen];

        IntakeMailUnfinishedException Unfinished(string reason)
        {
            _logger.LogWarning("Email door: {Table} {RecordId}: whether it is under a restricted record is not known ({Reason})", self.Table, self.Id, reason);
            return new IntakeMailUnfinishedException(communicationId, IntakeSubmitOutcome.ContainerRefused);
        }
    }

    /// <summary>
    /// The record a request's or a project's regarding pair names when no lookup repeats it, the two tables whose pair files a record on its
    /// own. The container rules have accepted the request's pair, so one without a type repeats a contact or an organization.
    /// </summary>
    private async Task<((string Table, Guid Id)? Parent, bool IsUnknown)> PairParentOfAsync(
        Entity row, IReadOnlyList<(string Table, Guid Id)> typed, CancellationToken ct)
    {
        var text = row.GetAttributeValue<string>(CoreAncestorResolver.RegardingRecordIdColumn);
        var type = row.GetAttributeValue<EntityReference>(CoreAncestorResolver.RegardingRecordTypeColumn)?.Id;
        if (row.LogicalName != IntakeRunStore.RequestEntity)
        {
            var (parent, undetermined) = await SecureRootInheritance.PairParentAsync(_entities, row.LogicalName, text, type, ct).ConfigureAwait(false);
            return (parent is null ? null : (parent.EntityLogicalName, parent.RecordId), undetermined is not null);
        }

        if (string.IsNullOrWhiteSpace(text) || type is not { } typeId)
        {
            return (null, false);
        }

        if (!Guid.TryParse(text.Trim(), out var id))
        {
            return (null, true);
        }

        if (typed.Any(p => p.Id == id))
        {
            return (null, false);
        }

        var named = (await _entities.RetrieveAsync(SecureRootInheritance.RecordTypeRefEntity, typeId, ["sprk_recordlogicalname"], ct).ConfigureAwait(false))
            .GetAttributeValue<string>("sprk_recordlogicalname")?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(named) || RecordContainerResolver.ChildAncestorLinks.KindOf(named) is not { } kind
            ? (null, true)
            : (kind == RecordContainerResolver.ChildAncestorLinks.RecordKind.Party ? null : (named, id), false);
    }

    /// <summary>
    /// <see cref="AreOrdinaryAsync"/> while files are being copied, and whether the request has ended meanwhile: an answer that cannot be told
    /// now stops the copy as a no does. <paramref name="emails"/> begins with the email itself.
    /// </summary>
    private async Task<bool> MayStillCopyAsync(IReadOnlyList<Guid> emails, Guid? replyTo, CancellationToken ct)
    {
        try
        {
            var request = await _submit.FindRequestAsync(replyTo ?? IntakeRequestSubmitService.MailRequestIdFor(emails[0]), ct).ConfigureAwait(false);
            return request is not { IsEnded: true } && await AreOrdinaryAsync(emails, replyTo, ct).ConfigureAwait(false);
        }
        catch (IntakeMailUnfinishedException)
        {
            return false; // the job retries and asks again
        }
    }

    /// <summary>
    /// Whether the email may be copied to an ordinary request. Asked of the email itself (the first of <paramref name="emails"/>) and of every
    /// stored email it answers: its filing is decided, and neither where it is filed nor any record the filing considered
    /// (<see cref="AssociationProvenance.Candidates"/>, written or not) is secure or restricted. No candidate at all is ordinary.
    /// </summary>
    /// <exception cref="IntakeMailUnfinishedException">It cannot be told now, or a filing was not written: the job retries, and at its last
    /// delivery a person is told.</exception>
    private async Task<bool> AreOrdinaryAsync(IReadOnlyList<Guid> emails, Guid? replyTo, CancellationToken ct)
    {
        var candidates = new HashSet<(string Table, Guid Id)>();
        foreach (var email in emails)
        {
            if (!await AddCandidatesAsync(email, replyTo, candidates, ct).ConfigureAwait(false)
                || !await IsOutsideSecureRecordsAsync(email, replyTo, ct).ConfigureAwait(false))
            {
                return false;
            }
        }

        try
        {
            foreach (var (table, id) in candidates)
            {
                if ((await _records.ResolveForRecordWithFixedFallbackAsync(table, id, Ordinary, ct).ConfigureAwait(false)).Outcome
                    != ContainerDecisionOutcome.ResolvedFallback)
                {
                    return false;
                }
            }
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            _logger.LogWarning("Email door: {CommunicationId}: a record it may belong to was refused ({Code})", emails[0], problem.Code);
            throw new IntakeMailUnfinishedException(emails[0], IntakeSubmitOutcome.ContainerRefused);
        }

        foreach (var email in emails)
        {
            if (await IsRestrictedAsync(email, candidates, ct).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Adds the records the email's filing considered. False when that filing is not complete, or names a request other than the one replied to.
    /// </summary>
    private async Task<bool> AddCandidatesAsync(Guid communicationId, Guid? replyTo, HashSet<(string Table, Guid Id)> candidates, CancellationToken ct)
    {
        var row = await _entities.RetrieveAsync(
            CommunicationEntity, communicationId, ["sprk_associationprovenance", CommunicationDirection], ct).ConfigureAwait(false);
        var trail = row.GetAttributeValue<string>("sprk_associationprovenance");
        if (string.IsNullOrWhiteSpace(trail) && row.GetAttributeValue<OptionSetValue>(CommunicationDirection) is { } direction && direction.Value != IncomingDirection)
        {
            return true; // an email we sent is filed by its sender, not by the matching; where it is filed is asked all the same
        }

        if (AssociationProvenanceJson.Read(trail) is not { } filing)
        {
            _logger.LogWarning("Email door: {CommunicationId}: its filing is not written", communicationId);
            throw new IntakeMailUnfinishedException(communicationId, IntakeSubmitOutcome.ContainerRefused);
        }

        if (filing.Incomplete)
        {
            _logger.LogWarning("Email door: {CommunicationId}: not every record it may belong to is known", communicationId);
            return false;
        }

        var parties = CoreAncestorResolver.PartyRegardingColumns[CommunicationEntity].Select(p => p.Column).ToHashSet(StringComparer.Ordinal);
        foreach (var candidate in filing.Candidates.Where(c => !parties.Contains(c.Field)))
        {
            if (!Guid.TryParse(candidate.TargetId, out var id))
            {
                return false;
            }

            if (candidate.Field != CommunicationRequest)
            {
                candidates.Add((candidate.TargetEntity, id));
            }
            else if (id != replyTo)
            {
                return false; // it only quotes a request: whether it belongs there, a person decides
            }
        }

        return true;
    }

    /// <summary>
    /// Whether the email itself, a record it is filed under or a candidate is Restricted, by the one lineage walk
    /// (<see cref="InheritedAccessPermission"/>). A blank value is Standard; a value that is no known level is Restricted.
    /// </summary>
    private async Task<bool> IsRestrictedAsync(Guid communicationId, IReadOnlyCollection<(string Table, Guid Id)> candidates, CancellationToken ct)
    {
        var walk = ParentLineageWalk.ForAccessPermission(_entities, _columns);
        var row = (await walk.RowsAsync(CommunicationEntity, [communicationId], ct).ConfigureAwait(false)).FirstOrDefault()
            ?? throw new InvalidOperationException($"Email {communicationId:D} was not found.");
        if (InheritedAccessPermission.RanksAsRestricted(row.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value))
        {
            return true;
        }

        var parents = (await walk.ParentsOfAsync(row, ct).ConfigureAwait(false)).Concat(candidates).Distinct().ToList();
        var answer = await InheritedAccessPermission.ResolveAsync(walk, parents, ct, (CommunicationEntity, communicationId)).ConfigureAwait(false);
        if (answer.AnyTopRanksAsRestricted)
        {
            return true;
        }

        if (!answer.NoRestrictedAncestor)
        {
            _logger.LogWarning("Email door: {CommunicationId}: whether it is under a restricted record is not known ({Reason})", communicationId, answer.Reason);
            throw new IntakeMailUnfinishedException(communicationId, IntakeSubmitOutcome.ContainerRefused);
        }

        return false;
    }

    /// <summary>The answer for a record under no secure record; never used as a container.</summary>
    private const string Ordinary = "ordinary";

    /// <summary>
    /// Whether the email is under no secure record, by the rule that places its own files (<see cref="CommunicationContainerResolver"/>; a
    /// filing that cannot be read or is being re-stamped throws, and is retried; the last delivery says that a person must act). That rule refuses every email filed on a service request. A reply to a status email is filed
    /// on the request it replies on, so exactly that link is left out of the question; every other record the email names still counts.
    /// </summary>
    private async Task<bool> IsOutsideSecureRecordsAsync(Guid communicationId, Guid? replyTo, CancellationToken ct)
    {
        var links = RecordContainerResolver.ChildAncestorLinks.For(CommunicationEntity)
            ?? throw new InvalidOperationException("The container rules do not know the communication table.");
        var row = await _entities.RetrieveAsync(CommunicationEntity, communicationId, [.. links.AllColumns], ct).ConfigureAwait(false);
        var asked = new Entity(CommunicationEntity, communicationId);
        foreach (var (column, value) in row.Attributes)
        {
            asked[column] = value;
        }

        if (replyTo is { } request)
        {
            if (row.GetAttributeValue<EntityReference>(CommunicationRequest)?.Id == request)
            {
                asked.Attributes.Remove(CommunicationRequest);
            }

            if (Guid.TryParse(row.GetAttributeValue<string>("sprk_regardingrecordid"), out var regarding) && regarding == request)
            {
                foreach (var column in links.PairColumns)
                {
                    asked.Attributes.Remove(column);
                }
            }
        }

        try
        {
            return await _containers.ResolvePreparedContainerAsync(asked, Ordinary, ct).ConfigureAwait(false) == Ordinary;
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            // Retried, although most of these never change: a failed read of a service request has the same code as a filing nobody can decide.
            _logger.LogWarning("Email door: {CommunicationId}: its container was refused ({Code})", communicationId, problem.Code);
            throw new IntakeMailUnfinishedException(communicationId, IntakeSubmitOutcome.ContainerRefused);
        }
    }

    /// <summary>A request and the filed email of it that a reply answers.</summary>
    private sealed record Answered(Entity Request, Entity Email)
    {
        public bool IsEmailRequest => Request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel)?.Value == IntakeChannels.Email;
    }

    /// <summary>
    /// The stored emails whose message ids the email answers, nearest first, and whether that is all of them. All ids are looked up, in parts.
    /// </summary>
    private async Task<(IReadOnlyList<Entity> Emails, bool AreAll)> ReadAnsweredEmailsAsync(IntakeMail mail, CancellationToken ct)
    {
        string[] columns = [CommunicationMessageId, CommunicationRequest, CommunicationDirection, CommunicationFrom, CommunicationTo, CommunicationCc, "createdon"];
        var ids = mail.AnsweredMessageIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        var emails = new List<Entity>();
        var areAll = true;
        foreach (var part in ids.Chunk(100))
        {
            var read = await ReadAsync(CommunicationEntity, columns, MaxEmailsRead, ct,
                new ConditionExpression(CommunicationMessageId, ConditionOperator.In, [.. part.Cast<object>()])).ConfigureAwait(false);
            areAll &= read.Count < MaxEmailsRead;
            emails.AddRange(read.Where(e => e.Id != mail.CommunicationId));
        }

        return ([.. emails.DistinctBy(e => e.Id).OrderBy(e => PlaceOf(e) is var place and >= 0 ? place : int.MaxValue)], areAll);

        int PlaceOf(Entity email) => ids.IndexOf(email.GetAttributeValue<string>(CommunicationMessageId) ?? string.Empty);
    }

    /// <summary>
    /// The request the email answers. Told ONLY by the filed emails whose message ids it answers, nearest
    /// first. Never by its own filing (quoting a request number files an email on that request), by its thread (emails of several senders can
    /// share one), or by text. No known email answered: a new request.
    /// </summary>
    private async Task<Answered?> FindAnsweredRequestAsync(IntakeMail mail, IReadOnlyList<Entity> answeredEmails, CancellationToken ct)
    {
        foreach (var email in answeredEmails
            .Where(e => mail.AnsweredMessageIds.Contains(e.GetAttributeValue<string>(CommunicationMessageId), StringComparer.Ordinal)).Take(MaxAnswered))
        {
            if (await FindRequestOfAsync(mail, email, ct).ConfigureAwait(false) is { } request)
            {
                return new Answered(request, email);
            }
        }

        return null;
    }

    /// <summary>The intake request of one answered email: an email we sent names it; an email we received started it, or a run of it.</summary>
    private async Task<Entity?> FindRequestOfAsync(IntakeMail mail, Entity answered, CancellationToken ct)
    {
        string[] columns = [IntakeRunStore.RequestChannel, IntakeRunStore.RequestIntakeStage, "statecode"];
        Guid? requestId;
        if (answered.GetAttributeValue<OptionSetValue>(CommunicationDirection)?.Value == IncomingDirection)
        {
            var started = await ReadAsync(IntakeRunStore.RequestEntity, columns, 10, ct,
                new ConditionExpression(IntakeRequestSubmitService.RequestCommunication, ConditionOperator.Equal, answered.Id)).ConfigureAwait(false);
            if (started.FirstOrDefault(IsIntake) is { } open)
            {
                return open;
            }

            if (started.FirstOrDefault(r => r.Id == IntakeRequestSubmitService.MailRequestIdFor(answered.Id)) is { } halfMade)
            {
                if (halfMade.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestChannel)?.Value == IntakeChannels.Console)
                {
                    return halfMade; // a person's (task 041): no job finishes it, so nothing waits for it
                }

                // The answered email's request is half made. This email waits for it; it must not become a second request.
                throw new IntakeMailUnfinishedException(mail.CommunicationId, null);
            }

            requestId = (await ReadAsync(IntakeRunStore.RunEntity, [IntakeRunStore.RunRequest], 1, ct,
                new ConditionExpression(RunCorrelation, ConditionOperator.Equal, answered.Id.ToString("D"))).ConfigureAwait(false))
                .FirstOrDefault()?.GetAttributeValue<EntityReference>(IntakeRunStore.RunRequest)?.Id;
            if (requestId is null
                && answered.GetAttributeValue<DateTime?>("createdon") > _time.GetUtcNow().UtcDateTime - AnsweredWait
                && !IsOld(mail))
            {
                // "I forgot the file", sent while the first email is still being processed: wait, or one conversation gets two requests.
                throw new IntakeMailUnfinishedException(mail.CommunicationId, null);
            }
        }
        else
        {
            requestId = answered.GetAttributeValue<EntityReference>(CommunicationRequest)?.Id;
        }

        return requestId is not { } id || id == Guid.Empty
            ? null
            : (await ReadAsync(IntakeRunStore.RequestEntity, columns, 1, ct,
                new ConditionExpression("sprk_servicerequestid", ConditionOperator.Equal, id)).ConfigureAwait(false)).FirstOrDefault(IsIntake);

        static bool IsIntake(Entity request) => request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestIntakeStage) is not null;
    }

    /// <summary>
    /// NFR-04: the runs today's mail of this sender started, new requests and replies alike, at every intake mailbox. A run carries its email's id
    /// as its correlation id, so no new column is needed. An email with no sender address counts with the others that have none.
    /// </summary>
    private async Task<bool> IsOverCapAsync(IntakeMail mail, CancellationToken ct)
    {
        var cap = _options.CurrentValue.Email.EffectivePerSenderDailyCap();
        var midnight = _time.GetUtcNow().UtcDateTime.Date;
        var emails = await ReadAsync(CommunicationEntity, [CommunicationFrom], MaxEmailsRead, ct,
            new ConditionExpression(CommunicationFrom, ConditionOperator.Equal, NormalizeSender(mail.Sender)),
            new ConditionExpression(CommunicationDirection, ConditionOperator.Equal, IncomingDirection),
            new ConditionExpression("createdon", ConditionOperator.GreaterEqual, midnight)).ConfigureAwait(false);
        var others = emails.Where(e => e.Id != mail.CommunicationId).Select(e => (object)e.Id.ToString("D")).ToArray();
        var runs = others.Length < cap
            ? 0 // fewer emails than the cap cannot have started that many runs
            : (await ReadAsync(IntakeRunStore.RunEntity, [RunCorrelation], cap, ct,
                new ConditionExpression(RunCorrelation, ConditionOperator.In, others)).ConfigureAwait(false)).Count;
        if (!IsOverCap(runs, emails.Count, cap))
        {
            return false;
        }

        IntakeEmailMetrics.SenderCapExceeded.Add(1);
        _logger.LogWarning("Email door: {CommunicationId} filed without a request: sender {SenderHash} reached the daily cap of {Cap} (Intake.SenderCapExceeded)",
            mail.CommunicationId, SenderHash(mail.Sender), cap);
        return true;
    }

    /// <summary>The cap rule: the cap is reached, or the sender mailed so much today that the runs cannot all be counted.</summary>
    internal static bool IsOverCap(int runsToday, int emailsRead, int cap) => runsToday >= cap || emailsRead >= MaxEmailsRead;

    /// <summary>The address as it is compared and hashed: trimmed, lower case; <c>unknown</c> (as the filing writes it) when there is none.</summary>
    internal static string NormalizeSender(string? sender) =>
        string.IsNullOrWhiteSpace(sender) ? "unknown" : sender.Trim().ToLowerInvariant();

    /// <summary>A short one-way name of the sender for logs, so an administrator can tell one sender's warnings from another's.</summary>
    internal static string SenderHash(string? sender) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeSender(sender))))[..12];

    /// <summary>The ONE active contact with the address. None, or more than one: the request names no requester (it is not guessed).</summary>
    private async Task<Guid?> FindRequesterAsync(string? sender, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sender))
        {
            return null;
        }

        var contacts = await ReadAsync("contact", ["contactid"], 2, ct,
            new ConditionExpression("emailaddress1", ConditionOperator.Equal, sender.Trim()),
            new ConditionExpression("statecode", ConditionOperator.Equal, 0)).ConfigureAwait(false);
        return contacts.Count == 1 ? contacts[0].Id : null;
    }

    /// <summary>One page of rows, oldest first.</summary>
    private async Task<IReadOnlyList<Entity>> ReadAsync(
        string entity, string[] columns, int top, CancellationToken ct, params ConditionExpression[] conditions)
    {
        var query = new QueryExpression(entity) { ColumnSet = new ColumnSet(columns), TopCount = top };
        foreach (var condition in conditions)
        {
            query.Criteria.AddCondition(condition);
        }

        query.AddOrder("createdon", OrderType.Ascending);
        return [.. (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities];
    }
}

/// <summary>The email is filed, but its intake request or run is not complete. The message carries ids and codes only: it becomes dead-letter text.</summary>
public sealed class IntakeMailUnfinishedException(Guid communicationId, IntakeSubmitOutcome? outcome)
    : Exception($"The intake request of email {communicationId:D} is not complete ({outcome?.ToString() ?? "AnsweredRequestUnfinished"}).")
{
    /// <summary>What the submit answered; null when the email waits for the request of the email it answers.</summary>
    public IntakeSubmitOutcome? Outcome { get; } = outcome;

    /// <summary>The request that may already hold a part of the email; null when there is none.</summary>
    public Guid? LeftRequestId { get; init; }
}

/// <summary>The door does not take the email for its attachments. Thrown before any content is read.</summary>
public sealed class IntakeMailNotTakenException(IntakeMailOutcome outcome, int count)
    : Exception($"The email door does not take the email ({outcome}, {count} attachments).")
{
    public IntakeMailOutcome Outcome { get; } = outcome;

    public int Count { get; } = count;
}

/// <summary>The email door's metric (NFR-04): how often a sender's mail was filed without a request because of the daily cap.</summary>
internal static class IntakeEmailMetrics
{
    public const string MeterName = "Sprk.Bff.Api.Intake";

    private static readonly System.Diagnostics.Metrics.Meter Meter = new(MeterName);

    public static readonly System.Diagnostics.Metrics.Counter<long> SenderCapExceeded = Meter.CreateCounter<long>("Intake.SenderCapExceeded");
}
