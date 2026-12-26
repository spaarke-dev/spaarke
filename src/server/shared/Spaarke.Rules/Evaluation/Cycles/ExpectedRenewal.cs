using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Timeline;

namespace Spaarke.Rules.Evaluation.Cycles;

/// <summary>What <see cref="ExpectedRenewal"/> answers for one slot. Closed: a caller always tells "nothing is due" from "could not plan".</summary>
public enum ExpectedRenewalStatus
{
    /// <summary>A period is expected; its dates and Tasks are set.</summary>
    Planned,

    /// <summary>Decided: no period is expected. The code says why.</summary>
    NothingDue,

    /// <summary>Not decided: a fact is missing, the content cannot be evaluated or a date cannot be rolled. The code says why.</summary>
    CouldNotPlan,
}

/// <summary>The reason codes of <see cref="ExpectedRenewalResult.Code"/>. Stored and counted by callers: a code never changes its text or its meaning.</summary>
public static class ExpectedRenewalCodes
{
    /// <summary>A period is expected (<see cref="ExpectedRenewalStatus.Planned"/>).</summary>
    public const string Planned = "planned";

    /// <summary>Nothing due: the latest recorded period was abandoned, or was not paid. For a reinstated right that is a period above the limit of its reinstatement.</summary>
    public const string Abandoned = "abandoned";

    /// <summary>Nothing due: every period of the series is recorded or past.</summary>
    public const string SeriesComplete = "series_complete";

    /// <summary>Nothing due: the period's date is outside the dates the rule covers.</summary>
    public const string OutsideRuleRange = "outside_rule_range";

    /// <summary>Nothing due: the slot has a rule for the right's country and type, and its tests do not match the right.</summary>
    public const string RuleNotMatched = "rule_not_matched";

    /// <summary>Nothing due: no renewal rule covers the right's country and type. Counted by callers, never a finding.</summary>
    public const string NoRule = "no_rule";

    /// <summary>Nothing due: the right is not at a start stage, or it has no grant or registration date and is not in force.</summary>
    public const string NotStarted = "not_started";

    /// <summary>Nothing due: the right's renewal scope is off. Said before anything else is asked, whatever else is missing.</summary>
    public const string ScopeOff = "scope_off";

    /// <summary>
    /// Could not plan: the right's renewal scope is a code the engine does not know. The planner plans nothing on it, as for off; it is not off,
    /// because nobody decided that.
    /// </summary>
    public const string ScopeNotKnown = "scope_not_known";

    /// <summary>Could not plan: a fact is missing (<see cref="ExpectedRenewalResult.MissingFacts"/>).</summary>
    public const string MissingFact = "missing_fact";

    /// <summary>Could not plan: more than one rule of the slot matches.</summary>
    public const string HitPolicyConflict = "hit_policy_conflict";

    /// <summary>Could not plan: the rule content cannot be evaluated as written.</summary>
    public const string ContentDefect = "content_defect";

    /// <summary>Could not plan: a date of the period is outside the calendar's coverage.</summary>
    public const string OutsideCalendarCoverage = "outside_calendar_coverage";

    /// <summary>Could not plan: the right's latest reinstatement is not trusted (task 405d).</summary>
    public const string ReinstatementNotTrusted = "reinstatement_not_trusted";

    /// <summary>Could not plan: the right was reinstated and has renewal rows of a design item; the engine plans per right (task 405d).</summary>
    public const string ReinstatementDesignItems = "reinstatement_design_items";

    /// <summary>
    /// Could not plan: a rule of the slot (<see cref="ExpectedRenewalResult.RuleKey"/>) reads a fact (<see cref="ExpectedRenewalResult.MissingFacts"/>) that
    /// the inputs fingerprint does not count, so nobody could tell when the period's inputs change (<see cref="RenewalInputsFingerprint.NotCounted"/>).
    /// </summary>
    public const string FactNotCounted = "fact_not_counted";
}

/// <summary>One Task the plan of an expected period has. A class: no culture-sensitive PrintMembers.</summary>
public sealed class ExpectedRenewalTask
{
    /// <summary>The member key (<c>period:2/due</c>).</summary>
    public required string MemberKey { get; init; }

