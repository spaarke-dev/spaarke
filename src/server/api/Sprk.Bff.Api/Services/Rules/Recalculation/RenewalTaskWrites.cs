using NodaTime;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Recalculation;

/// <summary>What a rollback adds to the turns of a renewal Task.</summary>
/// <param name="Releases">Says which release is in force.</param>
/// <param name="LookOnly">A preview: the same decision, with no lease and no proof.</param>
internal sealed record RenewalRollback(RuleStore Releases, bool LookOnly);

/// <summary>One try to write one date of a renewal Task.</summary>
/// <param name="Left">Set: the date is not written, and this is its outcome.</param>
/// <param name="RowVersion">The version the Task had before the facts were read; the write is conditional on it. Null in a preview, which writes nothing.</param>
/// <param name="Note">The comparison's answer as a code, when it was not "the same" and held nothing back (the renewal switch is off).</param>
internal readonly record struct RenewalTurn(RecalculationItemOutcome? Left, string? RowVersion, string? Note);

/// <summary>
/// The date writes of ONE renewal period's Task in a recalculation's apply, rollback or rollback preview (spaarke-rules-engine-r1 task 405n, slice 2b): each
/// try of each column takes a turn (<see cref="NextAsync"/>), which is one pass through <see cref="RenewalRightGuard"/> and, for a rollback, its limits.
/// </summary>
/// <remarks>
/// <para><b>Which Tasks.</b> Any whose member key names a renewal period (<see cref="RenewalTaskMember.AnyPeriodOf"/>). <see cref="Begin"/> answers null for
/// every other Task, whose write is what it was.</para>
/// <para><b>Order of one turn.</b> A rollback's change set and the release in force; the right's reinstatement; the lease; the Task's version; the facts; the
/// comparison; the lease again; the Action the date was planned by (task 405ad, <see cref="AnsweringPair"/>); for a rollback the period's own row; the right's reinstatement once more, last of all; then the caller's write, conditional on that
/// version. A date that conflicts takes a new turn.</para>
/// <para><b>A right with a reinstatement (task 405d).</b> A renewal date of a right that has a reinstatement, trusted or not, is written only when it was planned
/// from the right as it is now, by this planner. When the comparison does not answer "equal", or another planner made the change set, or it does not say which one
/// did, the date is left as it is with <see cref="ExecutorCodes.RenewalSuperseded"/>. So is any date when the two reads around the facts do not say the same of the
/// reinstatement (<see cref="RenewalRightGuard.Session.AreSame"/>): the facts were then not compared with the right as it is now. For a right with none at both reads
/// the comparison and the renewal switch alone decide.</para>
/// <para><b>Answers.</b> "Not the same" and the rollback's limits leave the date as it is, with the code that says why (Refused). A lease or a read that is not
/// available is <see cref="RecalculationItemState.Unavailable"/> with its code: nothing is written, the other items go on, and the run is tried again.</para>
/// <para><b>The renewal switch</b> is asked in <see cref="RenewalInputsReader.DecidesRecalculation"/> only. While it is off the comparison's answer goes to the log
/// and beside the outcome; the lease, the versions, the questions about the right's reinstatement and the rollback's limits stay.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RenewalRightGuard"/>, and the field write both services share. (2)
/// Extension: the guard knows no change set and no rollback, and the field write serves every rule. (3) Cost of doing nothing: an apply could put a date on
/// a renewal Task that a newer plan has replaced.</para>
/// </remarks>
internal sealed class RenewalTaskWrites : IAsyncDisposable
{
    private readonly RenewalRightGuard.Session _guard;
    private readonly AnsweringPair _pair;
    private readonly PlanExecutionRequest _request;
    private readonly RecalculationChangeSet _changeSet;
    private readonly RenewalRollback? _rollback;
    private readonly int _period;
    private readonly ILogger _logger;

    private RenewalTaskWrites(
        RenewalRightGuard.Session guard, AnsweringPair pair, PlanExecutionRequest request, RecalculationChangeSet changeSet, RenewalRollback? rollback, int period, ILogger logger)
    {
        _guard = guard;
        _pair = pair;
        _request = request;
        _changeSet = changeSet;
        _rollback = rollback;
        _period = period;
        _logger = logger;
    }

