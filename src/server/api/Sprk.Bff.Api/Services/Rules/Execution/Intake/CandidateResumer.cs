using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>What one run of <see cref="CandidateResumer"/> did, in counts.</summary>
/// <param name="Finishing">The confirmed candidates without an Action that were met.</param>
/// <param name="Finished">Those that now have it.</param>
/// <param name="Stopped">Those that this run stopped trying or that wait for a person again; each is logged as an error by its id and reason.</param>
/// <param name="Failed">Those whose try did not succeed; the next run tries again.</param>
/// <param name="LeftOut">The store holds rows it could not answer with (<see cref="CandidatePage.LeftOut"/>).</param>
/// <param name="Overdue">Those still without an Action after this run whose confirmation is older than <see cref="CandidateResumer.NormalTime"/>, or of no known time: the
/// ones an earlier run stopped are among them, in every run until a person has finished them.</param>
/// <param name="NoticeFaults">The stopped confirmations about which this run could not tell somebody because of a fault; a later run tries again.</param>
internal sealed record CandidateResumeRun(int Finishing, int Finished, int Stopped, int Failed, bool LeftOut, int Overdue = 0, int NoticeFaults = 0);

/// <summary>
/// Finishes the confirmations of docket candidates that were stored and whose Action is not kept on them (spaarke-rules-engine-r1 task 500b): the process ended,
/// or a part was not available, between the confirmation and the end of its recording. The schedule is <see cref="CandidateResumeJob"/>.
/// </summary>
/// <remarks>
/// <para><b>What it finishes.</b> Only what the payload says a person confirmed or corrected (<see cref="DocketCandidate.IsFinishing"/>, with
/// <see cref="DocketCandidate.DispositionedBy"/>), and only after <see cref="Grace"/>, so it does not run beside the confirm itself. It decides nothing for
/// anybody: a waiting, a dismissed and a finished candidate are left alone.</para>
/// <para><b>Values a person typed</b> were approved with the confirmation, so no caller's visibility check is made here.</para>
/// <para><b>The right, again.</b> While no Action is recorded, the right is read again: one that is gone, closed, or changed since the confirmation stops the
/// candidate. An Action that is already there is kept on its candidate whatever the right says now.</para>
/// <para><b>Tries.</b> At most <see cref="MaxTries"/>. Each is counted in the payload before it is made (<see cref="DocketCandidate.FinishTries"/>), by a write on
/// the version read, so two runs do not make the same one.</para>
/// <para><b>A stop</b> is kept in the payload with its reason (<see cref="DocketCandidate.StopReason"/>), so it is logged once, as an error with the candidate's id and
/// that reason, and stays among the store's cases (<see cref="ICandidateStore.CasesAsync"/>). The candidate stays "finishing" in the review
/// queue, and a person who confirms it again finishes it. Until then every run counts it (<see cref="CandidateResumeRun.Overdue"/>).</para>
/// <para><b>An Action that is not there.</b> The recorder stops such a confirmation itself. One stopped with <see cref="CandidateStop.ActionNotFound"/> is looked at in every
/// run, without a try and without a look at the right: a late row finishes it, and a day after its create began it waits again. This class never asks for a next entry. A
/// confirmation whose create has begun is judged by the recorder, whatever the right says: it creates nothing for it.</para>
/// <para><b>A closed right.</b> Nobody can confirm on it, so a confirmation without an Action waits for a person again, who can dismiss it; also one that was stopped
/// before the right was closed.</para>
/// <para><b>People are told of a stop</b> (<see cref="CandidateNotifier.TellStoppedAsync"/>) at the end of the run, from what is stored and not from what the run did,
/// so a run that ends between the two loses nothing. A person who was told costs one read. Also for a candidate that waits again since. A run takes <see cref="NoticesPerRun"/> stopped confirmations; when there
/// are more it begins at a place chosen anew, so each has the same chance in every run, whoever cannot be told. Where nobody can be, the case of
/// <see cref="ICandidateStore.CasesAsync"/> is all there is.</para>
/// </remarks>
internal sealed class CandidateResumer
{
    /// <summary>The most tries for one confirmation.</summary>
    internal const int MaxTries = 5;

    /// <summary>How long after the confirmation the first try is made.</summary>
    internal static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    /// <summary>The time in which every try is normally made: <see cref="Grace"/>, then one try per run of <see cref="CandidateResumeJob.DefaultCronSchedule"/> (15 minutes).</summary>
    internal static readonly TimeSpan NormalTime = Grace + (MaxTries * TimeSpan.FromMinutes(15));

    /// <summary>The most stopped confirmations one run tells people about.</summary>
    internal const int NoticesPerRun = 50;

    internal const string NoPerson = "no_person";
    internal const string RightChanged = "right_changed";
    internal const string TriesSpent = "tries_spent";

    /// <summary>The number of tries that says "stopped".</summary>
    internal const int Stop = MaxTries + 1;

    private const int PageSize = 500;

    private readonly ICandidateStore _store;
    private readonly CandidateDispositions _dispositions;
    private readonly CandidateActionRecorder _recorder;
    private readonly CandidateNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly ILogger<CandidateResumer> _logger;

