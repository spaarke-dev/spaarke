namespace Spaarke.Rules.Evaluation.RuleTypes;

/// <summary>
/// FieldDerivation rules. A stub: the evaluator dispatches here so task 108 edits only this file. Until then a triggered FieldDerivation rule throws.
/// </summary>
internal static class FieldDerivationEvaluator
{
    /// <summary>The intents a triggered FieldDerivation rule version plans.</summary>
    /// <exception cref="NotImplementedException">Always: owned by task 108.</exception>
    internal static void Trigger(RuleRun run, PlanBuilder plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);
        throw new NotImplementedException("owned by task 108");
    }
}
