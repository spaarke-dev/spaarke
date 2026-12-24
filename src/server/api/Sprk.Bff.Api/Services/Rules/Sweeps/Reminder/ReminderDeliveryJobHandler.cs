using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

/// <summary>One reminder to deliver: ids, a period code and dates only. With a person and a time, one person's snooze.</summary>
public sealed record ReminderDeliveryPayload(Guid TaskId, string Offset, string DueDate, Guid? Person = null, DateTimeOffset? SnoozeUntil = null)
{
    /// <summary>The deterministic key of this delivery (ADR-004), and the base of every recipient's outbox row id.</summary>
    internal string Key()
    {
        var key = $"rules-reminder|{TaskId:D}|{Offset}|{DueDate}";
        return Person is { } person ? $"{key}|{person:D}|{SnoozeUntil!.Value.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}" : key;
    }
}

/// <summary>
/// spaarke-rules-engine-r1 task 412 (FR-22, ADR-004): delivers one reminder. It plans the Task again before it sends, so a Task that has closed,
/// moved, been snoozed or been suppressed since the sweep queued it sends nothing. It sends first and logs after; the outbox row ids, not the
/// log, stop a second notice.
/// </summary>
public sealed class ReminderDeliveryJobHandler : IJobHandler
{
    public const string JobTypeName = "rules.reminder";

    internal const string PayloadInvalidCode = "reminder.payload.invalid";
    internal const string PlanUnavailableCode = "reminder.plan_unavailable";
    internal const string RecipientFaultCode = "reminder.recipient_fault";
    internal const string FaultCode = "reminder.fault";
    internal const string ReassignedCode = "reminder.reassigned";
    internal const string RecipientsChangedCode = "reminder.recipients_changed_during_delivery";

    internal const string HoldKeyPrefix = "rules:reminder:hold:";

    /// <summary>
    /// How long the sweep leaves a reminder alone after a delivery that reached nobody, or whose last attempt faulted. Without it the sweep would
    /// queue it (and, on a lasting fault, dead-letter it) on every run. Short, because someone may become reachable meanwhile, and never past the
    /// end of the due date.
    /// </summary>
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromHours(2);

    /// <summary>The same for a reminder that WAS sent but could not be logged: nobody is waiting for it.</summary>
    internal static readonly TimeSpan SentHold = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<ReminderDeliveryJobHandler> _logger;

