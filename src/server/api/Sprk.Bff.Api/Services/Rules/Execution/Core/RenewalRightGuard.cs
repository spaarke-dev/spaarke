using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>One pass through the guard. A lease or a read that is not available is thrown, never an answer here.</summary>
/// <param name="Proof">For the write that follows; null when nothing of the period is written.</param>
/// <param name="Now">What the period's own row says (<see cref="IpRenewalRowReader.StateOf"/>), for the caller's decision whether a Task is created, and what
/// became of the plan's inputs: <see cref="RenewalInputsAnswer.Equal"/> with a proof, unless the comparison decides nothing
/// (<see cref="RenewalInputsReader.Decides"/>).</param>
internal readonly record struct RenewalPass(RenewalWriteProof? Proof, RenewalInputsNow Now)
{
    /// <summary>What the period's own row says.</summary>
    public IpRenewalPeriodRowState Row => Now.Row;

    /// <summary>What became of the plan's inputs.</summary>
    public RenewalInputsAnswer Inputs => Now.Inputs;
}

/// <summary>
/// One writer per right, and no write from a plan whose inputs have changed (spaarke-rules-engine-r1 task 405n, G2 and G4; uac-r2 2026-12-22). Every write
/// of a renewal part (the period's row through W3, a Task, a Task's date) first passes here and takes a <see cref="RenewalWriteProof"/>.
/// </summary>
/// <remarks>
/// <para><b>Order of one pass.</b> The right's lease is held. THEN the rows: IP's state of the period's row, through W3's own read, and the versions of the
/// Tasks the caller names. THEN the inputs (<see cref="RenewalInputsReader"/>): the Action (which ends a plan's pass when it is not about the run's right now, task 405ag), the release in force, the renewal rows and the facts. Whatever is
/// written after the first read shows as another version, so the write that follows either finds the rows it was compared with or does nothing.</para>
/// <para><b>Lease.</b> <see cref="IScheduledJobLease"/>, key <see cref="LeaseIdOf"/>: not W3's own key, or W3 would answer busy to its own caller. Taken at
/// the first pass, renewed by each proof just before its write, released when the session ends. Not obtained, lost, or the store unavailable:
/// <see cref="RenewalGuardUnavailableException"/>, and the run is retried.</para>
/// <para><b>While the renewal switch is off</b> (<see cref="RenewalInputsReader.Decides"/>; uac-r2 2026-12-23) the comparison withholds and delays nothing: a pass
/// gives a proof whatever the answer is, the answer goes with it for a person to look at, and a read of the inputs or of the period's row that faults is an
/// answer, not a retry; a read of the right's reinstatements that faults is a retry, and so is a plan's read of its Action (task 405ag). The lease and the versions of named Tasks stay as they are. W3's state is not read: no period is raised.</para>
/// <para><b>A plan of a planner before <see cref="Spaarke.Rules.Evaluation.Cycles.RenewalInputsFingerprint.InstructionSourcePlanner"/> (task 405ap).</b> While the comparison decides, the pass
/// before a raise has <see cref="RenewalInputsAnswer.PlannerTooOld"/> and no proof. Every other write raises nothing, and its answers do not depend on that number.</para>
/// <para><b>Accepted.</b> A fact that changes after the comparison and before the write, when no newer plan has written yet: that change starts its own
/// evaluation, or the next daily check finds it. An outcome that lands after the last read of the period's row (<see cref="RenewalWriteProof.ReadPeriodRowAsync"/>) and before the
/// Task is stored, while the create does its own reads: the daily check shows the Task. A create has no
/// version to expect: two creates under different keys at one moment can both succeed, and the daily check shows the second.</para>
/// <para><b>A reinstated right (task 405d).</b> Every read of the period's own row also reads the right's reinstatements, through IP's one reader
/// (<see cref="IpRenewalRowReader.ReadPeriodStateAsync"/>). A period they leave behind is finished, also when its row cannot be read. When they cannot be read now, or
/// the row of a period that ends above their limit cannot, nothing is known of the period and the run is retried (<see cref="RenewalGuardUnavailableException.ReinstatementUnread"/>). Both hold in both positions of the switch.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="IScheduledJobLease"/> gives leases, and W3 has its own per call.
/// (2) Extension: W3's lease covers one call and knows no plan; this one covers a plan's renewal writes, Tasks included. (3) Cost of doing nothing: an older
/// plan could put an older date on a period.</para>
/// </remarks>
internal sealed class RenewalRightGuard
{
    /// <summary>How long the lease is held without being renewed.</summary>
    internal static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    private readonly IScheduledJobLease _lease;
    private readonly IpRenewalPeriodWriter _periods;
    private readonly RenewalInputsReader _inputs;
    private readonly IGenericEntityService _entities;
    private readonly IpReinstatementReader _reinstatements;
    private readonly ILogger<RenewalRightGuard> _logger;

