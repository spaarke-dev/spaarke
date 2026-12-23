using System.Globalization;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Evaluation.Cycles;

/// <summary>What the planner decided for a CycleSchedule rule.</summary>
internal enum CyclePlanKind
{
    /// <summary>One period is planned.</summary>
    Planned,

    /// <summary>Decided: nothing is planned after an abandoned period. Reported for information (task 405k).</summary>
    Abandoned,

    /// <summary>Decided: every period of the series is recorded or past. Reported for information (task 405k).</summary>
    SeriesComplete,

    /// <summary>Decided: the period is outside this rule's cycle-date range. Reported for information (task 405k).</summary>
    OutsideRuleRange,

    /// <summary>Decided: the series does not start, the right is not at a start stage (parameter 10). Reported for information (R4c-7).</summary>
    NotStarted,

    /// <summary>
    /// Decided: the right's renewal scope is Off, or a scope this engine does not know (fail closed: nothing is planned on it). Reported
    /// for information (task 405c).
    /// </summary>
    ScopeOff,

    /// <summary>A fact the cycle needs is missing (FR-03).</summary>
    Missing,

    /// <summary>The cycle cannot be evaluated as written.</summary>
    Defect,

    /// <summary>A date of the period cannot be rolled: the calendar does not cover a day the roll judges.</summary>
    OutsideCoverage,
}

/// <summary>A computed date and its rolled date, with the roll reason and the trace. A class: no culture-sensitive PrintMembers.</summary>
internal sealed class CycleDate(LocalDate computed, LocalDate rolled, RollReason reason, IReadOnlyList<DateTraceStep> trace)
{
    internal LocalDate Computed { get; } = computed;

    internal LocalDate Rolled { get; } = rolled;

    internal RollReason Reason { get; } = reason;

    internal IReadOnlyList<DateTraceStep> Trace { get; } = trace;
}

/// <summary>
/// The client's standing instruction for one period (IP fact contract 1.6.0 section 1.12): the level that covers the period, with the code and
/// the service start date of that level and no other. A class: no culture-sensitive PrintMembers.
/// </summary>
internal sealed class StandingInstruction
{
    internal const string AskCode = "ASK";

    /// <summary>The facts of the level that covers the period; null when no level does (the contract's DEFAULT, which is not a level).</summary>
    internal StandingInstructionLevel? Level { get; init; }

    /// <summary>The covering level's code as the facts give it, also when the engine does not know it; <see cref="AskCode"/> when no level covers the period.</summary>
    internal string Code { get; init; } = AskCode;

    /// <summary>The covering level's from-period; null when it applies to every period, or no level covers the period.</summary>
    internal long? FromPeriod { get; init; }

    /// <summary>The covering level's service start date; null when it has none, or no level covers the period.</summary>
    internal LocalDate? ServiceStart { get; init; }

    /// <summary>The names of the facts the resolution read, in order: what the derivation trace names when the instruction decided the plan.</summary>
    internal required IReadOnlyList<string> Walked { get; init; }

    /// <summary>The instruction as <see cref="RaiseRenewalIntent.StandingDecision"/> says it: the resolved code, whatever became of it. A code the engine does not know reads as ASK.</summary>
    internal string Decision =>
        Code is RenewalStandingDecision.PayAuto or RenewalStandingDecision.DoNotRenew or RenewalStandingDecision.PaidOtherChannel ? Code : RenewalStandingDecision.None;

    /// <summary>The covering level holds a code the engine does not know: read as ASK, and reported so that a person corrects it.</summary>
    internal bool IsUnknownCode => Level is not null && Code != AskCode && Decision == RenewalStandingDecision.None;

    /// <summary>
    /// The period is due before the covering level's service start date. The date itself is in service. <paramref name="rolledDue"/> is the date on
    /// the period's renewal row, the rolled one; with a service start and no due date the service is not shown to have started.
    /// </summary>
    internal bool IsBeforeServiceStart(LocalDate? rolledDue) => ServiceStart is { } start && !(rolledDue >= start);

    /// <summary>
    /// The instruction decides the period, so nobody is asked: DO_NOT_RENEW always, PAY_AUTO from the service start on. ASK, a code the engine does
    /// not know and PAID_OTHER_CHANNEL decide nothing. The IP module's standing entry gives the same answer (the shared cases,
    /// <c>tests/fixtures/ip-renewal-instruction-levels</c>).
    /// </summary>
    internal bool Decides(LocalDate? rolledDue) => Code switch
    {
        RenewalStandingDecision.DoNotRenew => true,
        RenewalStandingDecision.PayAuto => !IsBeforeServiceStart(rolledDue),
        _ => false,
    };
}

/// <summary>The fact names of one level of the standing instruction. A class: compared by reference.</summary>
internal sealed class StandingInstructionLevel(string? holder, string code, string fromPeriod, string serviceStart)
{
    /// <summary>The fact that holds the level: a null fact when there is no such level. No name for the first level, which every document has.</summary>
    internal string? Holder { get; } = holder;

