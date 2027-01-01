using System.Text.Json;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// The schedule of the daily renewal check (spaarke-rules-engine-r1 task 405l; ADR-036, ADR-052): an <see cref="IScheduledJob"/> registered with <c>AddScheduledJob</c> in
/// <c>RulesModule.RenewalCheck.cs</c>, every 15 minutes in UTC. The first tick after the daily start opens the day's pass and later ticks go on with it
/// (<see cref="RenewalCheckSweep"/>). The host's lease gives one dispatch per occurrence across instances; this job takes no lease and keeps nothing in memory.
/// </summary>
/// <remarks>
/// ADR-036 A1: rule 3, what a tick records has a computed id and is bound to the row version, and the pass goes on from its stored position, so no claim marker; rule 4, a tick that
/// could not do its work, or that has rights to ask again, returns <c>Success = false</c> with its code; rule 6, registered through <c>AddScheduledJob</c>; rule 7, no
/// dependency on the scheduler's store or lease. This is where the check becomes a background run: <see cref="FactCaller.ForBackgroundRun"/> is made here and nowhere below.
/// </remarks>
public sealed class RenewalCheckJob : IScheduledJob
{
    /// <summary>The stable job id (the scheduler's run history keys off it).</summary>
    public const string JobIdConstant = "rules-renewal-check";

    /// <summary>Every 15 minutes, UTC.</summary>
    internal const string DefaultCronSchedule = "*/15 * * * *";

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public RenewalCheckJob(IServiceScopeFactory scopes, TimeProvider time)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public string JobId => JobIdConstant;

    /// <inheritdoc />
    public string DisplayName => "Docketing Renewal Check";

    /// <inheritdoc />
    public string Description =>
        "Compares, once a day, every right's expected renewal with its renewal rows and Tasks, and checks the seal of every open engine Task (spaarke-rules-engine-r1 task 405l). " +
        "Records what differs in its own table. In mode Raise, with Rules:IpRenewals:Enabled, it also keeps one Task for each right that lists what to check " +
        "and starts the evaluations of renewal periods that are missing. " +
        "Runs only when Rules:RenewalCheck:Mode is not Off.";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();

        using var scope = _scopes.CreateScope();
        var run = await scope.ServiceProvider.GetRequiredService<RenewalCheckSweep>()
            .RunAsync(FactCaller.ForBackgroundRun(), context.CorrelationId, cancellationToken).ConfigureAwait(false);

        return new JobRunResult(
            Success: run.Success,
            ErrorMessage: run.Success ? null : run.ToAskAgain > 0 ? $"{run.Code}: {run.ToAskAgain} right(s) are asked again by the next run." : $"{run.Code}{(run.Fault is { } fault ? $" ({fault})" : string.Empty)}",
            ProcessedItems: run.RightsAsked + run.TasksAsked,
            Duration: _time.GetElapsedTime(started),
            ResultJson: JsonSerializer.Serialize(Report(run), ResultJsonOptions));
    }

    /// <summary>The numbers of the run-state row, and what this tick did. Ids, codes, dates and counts only.</summary>
    private static object Report(RenewalCheckRun run) => new
    {
        code = run.Code,
        rightsAsked = run.RightsAsked,
        tasksAsked = run.TasksAsked,
        rightsToAskAgain = run.ToAskAgain,
        starts = run.Started is not { } made ? null : new
        {
            evaluate = made.Evaluate,
            resend = made.Resend,
            checkPass = made.CheckPass,
            waiting = made.Waiting,
            running = made.Running,
            changedSince = made.ChangedSince,
            notReadable = made.NotReadable,
            notKept = made.NotKept,
            faulted = made.Faulted,
            fault = made.Fault,
        },
        sealStart = run.SealStartRead is null ? null : new
        {
            read = run.SealStartRead,
            startedOn = RenewalCheckColumns.InstantCode(run.SealStart),
            valid = run.SealStartRead == true ? run.SealStart is not null : (bool?)null,
            changed = run.SealStartChanged,
        },
        pass = run.State is not { } state ? null : new
        {
            mode = state.Mode.ToString(),
            release = state.ReleaseId,
            startedOn = RenewalCheckColumns.InstantCode(state.PassStartedOn),
            endedOn = RenewalCheckColumns.InstantCode(state.PassEndedOn),
            counts = new
            {
                planned = state.Counts.Planned,
                equal = state.Counts.Equal,
                toStart = state.Counts.ToStart,
                toShow = state.Counts.ToShow,
                couldNotPlan = state.Counts.CouldNotPlan,
                couldNotCheck = state.Counts.CouldNotCheck,
                noRule = state.Counts.NoRule,
                noRuleByOffice = state.NoRuleByOffice,
                rowsIgnored = state.Counts.RowsIgnored,
                rowsReplaced = state.Counts.RowsReplaced,
                completedNatively = state.Counts.CompletedNatively,
                acknowledged = state.Counts.Acknowledged,
                sealMismatch = state.Counts.SealMismatch,
                madeBeforeSeal = state.Counts.MadeBeforeSeal,
                hasNoSeal = state.Counts.HasNoSeal,
                findingTasksMade = state.Counts.FindingTasksMade,
                findingTasksReopened = state.Counts.FindingTasksReopened,
                findingTasksClosed = state.Counts.FindingTasksClosed,
                findingTasksNotOwn = state.Counts.FindingTasksNotOwn,
                findingTasksWithoutOwner = state.Counts.FindingTasksWithoutOwner,
                findingTasksNotDone = state.Counts.FindingTasksNotDone,
                findingLinesQuiet = state.Counts.FindingLinesQuiet,
                findingAssigneesNone = state.Counts.FindingAssigneesNone,
                findingAssigneesRefused = state.Counts.FindingAssigneesRefused,
                findingAssigneesNotAnswered = state.Counts.FindingAssigneesNotAnswered,
                findingTasksUnassigned = state.Counts.FindingTasksUnassigned,
            },
            sealsChecked = state.SealChecked,
            missingSealAlert = new
            {
                open = state.MissingSealAlertRaised,
                complete = state.IsComplete,
                madeBeforeSeal = state.Counts.MadeBeforeSeal,
                hasNoSeal = state.Counts.HasNoSeal,
                periodsDueSoon = state.Counts.MissingSealDueSoon,
                earliestDue = state.MissingSealEarliestDue?.ToDateOnly(),
                tasksWithNoKnownPeriod = state.Counts.MissingSealNoPeriod,
            },
            oldestUncheckedRight = state.OldestUncheckedRight,
        },
    };
}
