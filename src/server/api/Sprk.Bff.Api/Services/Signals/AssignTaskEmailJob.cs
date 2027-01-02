using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// The ADR-004 <see cref="IJobHandler"/> for Assign Task's system-mailbox email (task 168, D-194): the fallback
/// <see cref="AssignTaskNotifier.NotifyAsync"/> queues when the assigner's own send fails or times out. It sends from
/// <c>Communication:DefaultMailbox</c> through <see cref="AssignTaskNotifier.SendFromSystemMailboxAsync"/>.
/// </summary>
/// <remarks>
/// <para><b>Once per task.</b> Three layers, strongest last: an idempotency entry under the task's key (set after a send), a processing
/// lock owned by this job id (a second copy is refused while the first runs, and a refusal is a retry, never a completion; a redelivery
/// of this job takes over its own dead lock once it is <c>IdempotencyService.OwnerTakeoverAge</c> old), and the durable check in the notifier (an email whose <c>sprk_communication</c> carries the task's correlation id is not sent again). The
/// read of the idempotency entry fails open, which is why the last layer is a Dataverse read.</para>
/// <para><b>Outcomes.</b> Sent, already sent, nothing to send (the task or contact is gone, the task was closed or reassigned, or the
/// contact has no address) and not allowed (the recipient gate refused the assignee at send time, D-199 Q2) are <c>Success</c>. An
/// unreadable payload, and a fault no retry can fix (fix round, review finding 5: a 4xx from the send path such as an unset or
/// unapproved <c>DefaultMailbox</c>, an owner refusal or a validation error, and an <see cref="InvalidOperationException"/>) are
/// <c>Poisoned</c>. A gate that could not check (<see cref="AssignTaskSystemEmailOutcome.Unverified"/>), any other fault (Graph 5xx,
/// Dataverse, a timeout), a refused processing lock and one that could not be asked for (#4300) are <c>Failure</c>: redelivered, then dead-lettered by <c>ServiceBusJobProcessor</c>.
/// A refused lock is never a <c>Success</c>: it does not prove an email was sent (it may be this job's own leftover lock, after an attempt
/// failed and its release hit a cache fault, still younger than the takeover age), and completing would drop the email silently. The
/// processor redelivers after a growing delay (<see cref="JobContract.RetryDelay"/>), so a later delivery takes a leftover lock over, or
/// finds the email already sent (the check before the lock stays <c>Success</c>); a job refused on every delivery is dead-lettered (visible).
/// Faults are logged by exception type and error code, never the exception (its message can name an address).</para>
/// <para>The payload and every log line hold ids only. Placement (ADR-004, ADR-052): a queue consumer on the existing main-queue seam,
/// the <see cref="GateDecisionRecordJobHandler"/> shape. §11: see <see cref="AssignTaskNotifier"/>.</para>
/// </remarks>
public sealed class AssignTaskEmailJobHandler : IJobHandler
{
    /// <summary>The <see cref="JobOutcome"/> error text of a job refused the task's processing lock (a log and dead-letter reason).</summary>
    internal const string LockRefusedError = "ProcessingLockRefused";

    /// <summary>How long a job holds the task's processing lock.</summary>
    internal static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(5);

    /// <summary>How long the "sent" entry is kept (beyond the broker's redelivery window).</summary>
    internal static readonly TimeSpan SentRetention = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions PayloadOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly AssignTaskNotifier _notifier;
    private readonly IIdempotencyService _idempotency;
    private readonly ILogger<AssignTaskEmailJobHandler> _logger;

