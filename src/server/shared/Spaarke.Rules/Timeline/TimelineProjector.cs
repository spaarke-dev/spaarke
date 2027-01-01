using NodaTime;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Timeline;

/// <summary>
/// The projected timeline and the possible next steps of a right (design 8.8, spec FR-20, FR-37). Pure, like the evaluator: facts, the
/// release and an as-of date go in; a <see cref="TimelineProjection"/> comes out, the same bytes for the same inputs
/// (<see cref="TimelineJson.Canonical"/>). It is computed on read and stored nowhere (design 8.8: "needs no table").
/// </summary>
/// <remarks>
/// <para><b>What is projected.</b> Category 2 of design 8.8: the Tasks the rules would create if the expected Actions happened on their
/// expected dates (<see cref="ProjectionSettings.Expectations"/>), and the further periods of cycles, from an Action that starts one
/// (an expected one, or a recorded one in <see cref="ProjectionContext.RecordedActions"/>). Each period counts from the cycle's base
/// date; the one the right already has open is real and is not projected. Category 3, the branches, are the
/// <see cref="TimelineProjection.NextSteps"/>: no dates, and what would trigger each.</para>
/// <para><b>Never written.</b> Every item is typed <see cref="TimelineItemStatus.Projected"/>. Nothing in this namespace is, holds or
/// converts to a plan intent, so there is no path from a projected item to a Task, a field write or an executor.</para>
/// <para><b>Bounded.</b> The horizon (<see cref="ProjectionSettings.Horizon"/>, from the as-of date) and the step limit
/// (<see cref="ProjectionSettings.MaxSteps"/>) bound the output; a cycle of 20 terms with a limit of 5 shows 5.</para>
/// <para><b>Nothing is guessed.</b> A missing fact, a stale expectation, a date outside the calendar's coverage and content that cannot
/// be evaluated are <see cref="ProjectionDiagnostic"/>s with no item.</para>
/// </remarks>
public static class TimelineProjector
{
    /// <summary>What the timeline says for each kind of plan diagnostic; null for one it does not show. Every kind is named here.</summary>
    public static IReadOnlyDictionary<PlanDiagnosticKind, ProjectionDiagnosticKind?> DiagnosticKinds { get; } = new Dictionary<PlanDiagnosticKind, ProjectionDiagnosticKind?>
    {
        [PlanDiagnosticKind.MissingFact] = ProjectionDiagnosticKind.MissingFact,
        [PlanDiagnosticKind.HitPolicyConflict] = ProjectionDiagnosticKind.HitPolicyConflict,
        [PlanDiagnosticKind.OutsideCalendarCoverage] = ProjectionDiagnosticKind.OutsideCalendarCoverage,
        [PlanDiagnosticKind.ContentDefect] = ProjectionDiagnosticKind.ContentDefect,
        [PlanDiagnosticKind.FirstApplicationTypeNotCounted] = ProjectionDiagnosticKind.FirstApplicationTypeNotCounted,
        [PlanDiagnosticKind.RenewalPeriodPassedOver] = ProjectionDiagnosticKind.RenewalPeriodPassedOver,

        // The two of a reinstated right (task 405d) have no kind of their own on the timeline: the general one, with their text.
        [PlanDiagnosticKind.ReinstatementNotTrusted] = ProjectionDiagnosticKind.ContentDefect,
        [PlanDiagnosticKind.ReinstatementDesignItems] = ProjectionDiagnosticKind.ContentDefect,

        // Information only (R4c-7, tasks 405c and 405k): the projection plans nothing for that start, as the evaluator decided; never a defect.
        [PlanDiagnosticKind.NotStarted] = null,
        [PlanDiagnosticKind.ScopeOff] = null,
        [PlanDiagnosticKind.Abandoned] = null,
        [PlanDiagnosticKind.SeriesComplete] = null,
        [PlanDiagnosticKind.OutsideRuleRange] = null,
        [PlanDiagnosticKind.RuleNotMatched] = null,

        // Information about the Tasks a person left out: the simulated steps are given none, and the timeline shows none of these. The Tasks themselves: TimelineProjection.LeftOut.
        [PlanDiagnosticKind.LeftOutByPerson] = null,
    };

    /// <summary>Projects the right's timeline and lists its possible next steps (see the remarks).</summary>
    /// <exception cref="ArgumentNullException">An argument or a required part of it is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The step limit is outside 1 to <see cref="ProjectionSettings.HardMaxSteps"/>, or the horizon runs past the last date that can be represented.</exception>
    /// <exception cref="ArgumentException">An expectation has a blank code, anchor or code fact, or two expectations name one Action type.</exception>
    /// <exception cref="Plans.PlanModelException">A simulated step produced a plan that breaks its own invariants: an engine defect, as for <c>Evaluator.Evaluate</c>.</exception>
    public static TimelineProjection Project(ProjectionContext context, ProjectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context.Facts);
        ArgumentNullException.ThrowIfNull(context.Rules);
        ArgumentNullException.ThrowIfNull(context.Settings);
        ArgumentNullException.ThrowIfNull(context.Parameters);
        ArgumentNullException.ThrowIfNull(context.OpenBlocks);
        ArgumentNullException.ThrowIfNull(context.RecordedActions);
        settings.Validate();

        LocalDate horizonEnd;
        try
        {
            horizonEnd = DateOperators.Plus(context.AsOf, settings.Horizon);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            // NodaTime reports a date past its calendar bounds as an overflow (months and years) or an out-of-range argument (days).
            throw new ArgumentOutOfRangeException(nameof(settings), settings.Horizon.ToString(), "The horizon runs past the last date that can be represented.");
        }

        return new ProjectionRun(context, settings, horizonEnd).Run();
    }
}