    /// <summary>The Task type code.</summary>
    public required string TypeCode { get; init; }

    /// <summary>The Task's due date (rolled).</summary>
    public required LocalDate DueDate { get; init; }

    /// <summary>The final due date, or null.</summary>
    public LocalDate? FinalDueDate { get; init; }

    /// <summary>For a period the client instructed not to renew, which of the two sides the Task belongs to; null otherwise.</summary>
    public PlanAlternative? Alternative { get; init; }
}

/// <summary>
/// What is expected for one renewal slot of a right: the period and its dates, or the one reason there is none. A class: no
/// culture-sensitive PrintMembers.
/// </summary>
public sealed class ExpectedRenewalResult
{
    /// <summary>The renewal slot; null only when no rule covers the right, or its country or type is not known.</summary>
    public string? Slot { get; init; }

    /// <summary>Planned, nothing due, or could not plan.</summary>
    public required ExpectedRenewalStatus Status { get; init; }

    /// <summary>The reason, one of <see cref="ExpectedRenewalCodes"/>. Never empty.</summary>
    public required string Code { get; init; }

    /// <summary>The facts that are missing (<see cref="ExpectedRenewalCodes.MissingFact"/>), or the one that is not counted (<see cref="ExpectedRenewalCodes.FactNotCounted"/>); empty otherwise.</summary>
    public IReadOnlyList<string> MissingFacts { get; init; } = [];

    /// <summary>The rule that planned the period, or that reads the fact that is not counted. For a person to read: never compare on it (a first rule and its -NEXT rule share one slot).</summary>
    public string? RuleKey { get; init; }

    /// <summary>The rule version the period was planned with, and its content hash; set when planned. The dates of this result are that version's.</summary>
    public PlanRuleReference? Rule { get; init; }

    /// <summary>The expected period (its first term); set when planned.</summary>
    public int? Period { get; init; }

    /// <summary>The last term the period covers, when it covers several.</summary>
    public int? ThroughPeriod { get; init; }

    /// <summary>The kind of the period.</summary>
    public ParametersCyclePeriodKind? PeriodKind { get; init; }

    /// <summary>The date the period is counted from.</summary>
    public LocalDate? BaseDate { get; init; }

    /// <summary>The period's due date (rolled).</summary>
    public LocalDate? DueDate { get; init; }

    /// <summary>The last day of grace (rolled), when there is one.</summary>
    public LocalDate? GraceEnd { get; init; }

    /// <summary>The date by which the client must instruct (rolled), when the rule sets one.</summary>
    public LocalDate? InstructionDeadline { get; init; }

    /// <summary>
    /// The client's standing instruction the plan applied to the period, one of <see cref="RenewalStandingDecision"/>
    /// (<see cref="RaiseRenewalIntent.StandingDecision"/>); set when planned.
    /// </summary>
    public string? StandingDecision { get; init; }

    /// <summary>
    /// What the plan reports for review beside the planned period (<see cref="PlanDiagnosticKind.ContentDefect"/>: an instruction code the engine
    /// does not know); empty otherwise. The period is planned all the same: never read this as "could not plan".
    /// </summary>
    public IReadOnlyList<PlanDiagnostic> Review { get; init; } = [];

    /// <summary>
    /// The periods of a reinstated right that were passed over, because they could no longer be paid on the day it was reinstated or, with nothing of the right
    /// recorded above the limit and no open period, on the as-of date when that is later, in order (task 405d). Before
    /// an open period also those of which nobody can say it (<see cref="RenewalPeriodPassedOver.LastPayableDay"/> is null). Set with a planned period, with
    /// <see cref="ExpectedRenewalCodes.SeriesComplete"/> and when another rule covers the cycle date; empty otherwise.
    /// </summary>
    public IReadOnlyList<RenewalPeriodPassedOver> PassedOver { get; init; } = [];

    /// <summary>The period is due before the renewal service start date: the row is raised as paid elsewhere, with no Task.</summary>
    public bool PaidOtherChannel { get; init; }

    /// <summary>The period's Tasks in the plan's order; empty when none.</summary>
    public IReadOnlyList<ExpectedRenewalTask> Tasks { get; init; } = [];
}

