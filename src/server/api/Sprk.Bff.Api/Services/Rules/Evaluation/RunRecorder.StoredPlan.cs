using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>The plan a row's run stored, as far as it can be believed (<see cref="RunRecorder.ReadPlanAsync"/>).</summary>
/// <param name="Trusted">False when the run row or its plan is not this application's work for the Action and right asked about.</param>
/// <param name="Plan">The plan; null when it is not trusted, or when there is none to read (no run, a run that is gone, or a plan that did not fit the run row).</param>
/// <param name="Run">With a plan, the run's own state, read from the same trusted row.</param>
internal readonly record struct RunPlanRead(bool Trusted, OutcomePlan? Plan = null, RulesRunState? Run = null);

public partial class RunRecorder
{
    /// <summary>
    /// uac-r2 409a K3: the stored plan of the run a row names (<paramref name="runIdText"/>, its <c>sprk_runid</c>), for every reader of a plan that is not the
    /// run itself: the block close, the confirmation of a held item, and an evaluation that plans a held renewal Task again (<see cref="ReadPlanOfItemAsync"/>). One
    /// place, so they believe the same run. Believed only from a row this application alone created and modified that is the run of <paramref name="actionEventId"/> and
    /// <paramref name="rightId"/> (<see cref="IsTrustedRunOf"/> under the run's own pass key), and only when the stored plan hashes to the stored hash
    /// (<see cref="EvaluateActionJobHandler.StoredPlanOf"/>). A read that faults is thrown.
    /// </summary>
    internal Task<RunPlanRead> ReadPlanAsync(string? runIdText, Guid actionEventId, Guid rightId, CancellationToken ct) =>
        ReadPlanAsync(runIdText, rightId, run => Task.FromResult(run == actionEventId), ct);

    /// <summary>
    /// Task 405n (slice 2g, point 6): <see cref="ReadPlanAsync(string?, Guid, Guid, CancellationToken)"/> for a held item of a renewal period, which an evaluation of
    /// another Action of the same right may have planned again: the run is then that Action's, and the item keeps its own source Action.
    /// </summary>
    /// <remarks>
    /// Never "any run". The run row is trusted as everywhere, under the Action and right it names itself, and both its Action and the item's own source Action must be
    /// about <paramref name="rightId"/>, read now (<see cref="EvaluateActionJobHandler.ActionRightOfAsync"/>); only <paramref name="checkedAction"/>, which the caller
    /// has checked already, is not read again. An Action that is gone, or whose right cannot be trusted, is not about it. Which of the plan's Tasks the item is, the
    /// caller asks of the item's sealed stamps and its own key (<c>EngineTaskOrigin.RenewalIntentOf</c>).
    /// </remarks>
    /// <param name="item">The verified item, read with its run id.</param>
    /// <param name="rightId">The item's right, as the caller compared it: the look-up asks for the rows of one right, and the confirmation checks the item's own.</param>
    /// <param name="checkedAction">The Action the caller knows to be about that right: the evaluation's own, or the item's source Action.</param>
    /// <param name="ct">The caller's cancellation.</param>
    internal async Task<RunPlanRead> ReadPlanOfItemAsync(VerifiedEngineRow item, Guid rightId, Guid checkedAction, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.SourceActionId is not { } source || !await IsAboutAsync(source).ConfigureAwait(false))
            return new RunPlanRead(Trusted: false);
        return await ReadPlanAsync(item.Row.GetAttributeValue<string>(EngineEventColumns.RunId), rightId,
            run => run == source ? Task.FromResult(true) : IsAboutAsync(run), ct).ConfigureAwait(false);

        async Task<bool> IsAboutAsync(Guid action)
        {
            if (action == checkedAction)
                return true;
            if (await EvaluateActionJobHandler.ReadActionAsync(_entities, action, ct).ConfigureAwait(false) is not { } row)
                return false;
            var right = await EvaluateActionJobHandler.ActionRightOfAsync(_entities, row.Row, ct).ConfigureAwait(false);
            if (right.SealReason is { } reason)
                EngineRowSeal.LogRefused(_logger, action, reason, "Action of a stored plan");
            return right.RightId == rightId;
        }
    }

    /// <summary>The one reading of a stored plan: a trusted run row of the right, of an Action <paramref name="isOfAction"/> accepts.</summary>
    private async Task<RunPlanRead> ReadPlanAsync(string? runIdText, Guid rightId, Func<Guid, Task<bool>> isOfAction, CancellationToken ct)
    {
        if (!Guid.TryParseExact(runIdText, "D", out var runId) || runId == Guid.Empty)
            return new RunPlanRead(Trusted: true);

        StoredRun? run;
        try
        {
            run = await ReadAsync(runId, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // A row at the run's id that is not a rules run (RulesRunRefusedException when another identity wrote it).
            return new RunPlanRead(Trusted: false);
        }

        if (run is null)
            return new RunPlanRead(Trusted: true);
        if (run.State is not { } state || state.RunId != runId || string.IsNullOrWhiteSpace(state.PassKey)
            || !IsTrustedRunOf(run, state.ActionEventId, rightId, state.PassKey) || !await isOfAction(state.ActionEventId).ConfigureAwait(false))
        {
            return new RunPlanRead(Trusted: false);
        }

        if (!state.PlanStored)
            return new RunPlanRead(Trusted: true);
        return EvaluateActionJobHandler.StoredPlanOf(state) is { } plan ? new RunPlanRead(Trusted: true, plan, state) : new RunPlanRead(Trusted: false);
    }
}
