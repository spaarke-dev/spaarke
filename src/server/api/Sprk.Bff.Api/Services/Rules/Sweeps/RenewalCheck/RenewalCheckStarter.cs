using NodaTime;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>What the starts of one tick came to. Counts only.</summary>
internal sealed record RenewalStartCounts
{
    /// <summary>The evaluations that were submitted, by kind.</summary>
    public int Evaluate { get; init; }

    public int Resend { get; init; }

    public int CheckPass { get; init; }

    /// <summary>What is left for a later tick: the starts that were not made, because the most of a tick were made, the time was over or the queue took no job, and the rights that were not
    /// looked at again.</summary>
    public int Waiting { get; init; }

    /// <summary>What the check started earlier and has not ended.</summary>
    public int Running { get; init; }

    /// <summary>Something else was decided when everything was read again; that is kept in place of the start.</summary>
    public int ChangedSince { get; init; }

    /// <summary>Not started, because a read faulted or was not whole. A later tick asks again.</summary>
    public int NotReadable { get; init; }

    /// <summary>Not started, because the write that is to come before it did not go through.</summary>
    public int NotKept { get; init; }

    /// <summary>The queue did not take the job, as far as is known. It counts as started, and as failed when no run comes of it.</summary>
    public int Faulted { get; init; }

    /// <summary>The type of the fault that ended the starts of this tick; null when none did.</summary>
    public string? Fault { get; init; }

    internal int Made => Evaluate + Resend + CheckPass + Faulted;

    internal RenewalStartCounts With(RenewalStartKind kind) => kind switch
    {
        RenewalStartKind.Evaluate => this with { Evaluate = Evaluate + 1 },
        RenewalStartKind.Resend => this with { Resend = Resend + 1 },
        _ => this with { CheckPass = CheckPass + 1 },
    };
}

/// <summary>
/// spaarke-rules-engine-r1 task 405o: starts the evaluations the daily renewal check decided on (<see cref="RenewalStartRules"/>), the one due first before the others. It is the one place
/// of the check that submits a job, and the one caller of <see cref="EvaluateActionJobHandler.CreateCheckPassJob"/>. Only in mode Raise, with <c>Rules:IpRenewals:Enabled</c>.
/// </summary>
/// <remarks>
/// <para><b>Before each submit, in this order:</b> the switch and the mode; everything of the right again, the check's own rows first and the stored choices of left-out Tasks last, and the
/// decision again by the rules of the walk (<see cref="RenewalCheckService.DecideAgainAsync"/>); the switch and the mode once more; then the row says that the start is made. Only when that
/// write went through is the job submitted, and then also when the tick is cancelled. Another decision than the remembered one is kept and nothing is started. After a read that
/// faults it is kept that the right could not be decided about, for a later tick. After the first job the queue does not take the tick makes no more starts.</para>
/// <para><b>The time of a tick.</b> First the rights whose started run has ended, in at most half of the time, then the starts, then, with what is left, the rights that could not be decided
/// about. What one of those starts is kept and made by the next tick. So neither of the two can keep the starts from being made, and what was not reached is counted. Starts are
/// made in the order of their due dates. Of the rights that could not be decided about the one that was tried longest ago is first, and each of them is tried after every start. When the close
/// records hold the first one, the others are left to a later tick.</para>
/// <para><b>Left-out Tasks.</b> The stored choices are asked about the one right: a close record that is not trusted is shown for the right it names and holds no other. Only one that cannot be
/// read at all holds every start (<see cref="RunRecorder.CloseChoiceToComeAsync"/>).</para>
/// <para><b>What was started</b> is looked at by each later tick, in one read of the runs by their ids. Once a run has ended, or counts as failed
/// (<see cref="RenewalStartRules.IsOut"/>), its right is decided again, so that the next period can follow on the same day.</para>
/// <para><b>Two ticks at once.</b> The host's lease gives one dispatch of one occurrence; this class takes no lease. The write before the submit is conditional on every slot row of the right
/// as it was read for the decision, so of two ticks one starts an evaluation for the right. The ids of the runs are computed, so a second message of it finds the same run and makes nothing twice.</para>
/// <para><b>Who may start.</b> No person records anything here: the Action is one the engine sealed, or IP's own at its computed id, for the right that is checked
/// (<see cref="RenewalStartActions"/>). Pinned by <c>EvaluateActionProducerGuardTests</c>.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RenewalCheckSweep"/> walks the rights, and <c>CompletionActionEnqueuer</c> submits the evaluation of
/// an Action it records. (2) Extension: the sweep checks and never writes outside the check's table, which its own tests hold, and the enqueuer creates an Action, which is not wanted
/// here. (3) Cost of doing nothing: a renewal period whose evaluation never ran, or failed, stays without its Tasks until a person finds it.</para>
/// <para>Logs hold ids, counts and codes only (ADR-015). Registered in <c>RulesModule.RenewalCheck.cs</c>.</para>
/// </remarks>
internal sealed class RenewalCheckStarter
{
    internal const string ModeKey = RenewalCheckOptions.SectionName + ":" + nameof(RenewalCheckOptions.Mode);

