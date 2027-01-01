using System.Text.Json;
using Spaarke.Scheduling;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>
/// The schedule of <see cref="TaskCloseFinisher"/> (spaarke-rules-engine-r1 task 408b-2; ADR-036, ADR-052): registered with <c>AddScheduledJob</c>, disabled, in <c>RulesModule.Closures.cs</c>.
/// </summary>
/// <remarks>
/// <para>ADR-036 A1: rule 3, a try is claimed by a conditional write before it is made and the record's "submitted" is the completion marker; rule 4, a run that cannot list throws, and one with
/// closes to try again returns <c>Success = false</c>; rule 5, the finisher logs one line per run; rule 7, no dependency on the scheduler's store or lease. The host's lease keeps two runs of one
/// schedule apart; without it the claims do.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>CandidateResumeJob</c>. (2) Extension: its runs end at once while docket candidates are off, and closing a Task has
/// nothing to do with them. (3) Cost of doing nothing: nobody calls <see cref="TaskCloseFinisher"/>.</para>
/// </remarks>
internal sealed class TaskCloseFinishJob : IScheduledJob
{
    /// <summary>The stable job id.</summary>
    internal const string JobIdConstant = "rules-task-close-finish";

    /// <summary>Every 15 minutes, UTC, apart from <c>CandidateResumeJob</c>.</summary>
    internal const string DefaultCronSchedule = "12,27,42,57 * * * *";

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public TaskCloseFinishJob(IServiceScopeFactory scopes, TimeProvider time)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public string JobId => JobIdConstant;

    /// <inheritdoc />
    public string DisplayName => "Task Close Finish";

    /// <inheritdoc />
    public string Description =>
        "Finishes a close whose completion Action is not submitted yet (spaarke-rules-engine-r1 tasks 408b-2 and 405as). It closes nothing itself, " +
        $"tries at most {TaskCloseFinisher.MaxTries} times per close and logs an error for one an administrator has to look at.";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();
        using var scope = _scopes.CreateScope();
        var run = await scope.ServiceProvider.GetRequiredService<TaskCloseFinisher>().RunAsync(context.CorrelationId, cancellationToken).ConfigureAwait(false);
        return new JobRunResult(
            Success: run.Failed == 0,
            ErrorMessage: run.Failed > 0 ? $"task-close.finish: {run.Failed} close(s) are tried again by a later run." : null,
            ProcessedItems: run.Finished,
            Duration: _time.GetElapsedTime(started),
            ResultJson: JsonSerializer.Serialize(run, ResultJsonOptions));
    }
}
