using System.Text.Json;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

/// <summary>
/// The reminder sweep's schedule (spaarke-rules-engine-r1 task 412; ADR-036, ADR-052): an <see cref="IScheduledJob"/> registered with
/// <c>AddScheduledJob</c> in <c>RulesModule.ReminderSweep.cs</c>, every 15 minutes in UTC. The host's lease (<c>RedisScheduledJobLease</c> in the
/// BFF) gives one dispatch per occurrence across instances; this job takes no lease itself (ADR-036 A1 rule 7). Each run works out every
/// office's local date from the injected clock (<see cref="ReminderSweepService"/>), so a reminder is queued within 15 minutes of its office's local
/// midnight (NFR-05) while the open Tasks in range fit one run (page size x pages, 10,000 by default); beyond that the cursor spreads them over
/// several runs. Raise the options before a larger tenant is switched on (task 016 measures it).
/// </summary>
/// <remarks>
/// ADR-036 A1: rule 3, every queued delivery has a deterministic key and plans the Task again before it sends, so no claim marker; rule 4, a run that cannot
/// list the Tasks throws (a failed run, nothing decided), and a run with Tasks to retry returns <c>Success = false</c>; rule 6, registered
/// through <c>AddScheduledJob</c>; rule 7, no dependency on the scheduler's store or lease.
/// </remarks>
public sealed class ReminderSweepJob : IScheduledJob
{
    /// <summary>The stable job id (the scheduler's run history keys off it).</summary>
    public const string JobIdConstant = "rules-reminder-sweep";

    /// <summary>Every 15 minutes, UTC (design decision note: one UTC schedule; each run computes every zone's local date).</summary>
    internal const string DefaultCronSchedule = "*/15 * * * *";

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public ReminderSweepJob(IServiceScopeFactory scopes, TimeProvider time)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public string JobId => JobIdConstant;

    /// <inheritdoc />
    public string DisplayName => "Docketing Reminder Sweep";

    /// <inheritdoc />
    public string Description =>
        "Queues the reminders of open engine Tasks that are due now in their office's local date (spaarke-rules-engine-r1 task 412; FR-22). " +
        "Runs only when the deployment flag Rules:ReminderSweep:Enabled and the tenant kill switches both allow it.";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();

        using var scope = _scopes.CreateScope();
        var run = await scope.ServiceProvider.GetRequiredService<ReminderSweepService>()
            .RunAsync(context.CorrelationId, cancellationToken).ConfigureAwait(false);

        var result = JsonSerializer.Serialize(new
        {
            ran = run.Ran,
            @switch = run.SwitchCode,
            read = run.Read,
            queued = run.Queued,
            toRetry = run.Failed,
            moreRows = run.MoreRows,
            counts = run.Counts,
        }, ResultJsonOptions);

        return new JobRunResult(
            Success: run.Failed == 0,
            ErrorMessage: run.Failed == 0 ? null
                : run.Ran ? $"reminder.retry: {run.Failed} Task(s) are retried by the next run."
                : $"{run.SwitchCode}: the run could not start; the next run tries again.",
            ProcessedItems: run.Queued,
            Duration: _time.GetElapsedTime(started),
            ResultJson: result);
    }
}
