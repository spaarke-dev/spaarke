namespace Spaarke.Rules.Evaluation.RuleTypes;

/// <summary>
/// Notice rules. A stub: the evaluator dispatches here so task 108 edits only this file. Until then a triggered Notice rule throws.
/// </summary>
internal static class NoticeEvaluator
{
    /// <summary>The intents a triggered Notice rule version plans.</summary>
    /// <exception cref="NotImplementedException">Always: owned by task 108.</exception>
    internal static void Trigger(RuleRun run, PlanBuilder plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);
        throw new NotImplementedException("owned by task 108");
    }
}