    private readonly RenewalCheckStore _store;
    private readonly RenewalCheckService _service;
    private readonly RunRecorder _runs;
    private readonly JobSubmissionService _jobs;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _clock;
    private readonly ILogger<RenewalCheckStarter> _logger;

    public RenewalCheckStarter(
        RenewalCheckStore store, RenewalCheckService service, RunRecorder runs, JobSubmissionService jobs, IConfiguration configuration, TimeProvider clock, ILogger<RenewalCheckStarter> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The mode and the switch as the configuration has them now, and not as the tick began with them.</summary>
    private bool IsOn => RenewalCheckOptions.ModeOf(_configuration[ModeKey]) == RenewalCheckMode.Raise && IpRenewalsOptions.IsOn(_configuration[IpRenewalsOptions.EnabledKey]);

    /// <summary>Makes the starts that are due, at most <paramref name="most"/>. Every fault is counted; only the caller's own cancellation is thrown.</summary>
    /// <param name="tickOf">What the tick is run with, asked only when something is due; null when it cannot be had now.</param>
    /// <param name="identity">The tick's answer about the application's identity.</param>
    /// <param name="most">The most evaluations this tick starts.</param>
    /// <param name="time">How long it begins with one more right.</param>
    /// <param name="correlationId">The tick's correlation id, which each job carries.</param>
    /// <param name="ct">The caller's cancellation. What was started before it stays.</param>
    internal async Task<RenewalStartCounts> RunAsync(
        Func<Task<RenewalCheckTick?>> tickOf, RenewalIdentityAnswer identity, int most, TimeSpan time, string correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tickOf);
        var work = new Work(this, most, time, correlationId, ct);
        try
        {
            if (IsOn && await _store.ReadStartsAsync(identity, ct).ConfigureAwait(false) is { Count: > 0 } due)
                await work.DoAsync(due, tickOf).ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsCancelled(ex, ct))
        {
            _logger.LogWarning(RenewalCheckEvents.NotStarted,
                "[RENEWAL-CHECK] The starts of this tick ended before their work was done ({ExceptionType}); the next one goes on: correlation {CorrelationId}.", ex.GetType().Name, correlationId);
            return work.Counts with { Fault = ex.GetType().Name };
        }

        return work.Counts;
    }

    private static bool IsCancelled(Exception fault, CancellationToken ct) => fault is OperationCanceledException && ct.IsCancellationRequested;

    /// <summary>The starts of one tick.</summary>
    private sealed class Work(RenewalCheckStarter starter, int most, TimeSpan time, string correlationId, CancellationToken ct)
    {
        private readonly DateTimeOffset _began = starter._clock.GetUtcNow();

        internal RenewalStartCounts Counts { get; private set; } = new();

