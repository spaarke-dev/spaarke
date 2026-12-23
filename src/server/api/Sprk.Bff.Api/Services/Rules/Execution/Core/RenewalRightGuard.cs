using Spaarke.Dataverse;
using Spaarke.Scheduling;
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
/// Tasks the caller names. THEN the inputs (<see cref="RenewalInputsReader"/>): the Action, the release in force, the renewal rows and the facts. Whatever is
/// written after the first read shows as another version, so the write that follows either finds the rows it was compared with or does nothing.</para>
/// <para><b>Lease.</b> <see cref="IScheduledJobLease"/>, key <see cref="LeaseIdOf"/>: not W3's own key, or W3 would answer busy to its own caller. Taken at
/// the first pass, renewed by each proof just before its write, released when the session ends. Not obtained, lost, or the store unavailable:
/// <see cref="RenewalGuardUnavailableException"/>, and the run is retried.</para>
/// <para><b>While the renewal switch is off</b> (<see cref="RenewalInputsReader.Decides"/>; uac-r2 2026-12-23) the comparison withholds and delays nothing: a pass
/// gives a proof whatever the answer is, the answer goes with it for a person to look at, and a read of the inputs or of the period's row that faults is an
/// answer, not a retry. The lease and the versions of named Tasks stay as they are. W3's state is not read: no period is raised.</para>
/// <para><b>Accepted.</b> A fact that changes after the comparison and before the write, when no newer plan has written yet: that change starts its own
/// evaluation, or the next daily check finds it. An outcome that lands after the last read of the period's row (<see cref="RenewalWriteProof.ReadPeriodRowAsync"/>) and before the
/// Task is stored, while the create does its own reads: the daily check shows the Task. A create has no
/// version to expect: two creates under different keys at one moment can both succeed, and the daily check shows the second.</para>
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
    private readonly ILogger<RenewalRightGuard> _logger;

    public RenewalRightGuard(
        IScheduledJobLease lease, IpRenewalPeriodWriter periods, RenewalInputsReader inputs, IGenericEntityService entities, ILogger<RenewalRightGuard> logger)
    {
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _periods = periods ?? throw new ArgumentNullException(nameof(periods));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The per-right lease key.</summary>
    internal static string LeaseIdOf(Guid rightId) => $"rules-renewal-right:{rightId:D}";

    /// <summary>The guard for one execution of <paramref name="request"/>'s plan. Reads nothing and takes no lease until the first pass.</summary>
    public Session Begin(PlanExecutionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Session(this, request);
    }

    /// <summary>One execution's use of the guard: the lease, and a pass before each write.</summary>
    internal sealed class Session : IAsyncDisposable
    {
        private readonly RenewalRightGuard _guard;
        private readonly PlanExecutionRequest _request;
        private string? _token;

        internal Session(RenewalRightGuard guard, PlanExecutionRequest request) => (_guard, _request) = (guard, request);

        private string LeaseId => LeaseIdOf(_request.RightId);

        /// <summary>One pass, for the next write of <paramref name="period"/> under <paramref name="ruleKey"/>.</summary>
        /// <param name="ruleKey">The rule whose plan holds the period.</param>
        /// <param name="period">The period.</param>
        /// <param name="tasks">The existing Tasks the write will change; none for a create or the period's row.</param>
        /// <param name="ct">The caller's cancellation.</param>
        /// <exception cref="RenewalGuardUnavailableException">The lease, or a read, is not available now.</exception>
        public async Task<RenewalPass> PassAsync(string ruleKey, int period, IReadOnlyCollection<Guid> tasks, CancellationToken ct)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ruleKey);
            ArgumentNullException.ThrowIfNull(tasks);
            var decides = _guard._inputs.Decides(_request.Caller);
            if (decides && RenewalInputsReader.WithoutReading(_request.RenewalInputs, ruleKey, period) is { } known)
                return NotApplied(ruleKey, period, known with { Row = await ReadPeriodRowAsync(period, ct).ConfigureAwait(false) }); // No read of the inputs would change the answer.

            await HoldLeaseAsync(ct).ConfigureAwait(false);

            try
            {
                // The rows first (see the class remarks): never after the facts.
                var state = decides ? await _guard._periods.ReadRowStateAsync(_request.RightId, designItemId: null, period, ct).ConfigureAwait(false) : null;
                var versions = new Dictionary<Guid, string>();
                foreach (var task in tasks)
                    versions[task] = await VersionOfAsync(task, ct).ConfigureAwait(false);

                var now = decides
                    ? await _guard._inputs.AskAsync(_request, ruleKey, period, ct).ConfigureAwait(false)
                    : await AskForReviewAsync(ruleKey, period, ct).ConfigureAwait(false);
                if (!decides || now is { Inputs: RenewalInputsAnswer.Equal, Row: not IpRenewalPeriodRowState.UnknownOutcome })
                {
                    return new RenewalPass(RenewalWriteProof.Give(_request.RightId, _request.RunId, ruleKey, period, state, versions, ConfirmLeaseAsync,
                        token => ReadLastAsync(period, decides, token)), now);
                }

                return now is { Inputs: RenewalInputsAnswer.NotComputable, Row: not IpRenewalPeriodRowState.UnknownOutcome }
                    ? throw new RenewalGuardUnavailableException(ExecutorCodes.RenewalInputsUnavailable)
                    : NotApplied(ruleKey, period, now); // Another read would not say more.
            }
            catch (Exception ex) when (ex is not RenewalGuardUnavailableException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
            {
                _guard._logger.LogWarning("[RULES-RENEWAL] run {RunId}: right {RightId}, period {Period}: a read before the write faulted ({ExceptionType}).",
                    _request.RunId, _request.RightId, period, ex.GetType().Name);
                throw new RenewalGuardUnavailableException(ExecutorCodes.RenewalInputsUnavailable);
            }
        }

        /// <summary>The comparison for a person to look at, while it decides nothing: a read that faults, or a run that recorded nothing, is "cannot be computed".</summary>
        private async Task<RenewalInputsNow> AskForReviewAsync(string ruleKey, int period, CancellationToken ct)
        {
            try
            {
                var now = await _guard._inputs.AskAsync(_request, ruleKey, period, ct).ConfigureAwait(false);
                return _request.RenewalInputs is null ? now with { Inputs = RenewalInputsAnswer.NotComputable } : now;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _guard._logger.LogWarning("[RULES-RENEWAL] run {RunId}: right {RightId}, period {Period}: the plan's inputs could not be read ({ExceptionType}); its Tasks are not held back.",
                    _request.RunId, _request.RightId, period, ex.GetType().Name);
                return new RenewalInputsNow(IpRenewalPeriodRowState.NoRow, RenewalInputsAnswer.NotComputable);
            }
        }

        /// <summary>The proof's last read of the period's row. While the comparison decides nothing, a read that faults says nothing about the period.</summary>
        private async Task<IpRenewalPeriodRowState> ReadLastAsync(int period, bool decides, CancellationToken ct)
        {
            try
            {
                return await ReadPeriodRowAsync(period, ct).ConfigureAwait(false);
            }
            catch (RenewalGuardUnavailableException) when (!decides)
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

        /// <summary>What the period's own row says now. A read that faults is not an answer.</summary>
        private async Task<IpRenewalPeriodRowState> ReadPeriodRowAsync(int period, CancellationToken ct)
        {
            try
            {
                return await IpRenewalRowReader.ReadPeriodStateAsync(_guard._entities, _request.RightId, period, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _guard._logger.LogWarning("[RULES-RENEWAL] run {RunId}: right {RightId}, period {Period}: the period's row could not be read ({ExceptionType}).",
                    _request.RunId, _request.RightId, period, ex.GetType().Name);
                throw new RenewalGuardUnavailableException(ExecutorCodes.RenewalInputsUnavailable);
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
