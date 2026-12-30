using System.Globalization;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

/// <summary>What one run did, by stable codes. <c>SwitchCode</c>: why it did not run (a switch, unreadable settings or a missing table).</summary>
internal sealed record ReminderSweepRun(bool Ran, string? SwitchCode, int Read, int Queued, IReadOnlyDictionary<string, int> Counts, int Failed, bool MoreRows);

/// <summary>
/// spaarke-rules-engine-r1 task 412 (FR-22, NFR-05): reads the open engine Tasks due inside the settings' horizon, plans each one's reminders
/// and queues one delivery job per reminder due now. It sends nothing itself. Pages by key with a cursor kept across runs, as the miss sweep.
/// </summary>
internal sealed class ReminderSweepService
{
    internal const string CursorKey = "rules:reminder-sweep:cursor";
    internal const string RowFaultCode = "reminder.row.fault";
    internal const string HeldCode = "reminder.held";

    private static readonly DistributedCacheEntryOptions CursorEntry = new() { SlidingExpiration = TimeSpan.FromDays(7) };

    private readonly IGenericEntityService _dataverse;
    private readonly ReminderPlanner _planner;
    private readonly ReminderSettingsSource _settings;
    private readonly JobSubmissionService _jobs;
    private readonly ReminderSweepOptions _options;
    private readonly TimeProvider _time;
    private readonly IDistributedCache _cache;
    private readonly ILogger<ReminderSweepService> _logger;