    internal string Code { get; } = code;

    internal string FromPeriod { get; } = fromPeriod;

    internal string ServiceStart { get; } = serviceStart;
}

/// <summary>The planner's decision: the period to materialise and its dates, or why there is none.</summary>
internal sealed class CyclePlan
{
    internal required CyclePlanKind Kind { get; init; }

    internal IReadOnlyList<string> Missing { get; init; } = [];

    internal string? Defect { get; init; }

    /// <summary>The right's stage that refused the start (NotStarted).</summary>
    internal string? Stage { get; init; }

    /// <summary>The renewal scope code that switched planning off (ScopeOff): <see cref="CyclePlanner.ScopeOffCode"/>, or a code the engine does not know.</summary>
    internal string? Scope { get; init; }

    /// <summary>The computed date that could not be rolled, the day outside coverage and the calendar (OutsideCoverage).</summary>
    internal LocalDate? UnrolledDate { get; init; }

    internal LocalDate? OutsideOn { get; init; }

    internal string? OutsideCalendar { get; init; }

    /// <summary>The selected period; set for Planned and, when one was selected, for OutsideCoverage.</summary>
    internal CyclePeriod? Period { get; init; }

    internal LocalDate BaseDate { get; init; }

    /// <summary>The fact the base date was read from (<c>asset.dates.grant</c>, <c>action.baseDate</c>).</summary>
    internal string? BaseFact { get; init; }

    internal CycleDate? Due { get; init; }

    internal CycleDate? GraceEnd { get; init; }

    /// <summary>The earliest payable date: computed, never rolled (golden case-028 and case-029 window openings use roll none).</summary>
    internal LocalDate? WindowOpen { get; init; }

    internal CycleDate? Instruction { get; init; }

    /// <summary>The instruction Task is created (an instruction Task type is set and no standing instruction decides the period).</summary>
    internal bool InstructionTask { get; init; }

    /// <summary>The standing instruction of the selected period; set for Planned, null for a right whose provider decides (Monitor only: it is not read).</summary>
    internal StandingInstruction? Standing { get; init; }

    /// <summary>What <see cref="RaiseRenewalIntent.StandingDecision"/> says: the resolved code, or <see cref="RenewalStandingDecision.None"/>.</summary>
    internal string StandingDecision => Standing?.Decision ?? RenewalStandingDecision.None;

    /// <summary>
    /// The client's standing instruction is not to renew this period (task 405c, owner 2026-12-19), also when the period is due before the service
    /// start: the plan carries the closed do-not-pay record and, as its alternative, the open Tasks.
    /// </summary>
    internal bool DoNotRenew => string.Equals(StandingDecision, RenewalStandingDecision.DoNotRenew, StringComparison.Ordinal);

    /// <summary>
    /// The rule sets parameter 14b and the period is due before the renewal service start date: W3 records it as paid by another channel. Never
    /// with <see cref="DoNotRenew"/>, which goes first.
    /// </summary>
    internal bool PaidOtherChannel { get; init; }

    /// <summary>The calendar and version the rolls used (<c>USPTO 2027.1</c>); null for no roll.</summary>
    internal string? Calendar { get; init; }

    /// <summary>The cycle date: the selected period's computed due date (the <c>cycleDate</c> governing date); null when none.</summary>
    internal LocalDate? CycleDateValue => Period?.Due;
}