/// <summary>
/// What renewal period a right should have now, for each renewal slot, worked out from its stored dates (task 405k). The daily renewal check
/// compares this with the rows and Tasks the right has.
/// </summary>
/// <remarks>
/// <para><b>Stand-in milestone.</b> A renewal series starts from the Action that records the right's grant or registration. A right may hold the
/// date with no such Action (it was imported), so this evaluates a stand-in for that Action on the stored date:
/// <c>US.PAT.GRANTED</c> on <c>asset.dates.grant</c>, <c>ASSET.REGISTRATION.RECORDED</c> on <c>asset.dates.registration</c>, and no other
/// (<see cref="Milestones"/>). The period then comes from the right's own renewal state, exactly as for a real Action.</para>
/// <para><b>One evaluator.</b> Each slot is evaluated by <see cref="Evaluator.Evaluate"/> unchanged, over the slot's CycleSchedule rules and the
/// FieldDerivation rules (as <see cref="TimelineProjector"/> does). Nothing is stored and no intent leaves this class.</para>
/// <para><b>The scope first.</b> As the planner does, the renewal scope is read before anything else (<see cref="ByScope"/>): off is off whatever
/// else is missing, and a scope that is not known is never "nothing due".</para>
/// <para><b>Always a reason.</b> Every result has one code of <see cref="ExpectedRenewalCodes"/>. A right with a stored date that no
/// rule version's window contains is asked again without the window, so a missing fact is never reported as "nothing due".</para>
/// </remarks>
public static class ExpectedRenewal
{
    private const string RegistrationFact = "asset.dates.registration";
    private const string FilingFact = "asset.dates.filing";
    private const string LifecycleFact = "asset.status.lifecycle";
    private const string InForceCode = "IN_FORCE";

    /// <summary>The Action type codes a stand-in is made for, each with the stored date it stands on.</summary>
    public static IReadOnlyDictionary<string, string> Milestones { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["ASSET.REGISTRATION.RECORDED"] = RegistrationFact,
        ["US.PAT.GRANTED"] = CyclePlanner.GrantFact,
    };

    /// <summary>
    /// Every milestone a renewal series of the content starts from, each with the stored date its Action records: <see cref="Milestones"/>, and the grant and
    /// the filing of a right outside the US. For a period a right already has (<see cref="ForAnyStart"/>); the daily check asks for the two of
    /// <see cref="Milestones"/> only.
    /// </summary>
    public static IReadOnlyDictionary<string, string> SeriesStarts { get; } = new SortedDictionary<string, string>(Milestones.ToDictionary(), StringComparer.Ordinal)
    {
        ["ASSET.FILING.RECORDED"] = FilingFact,
        ["ASSET.GRANT.RECORDED"] = CyclePlanner.GrantFact,
    };

    /// <summary>
    /// The expected period, or the reason there is none, once for each renewal slot whose rules cover the right's country and type, slot order
    /// (ordinal). Never empty: a right no rule covers gives one result with <see cref="ExpectedRenewalCodes.NoRule"/>.
    /// </summary>
    /// <param name="context">
    /// The right's facts, the release (rules, calendars, parameters, catalog, settings) and the as-of date and instant, as the timeline takes
    /// them. The recorded Actions and open blocks are not read.
    /// </param>
    public static IReadOnlyList<ExpectedRenewalResult> For(ProjectionContext context) => For(context, Milestones);

    /// <summary>
    /// <see cref="For(ProjectionContext)"/> with a stand-in for each of <see cref="SeriesStarts"/>: for a period the right already has, whichever milestone its
    /// series started from. The facts of <paramref name="context"/> name that period as the open one.
    /// </summary>
    public static IReadOnlyList<ExpectedRenewalResult> ForAnyStart(ProjectionContext context) => For(context, SeriesStarts);

