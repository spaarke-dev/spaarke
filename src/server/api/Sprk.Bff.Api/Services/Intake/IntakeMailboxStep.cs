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
/// <param name="FailedBefore">The door failed on this email before, so a late delivery is a resubmit, not an old Inbox.</param>
/// <param name="ReadFilesAsync">Reads the email's files that count (the inbound filter applied). Called only when a run will start.</param>
public sealed record IntakeMail(
    Guid MailboxId, Guid CommunicationId, string? Sender, DateTimeOffset? ReceivedAt, IReadOnlyList<string> AnsweredMessageIds, bool IsAutomatic,
    bool FailedBefore,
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

    /// <summary>A reply on a request that came in by another door: filed, no request and no run.</summary>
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

    /// <summary>How many of the answered message ids are looked up, nearest first.</summary>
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
    /// True for mail a machine sent on its own (RFC 3834 <c>Auto-Submitted</c> other than <c>no</c>, the older auto-reply headers, an empty
    /// <c>Return-Path</c>: a bounce). Without this rule our own status email and the requester's out-of-office reply would start run after run.
    /// </summary>
    public static bool IsAutomatic(IEnumerable<(string Name, string? Value)> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        foreach (var (name, raw) in headers)
        {
            var value = raw?.Trim() ?? string.Empty;
            if ((Is(name, "Auto-Submitted") && value.Length > 0 && !value.StartsWith("no", StringComparison.OrdinalIgnoreCase))
                || Is(name, "X-Autoreply") || Is(name, "X-Autorespond")
                || (Is(name, "Return-Path") && value == "<>"))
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

    private bool IsOld(IntakeMail mail) => !mail.FailedBefore && IsOld(mail.ReceivedAt);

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
        var hasOwnRequest = await _submit.FindRequestAsync(ownRequestId, ct).ConfigureAwait(false) is not null;
        if (!hasOwnRequest)
        {
            answered = await FindAnsweredRequestAsync(mail, ct).ConfigureAwait(false);
            if (answered is { IsEmailRequest: false })
            {
                _logger.LogWarning(
                    "Email door: {CommunicationId} replies on request {RequestId}, which came in by another door; filed, no run",
                    mail.CommunicationId, answered.Request.Id);
                return IntakeMailOutcome.OtherDoorsRequest;
            }
        }

        var replyTo = answered?.Request.Id;

        // A repeat of an email whose run exists reads no file again. The cap is asked only before anything of the email exists.
        var hasRun = await _submit.HasRunAsync(replyTo ?? ownRequestId, PassFor(mail.CommunicationId), ct).ConfigureAwait(false);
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
        var leftBefore = hasOwnRequest ? ownRequestId : mail.FailedBefore ? replyTo : null;
        if (!hasRun && answered is not null && RefusedReply(mail, answered) is { } refusedReply)
        {
            _logger.LogWarning("Email door: {CommunicationId} replies on request {RequestId} ({Outcome}); filed, no run",
                mail.CommunicationId, replyTo, refusedReply);
            return new(refusedReply, leftBefore);
        }

        // Before a file is read or a row is written, and again before each file (SubmitMailAsync): a person can file the email meanwhile.
        bool ordinary;
        try
        {
            ordinary = hasRun || await IsOrdinaryAsync(mail.CommunicationId, replyTo, ct).ConfigureAwait(false);
        }
        catch (IntakeMailUnfinishedException ex) when (leftBefore is not null)
        {
            throw new IntakeMailUnfinishedException(mail.CommunicationId, ex.Outcome) { LeftRequestId = leftBefore };
        }

        if (!ordinary)
        {
            _logger.LogWarning("Email door: {CommunicationId} may not be copied from where it is filed; filed, no run", mail.CommunicationId);
            return new(IntakeMailOutcome.ContainerRefused, leftBefore);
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
                PassFor(mail.CommunicationId), mail.MailboxId, mail.CommunicationId,
                mailbox.GetAttributeValue<OptionSetValue>(DefaultRequestType)?.Value, replyTo,
                replyTo is null ? await FindRequesterAsync(mail.Sender, ct).ConfigureAwait(false) : null, files,
                async token => hasRun || await MayStillCopyAsync(mail.CommunicationId, replyTo, token).ConfigureAwait(false)), ct).ConfigureAwait(false);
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
        var stage = answered.Request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestIntakeStage)?.Value;
        if (stage is IntakeRequestStages.Closed or IntakeRequestStages.Returned
            || answered.Request.GetAttributeValue<OptionSetValue>("statecode") is { Value: not 0 })
        {
            return IntakeMailOutcome.RequestEnded;
        }

        var wasPartOfIt = !string.IsNullOrWhiteSpace(mail.Sender)
            && new[] { CommunicationFrom, CommunicationTo, CommunicationCc }
                .SelectMany(column => (answered.Email.GetAttributeValue<string>(column) ?? string.Empty).Split([';', ',']))
                .Any(address => string.Equals(address.Trim(), mail.Sender.Trim(), StringComparison.OrdinalIgnoreCase));
        return wasPartOfIt ? null : IntakeMailOutcome.ReplyFromOutsider;
    }

    /// <summary><see cref="IsOrdinaryAsync"/> while files are being copied: an answer that cannot be told now stops the copy as a no does.</summary>
    private async Task<bool> MayStillCopyAsync(Guid communicationId, Guid? replyTo, CancellationToken ct)
    {
        try
        {
            return await IsOrdinaryAsync(communicationId, replyTo, ct).ConfigureAwait(false);
        }
        catch (IntakeMailUnfinishedException)
        {
            return false; // the job retries and asks again
        }
    }

    /// <summary>
    /// Whether the email may be copied to an ordinary request: its filing is decided, and neither where it is filed nor any record the filing
    /// considered (<see cref="AssociationProvenance.Candidates"/>, written or not) is secure or restricted. No candidate at all is ordinary.
    /// </summary>
    /// <exception cref="IntakeMailUnfinishedException">It cannot be told now, or the filing was not written: the job retries, and at its last
    /// delivery a person is told.</exception>
    private async Task<bool> IsOrdinaryAsync(Guid communicationId, Guid? replyTo, CancellationToken ct)
    {
        var row = await _entities.RetrieveAsync(CommunicationEntity, communicationId, ["sprk_associationprovenance"], ct).ConfigureAwait(false);
        if (AssociationProvenanceJson.Read(row.GetAttributeValue<string>("sprk_associationprovenance")) is not { } filing)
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
        var candidates = new HashSet<(string Table, Guid Id)>();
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

        if (!await IsOutsideSecureRecordsAsync(communicationId, replyTo, ct).ConfigureAwait(false))
        {
            return false;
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
            _logger.LogWarning("Email door: {CommunicationId}: a record it may belong to was refused ({Code})", communicationId, problem.Code);
            throw new IntakeMailUnfinishedException(communicationId, IntakeSubmitOutcome.ContainerRefused);
        }

        return !await IsRestrictedAsync(communicationId, candidates, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the email itself, a record it is filed under or a candidate is Restricted, by the one lineage walk
    /// (<see cref="InheritedAccessPermission"/>). A blank value is Standard; a value that is no known level is Restricted.
    /// </summary>
    private async Task<bool> IsRestrictedAsync(Guid communicationId, IReadOnlyCollection<(string Table, Guid Id)> candidates, CancellationToken ct)
    {
        var walk = new ParentLineageWalk(_entities, _columns, [InheritedAccessPermission.Column]);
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
    /// The request the email answers. Told ONLY by the filed emails whose message ids it answers, nearest
    /// first. Never by its own filing (quoting a request number files an email on that request), by its thread (emails of several senders can
    /// share one), or by text. No known email answered: a new request.
    /// </summary>
    private async Task<Answered?> FindAnsweredRequestAsync(IntakeMail mail, CancellationToken ct)
    {
        var ids = mail.AnsweredMessageIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Take(MaxAnswered).ToArray();
        if (ids.Length == 0)
        {
            return null;
        }

        string[] columns = [CommunicationMessageId, CommunicationRequest, CommunicationDirection, CommunicationFrom, CommunicationTo, CommunicationCc, "createdon"];
        var emails = await ReadAsync(CommunicationEntity, columns, MaxEmailsRead, ct,
            new ConditionExpression(CommunicationMessageId, ConditionOperator.In, [.. ids.Cast<object>()])).ConfigureAwait(false);
        foreach (var email in ids.SelectMany(id => emails.Where(e =>
            e.Id != mail.CommunicationId && string.Equals(e.GetAttributeValue<string>(CommunicationMessageId), id, StringComparison.Ordinal))))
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

            if (started.Any(r => r.Id == IntakeRequestSubmitService.MailRequestIdFor(answered.Id)))
            {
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
