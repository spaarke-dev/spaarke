using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Cli.Golden;

/// <summary>
/// The hosts evaluate with <see cref="ActionRuleLookup.For"/>'s rules, not with the whole release (issue #4435). This checks, for a golden
/// evaluation, that both give the same plan bytes, so a content or engine change that breaks the lookup fails the golden run.
/// </summary>
internal static class RuleSelectionCheck
{
    /// <summary>Null when the selected rules give <paramref name="plan"/>, the plan of <paramref name="context"/> with every rule; else why not.</summary>
    internal static string? Problem(OutcomePlan plan, EvaluationContext context, ActionRuleLookup lookup)
    {
        var selected = Evaluator.Evaluate(new EvaluationContext
        {
            Action = context.Action,
            Facts = context.Facts,
            Rules = lookup.For(context.Action.TypeCode, context.OpenBlocks, context.LeftOut),
            Calendars = context.Calendars,
            Parameters = context.Parameters,
            Catalog = context.Catalog,
            Settings = context.Settings,
            AsOf = context.AsOf,
            CalendarKnownAt = context.CalendarKnownAt,
            OpenBlocks = context.OpenBlocks,
            LeftOut = context.LeftOut,
        });

        return PlanJson.Canonical(plan).AsSpan().SequenceEqual(PlanJson.Canonical(selected))
            ? null
            : "the rules the Action's type and open blocks select give another plan than every rule of the release.";
    }
}