    /// <summary>Whether these are a rollback's writes, or its preview.</summary>
    public bool IsRollback => _rollback is not null;

    /// <summary>The writes of the Task of <paramref name="item"/>, or null when it is no renewal period's Task. Reads nothing yet.</summary>
    /// <param name="renewals">The guard.</param>
    /// <param name="pair">Whether the date is still the business of the Action it was planned by (task 405ad).</param>
    /// <param name="changeSet">The change set, with what its renewal dates were made from.</param>
    /// <param name="route">The apply's or the rollback's own run.</param>
    /// <param name="item">One of the Task's items (they share their key).</param>
    /// <param name="rightId">The Task's own trusted engine right, which is its Action's.</param>
    /// <param name="caller">The background run the facts are read as.</param>
    /// <param name="correlationId">The correlation id of the run.</param>
    /// <param name="rollback">Set for a rollback or its preview.</param>
    /// <param name="logger">The service's log.</param>
    internal static RenewalTaskWrites? Begin(
        RenewalRightGuard renewals, AnsweringPair pair, RecalculationChangeSet changeSet, EngineRunRoute route, ChangeSetItem item, Guid rightId, FactCaller caller,
        string? correlationId, RenewalRollback? rollback, ILogger logger)
    {
        if (RenewalTaskMember.AnyPeriodOf(item.Key.MemberKey) is not { } period)
            return null;

        // The plan itself is gone since compute. The guard compares its recorded inputs and executes nothing, so the request holds a plan with no intents.
        var recorded = changeSet.RenewalOf(item);
        var plan = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = item.PlannedByActionId.ToString("D"), ActionTypeCode = recorded?.Inputs.ActionTypeCode ?? string.Empty },
            AsOf = default(LocalDate),
            Release = changeSet.ReleaseId,
            EngineVersion = EvaluateActionJobHandler.EngineVersion,
            CalendarVersions = [],
            Intents = [],
            Diagnostics = [],
        };
        var request = new PlanExecutionRequest(
            route.RunId, item.PlannedByActionId, rightId, recorded?.FamilyId, changeSet.ReleaseId, string.Empty, correlationId ?? string.Empty, plan,
            RenewalInputs: recorded?.Inputs, Caller: caller);
        return new RenewalTaskWrites(
            renewals.BeginRecalculation(request, underRelease: rollback is null ? null : recorded?.ReleaseContentHash), pair, request, changeSet, rollback, period, logger);
    }

    /// <summary>One turn, for the next try to write the date of <paramref name="item"/>. A fault of a read is an answer; only the caller's cancellation is thrown.</summary>
    internal async Task<RenewalTurn> NextAsync(ChangeSetItem item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        try
        {
            if (_rollback is not null && await RollbackLimitOfAsync(item, _rollback.Releases, ct).ConfigureAwait(false) is { } limit)
                return Left(item, limit);

            var ruleKey = item.Key.RuleKey;
            var taskId = item.TaskId!.Value;
            var reinstatement = await _guard.ReadReinstatementAsync(_period, ct).ConfigureAwait(false); // before the facts, to compare with at the end
            RenewalInputsNow now;
            string? version = null;
            if (_rollback is { LookOnly: true })
            {
                (var goesOn, now) = await _guard.LookAsync(ruleKey, _period, ct).ConfigureAwait(false);
                if (!goesOn)
                    return Left(item, CodeOf(now));
            }
            else
            {
                var pass = await _guard.PassAsync(ruleKey, _period, [taskId], raises: false, ct).ConfigureAwait(false);
                now = pass.Now;
                if (pass.Proof is not { } proof)
                    return Left(item, CodeOf(now));
                version = proof.VersionOf(taskId);
                await proof.SpendAsync(_request.RightId, _request.RunId, ruleKey, _period, ct).ConfigureAwait(false);
            }

            if (reinstatement is not IpLastingReinstatement.None && (now.Inputs != RenewalInputsAnswer.Equal || MadeByAnotherPlanner(_request.RenewalInputs)))
                return Left(item, ExecutorCodes.RenewalSuperseded);

            // Task 405ad: under the lease, in the turn the facts were read in: the date's Action still answers for the Task. For a Task of any other Action it asks
            // whether that Action was corrected since.
            if (item.IsGuardedPeriodTask()
                && await _pair.RefusalOfAsync(item.Key.SourceActionId, item.AnsweringActionId, _request.RightId, ct).ConfigureAwait(false) is { } pairChanged)
                return Left(item, pairChanged);

            // The last two reads before the write. An outcome that arrived since the facts were read is seen in the period's row; only a rollback asks for it. The
            // reinstatement is read last of all, for an apply and a rollback alike: it changes no Task, so the version the write is conditional on would not show it.
            // One that arrived since the first read answers before the row does, because the row was judged with it.
            var ended = _rollback is null ? null : PlanExecutor.CodeOf(await _guard.ReadPeriodRowAsync(_period, ct).ConfigureAwait(false));
            if (!RenewalRightGuard.Session.AreSame(reinstatement, await _guard.ReadReinstatementAsync(_period, ct).ConfigureAwait(false)))
                return Left(item, ExecutorCodes.RenewalSuperseded);
            if (ended is not null)
                return Left(item, ended);

            return new RenewalTurn(null, version, NoteOf(taskId, now.Inputs));
        }
        catch (RenewalGuardUnavailableException ex)
        {
            return new RenewalTurn(new RecalculationItemOutcome(item.TaskId!.Value, item.Column!, RecalculationItemState.Unavailable, ex.Code), null, null);
        }
    }

    private static bool MadeByAnotherPlanner(RenewalInputs? recorded) =>
        recorded is null || RenewalInputsReader.PlannerOf(recorded) != RenewalPlannerAnswer.Same;

    /// <summary>Why a rollback restores no renewal date of this change set, or not this one, whatever the facts are; null when it may.</summary>
    private async Task<string?> RollbackLimitOfAsync(ChangeSetItem item, RuleStore releases, CancellationToken ct)
    {
        if (_changeSet.Origin != ChangeSetOrigin.Release)
            return RecalculationCodes.RollbackCorrectedDate;

        AppliedReleaseRead inForce;
        try
        {
            inForce = await releases.ReadAppliedReleaseAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-RECALC] rollback {RunId}: the release in force could not be read ({ExceptionType}).", _request.RunId, ex.GetType().Name);
            throw new RenewalGuardUnavailableException(RecalculationJobHandler.ReleaseUnavailableCode);
        }

        if (inForce.State == AppliedReleaseState.Unavailable)
            throw new RenewalGuardUnavailableException(RecalculationJobHandler.ReleaseUnavailableCode);
        return string.Equals(inForce.Release?.ReleaseId, item.BeforeStamp!.ReleaseId, StringComparison.Ordinal) ? null : RecalculationCodes.RollbackReleaseInForce;
    }

    /// <summary>The code of a comparison that lets nothing be written: for a rollback first how the period ended, then what became of the inputs.</summary>
    private string CodeOf(RenewalInputsNow now) =>
        (IsRollback || now.Row is IpRenewalPeriodRowState.UnknownOutcome or IpRenewalPeriodRowState.Cancelled ? PlanExecutor.CodeOf(now.Row) : null) ?? PlanExecutor.CodeOf(now.Inputs);

    private RenewalTurn Left(ChangeSetItem item, string code)
    {
        _logger.LogInformation("[RULES-RECALC] run {RunId}: a date of renewal Task {TaskId} is left as it is ({Code}).", _request.RunId, item.TaskId, code);
        return new RenewalTurn(new RecalculationItemOutcome(item.TaskId!.Value, item.Column!, RecalculationItemState.Refused, code), null, null);
    }

    private string? NoteOf(Guid taskId, RenewalInputsAnswer inputs)
    {
        if (inputs == RenewalInputsAnswer.Equal)
            return null;
        var code = PlanExecutor.CodeOf(inputs);
        _logger.LogInformation("[RULES-RECALC] run {RunId}: renewal Task {TaskId}: the comparison of its inputs answers {Code}; it is not held back.",
            _request.RunId, taskId, code);
        return code;
    }

    /// <summary>Releases the right's lease.</summary>
    public ValueTask DisposeAsync() => _guard.DisposeAsync();
}
