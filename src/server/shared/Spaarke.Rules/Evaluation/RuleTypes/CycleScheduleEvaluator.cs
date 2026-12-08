namespace Spaarke.Rules.Evaluation.RuleTypes;

/// <summary>
/// CycleSchedule rules. A stub: the evaluator dispatches here so task 109 edits only this file. Until then a triggered CycleSchedule rule throws.
/// </summary>
internal static class CycleScheduleEvaluator
{
    /// <summary>The intents a triggered CycleSchedule rule version plans.</summary>
    /// <exception cref="NotImplementedException">Always: owned by task 109.</exception>
    internal static void Trigger(RuleRun run, PlanBuilder plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);
        throw new NotImplementedException("owned by task 109");
    }
}
