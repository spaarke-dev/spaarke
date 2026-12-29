using NodaTime;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Evaluation.RuleTypes;

/// <summary>
/// CycleSchedule rules (design 8.8, FR-04): renewals, annuities and maintenance windows over the 14 Helios parameters. Only the next
/// period is materialised: one <see cref="RaiseRenewalIntent"/> for the IP module's W3 write (contract 1.2.0/1.3.0, task 405) and its
/// Tasks. Later periods stay projected (<see cref="CycleSeries"/>).
/// </summary>
/// <remarks>
/// <para><b>Intents</b>, in this order, member keys <c>period:{N}</c> and <c>period:{N}/{task}</c> (N = the period's first term):</para>
/// <list type="number">
/// <item><c>RaiseRenewal</c>: period number, period kind, basis date and kind, rolled due date, grace end and instruction deadline,
/// the right's next renewal date (this period's rolled due date) and the client's standing instruction for the period
/// (<see cref="RaiseRenewalIntent.StandingDecision"/>, task 405f).</item>
/// <item>The instruction Task (when the rule declares one and no standing instruction decides the period).</item>
/// <item>The due-date Task, its final due date the rolled grace end.</item>
/// <item>The grace Task, when grace is a second tier (parameter 6). The schema names no grace Task type, so it is the due Task type.</item>
/// </list>
/// <para>A period the client's standing instruction says not to renew (task 405c, owner 2026-12-19; uac-r2 2026-12-22) has the renewal and two
/// marked alternatives (<see cref="CreateTaskIntent.Alternative"/>), of which an execution creates one. The first is ONE Task,
/// <c>period:{N}/do-not-pay</c>: the record of the instruction, of the due Task type at the period's due date, created already closed as
/// Abandoned (<see cref="CreateTaskIntent.ClosedOutcome"/>), with no reminders and no assignee roles: nobody acts on it. The second is the
/// period's ordinary due and grace Tasks. The instruction alone does not settle the period: IP may refuse to record the abandonment, or not have
/// been asked, and then somebody must have the open Tasks.</para>
/// <para>A period due before the renewal service start date (parameter 14b), unless the client said not to renew it, is raised as paid by another
/// channel, with no Task. A rule that sets
/// that parameter is refused until the conditions in the 405i brief are met (RV069): it plans no intent and says so as a content defect.
/// The plan is whole or nothing: a missing fact, a content defect or a roll outside coverage plans no intent and says why. A start
/// Action that arrives while the right is outside the start stages plans no intent and says so with an informational
/// <see cref="PlanDiagnosticKind.NotStarted"/> (review R4c-7). A right whose renewal scope is off plans no intent and says so with an
/// informational <see cref="PlanDiagnosticKind.ScopeOff"/> (task 405c). An abandoned period, a complete series and a cycle date outside the
/// rule's range each plan no intent and say so with their own informational kind (task 405k): an empty plan always has its reason.
/// A reinstated right whose reinstatement is not trusted, or that has renewal rows of a design item, plans no intent and says so for review (task 405d); the
/// periods a reinstated right's plan passes over are beside the plan (<see cref="OutcomePlan.PassedOver"/>). A rule that decides its first period by a date also says
/// for review each period of the right that has no record and is not planned (<see cref="PlanDiagnosticKind.RenewalPeriodPassedOver"/>, task 405al).</para>
/// </remarks>
internal static class CycleScheduleEvaluator
{
    /// <summary>The intents a triggered CycleSchedule rule version plans, or the reason it plans none.</summary>
    internal static void Trigger(RuleRun run, PlanBuilder plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);

        var rule = run.Document;
        if (rule.Cycle is not { } cycle)
        {
            plan.Add(Diagnostics.Defect("A CycleSchedule rule carries its cycle.", rule.RuleKey, null));
            return;
        }

        var facts = run.Facts.Fork();
        var result = CyclePlanner.Plan(run.Context, cycle, facts);
        var passedOver = PassedOver(rule, result);
        plan.AddAll(passedOver);
        plan.AddSeries(Series(rule, result));
        foreach (var diagnostic in PassedOverDiagnostics(rule, passedOver, run.Context.AsOf))
        {
            plan.Add(diagnostic);
        }

        if (ByState(rule, run.Context.Action.TypeCode, result) is { } byState)
        {
            plan.Add(byState);
            return;
        }