    private static IReadOnlyList<ExpectedRenewalResult> For(ProjectionContext context, IReadOnlyDictionary<string, string> milestones)
    {
        ArgumentNullException.ThrowIfNull(context);
        var derivations = context.Rules.Where(rule => rule.Document.RuleType == RuleType.FieldDerivation).ToList();
        var results = new List<ExpectedRenewalResult>();
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        var slots = context.Rules
            .Where(rule => rule.Document.RuleType == RuleType.CycleSchedule)
            .GroupBy(rule => rule.Document.Slot, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            var answers = new List<ExpectedRenewalResult>();
            foreach (var (code, dateFact) in milestones)
            {
                var probe = Context(context, code, context.AsOf, []);
                var starts = new List<CompiledRule>();
                foreach (var rule in slot.Where(rule => RuleMatcher.Triggers(rule.Document, code)))
                {
                    if (RuleMatcher.ScopeCovers(probe, rule, out var missing))
                    {
                        starts.Add(rule);
                        unknown.UnionWith(missing);
                    }
                }

                if (starts.Count > 0) // else the slot is another country's or another type's
                {
                    answers.Add(OfSlot(context, slot.Key, code, dateFact, starts, [.. derivations, .. slot]));
                }
            }

            if (answers.Count > 0)
            {
                results.Add(One(slot.Key, answers));
            }
        }

        if (unknown.Count > 0)
        {
            // The right's country or type is not known, so neither is which rules cover it.
            return [ByScope(context.Facts, null) ?? (milestones.Values.All(fact => NotYet(context.Facts, fact)) ? Nothing(null, ExpectedRenewalCodes.NotStarted) : Missing(null, [.. unknown]))];
        }

        if (results.Count > 0)
        {
            return results;
        }

        // No rule covers the right, so nothing is expected with the scope on or off; one that is not known is still said.
        return [ByScope(context.Facts, null) is { Status: ExpectedRenewalStatus.CouldNotPlan } notKnown ? notKnown : Nothing(null, ExpectedRenewalCodes.NoRule)];
    }

    /// <summary>What the right's renewal scope alone decides; null when it is one that is planned, or missing (the planner then names it).</summary>
    private static ExpectedRenewalResult? ByScope(FactSnapshot facts, string? slot) =>
        !facts.TryGet(CyclePlanner.ScopeFact, out var stored) ? null : stored.Text switch
        {
            null or CyclePlanner.ScopeEngineManagedCode or CyclePlanner.ScopeMonitorOnlyCode => null,
            CyclePlanner.ScopeOffCode => Nothing(slot, ExpectedRenewalCodes.ScopeOff),
            _ => CouldNot(slot, ExpectedRenewalCodes.ScopeNotKnown),
        };

    /// <summary>One answer per slot, also when both milestones start it: the one period, else what could not be decided, else why nothing is due.</summary>
    private static ExpectedRenewalResult One(string slot, List<ExpectedRenewalResult> answers) =>
        answers.Count(answer => answer.Status == ExpectedRenewalStatus.Planned) > 1
            ? CouldNot(slot, ExpectedRenewalCodes.HitPolicyConflict)
            : answers.OrderBy(answer => answer.Status switch
            {
                ExpectedRenewalStatus.Planned => 0,
                ExpectedRenewalStatus.CouldNotPlan => 1,
                _ => 2,
            }).First();

    /// <summary>
    /// The milestone has not happened yet: its date is stored as none and the right is known not to be in force. A right in force has been
    /// granted or registered, so an empty date is then a missing one; so it is when the lifecycle is not known.
    /// </summary>
    private static bool NotYet(FactSnapshot facts, string fact) =>
        facts.TryGet(fact, out var stored) && stored.Kind == FactKind.Null
        && facts.TryGet(LifecycleFact, out var lifecycle) && lifecycle.Text is { } state && !string.Equals(state, InForceCode, StringComparison.Ordinal);

