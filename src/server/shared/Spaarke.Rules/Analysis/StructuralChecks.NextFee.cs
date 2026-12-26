using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA107 and SA132 (task 405ad, rule 20): a next-fee rule, that is a CycleSchedule rule started by an Action that settles a fee of its own due
// Task type (CatalogTaskType.SettlingActionCodes). Only a CycleSchedule rule has a cycle (RV021).
public static partial class StructuralChecks
{
    /// <summary>
    /// SA107: a rule that the paid or filed Action starts answers the notPayableAction too, when the due Task type has one. SA132: a rule that
    /// either of them starts does not count its periods from the date of that Action. Without a catalog neither is judged.
    /// </summary>
    private static void CheckNextFeeRules(RunContext context)
    {
        foreach (var rule in context.Rules)
        {
            if (rule.Rule is not { Cycle: { } cycle, Match.Trigger: ActionTypeTrigger trigger }
                || context.Catalog?.FindTaskType(cycle.DueTaskType) is not { } taskType
                || !taskType.SettlingActionCodes.Any(trigger.Answers))
            {
                continue;
            }

            if (taskType.NotPayableActionCode is { } notPayable && !trigger.Answers(notPayable))
            {
                context.Add(
                    rule,
                    NextFeeLeavesOutNotPayable,
                    "/match/trigger",
                    "the rule plans the next fee of Task type '" + taskType.Code + "' but does not answer its notPayableAction '" + notPayable + "', so after a fee that is not payable nothing plans the next one",
                    notPayable);
            }

            if (cycle.Base.Kind == ParametersCycleBaseKind.ActionBaseDate)
            {
                context.Add(
                    rule,
                    NextFeeBaseIsActionDate,
                    "/cycle/base/kind",
                    "the rule plans the next fee of Task type '" + taskType.Code + "' from the date of the Action that starts it, so the periods would move with the day a fee was settled; the cycle counts from an asset date",
                    taskType.Code);
            }
        }
    }
}