        switch (result.Kind)
        {
            case CyclePlanKind.Missing:
                plan.Add(Diagnostics.Missing(result.Missing, rule.RuleKey, null));
                return;

            case CyclePlanKind.Defect:
                plan.Add(Diagnostics.Defect(result.Defect!, rule.RuleKey, null));
                return;

            case CyclePlanKind.OutsideCoverage:
                plan.Add(Diagnostics.OutsideCoverage(
                    result.UnrolledDate!.Value,
                    result.OutsideOn ?? result.UnrolledDate.Value,
                    result.OutsideCalendar ?? "(unnamed)",
                    rule.RuleKey,
                    result.Period is { } p ? PeriodKey(p) : null));
                return;

            case CyclePlanKind.ReinstatementNotTrusted:
                plan.Add(Diagnostics.ReinstatementNotTrusted(rule.RuleKey));
                return;

            case CyclePlanKind.ReinstatementDesignItems:
                plan.Add(Diagnostics.ReinstatementDesignItems(rule.RuleKey));
                return;

            case CyclePlanKind.SeriesComplete:
                plan.Add(Diagnostics.SeriesComplete(rule.RuleKey));
                return;

            case CyclePlanKind.OutsideRuleRange:
                plan.Add(Diagnostics.OutsideRuleRange(rule.RuleKey));
                return;
        }

        var period = result.Period!;
        var key = PeriodKey(period);
        if (cycle.FeeDependsOn.Count > 0)
        {
            // Parameter 13: a label for the Task only; fees are not computed (Helios review 5.4).
            facts.Record("cycle.feeDependsOn", string.Join(",", cycle.FeeDependsOn.Select(ContentEnumNames.ToSchemaName)));
        }

        if (period.LastTerm != period.FirstTerm)
        {
            facts.Record("cycle.terms", Diagnostics.Number(period.FirstTerm) + "-" + Diagnostics.Number(period.LastTerm) + (period.Accumulated ? " accumulated at grant" : " in one block"));
        }

        if (result.WindowOpen is { } windowOpen)
        {
            facts.Record("cycle.windowOpen", Diagnostics.Iso(windowOpen));
        }

        var due = result.Due!;
        var graceEnd = result.GraceEnd;
        plan.Add(new RaiseRenewalIntent
        {
            IntentId = run.IntentIdOf(IntentKind.RaiseRenewal, key),
            MemberKey = key,
            Gate = cycle.Gate,
            Trace = Trace(run, due, facts),
            PeriodNumber = period.FirstTerm,
            ThroughPeriodNumber = period.LastTerm != period.FirstTerm ? period.LastTerm : null,
            PeriodKind = cycle.PeriodKind,
            BasisDate = result.BaseDate,
            BasisDateKind = BasisDateKind(result.BaseFact),
            DueDate = due.Rolled,
            GraceEnd = graceEnd?.Rolled,
            InstructionDeadline = result.Instruction?.Rolled,
            NextRenewalDate = due.Rolled,
            PaidOtherChannel = result.PaidOtherChannel ? true : null,
            StandingDecision = result.StandingDecision,
        });
        plan.UsedCalendar(result.Calendar);
        if (result.Standing is { IsUnknownCode: true, Level: { } level } standing)
        {
            // The period is planned as for ASK, and somebody is told why (uac-r2 on task 405f): never a plan that looks like an ordinary ASK.
            plan.Add(Diagnostics.UnknownInstructionCode(level.Code, standing.Code, rule.RuleKey, key));
        }

        if (result.PaidOtherChannel)
        {
            return; // nothing to do: the period is paid elsewhere (parameter 14b)
        }

        if (result.DoNotRenew)
        {
            // The first alternative: one closed record of the instruction, for a period IP confirms abandoned (owner 2026-12-19).
            plan.Add(Task(run, cycle, PeriodKey(period, CycleMemberKeys.DoNotPayPart), cycle.DueTaskType, cycle.CloseMode, due, graceEnd?.Rolled, facts) with
            {
                ClosedOutcome = ContentCompletionOutcome.Abandoned,
                Reminders = null,
                Assignees = null,
                Alternative = PlanAlternative.DoNotPayRecord,
            });
        }

        if (result.InstructionTask && result.Instruction is { } instruction)
        {
            plan.Add(Task(run, cycle, PeriodKey(period, CycleMemberKeys.InstructionPart), cycle.InstructionTaskType!, cycle.InstructionCloseMode ?? cycle.CloseMode, instruction, null, facts));
        }

