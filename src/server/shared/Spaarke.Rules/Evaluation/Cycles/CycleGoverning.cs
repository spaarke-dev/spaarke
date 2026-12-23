using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Evaluation.Cycles;

/// <summary>
/// The <c>cycleDate</c> governing date (design 7.1, task 107 hand-off): the computed (unrolled) due date of the period each version of a
/// CycleSchedule rule would plan. The matcher chooses the version in force on its own cycle date.
/// </summary>
internal static class CycleGoverning
{
    /// <summary>
    /// The cycle date of each version that plans a period, or null when the matcher should fall back to the Action's base date: a
    /// version's cycle cannot be computed (missing fact, content defect), or no version plans a period. Computed silently: the facts
    /// read here are not traced, and nothing is reported; the evaluator reports what it finds once scope and tests have matched.
    /// </summary>
    internal static IReadOnlyDictionary<CompiledRule, LocalDate>? Dates(EvaluationContext ctx, IReadOnlyList<CompiledRule> versions)
    {
        var dates = new Dictionary<CompiledRule, LocalDate>(ReferenceEqualityComparer.Instance);
        foreach (var version in versions)
        {
            if (version.Document.Cycle is not { } cycle)
            {
                return null;
            }

            // The service-start flag does not move the date: a version that sets it is dated like any other, and the planner refuses it when it
            // is the version in force (RV069).
            var plan = CyclePlanner.Plan(ctx, cycle with { PaidOtherChannelBeforeServiceStart = false }, new FactReader(ctx));
            if (plan.Kind is CyclePlanKind.Missing or CyclePlanKind.Defect || (plan.Kind == CyclePlanKind.OutsideCoverage && plan.CycleDateValue is null))
            {
                return null;
            }

            if (plan.CycleDateValue is { } date)
            {
                dates.Add(version, date);
            }
        }

        return dates.Count == 0 ? null : dates;
    }
}