/// <summary>
/// Plans one CycleSchedule (design 8.8, FR-04, the 14 Helios parameters): projects the whole series, selects the one period to
/// materialise and dates it. Pure: facts, the Action, the calendars and the as-of date and instant are inputs (NFR-01).
/// </summary>
/// <remarks>
/// <para><b>Renewal scope (task 405c; IP fact contract 1.5.0 section 1.12).</b> <c>asset.renewalScope.code</c> is read before anything else.
/// Off, or a code the engine does not know, plans nothing and says so; Monitor only plans the period, its due Task and its grace Task, but no
/// instruction Task, and the standing instruction is not read (the provider decides); Engine-managed plans everything. A missing scope is a
/// missing fact.</para>
/// <para><b>Standing instruction (contract 1.6.0 section 1.12; task 405f).</b> Read for every Engine-managed cycle, whether or not the rule
/// declares an instruction Task type: Do not renew changes the plan of any rule. The period is matched to the levels right, parent, family by its
/// first term: a level with no from-period, or one at or below the term, covers it; otherwise the next level (<c>belowFromPeriod</c>) is asked,
/// at most three; with none left the answer is ASK. The code and the service start date are the covering level's. Pay automatically decides a period
/// due on or after that date, as rolled; before it, and for paid by another channel, somebody is asked. Do not renew decides either way. A level
/// the period needs and the facts do not hold is a missing fact; a level it does not need is not read. The derivation trace names the scope only
/// where it changed the plan, and the levels down to the covering one whenever the instruction is not NONE, also for a rule with no instruction
/// Task type; the service start date only where it was compared.</para>
/// <para><b>Which period.</b> The right's own renewal state (IP fact contract 1.3.0, <c>asset.renewal.*</c>) decides:</para>
/// <list type="number">
/// <item>Never after an abandon: when the Action is about an abandoned outcome (the LAPSE_INSTRUCTED completion), or the latest
/// recorded period was abandoned (<c>lastRecordedPeriod</c> above <c>lastPaidPeriod</c>), nothing is planned, whatever the right's
/// lifecycle (contract 1.3.0 section 3.4 step 7: the right stays In force until the office confirms the lapse).</item>
/// <item>An open period (<c>openPeriodNumber</c>) is planned again (a recalculation; W3 updates the open row and refuses N+1).</item>
/// <item>Otherwise the first period after the last recorded one; with parameter 14a the parent's last paid period counts too.</item>
/// <item>With no renewal history, the first period still payable on the as-of date: its grace end (or due date, without grace),
/// rolled, is on or after the as-of date. A right imported mid-life gets its current period.</item>
/// </list>
/// <para><b>Dates.</b> Every date goes through the date library: the due date and the grace end are rolled with the cycle's roll
/// (parameter 9) at the run's calendar as-of instant; the instruction deadline too. The window opening is computed and not rolled.
/// The grace end and the window opening (statutory periods) count from the origin the cycle states (<c>graceAndWindowFrom</c>,
/// review R4c-3). By default (<c>anchor</c>) from the period's anchor (the base) in one step, with the due offset plus or minus their
/// own period, so the clamp of the due date does not carry over (D-206-1; 37 CFR 1.362(e) anniversaries). With <c>due</c>, from the
/// computed (clamped, unrolled) due date plus or minus the period (15 USC 1059(a): after the end of the period). The instruction deadline (a firm-practice lead time)
/// counts back from the clamped, unrolled due date, so it is never less than the lead before it. With parameter 8 the grace end and
/// the window opening move to the month end like the due date (Helios). A roll outside the calendar's coverage plans nothing (no guessed date).</para>
/// <para><b>Changing this planner.</b> A change that gives some right another plan raises <see cref="RenewalInputsFingerprint.PlannerNumber"/>.
/// <c>RenewalPlannerPairTests</c> fails when the plans of its fixed cases change and the number does not; a change no case shows needs a case.</para>
/// </remarks>
internal static class CyclePlanner
{
    internal const string StageFact = "asset.status.stageCode";
    internal const string GrantFact = "asset.dates.grant";
    internal const string RenewalFact = "asset.renewal";
    internal const string LastRecordedFact = "asset.renewal.lastRecordedPeriod";
    internal const string LastPaidFact = "asset.renewal.lastPaidPeriod";
    internal const string OpenPeriodFact = "asset.renewal.openPeriodNumber";
    internal const string ParentFact = "asset.parent";
    internal const string ParentPaidFact = "asset.parent.lastPaidPeriod";
    internal const string ScopeFact = "asset.renewalScope.code";

    /// <summary>The scope code of a right the engine manages (contract 1.5.0; the default).</summary>
    internal const string ScopeEngineManagedCode = "ENGINE_MANAGED";

    /// <summary>The scope code of a right whose provider decides: tracked, never instructed.</summary>
    internal const string ScopeMonitorOnlyCode = "MONITOR_ONLY";

    /// <summary>The scope code of a right with no renewal planning.</summary>
    internal const string ScopeOffCode = "OFF";

    // A forward roll moves a date over closed days only: never anywhere near a month. Periods whose final day is further before the
    // as-of date are past without rolling them (their years may lie outside the calendar's coverage).
    private const int RollReachDays = 31;

    // The levels of the standing instruction in the order they are asked: right, procedural parent, family (contract 1.6.0: at most three). A
    // document leaves out the levels that hold no instruction, so a position is not a fixed source.
    private static readonly StandingInstructionLevel[] InstructionLevels =
    [
        new(null, "asset.renewalInstruction.code", "asset.renewalInstruction.fromPeriod", "asset.renewalInstruction.serviceStartDate"),
        new(
            "asset.renewalInstruction.belowFromPeriod",
            "asset.renewalInstruction.belowFromPeriod.code",
            "asset.renewalInstruction.belowFromPeriod.fromPeriod",
            "asset.renewalInstruction.belowFromPeriod.serviceStartDate"),
        new(
            "asset.renewalInstruction.belowFromPeriod.belowFromPeriod",
            "asset.renewalInstruction.belowFromPeriod.belowFromPeriod.code",
            "asset.renewalInstruction.belowFromPeriod.belowFromPeriod.fromPeriod",
            "asset.renewalInstruction.belowFromPeriod.belowFromPeriod.serviceStartDate"),
    ];