        // The ordinary open Tasks: under do not renew, the second alternative (uac-r2 2026-12-22); in every other plan, no alternative.
        PlanAlternative? side = result.DoNotRenew ? PlanAlternative.OpenTasks : null;
        plan.Add(Task(run, cycle, PeriodKey(period, CycleMemberKeys.DuePart), cycle.DueTaskType, cycle.CloseMode, due, graceEnd?.Rolled, facts) with { Alternative = side });
        if (graceEnd is not null && cycle.Grace is { AsTier: true })
        {
            plan.Add(Task(run, cycle, PeriodKey(period, CycleMemberKeys.GracePart), cycle.DueTaskType, cycle.CloseMode, graceEnd, graceEnd.Rolled, facts) with { Alternative = side });
        }
    }

    /// <summary>
    /// What is said, for information only, when the state of the right decides that the cycle plans nothing: the start Action came while the right is outside the start
    /// stages (R4c-7), its scope switches renewal planning off (task 405c), or its latest period was abandoned or not paid (task 405k). Null for every other plan.
    /// </summary>
    internal static PlanDiagnostic? ByState(RuleDocument rule, string actionTypeCode, CyclePlan plan) => plan.Kind switch
    {
        CyclePlanKind.NotStarted => Diagnostics.NotStarted(rule.RuleKey, actionTypeCode, plan.Stage!, rule.Cycle!.StartStageCodes),
        CyclePlanKind.ScopeOff => Diagnostics.ScopeOff(rule.RuleKey, plan.Scope!),
        CyclePlanKind.Abandoned => Diagnostics.Abandoned(rule.RuleKey),
        _ => null,
    };

    /// <summary>The periods the cycle's plan passes over, as the evaluation answers them.</summary>
    internal static IReadOnlyList<RenewalPeriodPassedOver> PassedOver(RuleDocument rule, CyclePlan plan) => Answered(rule, plan.PassedOver);

    /// <summary>The periods of the cycle's series (<see cref="CyclePlan.Series"/>), as the evaluation answers them.</summary>
    internal static IReadOnlyList<RenewalPeriodPassedOver> Series(RuleDocument rule, CyclePlan plan) => Answered(rule, plan.Series);

    private static List<RenewalPeriodPassedOver> Answered(RuleDocument rule, IReadOnlyList<PassedOver> periods) => periods.Select(passed => new RenewalPeriodPassedOver
    {
        RuleKey = rule.RuleKey,
        Period = passed.Period.FirstTerm,
        ThroughPeriod = passed.Period.LastTerm,
        LastPayableDay = passed.LastPayableDay,
        NotRolled = passed.NotRolled,
    }).ToList();

    /// <summary>
    /// What a person is told of them: one diagnostic for each, of a rule that decides its first period by a date (task 405al). Those of every other rule are for
    /// the caller to tell (task 405d).
    /// </summary>
    internal static IReadOnlyList<PlanDiagnostic> PassedOverDiagnostics(RuleDocument rule, IReadOnlyList<RenewalPeriodPassedOver> passedOver, LocalDate asOf) =>
        rule.Cycle?.FirstTermOnOrAfter is null ? [] : passedOver.Select(passed => Diagnostics.RenewalPeriodPassedOver(passed, asOf)).ToList();

    /// <summary>The member key of a period, or of its Task <paramref name="part"/> (<see cref="CycleMemberKeys.Of"/>, by its first term).</summary>
    internal static string PeriodKey(CyclePeriod period, string? part = null) => CycleMemberKeys.Of(period.FirstTerm, part);

    /// <summary>
    /// The W3 <c>basisDateKind</c> of the base fact (contract 3.3: FILING, GRANT, REGISTRATION, IR_DATE, EXPIRY); null when the base
    /// is not one of those asset dates (an Action's base date; owner question Q-109-8).
    /// </summary>
    internal static string? BasisDateKind(string? baseFact) => baseFact switch
    {
        "asset.dates.filing" => "FILING",
        "asset.dates.grant" => "GRANT",
        "asset.dates.registration" => "REGISTRATION",
        "asset.dates.expiry" => "EXPIRY",
        _ => null,
    };

    private static DerivationTrace Trace(RuleRun run, CycleDate date, FactReader facts) =>
        run.Trace(run.GoverningDate, date.Trace.Select(TraceStep.From).ToList(), facts.Read);

    private static CreateTaskIntent Task(RuleRun run, ParametersCycleSchedule cycle, string memberKey, string typeCode, ContentCloseMode closeMode, CycleDate date, LocalDate? finalDue, FactReader facts) => new()
    {
        IntentId = run.IntentIdOf(IntentKind.CreateTask, memberKey),
        MemberKey = memberKey,
        Gate = cycle.Gate,
        Trace = Trace(run, date, facts),
        EventKind = PlanEventKind.Task,
        TypeCode = typeCode,
        TaskClass = cycle.Class,
        CloseMode = closeMode,
        ComputedDate = date.Computed,
        DueDate = date.Rolled,
        RollReason = RuleExplainer.ExplainRollReason(PlanRollReason.From(date.Reason)),
        FinalDueDate = finalDue,
        Reminders = cycle.Reminders,
        Assignees = cycle.Assignees,
    };
}