    private static ExpectedRenewalResult OfSlot(ProjectionContext context, string slot, string code, string fact, List<CompiledRule> starts, IReadOnlyList<CompiledRule> rules)
    {
        if (ByScope(context.Facts, slot) is { } byScope)
        {
            return byScope;
        }

        // Whether a rule applies is asked before the date: a rule that does not match has nothing to say about a missing date.
        var probe = Context(context, code, context.AsOf, []);
        var applying = starts.Where(rule => RuleMatcher.MayApply(probe, rule)).ToList();
        if (applying.Count == 0)
        {
            return Nothing(slot, ExpectedRenewalCodes.RuleNotMatched);
        }

        if (!context.Facts.TryGet(fact, out var stored) || stored.Kind == FactKind.Null)
        {
            return NotYet(context.Facts, fact) ? Nothing(slot, ExpectedRenewalCodes.NotStarted) : Missing(slot, [fact]);
        }

        if (stored.Date is not { } date)
        {
            return CouldNot(slot, ExpectedRenewalCodes.ContentDefect);
        }

        var evaluation = Context(context, code, date, rules);
        var plan = Evaluator.Evaluate(evaluation);
        var raised = plan.Intents.OfType<RaiseRenewalIntent>().ToList();
        return raised.Count switch
        {
            1 => RenewalInputsFingerprint.NotCounted(rules, slot, raised[0].Rule.RuleKey) is { } notCounted
                ? new ExpectedRenewalResult
                {
                    Slot = slot,
                    Status = ExpectedRenewalStatus.CouldNotPlan,
                    Code = ExpectedRenewalCodes.FactNotCounted,
                    RuleKey = notCounted.RuleKey,
                    MissingFacts = [notCounted.Fact],
                }
                : Planned(slot, raised[0], plan),
            0 => Reason(slot, evaluation, plan, applying),
            _ => CouldNot(slot, ExpectedRenewalCodes.HitPolicyConflict), // two periods of one slot: neither is "the" expected one
        };
    }

    private static ExpectedRenewalResult Reason(string slot, EvaluationContext evaluation, OutcomePlan plan, List<CompiledRule> applying)
    {
        // Could not plan goes before any "nothing due": an answer that is not certain is not "nothing due".
        var diagnostics = plan.Diagnostics
            .Select(diagnostic => (Diagnostic: diagnostic, Code: CodeOf(diagnostic.Kind)))
            .OrderBy(entry => entry.Code.Status == ExpectedRenewalStatus.CouldNotPlan ? 0 : 1)
            .ToList();
        if (diagnostics.Count == 0)
        {
            return CouldNot(slot, ExpectedRenewalCodes.ContentDefect); // no period and no reason: never read as "nothing due"
        }

        var (first, (status, code)) = diagnostics[0];
        if (first.Kind != PlanDiagnosticKind.RuleNotMatched)
        {
            return new ExpectedRenewalResult { Slot = slot, Status = status, Code = code, MissingFacts = first.MissingFacts, PassedOver = PassedOverBy(plan, first.RuleKey) };
        }

        // No version's window contains the date, although a rule's scope and tests do not rule the right out. The cycle itself says why.
        foreach (var rule in applying)
        {
            var cycle = CyclePlanner.Plan(evaluation, rule.Document.Cycle!, new FactReader(evaluation));
            switch (cycle.Kind)
            {
                case CyclePlanKind.Missing:
                    return Missing(slot, cycle.Missing);
                case CyclePlanKind.Abandoned:
                    return Nothing(slot, ExpectedRenewalCodes.Abandoned);
                case CyclePlanKind.SeriesComplete:
                    return Nothing(slot, ExpectedRenewalCodes.SeriesComplete);
                case CyclePlanKind.OutsideRuleRange:
                    return Nothing(slot, ExpectedRenewalCodes.OutsideRuleRange);
                case CyclePlanKind.NotStarted:
                    return Nothing(slot, ExpectedRenewalCodes.NotStarted);
                case CyclePlanKind.ScopeOff:
                    return Nothing(slot, ExpectedRenewalCodes.ScopeOff);
                case CyclePlanKind.OutsideCoverage:
                    return CouldNot(slot, ExpectedRenewalCodes.OutsideCalendarCoverage);
                case CyclePlanKind.ReinstatementNotTrusted:
                    return CouldNot(slot, ExpectedRenewalCodes.ReinstatementNotTrusted);
                case CyclePlanKind.ReinstatementDesignItems:
                    return CouldNot(slot, ExpectedRenewalCodes.ReinstatementDesignItems);
                default:
                    return CouldNot(slot, ExpectedRenewalCodes.ContentDefect);
            }
        }

        return Nothing(slot, ExpectedRenewalCodes.RuleNotMatched);
    }