        internal async Task DoAsync(IReadOnlyList<RenewalDueStart> due, Func<Task<RenewalCheckTick?>> tickOf)
        {
            var ended = await EndedAsync(due).ConfigureAwait(false);
            var undecided = due.Where(d => d.Start.Kind == RenewalStartKind.Wait).OrderBy(d => d.Version).ThenBy(d => d.Key.RightId).Select(d => d.Key.RightId).Except(ended).ToList();
            var remembered = due.Where(d => d.Start.Kind is not (RenewalStartKind.Started or RenewalStartKind.Wait)).ToList();
            if (await tickOf().ConfigureAwait(false) is not { } tick)
            {
                Counts = Counts with { Waiting = ended.Count + remembered.Count + undecided.Count };
                return;
            }

            var (starts, endedLeft) = await LookAgainAsync(ended, time / 2, tick).ConfigureAwait(false);

            // What was decided just now stands for what was remembered of the same slot.
            var inOrder = starts.Concat(remembered).DistinctBy(s => s.Key)
                .OrderBy(s => s.DueDate ?? LocalDate.MaxIsoValue).ThenBy(s => s.Key.RightId).ThenBy(s => s.Key.Slot, StringComparer.Ordinal).ToList();
            var done = 0;
            while (done < inOrder.Count && Counts.Made < most && Counts.Faulted == 0 && HasTime(time) && await StartAsync(inOrder[done], tick).ConfigureAwait(false))
                done++;

            var (kept, undecidedLeft) = await LookAgainAsync(undecided, time, tick, endsWhenHeld: true).ConfigureAwait(false);
            Counts = Counts with { Waiting = endedLeft + inOrder.Skip(done).Concat(kept).DistinctBy(s => s.Key).Count() + undecidedLeft };
        }

        private bool HasTime(TimeSpan most) => starter._clock.GetUtcNow() - _began < most;

        /// <summary>The rights of these slots, the one due first before the others.</summary>
        private static IReadOnlyList<Guid> RightsOf(IEnumerable<RenewalDueStart> slots) =>
            [.. slots.OrderBy(d => d.DueDate ?? LocalDate.MaxIsoValue).ThenBy(d => d.Key.RightId).Select(d => d.Key.RightId).Distinct()];

        /// <summary>The rights whose started run has ended or counts as failed.</summary>
        private async Task<IReadOnlyList<Guid>> EndedAsync(IReadOnlyList<RenewalDueStart> due)
        {
            var found = new Dictionary<Guid, StoredRun>();
            var started = due.Where(d => d.Start.Kind == RenewalStartKind.Started).ToList();
            foreach (var ids in started.Select(d => d.Last?.RunId).OfType<Guid>().Distinct().Chunk(RunRecorder.MaxRunsOfAction))
            {
                foreach (var row in await starter._runs.ReadRunsAsync(ids, ct).ConfigureAwait(false))
                    found[row.RowId] = row.Run;
            }

            var now = starter._clock.GetUtcNow();
            var running = started.Where(IsOut).ToList();
            Counts = Counts with { Running = running.Count };
            return RightsOf(started.Except(running));

            bool IsOut(RenewalDueStart start)
            {
                if (start.Last is not { } last)
                    return false;
                if (!found.TryGetValue(last.RunId, out var run))
                    return RenewalStartRules.IsOut(last, run: null, now);
                return run is { IsIntact: true, State: { } state }
                       && RenewalStartRules.IsOut(last, (state.Status == RulesRunStatus.InProgress, run.ModifiedOn is { } written ? EngineSealStart.Utc(written) : null), now);
            }
        }

        /// <summary>
        /// Decides about <paramref name="rights"/> again while there is time and the starts are allowed: the starts among what was decided, and how many of the rights are left. With
        /// <paramref name="endsWhenHeld"/> it ends after the first right when the close records hold that one: they hold the others too.
        /// </summary>
        private async Task<(List<RenewalDueStart> Starts, int Left)> LookAgainAsync(IReadOnlyList<Guid> rights, TimeSpan until, RenewalCheckTick tick, bool endsWhenHeld = false)
        {
            var starts = new List<RenewalDueStart>();
            var (done, ends) = (0, false);
            while (!ends && done < rights.Count && HasTime(until) && starter.IsOn)
            {
                var (found, isHeld) = await LookAgainAsync(rights[done], tick).ConfigureAwait(false);
                starts.AddRange(found);
                ends = endsWhenHeld && isHeld && done == 0;
                done++;
            }

            return (starts, rights.Count - done);
        }

        /// <summary>Decides about a right again, keeps what was decided, and gives the starts among it, and whether the close records hold one.</summary>
        private async Task<(IEnumerable<RenewalDueStart> Starts, bool IsHeld)> LookAgainAsync(Guid rightId, RenewalCheckTick tick)
        {
            var again = await starter._service.DecideAgainAsync(rightId, tick, ct).ConfigureAwait(false);
            if (again.Code is not null || again.Records.Any(r => r.Start!.IsUnread))
                Counts = Counts with { NotReadable = Counts.NotReadable + 1 };

            var starts = await KeepAsync(rightId, again, tick).ConfigureAwait(false)
                ? again.Records.Where(r => r.Start!.Starts).Select(r => new RenewalDueStart(r.Key, new RenewalStoredStart(r.Start!.Kind, null, r.Start.RunOf(rightId)), null, r.AskedDueDate))
                : [];
            return (starts, again.Records.Any(r => r.Start!.IsOfCloseRecords));
        }