    public RenewalRightGuard(
        IScheduledJobLease lease, IpRenewalPeriodWriter periods, RenewalInputsReader inputs, IGenericEntityService entities,
        IpReinstatementReader reinstatements, ILogger<RenewalRightGuard> logger)
    {
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _periods = periods ?? throw new ArgumentNullException(nameof(periods));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _reinstatements = reinstatements ?? throw new ArgumentNullException(nameof(reinstatements));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The per-right lease key.</summary>
    internal static string LeaseIdOf(Guid rightId) => $"rules-renewal-right:{rightId:D}";

    /// <summary>The guard for one execution of <paramref name="request"/>'s plan. Reads nothing and takes no lease until the first pass.</summary>
    public Session Begin(PlanExecutionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Session(this, request, RenewalWriteKind.Plan, underRelease: null);
    }

    /// <summary>What the run's Action says of the run's right now (task 405ag), for a write that has no pass of its own: no lease, no proof. A read that faults is thrown.</summary>
    public Task<RunActionNow> ReadRunActionAsync(PlanExecutionRequest request, CancellationToken ct) => _inputs.ReadRunActionAsync(request, ct);

    /// <summary>The slot of each rule of the release in force (<see cref="RenewalInputsReader.ReadRuleSlotsAsync"/>; task 405ap). A read that faults is thrown.</summary>
    public Task<ILookup<string, string>> ReadRuleSlotsAsync(CancellationToken ct) => _inputs.ReadRuleSlotsAsync(ct);

    /// <summary>
    /// The guard for the dates a recalculation writes to existing Tasks of one right (task 405n, slice 2b): the same passes, with
    /// <see cref="RenewalInputsReader.DecidesRecalculation"/> as the switch's one place. <paramref name="request"/> carries the inputs the change set recorded
    /// and no intents: nothing is executed from it.
    /// </summary>
    /// <param name="request">The run, the Action, the Task's own right, the recorded inputs and the background run to read the facts as.</param>
    /// <param name="underRelease">A rollback's: the content hash of the release its apply ran under. Null (an apply): the release in force.</param>
    public Session BeginRecalculation(PlanExecutionRequest request, string? underRelease)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Session(this, request, RenewalWriteKind.Recalculation, underRelease);
    }