    internal static CyclePlan Plan(EvaluationContext ctx, ParametersCycleSchedule cycle, FactReader facts)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(cycle);
        ArgumentNullException.ThrowIfNull(facts);
        try
        {
            return PlanCore(ctx, cycle, facts);
        }
        catch (Stop stop)
        {
            return stop.Plan;
        }
        catch (ArgumentException ex)
        {
            return Defect("The cycle cannot be evaluated: " + ex.Message);
        }
        catch (OverflowException)
        {
            return Defect("The cycle's offsets overflow.");
        }
    }

    private static CyclePlan PlanCore(EvaluationContext ctx, ParametersCycleSchedule cycle, FactReader facts)
    {
        var missing = new List<string>();

        // The right's renewal scope, before everything else (contract 1.5.0): Off plans nothing, whatever else is missing or wrong. Read
        // untraced: it is recorded only for Monitor only and a rule with an instruction Task type, the one case it changes (class remarks).
        var untraced = new FactReader(ctx);
        var scope = Text(ScopeFact, untraced, missing);
        if (scope is not null and not ScopeEngineManagedCode and not ScopeMonitorOnlyCode)
        {
            return new CyclePlan { Kind = CyclePlanKind.ScopeOff, Scope = scope };
        }

        var monitorOnly = scope is ScopeMonitorOnlyCode;
        if (monitorOnly && cycle.InstructionTaskType is not null)
        {
            facts.TryRead(ScopeFact, out _);
        }

        if (RuleValidator.ServiceStartRefusal(cycle) is { } refusal)
        {
            return Defect(DiagnosticCodes.CycleServiceStartRefused + ": " + refusal + ". Nothing is planned for the rule."); // a stored rule (task 405i)
        }

        return PlanAccepted(ctx, cycle, facts, untraced, monitorOnly, missing);
    }

    /// <summary>The plan of a rule the planner accepts, for a right whose renewals are planned: everything after the scope and the refusal.</summary>
    private static CyclePlan PlanAccepted(EvaluationContext ctx, ParametersCycleSchedule cycle, FactReader facts, FactReader untraced, bool monitorOnly, List<string> missing)
    {
        if (cycle.Granularity != ParametersCycleGranularity.Right)
        {
            // The fact contract carries the renewal state per right only (1.3.0 renewal.*): a series per design item or class has no
            // state to select its period from (owner question Q-109-6).
            return Defect("A cycle with one series per " + ContentEnumNames.ToSchemaName(cycle.Granularity) + " is not evaluated in R1: the facts carry the renewal state per right only.");
        }

        if (cycle.AccumulatedAtGrant is { Mode: not ParametersCycleAccumulatedMode.ToGrantDate } other)
        {
            return Defect("The accumulated-at-grant mode " + ContentEnumNames.ToSchemaName(other.Mode) + " has no defined evaluation in R1 (owner question Q-109-3).");
        }

        // Parameter 1: the base date.
        var (baseDate, baseFact) = Base(ctx, cycle.Base, facts, missing);

        // Parameter 10: the series starts only at one of the stages.
        var stage = cycle.StartStageCodes.Count > 0 ? Text(StageFact, facts, missing) : null;

        // The right's own renewal state (contract 1.3.0; all null when the right has no renewal row).
        var lastRecorded = Integer(LastRecordedFact, RenewalFact, facts, missing);
        var lastPaid = Integer(LastPaidFact, RenewalFact, facts, missing);
        var open = Integer(OpenPeriodFact, RenewalFact, facts, missing);

        // Parameter 14a: terms paid at the procedural parent count for this right.
        var parentPaid = cycle.InheritPaidTermsFromParent ? Integer(ParentPaidFact, ParentFact, facts, missing) : null;

        // Parameter 5: the stop date of an assetDate stop.
        LocalDate? until = null;
        if (cycle.Until.Kind == ParametersCycleUntilKind.AssetDate)
        {
            var fact = cycle.Until.Fact ?? throw Stop.With(Defect("An assetDate stop names its fact."));
            until = RequiredDate(fact, facts, missing);
        }

        // Parameter 11: the grant date the accumulated terms are payable after.
        var grant = cycle.AccumulatedAtGrant is not null ? RequiredDate(GrantFact, facts, missing) : null;

        // The standing instruction decides whether the instruction Task is created, and Do not renew decides the whole period, so its first level
        // is needed for every rule. Monitor only ignores it: the provider decides. Parameter 14b needs its service start date either way.
        if (!monitorOnly || cycle.PaidOtherChannelBeforeServiceStart)
        {
            var instructionFacts = cycle.InstructionTaskType is not null && !monitorOnly ? facts : untraced;
            Text(InstructionLevels[0].Code, instructionFacts, missing);
            Integer(InstructionLevels[0].FromPeriod, null, instructionFacts, missing);
        }

        if (missing.Count > 0)
        {
            return new CyclePlan { Kind = CyclePlanKind.Missing, Missing = missing.Distinct(StringComparer.Ordinal).ToList() };
        }

        if (stage is not null && !cycle.StartStageCodes.Contains(stage, StringComparer.Ordinal))
        {
            return new CyclePlan { Kind = CyclePlanKind.NotStarted, Stage = stage }; // R4c-7: said, not silent
        }

        // Never raise the next period after an abandon (contract 1.3.0 section 3.4 step 7; IP gap G-2).
        if (ctx.Action.Regarding?.Outcome == ContentCompletionOutcome.Abandoned
            || (lastRecorded is { } recorded && (lastPaid is not { } paid || paid < recorded)))
        {
            return new CyclePlan { Kind = CyclePlanKind.Abandoned };
        }

        var baseTrace = new List<DateTraceStep> { new(DateTraceStep.AnchorOperator, baseFact, null, baseDate) };
        var start = baseDate;
        if (cycle.Base.ShiftDays is { } shift)
        {
            start = DateOperators.ShiftDays(start, shift);
            baseTrace.Add(new DateTraceStep("shiftDays", Diagnostics.Number(shift), null, start));
        }

        var periods = CycleSeries.Build(cycle, start, baseTrace, until, grant, out var defect);
        if (defect is not null)
        {
            return Defect(defect);
        }

        var view = View(ctx, cycle.Roll);
        CyclePeriod? selected;
        if (open is { } openNumber)
        {
            selected = periods.FirstOrDefault(p => p.Contains((int)openNumber))
                ?? throw Stop.With(Defect("The open renewal period " + Diagnostics.Number(openNumber) + " is not a term of this series."));
        }
        else if (Max(lastRecorded, parentPaid) is { } done)
        {
            selected = periods.FirstOrDefault(p => p.FirstTerm > done);
        }
        else
        {
            selected = Current(ctx, cycle, periods, view);
        }

        if (selected is null)
        {
            return new CyclePlan { Kind = CyclePlanKind.SeriesComplete };
        }

        if (cycle.AppliesWhenCycleDate is { } range
            && ((range.From is { } from && selected.Due < from) || (range.To is { } to && selected.Due > to)))
        {
            return new CyclePlan { Kind = CyclePlanKind.OutsideRuleRange }; // another rule (regime) covers this cycle date (legacy G8)
        }

        if (selected.FirstTerm < 1)
        {
            return Defect("The period number " + Diagnostics.Number(selected.FirstTerm) + " cannot be raised: W3 period numbers start at 1.");
        }

        // The instruction of this period. The lower levels are asked for now, not before: only the period says whether they are needed.
        var standing = !monitorOnly || cycle.PaidOtherChannelBeforeServiceStart
            ? InstructionFor(selected.FirstTerm, cycle.PaidOtherChannelBeforeServiceStart, untraced, missing)
            : null;
        if (missing.Count > 0)
        {
            return new CyclePlan { Kind = CyclePlanKind.Missing, Missing = missing };
        }

        var due = Roll(view, selected.Due, selected.Trace, selected);
        CycleDate? graceEnd = null;
        if (cycle.Grace is { } grace)
        {
            var trace = new List<DateTraceStep>(FromDue(cycle) ? selected.Trace : selected.AnchorTrace);
            var end = Statutory(cycle, selected, DatePeriod.Parse(grace.Period.Text), after: true, trace);
            end = EndOfMonth(cycle, end, trace);
            graceEnd = Roll(view, end, trace, selected);
        }

        LocalDate? windowOpen = null;
        if (cycle.WindowOpenBefore is { } before)
        {
            windowOpen = Statutory(cycle, selected, DatePeriod.Parse(before.Text), after: false, null);
            windowOpen = cycle.EndOfMonth ? DateOperators.EndOfMonth(windowOpen.Value) : windowOpen;
        }

        // Parameter 14b, reached only once its refusal is lifted: due before the covering level's service start, unless the period is not renewed.
        var paidOtherChannel = cycle.PaidOtherChannelBeforeServiceStart && standing!.IsBeforeServiceStart(due.Rolled)
            && (monitorOnly || standing.Decision != RenewalStandingDecision.DoNotRenew);

        CycleDate? instruction = null;
        if (cycle.InstructionLead is { } lead && !paidOtherChannel)
        {
            // Unlike the grace end and the window opening (statutory periods counted from the base anniversary), the instruction
            // lead is firm practice: a lead time before the due date itself. It counts from the clamped, unrolled due date, so it is
            // never later than the lead before it (31 August 2019 grant, period 2: due 2027-02-28, 1 month lead: 2027-01-28, not 01-31).
            var trace = new List<DateTraceStep>(selected.Trace);
            var period = DatePeriod.Parse(lead.Text);
            var deadline = DateOperators.Minus(selected.Due, period);
            trace.Add(new DateTraceStep("minus", period.ToString(), null, deadline));
            instruction = Roll(view, deadline, trace, selected);
        }

        var plan = new CyclePlan
        {
            Kind = CyclePlanKind.Planned,
            Period = selected,
            BaseDate = start,
            BaseFact = baseFact,
            Due = due,
            GraceEnd = graceEnd,
            WindowOpen = windowOpen,
            Instruction = instruction,
            InstructionTask = cycle.InstructionTaskType is not null && instruction is not null && !monitorOnly && !standing!.Decides(due.Rolled),
            Standing = monitorOnly ? null : standing,
            PaidOtherChannel = paidOtherChannel,
            Calendar = view?.Name,
        };
        TraceInstruction(plan, standing, cycle, facts);
        return plan;
    }

    /// <summary>
    /// The standing instruction for the period whose first term is <paramref name="period"/> (contract 1.6.0 section 1.12): from the first level
    /// down to the one that covers it. <paramref name="needsServiceStart"/>: the caller compares the service start whatever the code; otherwise
    /// only Pay automatically needs it. A fact that is needed and not there is added to <paramref name="missing"/>, and the answer is not to be used.
    /// </summary>
    private static StandingInstruction InstructionFor(int period, bool needsServiceStart, FactReader facts, List<string> missing)
    {
        var walked = new List<string>();
        foreach (var level in InstructionLevels)
        {
            if (level.Holder is { } holder)
            {
                if (facts.TryRead(holder, out var held) && held.Kind == FactKind.Null)
                {
                    walked.Add(holder);
                    break; // no further level: the periods before the last from-period are the default's
                }

                if (!facts.TryRead(level.Code, out _))
                {
                    missing.Add(holder); // the level is needed and the facts do not hold it: never read as ASK
                    break;
                }
            }

            var code = Text(level.Code, facts, missing);
            var from = Integer(level.FromPeriod, null, facts, missing);
            walked.Add(level.Code);
            walked.Add(level.FromPeriod);
            if (missing.Count > 0)
            {
                break;
            }

            if (from > period)
            {
                continue;
            }

            // Elsewhere the date decides nothing, so its absence is not a missing fact.
            var needed = needsServiceStart || code == RenewalStandingDecision.PayAuto;
            return new StandingInstruction
            {
                Level = level,
                Code = code!,
                FromPeriod = from,
                ServiceStart = OptionalDate(level.ServiceStart, facts, needed ? missing : []),
                Walked = walked,
            };
        }

        return new StandingInstruction { Walked = walked };
    }

    /// <summary>
    /// Names in the trace the level the standing instruction rests on: whenever <see cref="CyclePlan.StandingDecision"/> is not NONE, where the
    /// instruction decided whether somebody is asked (a rule with an instruction Task type), and in a period paid by another channel. The service
    /// start date only when it was compared: for Pay automatically, whether or not the rule asks somebody, and for parameter 14b.
    /// </summary>
    private static void TraceInstruction(CyclePlan plan, StandingInstruction? standing, ParametersCycleSchedule cycle, FactReader facts)
    {
        var decidesTask = plan.Standing is not null && cycle.InstructionTaskType is not null;
        var stands = plan.StandingDecision != RenewalStandingDecision.None;
        if (standing is null || !(stands || decidesTask || plan.PaidOtherChannel))
        {
            return;
        }

        foreach (var name in standing.Walked)
        {
            facts.TryRead(name, out _);
        }

        if (standing is { Level: { } level, ServiceStart: not null }
            && (plan.PaidOtherChannel || plan.StandingDecision == RenewalStandingDecision.PayAuto))
        {
            facts.TryRead(level.ServiceStart, out _);
        }
    }

    /// <summary>
    /// The service start date of the level that covers the period, as the renewal's own trace names it (<see cref="TraceInstruction"/>); null when the
    /// trace names none. The level is found as the planner finds it, so a fact the trace holds for another reason is not taken for it.
    /// </summary>
    internal static LocalDate? TracedServiceStart(RaiseRenewalIntent renewal)
    {
        ArgumentNullException.ThrowIfNull(renewal);
        string? Traced(string name) => renewal.Trace.Facts.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal))?.Value;
        var covering = InstructionLevels.FirstOrDefault(level => Traced(level.Code) is not null
            && !(long.TryParse(Traced(level.FromPeriod), NumberStyles.None, CultureInfo.InvariantCulture, out var from) && from > renewal.PeriodNumber));
        return covering is not null && Traced(covering.ServiceStart) is { } text && LocalDatePattern.Iso.Parse(text) is { Success: true } date ? date.Value : null;
    }

    /// <summary>With no renewal history: the first period whose final day (grace end, else due date), rolled, is not before the as-of date.</summary>
    private static CyclePeriod? Current(EvaluationContext ctx, ParametersCycleSchedule cycle, IReadOnlyList<CyclePeriod> periods, Roller? view)
    {
        var grace = cycle.Grace is { } g ? DatePeriod.Parse(g.Period.Text) : null;
        var reach = DateOperators.Minus(ctx.AsOf, DatePeriod.FromDays(RollReachDays));
        foreach (var period in periods)
        {
            var final = grace is null ? period.Due : Statutory(cycle, period, grace, after: true, null);
            final = cycle.EndOfMonth && grace is not null ? DateOperators.EndOfMonth(final) : final;
            if (final >= ctx.AsOf)
            {
                return period;
            }

            if (view is not null && final >= reach && Roll(view, final, [], period).Rolled >= ctx.AsOf)
            {
                return period;
            }
        }

        return null;
    }

    private static (LocalDate Date, string Fact) Base(EvaluationContext ctx, ParametersCycleBase cycleBase, FactReader facts, List<string> missing)
    {
        switch (cycleBase.Kind)
        {
            case ParametersCycleBaseKind.ActionBaseDate:
                facts.Record(FactReader.ActionBaseDate, Diagnostics.Iso(ctx.Action.BaseDate));
                return (ctx.Action.BaseDate, FactReader.ActionBaseDate);

            case ParametersCycleBaseKind.AssetDate:
                var fact = cycleBase.Fact ?? throw Stop.With(Defect("An assetDate base names its fact."));
                return (RequiredDate(fact, facts, missing) ?? default, fact);

            default:
                var first = cycleBase.Fact ?? throw Stop.With(Defect("A firstNonEmpty base names its fact."));
                var orElse = cycleBase.OrElse ?? throw Stop.With(Defect("A firstNonEmpty base names its orElse fact."));
                var probe = new List<string>();
                if (OptionalDate(first, facts, probe) is { } firstDate)
                {
                    return (firstDate, first);
                }

                var fallback = OptionalDate(orElse, facts, probe);
                if (fallback is { } orElseDate)
                {
                    return (orElseDate, orElse);
                }

                missing.Add(first);
                missing.Add(orElse);
                return (default, first);
        }
    }

    private static Roller? View(EvaluationContext ctx, ParametersCycleRoll roll)
    {
        if (roll.Mode == ParametersCycleRollMode.None)
        {
            return null;
        }

        var calendarId = roll.Calendar ?? throw Stop.With(Defect("A forward or backward roll names its calendar."));
        if (ctx.Calendars?.Find(calendarId) is null)
        {
            throw Stop.With(Defect("The calendar " + calendarId + " is not in the release."));
        }

        var mode = roll.Mode == ParametersCycleRollMode.Backward ? RuleRollMode.Backward : RuleRollMode.Forward;
        return new Roller(ctx.Calendars.AsOf(calendarId, ctx.CalendarKnownAt), mode);
    }

    private static CycleDate Roll(Roller? view, LocalDate computed, IReadOnlyList<DateTraceStep> trace, CyclePeriod period)
    {
        if (view is null)
        {
            return new CycleDate(computed, computed, RollReason.NotRolled, trace);
        }

        var result = view.View.Roll(computed, view.Mode);
        if (result.Rolled is not { } rolled)
        {
            throw Stop.With(new CyclePlan
            {
                Kind = CyclePlanKind.OutsideCoverage,
                Period = period,
                UnrolledDate = computed,
                OutsideOn = result.Reason.OutsideCoverageOn,
                OutsideCalendar = view.Name,
            });
        }

        var steps = new List<DateTraceStep>(trace);
        if (result.Reason.Moved)
        {
            steps.Add(new DateTraceStep(DateTraceStep.RollOperator, result.Reason.Mode == RuleRollMode.Backward ? "backward" : "forward", null, rolled, null, result.Reason));
        }

        return new CycleDate(computed, rolled, result.Reason, steps);
    }

    /// <summary>True when the cycle counts its grace end and window opening from the due date (R4c-3); absent means the anchor.</summary>
    private static bool FromDue(ParametersCycleSchedule cycle) => cycle.GraceAndWindowFrom == ParametersCycleDateOrigin.Due;

    /// <summary>
    /// A statutory date of the period (grace end, window opening) at <paramref name="shift"/> after or before it, from the origin the
    /// cycle states (<see cref="ParametersCycleSchedule.GraceAndWindowFrom"/>, review R4c-3): the period's computed (clamped, unrolled)
    /// due date, or by default the anchor in one step (<see cref="FromAnchor"/>).
    /// </summary>
    private static LocalDate Statutory(ParametersCycleSchedule cycle, CyclePeriod period, DatePeriod shift, bool after, List<DateTraceStep>? trace)
    {
        if (!FromDue(cycle))
        {
            return FromAnchor(period, shift, after, trace);
        }

        var result = after ? DateOperators.Plus(period.Due, shift) : DateOperators.Minus(period.Due, shift);
        trace?.Add(new DateTraceStep(after ? "plus" : "minus", shift.ToString(), null, result));
        return result;
    }

    /// <summary>
    /// A date of the period at <paramref name="shift"/> after (grace end) or before (window opening) its due
    /// offset, counted from the period's anchor in one step: anchor + (due offset ± shift), months then days, like
    /// <see cref="DateOperators.Plus"/>. Chaining from the due date would carry its month-end clamp into this date (D-206-1:
    /// 31 December + 7 years 6 months = 30 June, + 6 months = 30 December instead of 31 December).
    /// </summary>
    /// <remarks>
    /// It equals the unrolled due date ± <paramref name="shift"/> only when no month clamps and it is not the case that the due offset
    /// carries days while the shift carries months: one step adds all the months before any days, so such a pair differs from chaining
    /// even with no clamp (review R4c-5: due offset P1M10D, grace P1M, base 2020-01-25: one step
    /// 2020-04-04, the due date 2020-03-06 plus a month 2020-04-06). The validator rejects that combination on a cycle that counts from
    /// the anchor (RV067).
    /// </remarks>
    private static LocalDate FromAnchor(CyclePeriod period, DatePeriod shift, bool after, List<DateTraceStep>? trace)
    {
        var sign = after ? 1 : -1;
        var months = checked(period.OffsetMonths + (sign * shift.TotalMonths));
        var days = checked(period.OffsetDays + (sign * shift.TotalDays));

        // One plus or minus step when both parts go the same way; otherwise the months, then the days.
        if (Math.Sign(months) * Math.Sign(days) >= 0)
        {
            return Step(period.Anchor, months, days, trace);
        }

        return Step(Step(period.Anchor, months, 0, trace), 0, days, trace);
    }

    /// <summary>The date moved by <paramref name="months"/> and <paramref name="days"/>, both of one sign (or zero), as one traced step.</summary>
    private static LocalDate Step(LocalDate date, int months, int days, List<DateTraceStep>? trace)
    {
        if (months == 0 && days == 0)
        {
            return date;
        }

        var forward = months > 0 || days > 0;
        var text = CycleSeries.Text(Math.Abs(months), Math.Abs(days));
        var period = DatePeriod.Parse(text);
        var result = forward ? DateOperators.Plus(date, period) : DateOperators.Minus(date, period);
        trace?.Add(new DateTraceStep(forward ? "plus" : "minus", text, null, result));
        return result;
    }

    private static LocalDate EndOfMonth(ParametersCycleSchedule cycle, LocalDate date, List<DateTraceStep> trace)
    {
        if (!cycle.EndOfMonth)
        {
            return date;
        }

        var end = DateOperators.EndOfMonth(date);
        trace.Add(new DateTraceStep("endOfMonth", null, null, end));
        return end;
    }

    private static long? Max(long? a, long? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

    /// <summary>A date fact a rule needs: absent or null is missing (task 011 README, null semantics).</summary>
    private static LocalDate? RequiredDate(string fact, FactReader facts, List<string> missing)
    {
        if (!facts.TryRead(fact, out var value) || value.Kind == FactKind.Null)
        {
            missing.Add(fact);
            return null;
        }

        return value.Date ?? throw Stop.With(Defect("The fact " + fact + " is not a date."));
    }

    /// <summary>A date fact whose null means "none" (a service start, the first of firstNonEmpty); absent is missing.</summary>
    private static LocalDate? OptionalDate(string fact, FactReader facts, List<string> missing)
    {
        if (!facts.TryRead(fact, out var value))
        {
            missing.Add(fact);
            return null;
        }

        return value.Kind switch
        {
            FactKind.Null => null,
            FactKind.Date => value.Date,
            _ => throw Stop.With(Defect("The fact " + fact + " is not a date.")),
        };
    }

    private static string? Text(string fact, FactReader facts, List<string> missing)
    {
        if (!facts.TryRead(fact, out var value) || value.Kind == FactKind.Null)
        {
            missing.Add(fact);
            return null;
        }

        return value.Text ?? throw Stop.With(Defect("The fact " + fact + " is not a code."));
    }

    /// <summary>
    /// An integer fact whose null means "none". Absent is missing, unless the object that holds it is present as null (contract 1.3.0:
    /// "all null when the right has no renewal row"; a right with no parent has <c>parent: null</c>).
    /// </summary>
    private static long? Integer(string fact, string? holder, FactReader facts, List<string> missing)
    {
        if (!facts.TryRead(fact, out var value))
        {
            if (holder is not null && facts.TryRead(holder, out var held) && held.Kind == FactKind.Null)
            {
                return null;
            }

            missing.Add(fact);
            return null;
        }

        return value.Kind switch
        {
            FactKind.Null => null,
            FactKind.Integer => value.Integer,
            _ => throw Stop.With(Defect("The fact " + fact + " is not an integer.")),
        };
    }

    private static CyclePlan Defect(string message) => new() { Kind = CyclePlanKind.Defect, Defect = message };

    /// <summary>The calendar view a cycle rolls on and the direction (parameter 9).</summary>
    private sealed class Roller(CalendarView view, RuleRollMode mode)
    {
        internal CalendarView View { get; } = view;

        internal RuleRollMode Mode { get; } = mode;

        internal string Name => View.Calendar.CalendarId + " " + View.Calendar.CalendarVersion;
    }

    // Internal control flow of one plan; never leaves Plan.
    private sealed class Stop(CyclePlan plan) : Exception("cycle plan stopped")
    {
        internal CyclePlan Plan { get; } = plan;

        internal static Stop With(CyclePlan plan) => new(plan);
    }
}
