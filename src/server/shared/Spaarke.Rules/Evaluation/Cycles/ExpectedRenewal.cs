using NodaTime;
using Spaarke.Rules.Evaluation.RuleTypes;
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

    /// <summary>Nothing due: the slot has a rule for the right's country and type, and a value the right has does not match its tests. Where only a null fact fails them, it is <see cref="MissingFact"/>.</summary>
    public const string RuleNotMatched = "rule_not_matched";

    /// <summary>Nothing due: no renewal rule covers the right's country and type. Counted by callers, never a finding.</summary>
    public const string NoRule = "no_rule";

    /// <summary>Nothing due: the right is not at a start stage, or the milestone that starts its renewals has not happened yet (no grant, registration, filing or entry date).</summary>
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
    /// Could not plan: the right's first application is known, and is of a type the slot's rules do not count from (task 405al). An earlier application may not be recorded.
    /// </summary>
    public const string FirstApplicationTypeNotCounted = "first_application_type_not_counted";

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
    /// What that instruction decides of the period, one of <see cref="RenewalStandingDecision"/>: <see cref="RenewalStandingDecision.None"/> when it leaves the period to a person
    /// (<see cref="InstructionWalk.DecisionOf"/>); set when planned.
    /// </summary>
    public string? InstructionDecides { get; init; }

    /// <summary>
    /// What the plan reports for review beside the planned period (<see cref="PlanDiagnosticKind.ContentDefect"/>: an instruction code the engine
    /// does not know); and, with a planned period or with none, each period that has no record and is not planned
    /// (<see cref="PlanDiagnosticKind.RenewalPeriodPassedOver"/>, task 405al). Empty otherwise. Never read this as "could not plan".
    /// </summary>
    public IReadOnlyList<PlanDiagnostic> Review { get; init; } = [];

    /// <summary>
    /// The periods that were passed over (<see cref="RenewalPeriodPassedOver"/>). Of a rule that decides the first period by a date: every one from the right's
    /// first period on that has no record (task 405al). Of a reinstated right: those that were passed over, because they could no longer be paid on the day it was reinstated or, with nothing of the right
    /// recorded above the limit and no open period, on the as-of date when that is later, in order (task 405d). Before
    /// an open period also those of which nobody can say it (<see cref="RenewalPeriodPassedOver.LastPayableDay"/> is null). Set with a planned period, with
    /// <see cref="ExpectedRenewalCodes.SeriesComplete"/> and when another rule covers the cycle date; empty otherwise.
    /// </summary>
    public IReadOnlyList<RenewalPeriodPassedOver> PassedOver { get; init; } = [];

    /// <summary>
    /// The periods of a series whose first period a date decides (<c>firstTermOnOrAfter</c>), whether or not they have a record, each with its last payable day (task
    /// 405am): from the first one to the expected one, or to the last one of the series when it is complete; when another rule covers the cycle date, those before that
    /// period. A period of several terms is one entry. Empty for every other rule and when nobody planned the series. The type is that of
    /// <see cref="PassedOver"/>, but an entry here says nothing about a record: the caller compares it with the rows.
    /// </summary>
    public IReadOnlyList<RenewalPeriodPassedOver> Series { get; init; } = [];

    /// <summary>The first period of the series (<see cref="Series"/>); null for a rule whose first period no date decides, and with no planned series.</summary>
    public int? SeriesFrom => Series.Count > 0 ? Series[0].Period : null;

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
/// <para><b>Stand-in milestone.</b> A renewal series starts from the Action that records the right's filing, national phase entry, grant or
/// registration. A right may hold the date with no such Action (it was imported), so this evaluates a stand-in for that Action on the stored date, for the
/// Actions of <see cref="Milestones"/> and no other. The period then comes from the right's own renewal state, exactly as for a real Action.</para>
/// <para><b>One evaluator.</b> Each slot is evaluated by <see cref="Evaluator.Evaluate"/> unchanged, over the slot's CycleSchedule rules and the
/// FieldDerivation rules (as <see cref="TimelineProjector"/> does). Nothing is stored and no intent leaves this class.</para>
/// <para><b>The scope first.</b> As the planner does, the renewal scope is read before anything else (<see cref="ByScope"/>): off is off whatever
/// else is missing, and a scope that is not known is never "nothing due".</para>
/// <para><b>Always a reason.</b> Every result has one code of <see cref="ExpectedRenewalCodes"/>. A right with a stored date that no
/// rule version's window contains is asked again without the window, so a missing fact is never reported as "nothing due". The same holds where no rule matches only
/// because a fact it tests is null, or because of the type of the first application (<see cref="RuleDecision.NotCertain"/>, task 405al),
/// unless the state of the right decides that nothing is due whatever that fact is.</para>
/// </remarks>
public static class ExpectedRenewal
{
    private const string RegistrationFact = "asset.dates.registration";
    private const string FilingFact = "asset.dates.filing";
    private const string NationalPhaseEntryFact = "asset.dates.nationalPhaseEntry";
    internal const string LifecycleFact = "asset.status.lifecycle";
    internal const string InForceCode = "IN_FORCE";
    internal const string PendingCode = "PENDING";