    private static (ExpectedRenewalStatus Status, string Code) CodeOf(PlanDiagnosticKind kind) => kind switch
    {
        PlanDiagnosticKind.Abandoned => (ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.Abandoned),
        PlanDiagnosticKind.SeriesComplete => (ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.SeriesComplete),
        PlanDiagnosticKind.OutsideRuleRange => (ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.OutsideRuleRange),
        PlanDiagnosticKind.RuleNotMatched => (ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.RuleNotMatched),
        PlanDiagnosticKind.NotStarted => (ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.NotStarted),
        PlanDiagnosticKind.ScopeOff => (ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.ScopeOff),
        PlanDiagnosticKind.MissingFact => (ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact),
        PlanDiagnosticKind.HitPolicyConflict => (ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.HitPolicyConflict),
        PlanDiagnosticKind.OutsideCalendarCoverage => (ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.OutsideCalendarCoverage),
        PlanDiagnosticKind.ReinstatementNotTrusted => (ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.ReinstatementNotTrusted),
        PlanDiagnosticKind.ReinstatementDesignItems => (ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.ReinstatementDesignItems),
        _ => (ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.ContentDefect), // and a kind nobody classified: not certain, so not "nothing due"
    };

    private static ExpectedRenewalResult Planned(string slot, RaiseRenewalIntent raise, OutcomePlan plan) => new()
    {
        Slot = slot,
        Status = ExpectedRenewalStatus.Planned,
        Code = ExpectedRenewalCodes.Planned,
        RuleKey = raise.Rule.RuleKey,
        Rule = raise.Rule,
        Period = raise.PeriodNumber,
        ThroughPeriod = raise.ThroughPeriodNumber,
        PeriodKind = raise.PeriodKind,
        BaseDate = raise.BasisDate,
        DueDate = raise.DueDate,
        GraceEnd = raise.GraceEnd,
        InstructionDeadline = raise.InstructionDeadline,
        StandingDecision = raise.StandingDecision,
        Review = plan.Diagnostics
            .Where(d => string.Equals(d.RuleKey, raise.Rule.RuleKey, StringComparison.Ordinal) && string.Equals(d.MemberKey, raise.MemberKey, StringComparison.Ordinal))
            .ToList(),
        PassedOver = PassedOverBy(plan, raise.Rule.RuleKey),
        PaidOtherChannel = raise.PaidOtherChannel == true,
        Tasks = plan.Intents.OfType<CreateTaskIntent>()
            .Where(task => task.DueDate is not null)
            .Select(task => new ExpectedRenewalTask
            {
                MemberKey = task.MemberKey,
                TypeCode = task.TypeCode,
                DueDate = task.DueDate!.Value,
                FinalDueDate = task.FinalDueDate,
                Alternative = task.Alternative,
            })
            .ToList(),
    };

    private static List<RenewalPeriodPassedOver> PassedOverBy(OutcomePlan plan, string? ruleKey) =>
        plan.PassedOver.Where(passed => string.Equals(passed.RuleKey, ruleKey, StringComparison.Ordinal)).ToList();

    private static ExpectedRenewalResult Nothing(string? slot, string code) => new() { Slot = slot, Status = ExpectedRenewalStatus.NothingDue, Code = code };

    private static ExpectedRenewalResult CouldNot(string? slot, string code) => new() { Slot = slot, Status = ExpectedRenewalStatus.CouldNotPlan, Code = code };

    private static ExpectedRenewalResult Missing(string? slot, IReadOnlyList<string> facts) =>
        new() { Slot = slot, Status = ExpectedRenewalStatus.CouldNotPlan, Code = ExpectedRenewalCodes.MissingFact, MissingFacts = facts };

    private static EvaluationContext Context(ProjectionContext context, string code, LocalDate date, IReadOnlyList<CompiledRule> rules) => new()
    {
        Action = new EvaluationAction { ActionId = "expected:" + code, TypeCode = code, BaseDate = date },
        Facts = context.Facts,
        Rules = rules,
        Calendars = context.Calendars,
        Parameters = context.Parameters,
        Settings = context.Settings,
        AsOf = context.AsOf,
        CalendarKnownAt = context.CalendarKnownAt,
        Catalog = context.Catalog,
        OpenBlocks = [],
    };
}
