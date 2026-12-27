using System.Text.Json;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.DI;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>
/// The schedule of <see cref="CandidateResumer"/> and, after it, <see cref="CandidateRegisterCheck"/> (spaarke-rules-engine-r1 task 500b; ADR-036, ADR-052): registered with <c>AddScheduledJob</c>, disabled, in
/// <c>RulesModule.CandidateStore.cs</c>. While <c>Rules:DocketCandidates:Enabled</c> is off a run reads and writes nothing.
/// </summary>
/// <remarks>
/// ADR-036 A1: rule 3, a try is claimed by a conditional write before it is made and the finished payload is the completion marker; rule 4, a run that cannot list
/// throws, and one with candidates or notices to try again, or whose register check was not complete, returns <c>Success = false</c>; rule 5, the resumer and the check log one line
/// each per run; rule 7, no dependency on the scheduler's
/// store or lease.
/// </remarks>
internal sealed class CandidateResumeJob : IScheduledJob
{
    /// <summary>The stable job id.</summary>
    internal const string JobIdConstant = "rules-candidate-resume";

    /// <summary>Every 15 minutes, UTC.</summary>
    internal const string DefaultCronSchedule = "7,22,37,52 * * * *";

    private static readonly JsonSerializerOptions ResultJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;

    public CandidateResumeJob(IServiceScopeFactory scopes, TimeProvider time)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public string JobId => JobIdConstant;

    /// <inheritdoc />
    public string DisplayName => "Docket Candidate Resume";

    /// <inheritdoc />
    public string Description =>
        "Finishes docket candidates a person has confirmed whose Action is not recorded yet (spaarke-rules-engine-r1 task 500b). It confirms nothing itself, " +
        $"tries at most {CandidateResumer.MaxTries} times per confirmation and logs an error for one it stops. Then it compares the register of candidates with their rows " +
        "and checks their reviewers, for the list of cases a docketing administrator sees.";

    /// <inheritdoc />
    public async Task<JobRunResult> ExecuteAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var started = _time.GetTimestamp();
        using var scope = _scopes.CreateScope();
        if (!RulesModule.DocketCandidatesOn(scope.ServiceProvider.GetRequiredService<IConfiguration>()))
            return new JobRunResult(Success: true, ErrorMessage: null, ProcessedItems: 0, Duration: _time.GetElapsedTime(started), ResultJson: "{\"enabled\":false}");

        var run = await scope.ServiceProvider.GetRequiredService<CandidateResumer>().RunAsync(context.CorrelationId, cancellationToken).ConfigureAwait(false);
        var isChecked = await scope.ServiceProvider.GetRequiredService<CandidateRegisterCheck>().RunAsync(cancellationToken).ConfigureAwait(false);
        return new JobRunResult(
            Success: run.Failed == 0 && run.NoticeFaults == 0 && isChecked,
            ErrorMessage: run.Failed > 0 ? $"candidate.resume: {run.Failed} confirmation(s) are tried again by the next run."
                : run.NoticeFaults > 0 ? $"candidate.resume: people were not told of {run.NoticeFaults} stopped confirmation(s); a later run tries again."
                : isChecked ? null : "candidate.resume: the register of candidates was not checked in full; the next run does it.",
            ProcessedItems: run.Finished,
            Duration: _time.GetElapsedTime(started),
            ResultJson: JsonSerializer.Serialize(run, ResultJsonOptions));
    }
}