    // Only the provider: the processor builds every handler for every message, so this one's services are resolved when it runs.
    public ReminderDeliveryJobHandler(IServiceProvider services, TimeProvider time, ILogger<ReminderDeliveryJobHandler> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string JobType => JobTypeName;

    internal static string DateText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static JobContract CreateJob(ReminderDeliveryPayload payload, string correlationId, DateTimeOffset now) => new()
    {
        JobId = Guid.NewGuid(),
        JobType = JobTypeName,
        SubjectId = payload.TaskId.ToString("D"),
        CorrelationId = correlationId,
        IdempotencyKey = payload.Key(),
        Attempt = 1,
        MaxAttempts = JobContract.MaxDeliveryCount,
        CreatedAt = now,
        Payload = JsonSerializer.SerializeToDocument(payload, Json),
    };

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var watch = Stopwatch.StartNew();
        if (!TryRead(job, out var payload, out var due))
        {
            _logger.LogError("[RULES-REMINDER] job {JobId} has an unreadable payload; it is poisoned.", job.JobId);
            return JobOutcome.Poisoned(job.JobId, JobType, PayloadInvalidCode, job.Attempt, watch.Elapsed);
        }

        try
        {
            var fault = await DeliverAsync(job, payload, due, ct).ConfigureAwait(false);
            return fault is null
                ? JobOutcome.Success(job.JobId, JobType, watch.Elapsed)
                : JobOutcome.Failure(job.JobId, JobType, fault, job.Attempt, watch.Elapsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The type only: a message can name a column value.
            _logger.LogWarning("[RULES-REMINDER] Task {TaskId}, reminder {Offset}: the delivery faulted ({ExceptionType}); retried.",
                payload.TaskId, payload.Offset, ex.GetType().Name);
            return JobOutcome.Failure(job.JobId, JobType, ex is ReminderTableMissingException ? ReminderStore.TableMissingCode : FaultCode, job.Attempt, watch.Elapsed);
        }
    }

    /// <summary>Null when the job is done (delivered, or no longer due); otherwise the code of the fault to retry.</summary>
    private async Task<string?> DeliverAsync(JobContract job, ReminderDeliveryPayload payload, DateOnly due, CancellationToken ct)
    {
        if (!_services.GetRequiredService<IOptions<ReminderSweepOptions>>().Value.Enabled)
            return Skipped(payload, ReminderSwitch.DeploymentOffCode);
        var state = ReminderSwitch.Of(await _services.GetRequiredService<ReminderSettingsSource>().ReadAsync(ct).ConfigureAwait(false));
        if (state.ReasonCode == ReminderSwitch.SettingsUnavailableCode)
            return state.ReasonCode; // not read is not "switched off": retried
        if (state.Settings is not { } settings)
            return Skipped(payload, state.ReasonCode);

        var dataverse = _services.GetRequiredService<IGenericEntityService>();
        var app = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var tasks = (await dataverse.RetrieveMultipleAsync(ReminderQuery.One(payload.TaskId, app), ct).ConfigureAwait(false)).Entities;
        var now = _time.GetUtcNow();
        var planner = _services.GetRequiredService<ReminderPlanner>();
        var planned = (await planner.PlanAsync(tasks.ToList(), settings, app, now, ct).ConfigureAwait(false)).FirstOrDefault();
        if (planned is null)
            return Skipped(payload, "reminder.task_not_open");
        if (planned.Plan is not { } plan)
            return PlanUnavailableCode;
        if (planned.DueDate != due)
            return Skipped(payload, "reminder.due_date_moved");

        var main = payload.Person is null ? plan.Due.FirstOrDefault(d => d.Offset == payload.Offset) : null;
        var snooze = payload.Person is { } person
            ? plan.Snoozes.FirstOrDefault(s => s.Offset == payload.Offset && s.Person == person && s.Until == payload.SnoozeUntil)
            : null;
        if (main is null && snooze is null)
            return Skipped(payload, "reminder.no_longer_due");

        var key = payload.Key();
        string? fault;
        try
        {
            fault = await SendAndLogAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (job.IsFinalDelivery && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            await RetryLaterAsync().ConfigureAwait(false);
            throw;
        }

        if (fault == RecipientFaultCode && job.IsFinalDelivery)
            await RetryLaterAsync().ConfigureAwait(false);
        return fault;

        async Task<string?> SendAndLogAsync()
        {
            var result = await _services.GetRequiredService<ReminderNotifier>().NotifyAsync(
                planned.Task, main?.Reminders ?? snooze!.Reminders, main?.SnoozedBy ?? new HashSet<Guid>(), snooze?.Person, settings, key,
                RunIdOf(key), app, job.IsFinalDelivery, StillWantedAsync, ct).ConfigureAwait(false);
            _logger.LogInformation("[RULES-REMINDER] Task {TaskId}, reminder {Offset}: {Delivered} delivered, faulted: {Faulted} ({Codes}); job {JobId}.",
                payload.TaskId, payload.Offset, result.Delivered, result.Faulted, string.Join(",", result.Counts.Keys.Order(StringComparer.Ordinal)), job.JobId);
            if (result.Faulted)
                return RecipientFaultCode;

            var store = _services.GetRequiredService<ReminderStore>();
            if (snooze is not null)
            {
                // Nothing was decided for the person: the Task or its rows changed just now, and the next run plans them as they are.
                if (result.HeldBack)
                    return null;

                var settled = result.Delivered > 0
                    ? await store.MarkSnoozeDeliveredAsync(snooze.RowId, snooze.RowVersion, job.JobId, now, ct).ConfigureAwait(false)
                    : await store.EndSnoozeAsync(snooze.RowId, snooze.RowVersion, ct).ConfigureAwait(false);
                if (!settled)
                    _logger.LogInformation("[RULES-REMINDER] Task {TaskId}, reminder {Offset}: the snooze changed while it was delivered; the new one stands.",
                        payload.TaskId, payload.Offset);
                return null;
            }

            if (result.Delivered == 0)
            {
                await RetryLaterAsync().ConfigureAwait(false);
                return null;
            }

            if (await store.LogDeliveredAsync(payload.TaskId, payload.Offset, due, job.JobId, now, ct).ConfigureAwait(false))
                return null;

            await HoldAsync(payload.TaskId, key, now + SentHold, now, ct).ConfigureAwait(false);
            return ReminderStore.OwnerUnresolvedCode;
        }

        // No hold that would outlast the due date's last sweep (every 15 minutes): the reminder could then never be sent.
        Task RetryLaterAsync() => now + RetryAfter + TimeSpan.FromMinutes(30) < ReminderResolver.EndOf(due, planned.Office!)
            ? HoldAsync(payload.TaskId, key, now + RetryAfter, now, ct)
            : Task.CompletedTask;

        // The Task and its rows are read again for each person: it may have closed or moved, or been snoozed or suppressed, since the plan above.
        async Task<bool> StillWantedAsync(Guid user, CancellationToken token)
        {
            var open = (await dataverse.RetrieveMultipleAsync(ReminderQuery.One(payload.TaskId, app), token).ConfigureAwait(false)).Entities;
            var again = (await planner.PlanAsync(open.ToList(), settings, app, now, token).ConfigureAwait(false)).FirstOrDefault();
            if (again is null || again.DueDate != due)
                return false;
            var latest = again.Plan ?? throw new InvalidOperationException(PlanUnavailableCode);

            // Reassigned while this delivery runs: the recipients are out of date, so the job is retried with the new ones.
            if (!MissNotifier.SlotContacts(again.Task).SequenceEqual(MissNotifier.SlotContacts(planned.Task)))
                throw new InvalidOperationException(ReassignedCode);
            if (snooze is not null)
                return latest.Snoozes.Any(s => s.Offset == snooze.Offset && s.Person == user && s.Until == snooze.Until);
            if (latest.Due.FirstOrDefault(d => d.Offset == payload.Offset) is not { } still)
                return false;

            // Another recipient was named while this delivery runs: logging it now would settle the reminder for someone who was never told.
            if (!still.Reminders.Select(r => r.RecipientRole).ToHashSet(StringComparer.Ordinal).SetEquals(main!.Reminders.Select(r => r.RecipientRole)))
                throw new InvalidOperationException(RecipientsChangedCode);
            return !still.SnoozedBy.Contains(user);
        }
    }

    /// <summary>Best effort: without the marker the sweep only queues the reminder again sooner.</summary>
    private async Task HoldAsync(Guid taskId, string key, DateTimeOffset until, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await _services.GetRequiredService<IDistributedCache>().SetStringAsync(HoldKeyPrefix + key, until.ToString("O", CultureInfo.InvariantCulture),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = until - now }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-REMINDER] Task {TaskId}: the hold marker could not be written ({ExceptionType}).", taskId, ex.GetType().Name);
        }
    }

