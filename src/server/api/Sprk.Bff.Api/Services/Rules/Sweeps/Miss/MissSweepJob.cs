using System.Text.Json;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

/// <summary>
/// The miss sweep's schedule (spaarke-rules-engine-r1 task 411b; ADR-036, ADR-052): an <see cref="IScheduledJob"/> registered with
/// <c>AddScheduledJob</c> in <c>RulesModule.MissSweep.cs</c>, every 15 minutes in UTC. The host's lease (<c>RedisScheduledJobLease</c> in the
/// BFF) gives one dispatch per occurrence across instances; this job takes no lease itself (ADR-036 A1 rule 7). Each run works out every
/// office's local date from the injected clock (<see cref="MissSweepService"/>), so a Task is missed within 15 minutes of its office's local
/// midnight (NFR-05).
/// </summary>
/// <remarks>
/// ADR-036 A1: rule 3, every write is idempotent per (Task, due date) and bound to the row version, so no claim marker; rule 4, a run that cannot
/// list the Tasks throws (a failed run, nothing decided), and a run with writes to retry returns <c>Success = false</c>; rule 6, registered
/// through <c>AddScheduledJob</c>; rule 7, no dependency on the scheduler's store or lease.
/// </remarks>
public sealed class MissSweepJob : IScheduledJob
{
    /// <summary>The stable job id (the scheduler's run history keys off it).</summary>
    public const string JobIdConstant = "rules-miss-sweep";

    /// <summary>Every 15 minutes, UTC (design decision note: one UTC schedule; each run computes every zone's local date).</summary>
    internal const string DefaultCronSchedule = "*/15 * * * *";

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public MissSweepJob(IServiceScopeFactory scopes, TimeProvider time)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public string JobId => JobIdConstant;

    /// <inheritdoc />
    public string DisplayName => "Docketing Date-Passed Sweep";

    /// <inheritdoc />
    public string Description =>
        "Closes open engine Tasks as Date passed once their due date has passed in their office's local date (spaarke-rules-engine-r1 task 411; FR-21). " +
        "Runs only when the deployment flag Rules:MissSweep:Enabled and the tenant kill switches both allow it.";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();

        using var scope = _scopes.CreateScope();
        var run = await scope.ServiceProvider.GetRequiredService<MissSweepService>()
            .RunAsync(context.CorrelationId, cancellationToken).ConfigureAwait(false);

        var result = JsonSerializer.Serialize(new
        {
            ran = run.Ran,
            @switch = run.SwitchCode,
            read = run.Read,
            marked = run.Marked,
            toRetry = run.Failed,
            moreRows = run.MoreRows,
            counts = run.Counts,
        }, ResultJsonOptions);

        return new JobRunResult(
            Success: run.Failed == 0,
            ErrorMessage: run.Failed == 0 ? null : $"miss.retry: {run.Failed} write(s) are retried by the next run.",
            ProcessedItems: run.Marked,
            Duration: _time.GetElapsedTime(started),
            ResultJson: result);
    }
}