        /// <summary>Keeps what was decided again, or that the right could not be read for it.</summary>
        private async Task<bool> KeepAsync(Guid rightId, RenewalDecidedAgain again, RenewalCheckTick tick)
        {
            try
            {
                var write = again.Code is null
                    ? await starter._store.RecordStartsAsync(again.Records, again.Stored, tick.Identity, ct).ConfigureAwait(false)
                    : await starter._store.RecordUndecidedAsync(rightId, again.Stored, tick.Identity, ct).ConfigureAwait(false);
                if (write.IsKept)
                    return true;
            }
            catch (Exception ex) when (!IsCancelled(ex, ct))
            {
                Say(rightId, RenewalServiceReasons.NotRecorded, ex);
            }

            Counts = Counts with { NotKept = Counts.NotKept + 1 };
            return false;
        }

        /// <summary>Makes one start, when it still stands. False: the check may start nothing any more.</summary>
        private async Task<bool> StartAsync(RenewalDueStart due, RenewalCheckTick tick)
        {
            if (!starter.IsOn)
                return false;

            var rightId = due.Key.RightId;
            var again = await starter._service.DecideAgainAsync(rightId, tick, ct).ConfigureAwait(false);
            if (again.Code is not null || again.Records.FirstOrDefault(r => r.Key == due.Key) is not { Start: { IsUnread: false } start } record)
            {
                Counts = Counts with { NotReadable = Counts.NotReadable + 1 };
                await KeepAsync(rightId, again, tick).ConfigureAwait(false);
                return true;
            }

            if (start.Kind != due.Start.Kind || start.RunOf(rightId) != due.Start.RunId)
            {
                if (await KeepAsync(rightId, again, tick).ConfigureAwait(false))
                    Counts = Counts with { ChangedSince = Counts.ChangedSince + 1 };
                return true;
            }

            var job = JobOf(start, rightId);
            if (!starter.IsOn)
                return false;

            try
            {
                var claim = await starter._store.ClaimStartAsync(record, starter._clock.GetUtcNow(), again.Stored, tick.Identity, ct).ConfigureAwait(false);
                if (!claim.IsKept)
                {
                    Counts = Counts with { NotKept = Counts.NotKept + 1 };
                    return true;
                }
            }
            catch (Exception ex) when (!IsCancelled(ex, ct))
            {
                Say(rightId, RenewalServiceReasons.NotRecorded, ex);
                Counts = Counts with { NotKept = Counts.NotKept + 1 };
                return true;
            }

            try
            {
                // It is kept as made, so it is sent, whatever becomes of the tick.
                await starter._jobs.SubmitJobAsync(job, CancellationToken.None).ConfigureAwait(false);
                Counts = Counts.With(start.Kind);
            }
            catch (Exception ex)
            {
                Say(rightId, "renewal_check.not_submitted", ex);
                Counts = Counts with { Faulted = Counts.Faulted + 1 };
            }

            return true;
        }

        /// <summary>The evaluation of the decision: the Action's own, under its normal pass key, or the check pass the key names.</summary>
        private JobContract JobOf(RenewalStartDecision start, Guid rightId) => RenewalCheckPassKey.TryParse(start.PassKey) is { } key
            ? EvaluateActionJobHandler.CreateCheckPassJob(start.ActionId!.Value, rightId, familyId: null, key, correlationId)
            : start.PassKey == EvaluateActionJobHandler.DefaultPassKey
                ? EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(start.ActionId!.Value, rightId), correlationId)
                : throw new InvalidOperationException("The decision names a pass key the check does not start.");

        private void Say(Guid rightId, string code, Exception fault) => starter._logger.LogWarning(RenewalCheckEvents.NotStarted,
            "[RENEWAL-CHECK] The evaluation for right {RightId} was not started ({Code}, {ExceptionType}): correlation {CorrelationId}.", rightId, code, fault.GetType().Name, correlationId);
    }
}
