using NodaTime;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Evaluation.Cycles;

/// <summary>
/// The <c>cycleDate</c> governing date (design 7.1, task 107 hand-off): the computed (unrolled) due date of the period each version of a
/// CycleSchedule rule would plan. The matcher chooses the version in force on its own cycle date.
/// </summary>
internal sealed class CycleGoverning(IReadOnlyDictionary<CompiledRule, LocalDate> dates, IReadOnlyList<(CompiledRule Version, CyclePlan Plan)> undated)
{
    /// <summary>The cycle date of each version that plans a period; a version that decided to plan none has no entry.</summary>
    internal IReadOnlyDictionary<CompiledRule, LocalDate> Dates { get; } = dates;

    /// <summary>The versions whose cycle cannot be computed (missing fact, content defect), each with what the planner found.</summary>
    internal IReadOnlyList<(CompiledRule Version, CyclePlan Plan)> Undated { get; } = undated;

    /// <summary>
    /// True when the dates choose the version. Otherwise (a version is undated, or no version plans a period) the matcher falls back to the
    /// Action's base date, and never to a version that is not in force on the date of the cycle it plans.
    /// </summary>
    internal bool Decides => Undated.Count == 0 && Dates.Count > 0;

    /// <summary>
    /// Dates every version. Computed silently: the facts read here are not traced, and nothing is reported; the matcher and the evaluator
    /// report what they find once scope and tests have matched.
    /// </summary>
    internal static CycleGoverning Of(EvaluationContext ctx, IReadOnlyList<CompiledRule> versions)
    {
        var dates = new Dictionary<CompiledRule, LocalDate>(ReferenceEqualityComparer.Instance);
        var undated = new List<(CompiledRule, CyclePlan)>();
        foreach (var version in versions)
        {
            if (version.Document.Cycle is not { } cycle)
            {
                undated.Add((version, new CyclePlan { Kind = CyclePlanKind.Defect, Defect = "A CycleSchedule rule carries its cycle." }));
                continue;
            }

            // The service-start flag does not move the date: a version that sets it is dated like any other, and the planner refuses it when it
            // is the version in force (RV069).
            var plan = CyclePlanner.Plan(ctx, cycle with { PaidOtherChannelBeforeServiceStart = false }, new FactReader(ctx));
            if (plan.Kind is CyclePlanKind.Missing or CyclePlanKind.Defect || (plan.Kind == CyclePlanKind.OutsideCoverage && plan.CycleDateValue is null))
            {
                undated.Add((version, plan));
            }
            else if (plan.CycleDateValue is { } date)
            {
                dates.Add(version, date);
            }
        }

        return new CycleGoverning(dates, undated);
    }
}