    public CandidateResumer(
        ICandidateStore store, CandidateDispositions dispositions, CandidateActionRecorder recorder, CandidateNotifier notifier, TimeProvider time,
        ILogger<CandidateResumer> logger)
    {
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _dispositions = dispositions ?? throw new ArgumentNullException(nameof(dispositions));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private enum Step
    {
        Finished,
        Stopped,

        /// <summary>The recorder refused, or its Action is not there: the candidate waits for a person again. Counted as stopped.</summary>
        HandedBack,
        Failed,
        Skipped,
    }

    /// <summary>One run. A store that cannot list throws: nothing was done.</summary>
    internal async Task<CandidateResumeRun> RunAsync(string correlationId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        var steps = new Dictionary<Step, int>();
        var met = 0;
        var overdue = 0;
        var leftOut = false;
        var stopped = new List<Guid>();
        CandidatePosition? after = null;
        while (true)
        {
            var page = await _store.QueryAsync(new CandidateQuery(CandidateQueryScope.Finishing, PageSize, after), ct).ConfigureAwait(false);
            leftOut |= page.LeftOut;
            stopped.AddRange(page.Items.Where(c => c is { IsStopped: true, IsFinishing: false }).Select(c => c.Id));
            foreach (var candidate in page.Items.Where(c => c.IsFinishing))
            {
                met++;
                var step = await TryAsync(candidate, correlationId, ct).ConfigureAwait(false);
                steps[step] = steps.GetValueOrDefault(step) + 1;
                if (step is Step.Stopped or Step.HandedBack || candidate.StopReason is not null)
                    stopped.Add(candidate.Id);
                if (step is not (Step.Finished or Step.HandedBack) && !(candidate.DispositionedAt > _time.GetUtcNow() - NormalTime))
                    overdue++;
            }

            if (!page.HasMore || page.Items.Count == 0)
                break;
            after = CandidatePosition.Of(page.Items[^1]);
        }

        var run = new CandidateResumeRun(
            met, steps.GetValueOrDefault(Step.Finished), steps.GetValueOrDefault(Step.Stopped) + steps.GetValueOrDefault(Step.HandedBack),
            steps.GetValueOrDefault(Step.Failed), leftOut, overdue, await TellStoppedAsync(stopped, ct).ConfigureAwait(false));
        _logger.LogInformation(
            "[RULES-INTAKE] resume run: {Finishing} finishing, {Finished} finished, {Stopped} stopped, {Failed} to try again, rows left out: {LeftOut}, overdue: {Overdue}, notices to try again: {NoticeFaults}.",
            run.Finishing, run.Finished, run.Stopped, run.Failed, run.LeftOut, run.Overdue, run.NoticeFaults);
        return run;
    }

    /// <summary>Tells people of up to <see cref="NoticesPerRun"/> of <paramref name="stopped"/>, each read again: a person may have confirmed it since. Answers for how many a fault left it open.</summary>
    private async Task<int> TellStoppedAsync(IReadOnlyList<Guid> stopped, CancellationToken ct)
    {
        var start = stopped.Count > NoticesPerRun ? Random.Shared.Next(stopped.Count) : 0;
        var faults = 0;
        for (var i = 0; i < Math.Min(stopped.Count, NoticesPerRun); i++)
        {
            var id = stopped[(start + i) % stopped.Count];
            try
            {
                if (await _store.FindAsync(id, ct).ConfigureAwait(false) is { IsStopped: true } candidate
                    && (await _notifier.TellStoppedAsync(candidate, ct).ConfigureAwait(false)).Faults > 0)
                {
                    faults++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: it could not be read to tell people of its stop ({ExceptionType}).", id, ex.GetType().Name);
                faults++;
            }
        }

        return faults;
    }

    private async Task<Step> TryAsync(DocketCandidate candidate, string correlationId, CancellationToken ct)
    {
        try
        {
            if (candidate.StopReason == CandidateStop.ActionNotFound)
                return StepOf(candidate, await _dispositions.FinishAsync(candidate, correlationId, ct).ConfigureAwait(false));
            if (candidate.FinishTries >= Stop)
                return await LookAtStoppedAsync(candidate, correlationId, ct).ConfigureAwait(false);
            if (candidate.DispositionedBy is not { } person || person == Guid.Empty || candidate.DispositionedAt is not { } confirmedAt)
                return await StopAsync(candidate, NoPerson, ct).ConfigureAwait(false);
            if (confirmedAt > _time.GetUtcNow() - Grace)
                return Step.Skipped;
            if (candidate.FinishTries >= MaxTries)
                return await StopAsync(candidate, TriesSpent, ct).ConfigureAwait(false);

            // The try is counted before it is made; whoever loses this write leaves the candidate to the other.
            var counted = await _store.ReplaceAsync(candidate with { FinishTries = candidate.FinishTries + 1 }, candidate.Version, ct).ConfigureAwait(false);
            if (counted is not { Outcome: CandidateStoreOutcome.Replaced, Candidate: { } claimed })
                return Step.Skipped;

            if (claimed.ActionBegun is null && !await _recorder.HasHolderAsync(claimed.Id, ct).ConfigureAwait(false)
                && await RightRefusalAsync(claimed.RightId, confirmedAt, ct).ConfigureAwait(false) is { } reason)
            {
                return reason == CandidateStop.RightClosed
                    ? await HandBackAsync(claimed, person, ct).ConfigureAwait(false)
                    : await StopAsync(claimed, reason, ct).ConfigureAwait(false);
            }

            var result = await _dispositions.FinishAsync(claimed, correlationId, ct).ConfigureAwait(false);
            var step = StepOf(claimed, result);
            if (step == Step.Failed)
            {
                _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: try {Try} of {MaxTries} did not finish it ({Code}).",
                    candidate.Id, claimed.FinishTries, MaxTries, result.Code);
            }

            return step;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: a try to finish it faulted ({ExceptionType}).", candidate.Id, ex.GetType().Name);
            return candidate.FinishTries >= Stop && candidate.StopReason != CandidateStop.ActionNotFound ? Step.Skipped : Step.Failed;
        }
    }

    /// <summary>What <paramref name="result"/> means for <paramref name="before"/>. The recorder has logged a stop it stored.</summary>
    private Step StepOf(DocketCandidate before, DispositionResult result)
    {
        if (result.Outcome is DispositionOutcome.Applied or DispositionOutcome.AlreadyDone)
            return Step.Finished;
        if (result.Candidate is { IsStopped: true } stopped && (result.Outcome != DispositionOutcome.Refused || result.Code == GateCodes.RightClosed))
            return !stopped.IsFinishing ? Step.HandedBack : before.StopReason == stopped.StopReason ? Step.Skipped : Step.Stopped;
        if (result.Outcome != DispositionOutcome.Refused)
            return Step.Failed;

        _logger.LogError("[RULES-INTAKE] candidate {CandidateId}: its confirmation cannot be finished ({Code}); it waits for a person again.", before.Id, result.Code);
        return Step.HandedBack;
    }

    /// <summary>A stopped confirmation: nothing is tried. Only when its right is closed and no Action is there does it wait for a person again.</summary>
    private async Task<Step> LookAtStoppedAsync(DocketCandidate candidate, string correlationId, CancellationToken ct)
    {
        if (candidate.DispositionedBy is not { } person || person == Guid.Empty
            || (await _recorder.ReadRightAsync(candidate.RightId, ct).ConfigureAwait(false)).State != CandidateRightState.Closed
            || await _recorder.HasHolderAsync(candidate.Id, ct).ConfigureAwait(false))
        {
            return Step.Skipped;
        }

        return candidate.ActionBegun is null
            ? await HandBackAsync(candidate, person, ct).ConfigureAwait(false)
            : StepOf(candidate, await _dispositions.FinishAsync(candidate, correlationId, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// The right is closed and no create has begun: the candidate waits again. The write is conditional on the version read, and a create stores that it begins first, so
    /// none can have begun since.
    /// </summary>
    private async Task<Step> HandBackAsync(DocketCandidate candidate, Guid person, CancellationToken ct)
    {
        var next = CandidateActionRecorder.Waiting(candidate, person, CandidateStop.RightClosed);
        if ((await _store.ReplaceAsync(next, candidate.Version, ct).ConfigureAwait(false)).Outcome != CandidateStoreOutcome.Replaced)
            return Step.Skipped;
        _logger.LogError("[RULES-INTAKE] candidate {CandidateId} of right {RightId}: the confirmation of {PersonId} has no Action and is not tried again ({Reason}); a person has to decide again.",
            candidate.Id, candidate.RightId, person, CandidateStop.RightClosed);
        return Step.HandedBack;
    }

    private async Task<Step> StopAsync(DocketCandidate candidate, string reason, CancellationToken ct)
    {
        var stored = await _store.ReplaceAsync(candidate with { FinishTries = Stop, StopReason = reason }, candidate.Version, ct).ConfigureAwait(false);
        if (stored.Outcome != CandidateStoreOutcome.Replaced)
            return Step.Skipped;
        _logger.LogError("[RULES-INTAKE] candidate {CandidateId} of right {RightId}: its confirmation is not finished and is not tried again ({Reason}); a person has to confirm it again.",
            candidate.Id, candidate.RightId, reason);
        return Step.Stopped;
    }

    /// <summary>Why the right does not take the Action any more, read as the application now; null when it does.</summary>
    private async Task<string?> RightRefusalAsync(Guid rightId, DateTimeOffset confirmedAt, CancellationToken ct)
    {
        var (state, modifiedOn) = await _recorder.ReadRightAsync(rightId, ct).ConfigureAwait(false);
        if (state != CandidateRightState.Open)
            return state == CandidateRightState.Gone ? CandidateStop.RightGone : CandidateStop.RightClosed;

        // A right whose last change cannot be read counts as changed.
        return modifiedOn is { } modified
               && new DateTimeOffset(DateTime.SpecifyKind(modified, DateTimeKind.Utc)) <= confirmedAt
            ? null
            : RightChanged;
    }
}