    private string? Skipped(ReminderDeliveryPayload payload, string? code)
    {
        _logger.LogInformation("[RULES-REMINDER] Task {TaskId}, reminder {Offset}: nothing sent ({Code}).", payload.TaskId, payload.Offset, code);
        return null;
    }

    private static Guid RunIdOf(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes("spaarke.rules.reminder/1|" + key)).AsSpan(0, 16));

    private static bool TryRead(JobContract job, out ReminderDeliveryPayload payload, out DateOnly due)
    {
        (payload, due) = (null!, default);
        try
        {
            if (job.Payload?.Deserialize<ReminderDeliveryPayload>(Json) is not { } read)
                return false;
            payload = read;
        }
        catch (JsonException)
        {
            return false;
        }

        return payload.TaskId != Guid.Empty && Spaarke.Rules.Model.ParametersPeriod.TryParse(payload.Offset, out _)
               && DateOnly.TryParseExact(payload.DueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out due)
               && payload.Person.HasValue == payload.SnoozeUntil.HasValue && payload.Person != Guid.Empty;
    }
}

/// <summary>The current docketing settings, read once per scope. Its delegate is the seam tests use.</summary>
internal sealed class ReminderSettingsSource(Func<CancellationToken, Task<CurrentSettingsRead>> read)
{
    internal Task<CurrentSettingsRead> ReadAsync(CancellationToken ct) => read(ct);
}
