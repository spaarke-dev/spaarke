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

    internal const string HoldKeyPrefix = "rules:reminder:hold:";

    /// <summary>
    /// How long the sweep leaves a reminder alone after a delivery that reached nobody, or that was sent but could not be logged. Without it the
    /// sweep would queue the same reminder on every run.
    /// </summary>
    internal static readonly TimeSpan HoldFor = TimeSpan.FromHours(24);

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
            return JobOutcome.Failure(job.JobId, JobType, FaultCode, job.Attempt, watch.Elapsed);
        }
    }

    /// <summary>Null when the job is done (delivered, or no longer due); otherwise the code of the fault to retry.</summary>
    private async Task<string?> DeliverAsync(JobContract job, ReminderDeliveryPayload payload, DateOnly due, CancellationToken ct)
    {
        if (!_services.GetRequiredService<IOptions<ReminderSweepOptions>>().Value.Enabled)
            return Skipped(payload, ReminderSwitch.DeploymentOffCode);
        var state = ReminderSwitch.Of(await _services.GetRequiredService<ReminderSettingsSource>().ReadAsync(ct).ConfigureAwait(false));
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
        var result = await _services.GetRequiredService<ReminderNotifier>().NotifyAsync(
            planned.Task, main?.Reminders ?? snooze!.Reminders, main?.SnoozedBy ?? new HashSet<Guid>(), snooze?.Person, settings.NoticeGroups, key,
            RunIdOf(key), app, job.IsFinalDelivery, StillWantedAsync, ct).ConfigureAwait(false);
        _logger.LogInformation("[RULES-REMINDER] Task {TaskId}, reminder {Offset}: {Delivered} delivered, faulted: {Faulted} ({Codes}); job {JobId}.",
            payload.TaskId, payload.Offset, result.Delivered, result.Faulted, string.Join(",", result.Counts.Keys.Order(StringComparer.Ordinal)), job.JobId);
        if (result.Faulted)
            return RecipientFaultCode;

        var store = _services.GetRequiredService<ReminderStore>();
        if (snooze is not null)
        {
            // Settled either way: a person who may no longer read the Task is not asked again on every run.
            await store.MarkSnoozeDeliveredAsync(snooze.RowId, job.JobId, now, ct).ConfigureAwait(false);
            return null;
        }

        if (result.Delivered == 0)
        {
            await HoldAsync(key, ct).ConfigureAwait(false);
            return null;
        }

        if (await store.LogDeliveredAsync(payload.TaskId, payload.Offset, due, job.JobId, now, ct).ConfigureAwait(false))
            return null;

        await HoldAsync(key, ct).ConfigureAwait(false);
        return ReminderStore.OwnerUnresolvedCode;

        // The rows are read again for each person: their snooze (or the Task's Suppress row) may have arrived since the plan above.
        async Task<bool> StillWantedAsync(Guid user, CancellationToken token)
        {
            var latest = (await planner.PlanAsync([planned.Task], settings, app, now, token).ConfigureAwait(false))[0].Plan
                         ?? throw new InvalidOperationException(PlanUnavailableCode);
            return snooze is not null
                ? latest.Snoozes.Any(s => s.Offset == snooze.Offset && s.Person == user && s.Until == snooze.Until)
                : latest.Due.FirstOrDefault(d => d.Offset == payload.Offset) is { } still && !still.SnoozedBy.Contains(user);
        }
    }

    private Task HoldAsync(string key, CancellationToken ct) => _services.GetRequiredService<IDistributedCache>().SetStringAsync(
        HoldKeyPrefix + key, "1", new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = HoldFor }, ct);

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
