using System.Diagnostics;
using System.Text.Json;
using Sprk.Bff.Api.Services.Communication;

namespace Sprk.Bff.Api.Services.Jobs.Handlers;

/// <summary>
/// Job handler for incoming email communication processing.
/// Extracts mailbox and message ID from the job payload, then delegates to
/// IncomingCommunicationProcessor for full message fetch, Dataverse record creation,
/// attachment processing, and .eml archival.
///
/// Follows ADR-004 for job contract patterns and idempotency.
/// The processor handles deduplication via sprk_graphmessageid checks, and resumes an email whose run did not finish (#2625).
/// </summary>
/// <remarks>
/// Job type: "IncomingCommunication"
/// Enqueued by: CommunicationEndpoints.HandleIncomingWebhookAsync
/// Payload fields: SubscriptionId, Resource, MessageId, ChangeType, TenantId, TriggerSource
///
/// The Resource field contains the Graph resource path:
///   "users/{mailbox}/mailFolders/{folder}/messages/{messageId}"
/// or "users/{mailbox}/messages/{messageId}"
///
/// Idempotency key pattern: IncomingComm:{subscriptionId}:{messageId}
/// </remarks>
public class IncomingCommunicationJobHandler : IJobHandler
{
    private readonly IncomingCommunicationProcessor _processor;
    private readonly NotificationService _notifications;
    private readonly Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Configuration.CommunicationOptions> _options;
    private readonly ILogger<IncomingCommunicationJobHandler> _logger;

    /// <summary>
    /// Job type constant - must match JobTypeIncomingCommunication in CommunicationEndpoints.
    /// </summary>
    public const string JobTypeName = "IncomingCommunication";