    /// <summary>
    /// The guard for one held item a person confirms or accepts (task 405n, slice 2c): the same passes, with
    /// <see cref="RenewalInputsReader.DecidesHeldItem"/> as the switch's one place. Its caller is <see cref="HeldRenewalItem"/>.
    /// </summary>
    /// <param name="request">The item's own run, source Action and right, the inputs recorded for it, and no intents.</param>
    /// <param name="throughPeriod">The last term the item's period covers, where its own plan says it; else the period itself.</param>
    public Session BeginHeldItem(PlanExecutionRequest request, int throughPeriod)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Session(this, request, RenewalWriteKind.HeldItem, underRelease: null, throughPeriod);
    }

    /// <summary>Which kind of write a session guards: each asks its own place whether the comparison decides.</summary>
    internal enum RenewalWriteKind
    {
        /// <summary>The executor's writes of a plan.</summary>
        Plan,

        /// <summary>The dates of a recalculation.</summary>
        Recalculation,

        /// <summary>A held item a person confirms or accepts.</summary>
        HeldItem,
    }

    /// <summary>One execution's use of the guard: the lease, and a pass before each write.</summary>
    internal sealed class Session : IAsyncDisposable
    {
        private readonly RenewalRightGuard _guard;
        private readonly PlanExecutionRequest _request;
        private readonly RenewalWriteKind _kind;
        private readonly string? _underRelease;
        private readonly int? _throughPeriod;
        private string? _token;

        internal Session(RenewalRightGuard guard, PlanExecutionRequest request, RenewalWriteKind kind, string? underRelease, int? throughPeriod = null) =>
            (_guard, _request, _kind, _underRelease, _throughPeriod) = (guard, request, kind, underRelease, throughPeriod);

        /// <summary>Whether the comparison decides, asked at every use: each kind of write has its one place in <see cref="RenewalInputsReader"/>.</summary>
        internal bool Decides => _kind switch
        {
            RenewalWriteKind.Recalculation => _guard._inputs.DecidesRecalculation(_request.Caller),
            RenewalWriteKind.HeldItem => _guard._inputs.DecidesHeldItem(_request.Caller),
            _ => _guard._inputs.Decides(_request.Caller),
        };

        private string LeaseId => LeaseIdOf(_request.RightId);

        /// <summary>One pass, for the next write of <paramref name="period"/> under <paramref name="ruleKey"/>.</summary>
        /// <param name="ruleKey">The rule whose plan holds the period.</param>
        /// <param name="period">The period.</param>
        /// <param name="tasks">The existing Tasks the write will change; none for a create or the period's row.</param>
        /// <param name="raises">Whether the write raises the period from the plan: never from one of too old a planner (task 405ap). Every caller says it.</param>
        /// <param name="ct">The caller's cancellation.</param>
        /// <exception cref="RenewalGuardUnavailableException">The lease, or a read, is not available now.</exception>
        public async Task<RenewalPass> PassAsync(string ruleKey, int period, IReadOnlyCollection<Guid> tasks, bool raises, CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ruleKey);
            ArgumentNullException.ThrowIfNull(tasks);
            var decides = Decides;
            if (decides && RenewalInputsReader.WithoutReading(_request.RenewalInputs, ruleKey, period, anyPlanner: !raises) is { } known)
                return NotApplied(ruleKey, period, known with { Row = await ReadPeriodRowAsync(period, ct).ConfigureAwait(false) }); // No read of the inputs would change the answer.

            await HoldLeaseAsync(ct).ConfigureAwait(false);

            try
            {
                // The rows first (see the class remarks): never after the facts.
                var state = decides ? await _guard._periods.ReadRowStateAsync(_request.RightId, designItemId: null, period, ct).ConfigureAwait(false) : null;
                var versions = new Dictionary<Guid, string>();
                foreach (var task in tasks)
                    versions[task] = await VersionOfAsync(task, ct).ConfigureAwait(false);

                // Task 405ag: a plan's write first asks for the Action's right, in both positions of the switch, and the comparison goes on from that same read. A
                // fault is thrown here, before anything may take it for "cannot be computed".
                RunActionNow? action = _kind == RenewalWriteKind.Plan ? await _guard._inputs.ReadRunActionAsync(_request, ct).ConfigureAwait(false) : null;
                if (action?.Code is { } notOfTheRight)
                    return NotApplied(ruleKey, period, new RenewalInputsNow(IpRenewalPeriodRowState.NoRow, RenewalInputsAnswer.Changed, ActionCode: notOfTheRight));

                var (goesOn, now) = await CompareAsync(decides, ruleKey, period, ct, action).ConfigureAwait(false);
                return goesOn
                    ? new RenewalPass(RenewalWriteProof.Give(_request.RightId, _request.RunId, ruleKey, period, state, versions, ConfirmLeaseAsync,
                        token => ReadLastAsync(period, decides, token)), now)
                    : NotApplied(ruleKey, period, now); // Another read would not say more.
            }
            catch (Exception ex) when (ex is not RenewalGuardUnavailableException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
            {
                throw Faulted(period, ex);
            }
        }

        /// <summary>
        /// What <see cref="PassAsync"/> would answer now, for a preview: the same comparison and the same decision, with no lease, no proof and so no write. The
        /// write asks again.
        /// </summary>
        /// <exception cref="RenewalGuardUnavailableException">A read is not available now.</exception>
        public async Task<(bool GoesOn, RenewalInputsNow Now)> LookAsync(string ruleKey, int period, CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ruleKey);
            var decides = Decides;
            if (decides && RenewalInputsReader.WithoutReading(_request.RenewalInputs, ruleKey, period, anyPlanner: true) is { } known)
                return (false, known with { Row = await ReadPeriodRowAsync(period, ct).ConfigureAwait(false) });
            try
            {
                return await CompareAsync(decides, ruleKey, period, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not RenewalGuardUnavailableException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
            {
                throw Faulted(period, ex);
            }
        }

        /// <summary>
        /// What the comparison says now about what another run of this right recorded (task 405ae): that run's own Action and family, the same reads, the same decision and
        /// no proof, so no write. For a held item of another Action, which this session's run only shows. The answer says what the period's row is at that read, too.
        /// </summary>
        /// <exception cref="RenewalGuardUnavailableException">A read is not available now.</exception>
        public async Task<RenewalInputsNow> LookAtRunAsync(Guid action, Guid? family, RenewalInputs recorded, string ruleKey, int period, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(recorded);
            await using var other = new Session(_guard, _request with { ActionEventId = action, FamilyId = family, RenewalInputs = recorded }, _kind, _underRelease);
            return (await other.LookAsync(ruleKey, period, ct).ConfigureAwait(false)).Now;
        }

        /// <summary>The comparison, and whether a write may follow it. "Cannot be computed" is thrown while the comparison decides: it is retried.</summary>
        private async Task<(bool GoesOn, RenewalInputsNow Now)> CompareAsync(bool decides, string ruleKey, int period, CancellationToken ct, RunActionNow? action = null)
        {
            if (!decides)
            {
                // A cancelled period, and one after a cancelled period that nothing settles, is held back in both positions.
                var shown = await AskForReviewAsync(ruleKey, period, action, ct).ConfigureAwait(false);
                return (shown is { Inputs: not RenewalInputsAnswer.CancelledBefore, Row: not IpRenewalPeriodRowState.Cancelled }, shown);
            }

            var now = await _guard._inputs.AskAsync(_request, ruleKey, period, _underRelease, ct, action).ConfigureAwait(false);
            if (now is { Inputs: RenewalInputsAnswer.NotComputable, Row: not IpRenewalPeriodRowState.UnknownOutcome })
                throw new RenewalGuardUnavailableException(ExecutorCodes.RenewalInputsUnavailable);
            // Equal inputs only say that the plan was made from the cancelled row; nothing is written for it.
            return (now is { Inputs: RenewalInputsAnswer.Equal, Row: not (IpRenewalPeriodRowState.UnknownOutcome or IpRenewalPeriodRowState.Cancelled) }, now);
        }

        private RenewalGuardUnavailableException Faulted(int period, Exception ex)
        {
            _guard._logger.LogWarning("[RULES-RENEWAL] run {RunId}: right {RightId}, period {Period}: a read before the write faulted ({ExceptionType}).",
                _request.RunId, _request.RightId, period, ex.GetType().Name);
            return new RenewalGuardUnavailableException(
                RenewalInputsReader.IsFamilyUnread(ex) ? EvaluateActionJobHandler.FamilyUnreadableCode : ExecutorCodes.RenewalInputsUnavailable,
                IpReinstatementUnreadException.IsCauseOf(ex));
        }

        /// <summary>
        /// The comparison for a person to look at, while it decides nothing: a read that faults, or a run that recorded nothing, is "cannot be computed". Two
        /// faults are thrown, as while it decides, because they are never an answer: the right's reinstatements cannot be read (task 405d), and its family
        /// cannot be read (task 405ag).
        /// </summary>
        private async Task<RenewalInputsNow> AskForReviewAsync(string ruleKey, int period, RunActionNow? action, CancellationToken ct)
        {
            try
            {
                var now = await _guard._inputs.AskAsync(_request, ruleKey, period, _underRelease, ct, action).ConfigureAwait(false);
                return _request.RenewalInputs is null && now.Inputs != RenewalInputsAnswer.CancelledBefore ? now with { Inputs = RenewalInputsAnswer.NotComputable } : now;
            }
            catch (Exception ex) when (!IpReinstatementUnreadException.IsCauseOf(ex) && !RenewalInputsReader.IsFamilyUnread(ex) && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
            {
                _guard._logger.LogWarning("[RULES-RENEWAL] run {RunId}: right {RightId}, period {Period}: the plan's inputs could not be read ({ExceptionType}); its Tasks are not held back.",
                    _request.RunId, _request.RightId, period, ex.GetType().Name);
                return new RenewalInputsNow(IpRenewalPeriodRowState.NoRow, RenewalInputsAnswer.NotComputable);
            }
        }

        /// <summary>
        /// The proof's last read of the period's row. While the comparison decides nothing, a row that cannot be read says nothing about the period, unless the
        /// right's reinstatements leave the period behind (<see cref="IpRenewalRowReader.ReadPeriodStateAsync"/>); reinstatements that cannot be read are never an answer.
        /// </summary>
        private async Task<IpRenewalPeriodRowState> ReadLastAsync(int period, bool decides, CancellationToken ct)
        {
            try
            {
                return await ReadPeriodRowAsync(period, ct).ConfigureAwait(false);
            }
            catch (RenewalGuardUnavailableException ex) when (!decides && !ex.ReinstatementUnread)
            {
                return IpRenewalPeriodRowState.NoRow;
            }
        }

        private RenewalPass NotApplied(string ruleKey, int period, RenewalInputsNow now)
        {
            _guard._logger.LogInformation(RulesExecutionEvents.RenewalPlanSuperseded,
                "[RULES-RENEWAL] run {RunId}: right {RightId}, rule {RuleKey}, period {Period}: the plan's inputs are not the ones of now, or cannot be compared ({Inputs}, {Row}); nothing written.",
                _request.RunId, _request.RightId, ruleKey, period, now.Inputs, now.Row);
            return new RenewalPass(null, now);
        }

        /// <summary>
        /// What the period's own row says now, whichever way the switch stands. A read that faults is not an answer, except of the row of a period that the right's
        /// reinstatements leave behind: that period is finished without it.
        /// </summary>
        /// <exception cref="RenewalGuardUnavailableException">The row, or the right's reinstatements, could not be read.</exception>
        public async Task<IpRenewalPeriodRowState> ReadPeriodRowAsync(int period, CancellationToken ct)
        {
            try
            {
                return await IpRenewalRowReader.ReadPeriodStateAsync(
                    _guard._entities, _guard._reinstatements, _request.RightId, period, ThroughOf(period), _guard._logger, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _guard._logger.LogWarning("[RULES-RENEWAL] run {RunId}: right {RightId}, period {Period}: the period's row could not be read ({ExceptionType}).",
                    _request.RunId, _request.RightId, period, ex.GetType().Name);
                throw new RenewalGuardUnavailableException(ExecutorCodes.RenewalInputsUnavailable, IpReinstatementUnreadException.IsCauseOf(ex));
            }
        }

        /// <summary>The last term <paramref name="period"/> covers: as the plan's raise says, or as the caller did for a held item; else the period itself.</summary>
        private int ThroughOf(int period) =>
            _request.Plan.Intents.OfType<RaiseRenewalIntent>().Where(r => r.PeriodNumber == period).Max(r => r.ThroughPeriodNumber) ?? _throughPeriod ?? period;

        /// <summary>
        /// Whether a check pass may not be made for one period, and with which code; null: it may (task 405d). A period at or below the skip limit of the right's
        /// reinstatements is finished; while a reinstatement of the right is not trusted, no period of it can be told. The same in both positions of the switch.
        /// </summary>
        /// <param name="period">The period.</param>
        /// <param name="throughPeriod">The last period it covers.</param>
        /// <param name="ct">The caller's cancellation.</param>
        /// <exception cref="RenewalGuardUnavailableException">The right's reinstatements cannot be read now.</exception>
        public async Task<string?> CheckPassRefusalAsync(int period, int throughPeriod, CancellationToken ct) =>
            RefusalOf(await ReadReinstatementAsync(period, ct).ConfigureAwait(false), period, throughPeriod);

        /// <summary>
        /// THE one place that says what the right's reinstatement leaves of one period (task 405d), for a check pass and for a held item: the period cannot be told
        /// while it is not trusted (<see cref="ExecutorCodes.PeriodOutcomeUnknown"/>), or it is at or below the skip limit (<see cref="ExecutorCodes.PeriodSettled"/>);
        /// null: neither.
        /// </summary>
        internal static string? RefusalOf(IpLastingReinstatement reinstatement, int period, int throughPeriod) =>
            reinstatement is IpLastingReinstatement.NotTrusted ? ExecutorCodes.PeriodOutcomeUnknown
            : IpRenewalRowReader.IsPeriodSkipped(period, throughPeriod, reinstatement.SkippedThroughPeriod) ? ExecutorCodes.PeriodSettled
            : null;

        /// <summary>
        /// THE one comparison of two reads of the right's reinstatement around the read of the facts (task 405d), for a held item and for a recalculation's date: both
        /// found none, or both found one with the same three values a plan is made from. One that is not trusted is never the same as another.
        /// </summary>
        internal static bool AreSame(IpLastingReinstatement? first, IpLastingReinstatement last) => (first, last) switch
        {
            (IpLastingReinstatement.None, IpLastingReinstatement.None) => true,
            (IpLastingReinstatement.Found a, IpLastingReinstatement.Found b) =>
                a.Limit == b.Limit && a.Facts.Answers.ReinstatedOn == b.Facts.Answers.ReinstatedOn && a.Facts.HasDesignItemRows == b.Facts.HasDesignItemRows,
            _ => false,
        };

        /// <summary>The right's lasting reinstatement, read now (task 405d).</summary>
        /// <param name="period">The period it is asked for (for the log).</param>
        /// <param name="ct">The caller's cancellation.</param>
        /// <exception cref="RenewalGuardUnavailableException">It cannot be read now. Never answered as "none".</exception>
        public async Task<IpLastingReinstatement> ReadReinstatementAsync(int period, CancellationToken ct)
        {
            try
            {
                return await IpRenewalRowReader.ReadReinstatementAsync(_guard._reinstatements, _request.RightId, _guard._logger, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                throw Faulted(period, ex);
            }
        }

        private async Task HoldLeaseAsync(CancellationToken ct)
        {
            if (_token is not null)
                return;
            ScheduledJobLeaseGrant grant;
            try
            {
                grant = await _guard._lease.TryAcquireAsync(LeaseId, occurrenceUtc: null, LeaseDuration, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                throw LeaseUnavailable(ex.GetType().Name);
            }

            _token = grant is { Status: ScheduledJobLeaseStatus.Granted, Token: { } token } ? token : throw LeaseUnavailable(grant.Status.ToString());
        }

        /// <summary>Renews the lease; every proof does it just before its write.</summary>
        private async Task ConfirmLeaseAsync(CancellationToken ct)
        {
            bool held;
            try
            {
                held = _token is { } token && await _guard._lease.RenewAsync(LeaseId, token, LeaseDuration, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                throw LeaseUnavailable(ex.GetType().Name);
            }

            if (!held)
                throw LeaseUnavailable("lost");
        }

        private RenewalGuardUnavailableException LeaseUnavailable(string why)
        {
            _guard._logger.LogWarning("[RULES-RENEWAL] run {RunId}: the renewal lease of right {RightId} is not held ({Reason}); nothing written.",
                _request.RunId, _request.RightId, why);
            return new RenewalGuardUnavailableException(ExecutorCodes.RenewalLeaseUnavailable);
        }

        private async Task<string> VersionOfAsync(Guid task, CancellationToken ct)
        {
            var row = await _guard._entities.RetrieveAsync(EngineEventColumns.Table, task, [EngineEventWriter.VersionNumberColumn], ct).ConfigureAwait(false);
            return EngineEventWriter.VersionOf(row) ?? throw new InvalidOperationException("The Task has no row version.");
        }

        /// <summary>Releases the lease. A release that fails is logged; the lease then ends by itself.</summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _token, null) is not { } token)
                return;
            try
            {
                await _guard._lease.ReleaseAsync(LeaseId, token, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _guard._logger.LogWarning("[RULES-RENEWAL] run {RunId}: the renewal lease of right {RightId} was not released ({ExceptionType}).",
                    _request.RunId, _request.RightId, ex.GetType().Name);
            }
        }
    }
}
