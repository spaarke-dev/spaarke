using Spaarke.Rules.Plans;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// What a run keeps of a plan's diagnostics, and what they make of its status (spaarke-rules-engine-r1 task 401; review R4c-7). Every
/// <see cref="PlanDiagnosticKind"/> is classified here, by name, in one table: there is no <c>default</c> branch that could turn an
/// informational kind into a defect, and a kind added to the plan model that is not in the table is kept and shown as a review item
/// (never dropped) until someone classifies it (<c>RunDiagnosticsTests.EveryPlanDiagnosticKind_IsClassified</c> fails first).
/// </summary>
internal static class RunDiagnostics
{
    /// <summary>A run-level kind: the right's facts could not be read (not found, or not readable by the background identity).</summary>
    public const string FactsUnavailableKind = "FactsUnavailable";

    /// <summary>
    /// A run-level kind: the facts came from the development-only synthetic IP portfolio (<c>Rules:Facts:SyntheticPortfolio</c>), not from real
    /// rights. A review item, so such a run is never a plain Completed and nobody takes its output for real data.
    /// </summary>
    public const string SyntheticFactsKind = Sprk.Bff.Api.Services.Rules.Facts.SyntheticPortfolio.DiagnosticCode;

    /// <summary>
    /// A run-level kind (task 405a, owner decision Q-IP-4043): the run's right is Closed, so the run was Skipped and nothing was evaluated.
    /// Information only: closed means no further work, so it is never a review item.
    /// </summary>
    public const string SubjectInactiveKind = "SubjectInactive";

    /// <summary>The severity of each plan diagnostic kind.</summary>
    internal static readonly IReadOnlyDictionary<PlanDiagnosticKind, RunDiagnosticSeverity> SeverityByKind =
        new Dictionary<PlanDiagnosticKind, RunDiagnosticSeverity>
        {
            [PlanDiagnosticKind.MissingFact] = RunDiagnosticSeverity.Review,
            [PlanDiagnosticKind.HitPolicyConflict] = RunDiagnosticSeverity.Review,
            [PlanDiagnosticKind.OutsideCalendarCoverage] = RunDiagnosticSeverity.Review,
            [PlanDiagnosticKind.ContentDefect] = RunDiagnosticSeverity.Review,

            // Informational: a cycle did not start because the right was at a stage outside its start stages. Never a review item, never blocking.
            [PlanDiagnosticKind.NotStarted] = RunDiagnosticSeverity.Info,

            // Informational (task 405c): the right's renewal scope is off, so nothing is planned for it. A setting somebody chose, not a problem.
            [PlanDiagnosticKind.ScopeOff] = RunDiagnosticSeverity.Info,

            // Informational (task 405k): why a renewal rule planned nothing. Each is a decision, not a problem.
            [PlanDiagnosticKind.Abandoned] = RunDiagnosticSeverity.Info,
            [PlanDiagnosticKind.SeriesComplete] = RunDiagnosticSeverity.Info,
            [PlanDiagnosticKind.OutsideRuleRange] = RunDiagnosticSeverity.Info,
            [PlanDiagnosticKind.RuleNotMatched] = RunDiagnosticSeverity.Info,
        };

    /// <summary>The severity of <paramref name="kind"/>: its table entry, or Review for a kind nobody classified yet (visible, never silent).</summary>
    public static RunDiagnosticSeverity SeverityOf(PlanDiagnosticKind kind) =>
        SeverityByKind.TryGetValue(kind, out var severity) ? severity : RunDiagnosticSeverity.Review;

    /// <summary>The run's compact form of the plan's diagnostics, in the plan's order, whatever their severity.</summary>
    public static IReadOnlyList<RunDiagnostic> From(OutcomePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Diagnostics.Select(d => new RunDiagnostic(
            d.Kind.ToString(),
            SeverityOf(d.Kind),
            d.RuleKey,
            d.MemberKey,
            d.MissingFacts is { Count: > 0 } ? d.MissingFacts.ToList() : null,
            d.ActionTypeCode,
            d.StageCode,
            d.StartStageCodes?.ToList())).ToList();
    }

    /// <summary>
    /// The diagnostics a run keeps when there are more than <see cref="RulesRunState.MaxDiagnostics"/>: review items first, then the
    /// informational ones, each group in the plan's order, so the cap never drops something a person must look at to keep a not-started
    /// note. <paramref name="truncated"/> is true when anything was left out.
    /// </summary>
    public static IReadOnlyList<RunDiagnostic> Capped(IReadOnlyList<RunDiagnostic> diagnostics, out bool truncated)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var ordered = ReviewFirst(diagnostics);
        truncated = ordered.Count > RulesRunState.MaxDiagnostics;
        return truncated ? ordered.Take(RulesRunState.MaxDiagnostics).ToList() : ordered;
    }

    /// <summary>The diagnostics with every review item before every informational one; a stable order within each group.</summary>
    public static IReadOnlyList<RunDiagnostic> ReviewFirst(IReadOnlyList<RunDiagnostic> diagnostics) =>
        diagnostics.Where(d => d.Severity == RunDiagnosticSeverity.Review)
            .Concat(diagnostics.Where(d => d.Severity != RunDiagnosticSeverity.Review))
            .ToList();

    /// <summary>The run-level diagnostic of facts that could not be read.</summary>
    public static RunDiagnostic FactsUnavailable() => new(FactsUnavailableKind, RunDiagnosticSeverity.Review);

    /// <summary>The run-level diagnostic of a run that read the synthetic portfolio (<see cref="SyntheticFactsKind"/>).</summary>
    public static RunDiagnostic SyntheticFacts() => new(SyntheticFactsKind, RunDiagnosticSeverity.Review);

    /// <summary>The run-level diagnostic of a run Skipped because its right is Closed (<see cref="SubjectInactiveKind"/>).</summary>
    public static RunDiagnostic SubjectInactive() => new(SubjectInactiveKind, RunDiagnosticSeverity.Info);

    /// <summary>
    /// The status a finished run gets: <see cref="RulesRunStatus.CompletedWithDiagnostics"/> when any diagnostic asks for review,
    /// otherwise <see cref="RulesRunStatus.Completed"/>. Information-only diagnostics are kept and never change the status.
    /// </summary>
    public static RulesRunStatus StatusOf(IReadOnlyList<RunDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == RunDiagnosticSeverity.Review) ? RulesRunStatus.CompletedWithDiagnostics : RulesRunStatus.Completed;
}
