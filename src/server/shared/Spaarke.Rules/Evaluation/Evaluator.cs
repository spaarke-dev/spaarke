using Spaarke.Rules.Evaluation.RuleTypes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation;

/// <summary>
/// The rule evaluator (spec FR-03): facts, the Action, the compiled rules, the calendars and parameters, a settings snapshot and an
/// as-of date in; an <see cref="OutcomePlan"/> out. Pure: no I/O, no clock, no culture. The same inputs give a byte-identical plan
/// (<see cref="PlanJson.Canonical"/>), whatever order the rules come in.
/// </summary>
/// <remarks>
/// <para><b>Order of the plan.</b> First the closes the Action makes in the right's open blocks, then the remedy members it activates
/// there, then the outcomes of the rules it triggers: slot order (ordinal), the hit policy's order inside a slot, each rule's members
/// in declared order and then its outcomes in declared order.</para>
/// <para><b>Nothing is guessed.</b> A missing fact, a hit-policy conflict, content that cannot be evaluated and a roll outside the
/// calendar's coverage are <see cref="PlanDiagnostic"/>s with no intent (FR-03).</para>
/// <para><b>One pass.</b> This is a single evaluation of the rules the Action triggers. Hosts evaluate an Action through
/// <see cref="CompletionActions.Reenter"/>, which runs this pass with the Action's milestone date and field derivations visible to its
/// rules and resolves open watch items (task 108). Do not pass a watch's block here: it is reported as a content defect.</para>
/// </remarks>
public static class Evaluator
{
    /// <summary>Evaluates one Action and returns its plan.</summary>
    public static OutcomePlan Evaluate(EvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(context.Action);

        var plan = new PlanBuilder();
        DeadlineFamilyEvaluator.Closes(context, plan);
        DeadlineFamilyEvaluator.Remedies(context, plan);

        foreach (var slot in HitPolicies.Resolve(RuleMatcher.Decide(context)))
        {
            plan.AddAll(slot.Diagnostics);
            foreach (var winner in slot.Winners)
            {
                Dispatch(winner.Run!, plan);
            }
        }

        var result = new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = context.Action.ActionId, ActionTypeCode = context.Action.TypeCode },
            AsOf = context.AsOf,
            Release = context.Settings.Release,
            EngineVersion = context.Settings.EngineVersion,
            CalendarVersions = plan.CalendarVersions,
            Intents = plan.Intents.ToList(),
            Diagnostics = plan.Diagnostics.ToList(),
        };

        // A plan that breaks its own invariants is an engine defect: fail loudly rather than hand it to the executor.
        result.Validate();
        return result;
    }

    private static void Dispatch(RuleRun run, PlanBuilder plan)
    {
        switch (run.Document.RuleType)
        {
            case RuleType.DeadlineFamily:
                DeadlineFamilyEvaluator.Trigger(run, plan);
                break;

            case RuleType.Watch:
                WatchEvaluator.Trigger(run, plan);
                break;

            case RuleType.FieldDerivation:
                FieldDerivationEvaluator.Trigger(run, plan);
                break;

            case RuleType.Notice:
                NoticeEvaluator.Trigger(run, plan);
                break;

            case RuleType.CycleSchedule:
                CycleScheduleEvaluator.Trigger(run, plan);
                break;

            default:
                plan.Add(Diagnostics.Defect("The rule type " + run.Document.RuleType + " is not known to this engine.", run.Document.RuleKey, null));
                break;
        }
    }
}