    /// <summary>
    /// The Action type codes a stand-in is made for, each with the stored date it stands on: every milestone a renewal series starts from. The one list, for the daily
    /// check and for a period a right already has.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Milestones { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["ASSET.FILING.RECORDED"] = FilingFact,
        ["ASSET.GRANT.RECORDED"] = CyclePlanner.GrantFact,
        ["ASSET.NATIONAL_PHASE_ENTRY.RECORDED"] = NationalPhaseEntryFact,
        ["ASSET.REGISTRATION.RECORDED"] = RegistrationFact,
        ["US.PAT.GRANTED"] = CyclePlanner.GrantFact,
    };

    /// <summary>
    /// The patent filing types that owe no renewal fee at all, each with its reason and source (task 405am): for these a missing renewal rule is right, and the
    /// timeline says nothing. Closed. Another type is added only with a source. A state is never an entry: that no rule covers it says nothing about its fees.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FilingTypesWithoutRenewalFee { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["US-PAT-PLANT"] = "A US plant patent has no maintenance fee: 35 U.S.C. 41(b)(3).",
        ["US-PAT-PROV"] = "A US provisional application is regarded as abandoned 12 months after its filing, and maintenance fees are for patents: 35 U.S.C. 111(b)(5) and 41(b)(1).",
        ["WO-PAT-PCT"] = "The fees of an international application are those of the Schedule of Fees of the PCT Regulations (Rule 96), with no yearly fee. A yearly fee is owed for the national or regional right.",
    };

    /// <summary>
    /// No renewal rule applies to the right: every result has the code <see cref="ExpectedRenewalCodes.NoRule"/> or <see cref="ExpectedRenewalCodes.RuleNotMatched"/>
    /// (task 405am). The one test for this, for every reader.
    /// </summary>
    /// <param name="results">All the results of one right (<see cref="For"/>): one slot alone does not tell, because a rule of another slot may apply.</param>
    public static bool NoRuleApplies(IEnumerable<ExpectedRenewalResult> results) =>
        results.All(result => result.Code is ExpectedRenewalCodes.NoRule or ExpectedRenewalCodes.RuleNotMatched);

    /// <summary>
    /// The expected period, or the reason there is none, once for each renewal slot whose rules cover the right's country and type, slot order
    /// (ordinal). Never empty: a right no rule covers gives one result with <see cref="ExpectedRenewalCodes.NoRule"/>. For a period the right already has (task 405ah)
    /// the facts of <paramref name="context"/> name that period as the open one; it is then the period planned, whichever milestone its series started from.
    /// </summary>
    /// <param name="context">
    /// The right's facts, the release (rules, calendars, parameters, catalog, settings) and the as-of date and instant, as the timeline takes
    /// them. The recorded Actions and open blocks are not read.
    /// </param>
    public static IReadOnlyList<ExpectedRenewalResult> For(ProjectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var derivations = context.Rules.Where(rule => rule.Document.RuleType == RuleType.FieldDerivation).ToList();
        var results = new List<ExpectedRenewalResult>();
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        var asked = new HashSet<string>(StringComparer.Ordinal); // the milestones of the rules that may cover a right whose country or type is not known
        var slots = context.Rules
            .Where(rule => rule.Document.RuleType == RuleType.CycleSchedule)
            .GroupBy(rule => rule.Document.Slot, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            var answers = new List<ExpectedRenewalResult>();
            foreach (var (code, dateFact) in Milestones)
            {
                var probe = Context(context, code, context.AsOf, []);
                var starts = new List<CompiledRule>();
                foreach (var rule in slot.Where(rule => RuleMatcher.Triggers(rule.Document, code)))
                {
                    if (RuleMatcher.ScopeCovers(probe, rule, out var missing))
                    {
                        starts.Add(rule);
                        unknown.UnionWith(missing);
                        if (missing.Count > 0)
                        {
                            asked.Add(dateFact);
                        }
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
            return [ByScope(context.Facts, null) ?? (asked.All(fact => NotYet(context.Facts, fact)) ? Nothing(null, ExpectedRenewalCodes.NotStarted) : Missing(null, [.. unknown]))];
        }

        if (results.Count > 0)
        {
            return results;
        }

        // No rule covers the right, so nothing is expected with the scope on or off; one that is not known is still said.
        return [ByScope(context.Facts, null) is { Status: ExpectedRenewalStatus.CouldNotPlan } notKnown ? notKnown : Nothing(null, ExpectedRenewalCodes.NoRule)];
    }

    /// <summary>
    /// The dates the rules give one named period of a right, from the facts of the right itself (task 405m). What is recorded about its renewals is left out: the periods that are
    /// recorded, paid, open, not payable or left behind by a reinstatement, the parent's payments, the standing instruction and the renewal scope. So the answer is the same
    /// whatever becomes of the period. Null when the rules plan no such period, or cannot plan it.
    /// </summary>
    /// <remarks>§11: (1) Existing: <see cref="For"/>, which is asked here with the period as the open one. (2) Extension: <see cref="For"/> answers what is expected now, and that
    /// follows the record. (3) Cost of doing nothing: a date that is shown for a period would change, or go, when something is recorded about the period.</remarks>
    /// <param name="context">As for <see cref="For"/>.</param>
    /// <param name="period">The period. One inside a payment for several terms gives that payment.</param>
    public static ExpectedRenewalResult? OfPeriod(ProjectionContext context, int period)
    {
        ArgumentNullException.ThrowIfNull(context);
        var instruction = CyclePlanner.InstructionLevels[0];
        KeyValuePair<string, FactValue>[] asked =
        [
            new(CyclePlanner.OpenPeriodFact, FactValue.OfInteger(period)),
            new(CyclePlanner.LastRecordedFact, FactValue.Null),
            new(CyclePlanner.LastPaidFact, FactValue.Null),
            new(CyclePlanner.ParentPaidFact, FactValue.Null),
            new(CyclePlanner.ScopeFact, FactValue.OfText(CyclePlanner.ScopeEngineManagedCode)),
            new(instruction.Code, FactValue.OfText(StandingInstruction.AskCode)),
            new(instruction.Source, FactValue.OfText(InstructionWalk.DefaultSource)),
            new(instruction.FromPeriod, FactValue.Null),
            new(instruction.ServiceStart, FactValue.Null),
        ];
        var ofTheRight = context.Facts.Names
            .Where(name => !IsOfTheRecord(name))
            .Select(name => KeyValuePair.Create(name, context.Facts.TryGet(name, out var value) ? value : FactValue.Null));
        var results = For(new ProjectionContext
        {
            Facts = FactSnapshot.Create(ofTheRight.Concat(asked), context.Facts.Links),
            Rules = context.Rules,
            Calendars = context.Calendars,
            Parameters = context.Parameters,
            Settings = context.Settings,
            AsOf = context.AsOf,
            CalendarKnownAt = context.CalendarKnownAt,
            Catalog = context.Catalog,
        });
        return results.FirstOrDefault(r => r is { Status: ExpectedRenewalStatus.Planned, Period: { } first } && first <= period && period <= (r.ThroughPeriod ?? first));
    }

    /// <summary>The fact says what is recorded about the renewals of the right or of its parent, what was instructed for them, or whether they are managed.</summary>
    private static bool IsOfTheRecord(string fact) =>
        fact is CyclePlanner.RenewalFact or CyclePlanner.UnavailableFact or CyclePlanner.ScopeFact or CyclePlanner.ParentPaidFact
        || fact.StartsWith(CyclePlanner.RenewalFact + ".", StringComparison.Ordinal)
        || CyclePlanner.InstructionLevels.Any(level => fact == level.Holder || fact == level.Code || fact == level.FromPeriod || fact == level.Source || fact == level.ServiceStart);

    /// <summary>What the right's renewal scope alone decides; null when it is one that is planned, or missing (the planner then names it).</summary>
    private static ExpectedRenewalResult? ByScope(FactSnapshot facts, string? slot) =>
        !facts.TryGet(CyclePlanner.ScopeFact, out var stored) ? null : stored.Text switch
        {
            null or CyclePlanner.ScopeEngineManagedCode or CyclePlanner.ScopeMonitorOnlyCode => null,
            CyclePlanner.ScopeOffCode => Nothing(slot, ExpectedRenewalCodes.ScopeOff),
            _ => CouldNot(slot, ExpectedRenewalCodes.ScopeNotKnown),
        };

    /// <summary>
    /// One answer per slot, also when several milestones start it: the one period, else what could not be decided, else why nothing is due. That no rule of a
    /// milestone matches is the last of these reasons: the milestone whose rule does match says why.
    /// </summary>
    private static ExpectedRenewalResult One(string slot, List<ExpectedRenewalResult> answers) =>
        answers.Count(answer => answer.Status == ExpectedRenewalStatus.Planned) > 1
            ? CouldNot(slot, ExpectedRenewalCodes.HitPolicyConflict)
            : answers.OrderBy(answer => answer.Status switch
            {
                ExpectedRenewalStatus.Planned => 0,
                ExpectedRenewalStatus.CouldNotPlan => 1,
                _ => answer.Code == ExpectedRenewalCodes.RuleNotMatched ? 3 : 2,
            }).First();

    /// <summary>
    /// The milestone has not happened yet: its date is stored as none and the right is known not to be in force. A right in force has been
    /// granted or registered, so an empty date is then a missing one; so it is when the lifecycle is not known. A pending right has been filed, or has entered the
    /// national phase, so there an empty date of these two is a missing one as well.
    /// </summary>
    private static bool NotYet(FactSnapshot facts, string fact) =>
        facts.TryGet(fact, out var stored) && stored.Kind == FactKind.Null
        && facts.TryGet(LifecycleFact, out var lifecycle) && lifecycle.Text is { } state && !string.Equals(state, InForceCode, StringComparison.Ordinal)
        && !(fact is FilingFact or NationalPhaseEntryFact && string.Equals(state, PendingCode, StringComparison.Ordinal));

    private static ExpectedRenewalResult OfSlot(ProjectionContext context, string slot, string code, string fact, List<CompiledRule> starts, IReadOnlyList<CompiledRule> rules)
    {
        if (ByScope(context.Facts, slot) is { } byScope)
        {
            return byScope;
        }

        // Whether a rule applies is asked before the date: a rule that does not match has nothing to say about a missing date.
        var probe = Context(context, code, context.AsOf, []);
        var applying = starts.Where(rule => RuleMatcher.MayApply(probe, rule)).ToList();
        var noDate = !context.Facts.TryGet(fact, out var stored) || stored.Kind == FactKind.Null;
        if (applying.Count == 0)
        {
            var notCertain = starts.SelectMany(rule => RuleMatcher.NotCertain(probe, rule)).ToList();
            if (notCertain.Count == 0)
            {
                return Nothing(slot, ExpectedRenewalCodes.RuleNotMatched);
            }

            if (NotYet(context.Facts, fact))
            {
                return Nothing(slot, ExpectedRenewalCodes.NotStarted);
            }

            // The state of the right decided it for every rule: the same answer as with the fact.
            var decided = notCertain.Select(d => CodeOf(d.Kind)).ToList();
            if (decided.TrueForAll(answer => answer.Status == ExpectedRenewalStatus.NothingDue))
            {
                return Nothing(slot, decided[0].Code);
            }

            var missing = notCertain.SelectMany(d => d.MissingFacts).Concat(noDate ? [fact] : []).Distinct(StringComparer.Ordinal).ToList();
            return missing.Count > 0 ? Missing(slot, missing) : CouldNot(slot, ExpectedRenewalCodes.FirstApplicationTypeNotCounted);
        }

        if (noDate)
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
        // A period passed over is said beside the answer and is never the reason for it; nor is a block's Task that a person left out (none is passed here).
        var diagnostics = plan.Diagnostics
            .Where(diagnostic => diagnostic.IsAboutTheOutcome())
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
            return new ExpectedRenewalResult
            {
                Slot = slot,
                Status = status,
                Code = code,
                MissingFacts = first.MissingFacts,
                Review = ReviewOf(plan, first.RuleKey, null),
                PassedOver = OfRule(plan.PassedOver, first.RuleKey),
                Series = OfRule(plan.Series, first.RuleKey),
            };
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
                    return NothingAfter(ExpectedRenewalCodes.SeriesComplete);
                case CyclePlanKind.OutsideRuleRange:
                    return NothingAfter(ExpectedRenewalCodes.OutsideRuleRange);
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

            ExpectedRenewalResult NothingAfter(string why)
            {
                var passedOver = CycleScheduleEvaluator.PassedOver(rule.Document, cycle);
                return new ExpectedRenewalResult
                {
                    Slot = slot,
                    Status = ExpectedRenewalStatus.NothingDue,
                    Code = why,
                    Review = CycleScheduleEvaluator.PassedOverDiagnostics(rule.Document, passedOver, evaluation.AsOf),
                    PassedOver = passedOver,
                    Series = CycleScheduleEvaluator.Series(rule.Document, cycle),
                };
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
        PlanDiagnosticKind.FirstApplicationTypeNotCounted => (ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.FirstApplicationTypeNotCounted),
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
        InstructionDecides = InstructionWalk.DecisionOf(raise),
        Review = ReviewOf(plan, raise.Rule.RuleKey, raise.MemberKey),
        PassedOver = OfRule(plan.PassedOver, raise.Rule.RuleKey),
        Series = OfRule(plan.Series, raise.Rule.RuleKey),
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

    /// <summary>What the plan says for review beside the answer of the rule: about the planned period, when there is one, and each period with no record.</summary>
    private static List<PlanDiagnostic> ReviewOf(OutcomePlan plan, string? ruleKey, string? memberKey) => plan.Diagnostics
        .Where(d => string.Equals(d.RuleKey, ruleKey, StringComparison.Ordinal)
            && (d.Kind == PlanDiagnosticKind.RenewalPeriodPassedOver || (memberKey is not null && string.Equals(d.MemberKey, memberKey, StringComparison.Ordinal))))
        .ToList();

    private static List<RenewalPeriodPassedOver> OfRule(IReadOnlyList<RenewalPeriodPassedOver> periods, string? ruleKey) =>
        periods.Where(period => string.Equals(period.RuleKey, ruleKey, StringComparison.Ordinal)).ToList();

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