    public ReminderSweepService(
        IGenericEntityService dataverse, ReminderPlanner planner, ReminderSettingsSource settings, JobSubmissionService jobs,
        IOptions<ReminderSweepOptions> options, TimeProvider time, IDistributedCache cache, ILogger<ReminderSweepService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    internal async Task<ReminderSweepRun> RunAsync(string correlationId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!_options.Enabled)
            return new ReminderSweepRun(false, ReminderSwitch.DeploymentOffCode, 0, 0, counts, 0, false);
        var state = ReminderSwitch.Of(await _settings.ReadAsync(ct).ConfigureAwait(false));
        if (state.ReasonCode == ReminderSwitch.SettingsUnavailableCode)
        {
            // Not read is not "switched off": the run is reported as failed, so an outage or a broken body is seen.
            _logger.LogWarning("[RULES-REMINDER] The reminder sweep did not run ({Code}): correlation {CorrelationId}.", state.ReasonCode, correlationId);
            return new ReminderSweepRun(false, state.ReasonCode, 0, 0, counts, 1, false);
        }

        if (state.Settings is not { } settings)
        {
            _logger.LogInformation("[RULES-REMINDER] The reminder sweep did not run ({Code}): correlation {CorrelationId}.", state.ReasonCode, correlationId);
            return new ReminderSweepRun(false, state.ReasonCode, 0, 0, counts, 0, false);
        }

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (app == Guid.Empty)
            throw new InvalidOperationException("reminder.app_identity_unknown: the application's own systemuser could not be read; nothing is decided.");

        var now = _time.GetUtcNow();
        int read = 0, queued = 0, failed = 0;
        var offsets = await _planner.OffsetsInUseAsync(ct).ConfigureAwait(false);
        if (offsets is null)
        {
            // The setting alone may be too short, so the run is reported as failed; what is in range is still queued.
            failed++;
            ReminderResolver.Count(counts, ReminderPlanner.ReleaseUnavailableCode);
        }

        var (from, to) = ReminderQuery.Range(now, [settings.Horizon, .. offsets ?? []]);
        var more = false;
        var after = await ReadCursorAsync(correlationId, ct).ConfigureAwait(false);
        for (var page = 1; ; page++)
        {
            if (page > _options.EffectiveMaxPages)
            {
                more = true;
                break;
            }

            var tasks = (await _dataverse.RetrieveMultipleAsync(ReminderQuery.Page(from, to, after, _options.EffectivePageSize, app), ct)
                .ConfigureAwait(false)).Entities;
            read += tasks.Count;
            IReadOnlyList<TaskReminderPlan> plans;
            try
            {
                plans = await _planner.PlanAsync(tasks.ToList(), settings, app, now, ct).ConfigureAwait(false);
            }
            catch (ReminderTableMissingException)
            {
                _logger.LogError("[RULES-REMINDER] The reminder sweep stopped ({Code}): the table is not in this environment; correlation {CorrelationId}.",
                    ReminderStore.TableMissingCode, correlationId);
                return new ReminderSweepRun(false, ReminderStore.TableMissingCode, read, queued, counts, failed + 1, false);
            }

            foreach (var planned in plans)
            {
                try
                {
                    if (planned.Plan is not { } plan)
                    {
                        failed++;
                        ReminderResolver.Count(counts, ReminderPlanner.ReleaseUnavailableCode);
                        continue;
                    }

                    foreach (var (code, n) in plan.Counts)
                        counts[code] = counts.GetValueOrDefault(code) + n;
                    queued += await QueueAsync(planned, plan, counts, correlationId, now, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failed++;
                    ReminderResolver.Count(counts, RowFaultCode);
                    _logger.LogWarning("[RULES-REMINDER] Task {TaskId}: its reminders were not queued ({Code}, {ExceptionType}); the next run retries: correlation {CorrelationId}.",
                        planned.Task.Id, RowFaultCode, ex.GetType().Name, correlationId);
                }
            }

            if (tasks.Count < _options.EffectivePageSize)
            {
                after = null;
                break;
            }

            after = tasks[^1].Id;
        }

        await WriteCursorAsync(after, correlationId, ct).ConfigureAwait(false);
        _logger.LogInformation("[RULES-REMINDER] Reminder sweep run: {Read} read, {Queued} queued, {Failed} to retry, more rows: {More}; correlation {CorrelationId}.",
            read, queued, failed, more, correlationId);
        return new ReminderSweepRun(true, null, read, queued, counts, failed, more);
    }

    private async Task<int> QueueAsync(
        TaskReminderPlan planned, ReminderPlan plan, Dictionary<string, int> counts, string correlationId, DateTimeOffset now, CancellationToken ct)
    {
        var due = ReminderDeliveryJobHandler.DateText(planned.DueDate);
        var queued = 0;
        foreach (var reminder in plan.Due)
        {
            var payload = new ReminderDeliveryPayload(planned.Task.Id, reminder.Offset, due);
            if (await IsHeldAsync(payload, now, ct).ConfigureAwait(false))
            {
                ReminderResolver.Count(counts, HeldCode);
                continue;
            }

            await _jobs.SubmitJobAsync(ReminderDeliveryJobHandler.CreateJob(payload, correlationId, now), ct).ConfigureAwait(false);
            queued++;
        }

        foreach (var snooze in plan.Snoozes)
        {
            var payload = new ReminderDeliveryPayload(planned.Task.Id, snooze.Offset, due, snooze.Person, snooze.Until);
            if (await IsHeldAsync(payload, now, ct).ConfigureAwait(false))
            {
                ReminderResolver.Count(counts, HeldCode);
                continue;
            }

            await _jobs.SubmitJobAsync(ReminderDeliveryJobHandler.CreateJob(payload, correlationId, now), ct).ConfigureAwait(false);
            queued++;
        }

        return queued;
    }

    /// <summary>A cache fault answers no: the outbox row ids already stop a second notice, and a reminder must not wait for the cache.</summary>
    private async Task<bool> IsHeldAsync(ReminderDeliveryPayload payload, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            return DateTimeOffset.TryParseExact(await _cache.GetStringAsync(ReminderDeliveryJobHandler.HoldKeyPrefix + payload.Key(), ct).ConfigureAwait(false),
                "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) && now < until;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-REMINDER] Task {TaskId}: the hold marker could not be read ({ExceptionType}); queued.", payload.TaskId, ex.GetType().Name);
            return false;
        }
    }

    private async Task<Guid?> ReadCursorAsync(string correlationId, CancellationToken ct)
    {
        try
        {
            return Guid.TryParse(await _cache.GetStringAsync(CursorKey, ct).ConfigureAwait(false), out var id) && id != Guid.Empty ? id : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-REMINDER] The cursor could not be read ({ExceptionType}); starting from the beginning: correlation {CorrelationId}.",
                ex.GetType().Name, correlationId);
            return null;
        }
    }

    private async Task WriteCursorAsync(Guid? after, string correlationId, CancellationToken ct)
    {
        try
        {
            if (after is { } id)
                await _cache.SetStringAsync(CursorKey, id.ToString("D"), CursorEntry, ct).ConfigureAwait(false);
            else
                await _cache.RemoveAsync(CursorKey, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-REMINDER] The cursor could not be written ({ExceptionType}): correlation {CorrelationId}.", ex.GetType().Name, correlationId);
        }
    }
}