    public IncomingCommunicationJobHandler(
        IncomingCommunicationProcessor processor,
        NotificationService notifications,
        Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Configuration.CommunicationOptions> options,
        ILogger<IncomingCommunicationJobHandler> logger)
    {
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => JobTypeName;

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            _logger.LogInformation(
                "Processing incoming communication job {JobId}, Attempt {Attempt}/{MaxAttempts}, " +
                "CorrelationId {CorrelationId}",
                job.JobId, job.Attempt, job.MaxAttempts, job.CorrelationId);

            // Parse payload
            var payload = ParsePayload(job.Payload);
            if (payload is null)
            {
                _logger.LogError(
                    "Invalid payload for incoming communication job {JobId}",
                    job.JobId);
                return Held(
                    job,
                    "Invalid job payload: could not extract MessageId or Resource",
                    stopwatch.Elapsed, HeldEmail.InvalidPayloadReason);
            }

            var messageId = payload.MessageId;
            var mailboxIdentifier = ExtractMailboxFromResource(payload.Resource);

            if (string.IsNullOrEmpty(messageId))
            {
                _logger.LogError(
                    "Missing MessageId in incoming communication job {JobId} payload",
                    job.JobId);
                return Held(
                    job,
                    "Missing MessageId in job payload",
                    stopwatch.Elapsed, HeldEmail.InvalidPayloadReason);
            }

            if (string.IsNullOrEmpty(mailboxIdentifier))
            {
                _logger.LogError(
                    "Could not extract mailbox email from Resource '{Resource}' in job {JobId}",
                    payload.Resource, job.JobId);
                return Held(
                    job,
                    $"Could not extract mailbox email from Resource: {payload.Resource}",
                    stopwatch.Elapsed, HeldEmail.InvalidPayloadReason);
            }

            _logger.LogInformation(
                "Dispatching to IncomingCommunicationProcessor | Mailbox: {Mailbox}, " +
                "MessageId: {MessageId}, SubscriptionId: {SubscriptionId}, JobId: {JobId}",
                mailboxIdentifier, messageId, payload.SubscriptionId, job.JobId);

            // Delegate to processor — GUID-to-email resolution is handled inside the processor
            // via subscription-based matching (shared mailboxes can't be resolved via Graph Users API)
            await _processor.ProcessAsync(mailboxIdentifier, messageId, payload.SubscriptionId, ct, job.JobId, isRetry: job.DeliveryCount > 1,
                jobCreatedAt: job.CreatedAt);

            stopwatch.Stop();
            _logger.LogInformation(
                "Incoming communication job {JobId} completed in {Duration}ms | " +
                "Mailbox: {Mailbox}, MessageId: {MessageId}",
                job.JobId, stopwatch.ElapsedMilliseconds, mailboxIdentifier, messageId);

            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // #2625: the host stops. The message is redelivered and the next run resumes the email.
            stopwatch.Stop();
            _logger.LogInformation("Incoming communication job {JobId} stopped with its host; it is redelivered.", job.JobId);
            return JobOutcome.Failure(
                job.JobId, JobType, "The host stopped while the inbound email was processed.", job.Attempt, stopwatch.Elapsed);
        }
        catch (InboundEmailUnfinishedException unfinished)
        {
            stopwatch.Stop();
            return await UnfinishedAsync(job, unfinished, stopwatch.Elapsed, ct);
        }
        catch (Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException hold)
        {
            stopwatch.Stop();
            return await HoldAsync(job, hold, stopwatch.Elapsed, ct);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            // #4717: what reaches here failed before a row of the email was known, and is retried whatever its cause. The types and the
            // stack only: a message can carry a name.
            _logger.LogWarning(
                "Incoming communication job {JobId} failed before a record of the email existed: {Failure}\n{StackTrace}",
                job.JobId, IncomingCommunicationProcessor.DescribeFailure(ex), ex.StackTrace);
            return await UnfinishedAsync(
                job,
                new InboundEmailUnfinishedException(InboundEmailUnfinishedReason.NotCreated, communicationId: null, innerException: ex),
                stopwatch.Elapsed, ct);
        }
    }

    /// <summary>
    /// #2625: the email's run stopped before its end. Retried until the last delivery, whatever the cause: each run goes on where the
    /// one before it stopped. At the last delivery the email stays as it is filed, its job is dead-lettered and the administrators are
    /// told once, so a file that can never be stored ends as a visible gap and never as success. Another run holding the lock is no
    /// failure of the email, so nobody is told. A message that is gone from the mailbox is not retried (#4717);
    /// the administrators are told only when an earlier delivery failed, so the email may be lost through a fault of this side. Nor is an
    /// email whose markers expired (#4825): no delivery can tell what it lacks, so its job goes back to the dead-letter at once.
    /// </summary>
    private async Task<JobOutcome> UnfinishedAsync(
        JobContract job, InboundEmailUnfinishedException unfinished, TimeSpan elapsed, CancellationToken ct)
    {
        // The exception itself is not logged: what it wraps can carry a name.
        if (!job.IsFinalDelivery
            && unfinished.Reason is not (InboundEmailUnfinishedReason.MessageGone or InboundEmailUnfinishedReason.TooOldToResume))
        {
            _logger.LogWarning(
                "Incoming communication job {JobId} unfinished ({Reason}, {Cause}) on attempt {Attempt}/{MaxAttempts} (delivery "
                + "{DeliveryCount}/{MaxDeliveryCount}): {Error} Retrying.",
                job.JobId, unfinished.Reason, unfinished.InnerException?.GetType().Name, job.Attempt, job.MaxAttempts,
                job.DeliveryCount, JobContract.MaxDeliveryCount, unfinished.Message);
            return JobOutcome.Failure(job.JobId, JobType, unfinished.Message, job.Attempt, elapsed);
        }

        var goneAtFirstSight = unfinished.Reason == InboundEmailUnfinishedReason.MessageGone && job.DeliveryCount <= 1;
        _logger.Log(
            goneAtFirstSight ? LogLevel.Warning : LogLevel.Error,
            "Incoming communication job {JobId} dead-lettered unfinished ({Reason}, {Cause}): communication {CommunicationId}, "
            + "up to {MissingFiles} file(s) missing. {Error}",
            job.JobId, unfinished.Reason, unfinished.InnerException?.GetType().Name, unfinished.CommunicationId,
            unfinished.MissingFiles, unfinished.Message);

        if (!goneAtFirstSight
            && unfinished.Reason != InboundEmailUnfinishedReason.LockNotAcquired
            && ParsePayload(job.Payload)?.MessageId is { Length: > 0 } graphMessageId)
        {
            try
            {
                if (unfinished.Reason == InboundEmailUnfinishedReason.IntakeRefused)
                {
                    await _processor.AlertIntakeRefusedAsync(
                        graphMessageId, unfinished.CommunicationId, unfinished.SenderHash, unfinished.MissingFiles, ct,
                        unfinished.LeftRequestId);
                    return Held(job, unfinished.Message, elapsed, unfinished.Reason.ToString(), unfinished.CommunicationId);
                }

                await _processor.AlertAdministratorsAsync(
                    unfinished.Reason switch
                    {
                        InboundEmailUnfinishedReason.StorageIncomplete => IncomingCommunicationProcessor.InboundAlert.FilesMissing,
                        InboundEmailUnfinishedReason.LookupFailed => IncomingCommunicationProcessor.InboundAlert.MayBeAbsent,
                        InboundEmailUnfinishedReason.NotStarted => IncomingCommunicationProcessor.InboundAlert.NotStarted,
                        InboundEmailUnfinishedReason.NotCreated => IncomingCommunicationProcessor.InboundAlert.NotCreated,
                        InboundEmailUnfinishedReason.MessageGone => IncomingCommunicationProcessor.InboundAlert.MessageGoneUnprocessed,
                        InboundEmailUnfinishedReason.StateUnknown => IncomingCommunicationProcessor.InboundAlert.StateUnknown,
                        InboundEmailUnfinishedReason.TooOldToResume => IncomingCommunicationProcessor.InboundAlert.TooOldToResume,
                        InboundEmailUnfinishedReason.IntakeIncomplete => IncomingCommunicationProcessor.InboundAlert.IntakeIncomplete,
                        _ => IncomingCommunicationProcessor.InboundAlert.NotFinished,
                    },
                    graphMessageId, unfinished.CommunicationId, unfinished.MissingFiles, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not alert the administrators about the unfinished email of job {JobId}", job.JobId);
            }
        }

        var outcome = Held(job, unfinished.Message, elapsed, unfinished.Reason.ToString(), unfinished.CommunicationId);
        outcome.DeadLetterReason = goneAtFirstSight ? DeadLetterQueueService.LeftMailboxReason : null;
        return outcome;
    }

    /// <summary>
    /// HOLD (task 146; owner round 3 amendment R3 — "never create a record nobody can see"). The email names a record
    /// whose owner cannot be resolved (unreadable, flagged secure but not isolated, its team missing). Nothing was
    /// written. Retry — the usual cause is transient or a provisioning step in flight — and at the last attempt leave
    /// it UNPROCESSED in the ingestion queue (dead-letter) and alert the administrators. Never Success, never a create
    /// owned by a memberless team.
    /// </summary>
    internal async Task<JobOutcome> HoldAsync(
        JobContract job, Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException hold, TimeSpan elapsed,
        CancellationToken ct)
    {
        // r2 (verifier item 11): the LAST delivery is the processor's dead-letter condition — attempts exhausted OR the
        // broker's delivery count reached. A redelivered message keeps its Attempt, so keying on attempts alone let the
        // processor dead-letter the email by delivery count while this answered "retry", and no administrator was told.
        if (!job.IsFinalDelivery)
        {
            _logger.LogWarning(
                "Incoming communication job {JobId} HELD on attempt {Attempt}/{MaxAttempts} (delivery {DeliveryCount}/{MaxDeliveryCount}): {Error}. Retrying.",
                job.JobId, job.Attempt, job.MaxAttempts, job.DeliveryCount, JobContract.MaxDeliveryCount, hold.Message);
            return JobOutcome.Failure(job.JobId, JobType, hold.Message, job.Attempt, elapsed);
        }

        _logger.LogCritical(
            "Incoming communication job {JobId} HELD after {Attempt} attempts and dead-lettered unprocessed: "
            + "{Error} (RefusalCode {RefusalCode}). Nothing was written to Dataverse; resolve the record's ownership "
            + "and resubmit the dead-lettered message. CorrelationId {CorrelationId}",
            job.JobId, job.Attempt, hold.Message, hold.RefusalCode, job.CorrelationId);
        await AlertAdministratorsAsync(job, hold, ct);
        return Held(job, hold.Message, elapsed, HeldEmail.RecordOwnerUnresolvedReason);
    }

    /// <summary>The job is dead-lettered, with the code (and the communication, when the e-mail is filed) that the list of held e-mails shows.</summary>
    private JobOutcome Held(JobContract job, string error, TimeSpan elapsed, string reason, Guid? communicationId = null)
    {
        var outcome = JobOutcome.Poisoned(job.JobId, JobType, error, job.Attempt, elapsed);
        outcome.HeldReason = reason;
        outcome.HeldCommunicationId = communicationId;
        return outcome;
    }

    /// <summary>
    /// One in-app notification per configured administrator (<c>Communication:OwnershipHoldAlertUserIds</c>) for a HELD
    /// email, carrying what an administrator needs to resolve it: the refusal code and reason, the job id and its
    /// correlation id (which find the dead-lettered message). Best-effort per recipient — an alert failure never turns
    /// the hold into anything else; the Critical log above is the floor.
    /// </summary>
    private async Task AlertAdministratorsAsync(
        JobContract job, Sprk.Bff.Api.Services.Dataverse.RecordOwnerUnresolvedException hold, CancellationToken ct)
    {
        var recipients = _options.Value.OwnershipHoldAlertUserIds ?? Array.Empty<Guid>();
        if (recipients.Length == 0)
        {
            _logger.LogWarning(
                "No administrators configured (Communication:OwnershipHoldAlertUserIds) for the held email of job {JobId}; "
                + "the Critical log entry is the only alert.",
                job.JobId);
            return;
        }

        // The identifiers and the instruction come first: appnotification.body holds 500 characters and
        // NotificationService shortens a longer body, so the variable-length hold message goes last.
        var body =
            $"An inbound email was not filed and is held in the ingestion queue's dead-letter.\n"
            + $"Refusal: {hold.RefusalCode}\nJob: {job.JobId}\nCorrelation: {job.CorrelationId}\n"
            + "Resolve the record's ownership (for a secure record: complete its provisioning), then resubmit the message.\n"
            + hold.Message;
        foreach (var userId in recipients.Where(id => id != Guid.Empty).Distinct())
        {
            try
            {
                await _notifications.CreateNotificationAsync(
                    userId,
                    title: "Inbound email held: record owner unresolved",
                    body: body,
                    category: "error",
                    priority: Sprk.Bff.Api.Services.AppNotificationOptions.Priority.High, // the highest appnotification priority (there is no Critical)
                    cancellationToken: ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex, "Could not alert administrator {UserId} about the held email of job {JobId}", userId, job.JobId);
            }
        }
    }

    /// <summary>
    /// Extracts the mailbox email from the Graph resource path.
    /// Resource format: "users/{mailboxEmail}/mailFolders/{folder}/messages/{messageId}"
    ///               or "users/{mailboxEmail}/messages/{messageId}"
    /// </summary>
    private static string? ExtractMailboxFromResource(string? resource)
    {
        if (string.IsNullOrEmpty(resource))
            return null;

        // Expected: "users/{email}/..." — extract the segment after "users/"
        const string prefix = "users/";
        var startIndex = resource.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (startIndex < 0)
            return null;

        var emailStart = startIndex + prefix.Length;
        var nextSlash = resource.IndexOf('/', emailStart);

        return nextSlash > emailStart
            ? resource[emailStart..nextSlash]
            : resource[emailStart..]; // email is the last segment (unlikely but safe)
    }

    private IncomingCommunicationPayload? ParsePayload(JsonDocument? payload)
    {
        if (payload is null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<IncomingCommunicationPayload>(payload, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse incoming communication job payload");
            return null;
        }
    }
}

/// <summary>
/// Payload structure for incoming communication jobs.
/// Matches the anonymous object serialized in HandleIncomingWebhookAsync.
/// </summary>
public class IncomingCommunicationPayload
{
    /// <summary>Graph subscription ID that received the notification.</summary>
    public string? SubscriptionId { get; set; }

    /// <summary>Graph resource path (e.g., "users/{email}/messages/{id}").</summary>
    public string? Resource { get; set; }

    /// <summary>Graph message ID.</summary>
    public string? MessageId { get; set; }

    /// <summary>Change type (e.g., "created").</summary>
    public string? ChangeType { get; set; }

    /// <summary>Azure AD tenant ID.</summary>
    public string? TenantId { get; set; }

    /// <summary>Source of the trigger (e.g., "GraphWebhook").</summary>
    public string? TriggerSource { get; set; }
}
