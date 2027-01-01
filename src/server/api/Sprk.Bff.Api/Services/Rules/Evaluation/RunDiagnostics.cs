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

    /// <summary>A run-level kind (task 405an): a person deleted the run's Action, so nothing more was evaluated or executed. Information only.</summary>
    public const string ActionDeletedKind = "ActionDeletedByPerson";

    /// <summary>
    /// A run-level kind (task 405an; uac-r2 2026-12-27): a person deleted the run's Action after the run had begun to apply its plan, so what it made since may stay. A review item with
    /// <c>EvaluateActionJobHandler.ActionDeletedByPersonCode</c> and the right's id: a person looks at the right's open Tasks and closes what nothing asks for any more.
    /// </summary>
    public const string ActionDeletedWhileRunningKind = "ActionDeletedWhileRunning";

    /// <summary>
    /// A run-level kind (task 405n): the renewal parts of the plan were not applied, because its inputs have changed since it was made. A review item, so
    /// the run is never a plain Completed; the intents carry the code (<c>rules.exec.renewal_superseded</c>) and the daily check decides about the period.
    /// </summary>
    public const string RenewalSupersededKind = "RenewalSuperseded";

    /// <summary>
    /// A run-level kind (task 405n; uac-r2 2026-12-22): a renewal period needs a person: its row is not IP's own, holds an outcome this build does not know or is
    /// cancelled (<c>rules.exec.period_outcome_unknown</c>), an earlier period is cancelled and nothing at or after it is settled
    /// (<c>rules.exec.neighbour_outcome_unknown</c>, one per period with the ids of the cancelled rows),
    /// a Task of it cannot be proven to be its Task or has another Task type than the plan gives, or what the plan was made from cannot be compared. Nothing was created for it, and a retry would find the
    /// same. The intents carry the code (<c>rules.exec.period_row_untrusted</c>, <c>rules.exec.period_outcome_unknown</c>,
    /// <c>rules.exec.period_task_unproven</c>, <c>rules.exec.period_task_other_type</c>, <c>rules.exec.renewal_inputs_not_comparable</c>). For a fact the fingerprint does not count
    /// (<c>rules.exec.renewal_fact_not_counted</c>) and for another period's outcome this build does not know (<c>rules.exec.neighbour_outcome_unknown</c>)
    /// there is one per period, with the code and the rule and fact, or the ids of the rows. Since task 405ap also one per period that is not raised because an earlier planner made the plan
    /// (<c>rules.exec.renewal_planner_too_old</c>), with its rule, and one per open row, or closed held item, of a period that stands abandoned
    /// and gets no do-not-pay record because of it (<c>rules.exec.period_open_side_kept</c>, <c>rules.exec.held_item_keeps_key</c>, or one of the Task codes above), with its id, and one per
    /// rule and period, without a row, for a record that the gate of the rule's Tasks holds (<c>rules.exec.closed_record_held</c>). Since task 405ag also one, for any intent, with the code and the id of a
    /// row whose key is held for another right (<c>rules.exec.claim_of_another_right</c>), or of the run's own Action when it is not about the run's right just before a
    /// write (<c>rules.evaluate.right_mismatch</c>, <c>rules.evaluate.right_absent</c>, or the code of an Action that is not verified).
    /// </summary>
    public const string RenewalPeriodReviewKind = "RenewalPeriodReview";

    /// <summary>
    /// A run-level kind (task 405n; uac-r2 2026-12-23): the renewal switch is off, so the period's Tasks were created as planned although the inputs of the plan
    /// were not found equal. One per period and code: what the comparison answered. A review item: a person compares the Tasks with the right.
    /// </summary>
    public const string RenewalInputsReviewKind = "RenewalInputsReview";

    /// <summary>
    /// A run-level kind (task 405n; uac-r2 2026-12-23): the run had begun, and it was finished on the renewal plan an earlier planner made (#4382: no new plan
    /// over a begun run). Information: it says who planned, never that something changed (<see cref="RenewalSupersededKind"/>). Whether this version would plan
    /// the period differently, the daily check finds.
    /// </summary>
    public const string PlannedByEarlierVersionKind = "PlannedByEarlierVersion";

    /// <summary>The same as <see cref="PlannedByEarlierVersionKind"/>, for a plan of a later planner: this version was put back while the run was open.</summary>
    public const string PlannedByLaterVersionKind = "PlannedByLaterVersion";

    /// <summary>
    /// A run-level kind (task 405h; uac-r2 2026-12-23): a completion Action, or since task 405af an Action of a passed Task date, names no source Action and is
    /// not verified, so nothing was evaluated or planned from it. A review item with the Action's id and why (<c>SourceDeletedAction.Reasons</c>): a person checks
    /// the right, and its next period when the Action is a renewal period's. For any other of these Actions whose link is empty the words are
    /// <c>SourceDeletedAction.SourceLinkEmptyDetail</c>. The right it stands under is from a stamp that is not proven (<see cref="RunDiagnostic.RightUnproven"/>).
    /// </summary>
    public const string CompletionActionUnprovenKind = "CompletionActionUnproven";

    /// <summary>
    /// A run-level kind (task 405h; uac-r2, 2026-12-24): an open engine Task is overdue by its own stored due date and zone and is not verified, so the miss
    /// sweep did not mark it. One review item per Task, with the Task's id and <c>MissDecision.TaskUnprovenCode</c>, or
    /// <c>MissDecision.TaskUnprovenNobodyToldCode</c> while none of the people assigned to it can be told (task 405ac); the words of each stand beside the code.
    /// The run row names no right, because the Task's own is not proven (<see cref="RunDiagnostic.RightUnproven"/>): a person opens the Task.
    /// </summary>
    public const string OverdueTaskUnprovenKind = "OverdueTaskUnproven";

    /// <summary>
    /// A run-level kind (task 500b): the Action of a confirmed docket candidate is not what was confirmed, so nothing was evaluated or planned from it. A review
    /// item with the Action's id and why (<c>EvaluateActionJobHandler.CandidateMovedReason</c> or <c>CandidateNotAsConfirmedReason</c>); the words of each are
    /// <c>EvaluateActionJobHandler.CandidateMismatchText</c>.
    /// </summary>
    public const string CandidateActionChangedKind = "CandidateActionChanged";

    /// <summary>
    /// A run-level kind (task 408b-2): what is stored about the Tasks a person left out is not as this application wrote it, so every Task of the plan was created. A review item with
    /// <c>rules.exec.task_choice_not_trusted</c> and the Action's id, and nothing of what is stored: a person opens the Action and deletes the Tasks that are not needed. For a docket candidate's
    /// Action it is on the administrators' list too (<see cref="RunCandidate.ChoiceNotUsed"/>).
    /// </summary>
    public const string TaskChoiceNotTrustedKind = "TaskChoiceNotTrusted";

    /// <summary>The severity of each plan diagnostic kind.</summary>
    internal static readonly IReadOnlyDictionary<PlanDiagnosticKind, RunDiagnosticSeverity> SeverityByKind =
        new Dictionary<PlanDiagnosticKind, RunDiagnosticSeverity>
        {
            [PlanDiagnosticKind.MissingFact] = RunDiagnosticSeverity.Review,
            [PlanDiagnosticKind.HitPolicyConflict] = RunDiagnosticSeverity.Review,
            [PlanDiagnosticKind.OutsideCalendarCoverage] = RunDiagnosticSeverity.Review,
            [PlanDiagnosticKind.ContentDefect] = RunDiagnosticSeverity.Review,

            // A reinstated right that a renewal rule cannot plan for (task 405d): a person must look.
            [PlanDiagnosticKind.ReinstatementNotTrusted] = RunDiagnosticSeverity.Review,
            [PlanDiagnosticKind.ReinstatementDesignItems] = RunDiagnosticSeverity.Review,

            // A renewal that may be owed (task 405al): an earlier application may not be recorded, or a period has no record and is not planned.
            [PlanDiagnosticKind.FirstApplicationTypeNotCounted] = RunDiagnosticSeverity.Review,
            [PlanDiagnosticKind.RenewalPeriodPassedOver] = RunDiagnosticSeverity.Review,

            // Informational: a cycle did not start because the right was at a stage outside its start stages. Never a review item, never blocking.
            [PlanDiagnosticKind.NotStarted] = RunDiagnosticSeverity.Info,

            // Informational (task 405c): the right's renewal scope is off, so nothing is planned for it. A setting somebody chose, not a problem.
            [PlanDiagnosticKind.ScopeOff] = RunDiagnosticSeverity.Info,

            // Informational (task 405k): why a renewal rule planned nothing. Each is a decision, not a problem.
            [PlanDiagnosticKind.Abandoned] = RunDiagnosticSeverity.Info,
            [PlanDiagnosticKind.SeriesComplete] = RunDiagnosticSeverity.Info,
            [PlanDiagnosticKind.OutsideRuleRange] = RunDiagnosticSeverity.Info,
            [PlanDiagnosticKind.RuleNotMatched] = RunDiagnosticSeverity.Info,

            // Informational: a person chose not to create this Task.
            [PlanDiagnosticKind.LeftOutByPerson] = RunDiagnosticSeverity.Info,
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

    /// <summary>The run-level diagnostic of a run whose Action a person deleted (<see cref="ActionDeletedKind"/>).</summary>
    public static RunDiagnostic ActionDeleted() => new(ActionDeletedKind, RunDiagnosticSeverity.Info);

    /// <summary>The review item of a run that had begun to apply its plan when a person deleted its Action (<see cref="ActionDeletedWhileRunningKind"/>).</summary>
    public static RunDiagnostic ActionDeletedWhileRunning(Guid rightId) =>
        new(ActionDeletedWhileRunningKind, RunDiagnosticSeverity.Review, Code: EvaluateActionJobHandler.ActionDeletedByPersonCode, RowIds: [rightId]);

    /// <summary>The review item of a completion Action that stays refused (<see cref="CompletionActionUnprovenKind"/>).</summary>
    public static RunDiagnostic CompletionActionUnproven(Guid actionEventId, string reason) =>
        new(CompletionActionUnprovenKind, RunDiagnosticSeverity.Review, Code: reason, RowIds: [actionEventId], RightUnproven: true);

    /// <summary>The review item of a candidate's Action that is not what was confirmed (<see cref="CandidateActionChangedKind"/>).</summary>
    public static RunDiagnostic CandidateActionChanged(Guid actionEventId, string reason) =>
        new(CandidateActionChangedKind, RunDiagnosticSeverity.Review, Code: reason, RowIds: [actionEventId]);

    /// <summary>The review item of an Action whose stored choice is not trusted (<see cref="TaskChoiceNotTrustedKind"/>).</summary>
    public static RunDiagnostic TaskChoiceNotTrusted(Guid actionEventId) =>
        new(TaskChoiceNotTrustedKind, RunDiagnosticSeverity.Review, Code: Execution.Core.ExecutorCodes.TaskChoiceNotTrusted, RowIds: [actionEventId]);

    /// <summary>The review item of an overdue engine Task that is not verified (<see cref="OverdueTaskUnprovenKind"/>).</summary>
    /// <param name="taskId">The Task.</param>
    /// <param name="nobodyTold">Task 405ac: true when it is settled that none of the people assigned to the Task can be told.</param>
    public static RunDiagnostic OverdueTaskUnproven(Guid taskId, bool nobodyTold) =>
        new(OverdueTaskUnprovenKind, RunDiagnosticSeverity.Review,
            Code: nobodyTold ? Sweeps.Miss.MissDecision.TaskUnprovenNobodyToldCode : Sweeps.Miss.MissDecision.TaskUnprovenCode, RowIds: [taskId], RightUnproven: true);

    /// <summary>
    /// <paramref name="diagnostics"/> with what the execution adds (task 405n): the periods it shows (<paramref name="reviews"/>), one <see cref="RenewalSupersededKind"/> when a renewal part was not applied
    /// because its inputs changed, one <see cref="RenewalPeriodReviewKind"/> without a row when a person must look at a period (not for a Task the execution shows by its id), and one
    /// <see cref="PlannedByEarlierVersionKind"/> or <see cref="PlannedByLaterVersionKind"/> when another planner made the renewal plan. Asked again for every
    /// delivery, so an earlier delivery's never stays.
    /// </summary>
    /// <param name="diagnostics">The run's own.</param>
    /// <param name="intents">What this delivery did with each intent.</param>
    /// <param name="renewalInputs">What the executed plan's renewal parts were made from; null when it has none.</param>
    /// <param name="reviews">The renewal periods, and since task 408b-2 the choice, that this delivery shows (<see cref="PlanExecutionResult.Reviews"/>).</param>
    /// <param name="truncated">True when the cap left something out: the run then says so (<see cref="RulesRunState.DiagnosticsTruncated"/>).</param>
    public static IReadOnlyList<RunDiagnostic> WithExecution(
        IReadOnlyList<RunDiagnostic>? diagnostics, IReadOnlyList<IntentOutcome>? intents, RenewalInputs? renewalInputs, IReadOnlyList<RunDiagnostic>? reviews,
        out bool truncated)
    {
        var plan = (diagnostics ?? [])
            .Where(d => d.Kind is not (RenewalSupersededKind or RenewalPeriodReviewKind or RenewalInputsReviewKind or PlannedByEarlierVersionKind or PlannedByLaterVersionKind
                or TaskChoiceNotTrustedKind)).ToList();
        var added = new List<RunDiagnostic>(reviews ?? []);
        if (intents?.Any(i => i.Code == Execution.Core.ExecutorCodes.RenewalSuperseded) == true)
            added.Add(new RunDiagnostic(RenewalSupersededKind, RunDiagnosticSeverity.Review));
        // Task 405ap: a Task that is shown with its id is listed once.
        bool ShownById(IntentOutcome intent) => intent.LookalikeEventId is { } row
            && reviews?.Any(r => r.Kind == RenewalPeriodReviewKind && r.Code == intent.Code && r.RowIds?.Contains(row) == true) == true;
        if (intents?.Any(i => i.Code is Execution.Core.ExecutorCodes.PeriodRowUntrusted or Execution.Core.ExecutorCodes.PeriodOutcomeUnknown
                or Execution.Core.ExecutorCodes.RenewalInputsNotComparable
                || (i.Code is Execution.Core.ExecutorCodes.PeriodTaskUnproven or Execution.Core.ExecutorCodes.PeriodTaskOtherType && !ShownById(i))) == true)
            added.Add(new RunDiagnostic(RenewalPeriodReviewKind, RunDiagnosticSeverity.Review));
        if (RenewalInputsReader.PlannerOf(renewalInputs) is not RenewalPlannerAnswer.Same and var planner)
            added.Add(new RunDiagnostic(
                planner == RenewalPlannerAnswer.Earlier ? PlannedByEarlierVersionKind : PlannedByLaterVersionKind, RunDiagnosticSeverity.Info));
        return Capped([.. added, .. plan], out truncated);
    }

    /// <summary>
    /// The status a finished run gets: <see cref="RulesRunStatus.CompletedWithDiagnostics"/> when any diagnostic asks for review,
    /// otherwise <see cref="RulesRunStatus.Completed"/>. Information-only diagnostics are kept and never change the status.
    /// </summary>
    public static RulesRunStatus StatusOf(IReadOnlyList<RunDiagnostic> diagnostics) =>
        diagnostics.Any(d => d.Severity == RunDiagnosticSeverity.Review) ? RulesRunStatus.CompletedWithDiagnostics : RulesRunStatus.Completed;
}
