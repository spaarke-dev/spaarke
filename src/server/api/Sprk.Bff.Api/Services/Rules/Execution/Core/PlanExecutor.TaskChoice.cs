using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>
/// The Tasks of a plan that a person left out when recording the Action (spaarke-rules-engine-r1 task 408b-2): they are not created. Which ones they are is decided by
/// <see cref="TaskChoices.Apply"/> alone, as for the recalculation, the preview and the timeline.
/// </summary>
internal sealed partial class PlanExecutor
{
    /// <summary>What an execution knows about the Tasks left out.</summary>
    /// <param name="TaskIds">The intent ids of the Tasks that are not created.</param>
    /// <param name="Review">The review item of a stored choice that is not trusted; then no Task is left out.</param>
    private sealed record LeftOutOfPlan(IReadOnlySet<string> TaskIds, RunDiagnostic? Review = null)
    {
        public static readonly LeftOutOfPlan Nothing = new(new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>Whether this pass has to know the choice for <paramref name="intent"/>. A check pass is for one renewal period, whose Tasks nobody can leave out, so it asks for none.</summary>
    private static bool MayBeLeftOut(PlanExecutionRequest request, PlanIntent intent) =>
        TaskChoices.CanBeLeftOut(intent) && request.CheckPeriod?.Covers(intent) != false;

    /// <summary>
    /// Which Tasks of the plan are left out, read once and before anything is created; null when that is not known, and then nothing may be created.
    /// </summary>
    /// <remarks>
    /// <para><b>The Action's first run</b> is the one of the default pass key. There a Task is left out only with the date the person saw. With another date it is created, and that is stored
    /// with the choice before anything is created, so that a delivery that ends in between and every later run know it. When it cannot be stored, or somebody else wrote the row in between,
    /// nothing is created and the retry reads the choice again. A mark that is there already is not written twice.</para>
    /// <para>A choice that is not as this application wrote it leaves out nothing, and a person is shown it.</para>
    /// </remarks>
    private async Task<LeftOutOfPlan?> ReadLeftOutAsync(PlanExecutionRequest request, CancellationToken ct)
    {
        if (!request.Plan.Intents.Any(intent => MayBeLeftOut(request, intent)))
            return LeftOutOfPlan.Nothing;

        var answer = await _runs.ReadTaskChoiceAsync(request.ActionEventId, request.RightId, ct).ConfigureAwait(false);
        switch (answer.Outcome)
        {
            case TaskChoiceReadOutcome.None:
                return LeftOutOfPlan.Nothing;

            case TaskChoiceReadOutcome.NotTrusted:
                _logger.LogWarning("[RULES-EXEC] run {RunId}: what is stored about Action {ActionEventId} is not trusted ({Code}); every Task of the plan is created.",
                    request.RunId, request.ActionEventId, ExecutorCodes.TaskChoiceNotTrusted);
                return LeftOutOfPlan.Nothing with { Review = RunDiagnostics.TaskChoiceNotTrusted(request.ActionEventId) };

            case TaskChoiceReadOutcome.Choice when answer.Found is { } found:
                var firstRun = request.RunId == RunRecorder.RunIdFor(request.ActionEventId, request.RightId, EvaluateActionJobHandler.DefaultPassKey);
                var applied = TaskChoices.Apply(request.Plan, found.ToChoice(), request.RightId.ToString("D"), firstRun);
                if (applied.NotCounted.Count > 0
                    && await _runs.MarkTaskChoiceNotCountedAsync(request.ActionEventId, request.RightId,
                            [.. applied.NotCounted.Select(entry => (request.RightId, entry.RuleKey, entry.MemberKey))], ct).ConfigureAwait(false)
                        is not (TaskChoiceRefreshOutcome.Written or TaskChoiceRefreshOutcome.NothingToWrite))
                {
                    break;
                }

                if (applied.LeftOut.Count > 0)
                    _logger.LogInformation("[RULES-EXEC] run {RunId}: {Count} Tasks of the plan are not created ({Code}).", request.RunId, applied.LeftOut.Count, ExecutorCodes.TaskLeftOut);
                return new LeftOutOfPlan(applied.LeftOut.Select(left => left.Task.IntentId).ToHashSet(StringComparer.Ordinal));
        }

        _logger.LogWarning("[RULES-EXEC] run {RunId}: what is stored about Action {ActionEventId} could not be read or written ({Code}); nothing of the plan is created; retried.",
            request.RunId, request.ActionEventId, ExecutorCodes.TaskChoiceUnavailable);
        return null;
    }
}