    public AssignTaskEmailJobHandler(AssignTaskNotifier notifier, IIdempotencyService idempotency, ILogger<AssignTaskEmailJobHandler> logger)
    {
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => AssignTaskNotifier.JobTypeName;

    /// <summary>The idempotency key of one task's email.</summary>
    internal static string KeyFor(Guid taskId) => $"assign-task-email:{taskId:N}";

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stopwatch = Stopwatch.StartNew();

        if (!TryReadPayload(job, out var payload))
        {
            _logger.LogError(AssignTaskNotifierEvents.SystemEmailJob,
                "[ASSIGN-TASK-NOTIFY] job {JobId} has an unreadable payload; it is poisoned (a retry cannot fix it).", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, "Invalid assign-task email payload", job.Attempt, stopwatch.Elapsed);
        }

        var key = KeyFor(payload.TaskId);
        if (await _idempotency.IsEventProcessedAsync(key, ct).ConfigureAwait(false))
        {
            _logger.LogInformation(AssignTaskNotifierEvents.SystemEmailJob,
                "[ASSIGN-TASK-NOTIFY] job {JobId}: the email for task {TaskId} was already sent.", job.JobId, payload.TaskId);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }

        var owner = job.JobId.ToString("N", CultureInfo.InvariantCulture);
        bool acquired;
        try
        {
            acquired = await _idempotency.TryAcquireProcessingLockAsync(key, owner, LockDuration, ct).ConfigureAwait(false);
        }
        catch (ProcessingLockUnavailableException ex)
        {
            // #4300: the lock's store gave no answer. A Failure like a held lock, so the job keeps all its deliveries; no email was sent.
            _logger.Log(job.IsFinalDelivery ? LogLevel.Error : LogLevel.Warning, AssignTaskNotifierEvents.SystemEmailJob,
                "[ASSIGN-TASK-NOTIFY] job {JobId} not run: the processing lock for task {TaskId} could not be asked for ({ExceptionType}); it will be " +
                "redelivered (attempt {Attempt}, delivery {Delivery}), and dead-lettered after the last delivery.",
                job.JobId, payload.TaskId, (ex.InnerException ?? ex).GetType().Name, job.Attempt, job.DeliveryCount);
            return JobOutcome.Failure(job.JobId, JobType, ProcessingLockUnavailableException.JobError, job.Attempt, stopwatch.Elapsed);
        }

        if (!acquired)
        {
            // A refused lock is not proof that the email was sent: it may be a concurrent copy that is still sending, or this job's OWN
            // leftover lock (its earlier attempt failed and the release hit a cache fault; the lock is younger than
            // IdempotencyService.OwnerTakeoverAge). Completing here would drop the email, so it is a Failure: the processor abandons it
            // for redelivery and dead-letters it after the last delivery. The lock is not ours, so it is neither released nor sent under.
            if (job.IsFinalDelivery)
            {
                _logger.LogError(AssignTaskNotifierEvents.SystemEmailJob,
                    "[ASSIGN-TASK-NOTIFY] job {JobId} for task {TaskId} was refused the processing lock on its final delivery " +
                    "(attempt {Attempt}, delivery {Delivery}); it will be dead-lettered and no email was sent by it.",
                    job.JobId, payload.TaskId, job.Attempt, job.DeliveryCount);
            }
            else
            {
                _logger.LogWarning(AssignTaskNotifierEvents.SystemEmailJob,
                    "[ASSIGN-TASK-NOTIFY] job {JobId} not run: the processing lock for task {TaskId} is held; it will be redelivered " +
                    "(attempt {Attempt}, delivery {Delivery}), and dead-lettered after the last delivery.",
                    job.JobId, payload.TaskId, job.Attempt, job.DeliveryCount);
            }

            return JobOutcome.Failure(job.JobId, JobType, LockRefusedError, job.Attempt, stopwatch.Elapsed);
        }

        try
        {
            var outcome = await _notifier.SendFromSystemMailboxAsync(payload, ct).ConfigureAwait(false);
            if (outcome is AssignTaskSystemEmailOutcome.Sent or AssignTaskSystemEmailOutcome.AlreadySent)
                await _idempotency.MarkEventAsProcessedAsync(key, SentRetention, CancellationToken.None).ConfigureAwait(false);

            if (outcome == AssignTaskSystemEmailOutcome.Unverified)
            {
                // Fail closed now; whether the assignee may be emailed is asked again on the redelivery.
                _logger.LogWarning(AssignTaskNotifierEvents.SystemEmailJob,
                    "[ASSIGN-TASK-NOTIFY] job {JobId}: whether contact {ContactId} may be emailed about task {TaskId} could not be checked; " +
                    "nothing sent, it will be redelivered (attempt {Attempt}, delivery {Delivery}).",
                    job.JobId, payload.AssigneeContactId, payload.TaskId, job.Attempt, job.DeliveryCount);
                return JobOutcome.Failure(job.JobId, JobType, "recipient_unverified", job.Attempt, stopwatch.Elapsed);
            }

            _logger.LogInformation(AssignTaskNotifierEvents.SystemEmailJob,
                "[ASSIGN-TASK-NOTIFY] job {JobId} done: task {TaskId}, contact {ContactId}: {Outcome}.",
                job.JobId, payload.TaskId, payload.AssigneeContactId, outcome);
            return JobOutcome.Success(job.JobId, JobType, stopwatch.Elapsed);
        }
        catch (Exception ex) when (IsPermanent(ex))
        {
            _logger.LogError(AssignTaskNotifierEvents.SystemEmailJob,
                "[ASSIGN-TASK-NOTIFY] job {JobId}: the system-mailbox email for task {TaskId} cannot succeed ({ExceptionType}, {ErrorCode}); " +
                "it is poisoned, not retried.", job.JobId, payload.TaskId, ex.GetType().Name, AssignTaskNotifier.ErrorCode(ex));
            return JobOutcome.Poisoned(job.JobId, JobType, $"{ex.GetType().Name} {AssignTaskNotifier.ErrorCode(ex)}", job.Attempt, stopwatch.Elapsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(AssignTaskNotifierEvents.SystemEmailJob,
                "[ASSIGN-TASK-NOTIFY] job {JobId}: the system-mailbox email for task {TaskId} failed ({ExceptionType}, {ErrorCode}); it will be " +
                "redelivered (attempt {Attempt}, delivery {Delivery}).",
                job.JobId, payload.TaskId, ex.GetType().Name, AssignTaskNotifier.ErrorCode(ex), job.Attempt, job.DeliveryCount);
            return JobOutcome.Failure(job.JobId, JobType, ex.GetType().Name, job.Attempt, stopwatch.Elapsed);
        }
        finally
        {
            // Not with ct: a cancelled token never reaches the cache (task 068, #1086).
            await _idempotency.ReleaseProcessingLockAsync(key, owner, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>A fault no redelivery can fix (review finding 5): a 4xx from the send path (an unset or unapproved sender, an owner
    /// refusal, a validation error) or an <see cref="InvalidOperationException"/> (a configuration or contract fault). Not 408 or 429
    /// (fix round 2): a timeout, Graph throttling and the send path's own daily limit (<c>DAILY_SEND_LIMIT_REACHED</c>) pass with
    /// time, so they are retried, never dead-lettered.</summary>
    internal static bool IsPermanent(Exception ex) => ex switch
    {
        Sprk.Bff.Api.Infrastructure.Exceptions.SdapProblemException { StatusCode: >= 400 and < 500 and not 408 and not 429 } => true,
        InvalidOperationException => true,
        _ => false,
    };

    private static bool TryReadPayload(JobContract job, out AssignTaskEmailPayload payload)
    {
        payload = null!;
        if (job.Payload is null) return false;

        AssignTaskEmailPayload? read;
        try
        {
            read = job.Payload.Deserialize<AssignTaskEmailPayload>(PayloadOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        if (read is null || read.TaskId == Guid.Empty || read.AssigneeContactId == Guid.Empty)
            return false;

        payload = read;
        return true;
    }
}
