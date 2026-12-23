using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;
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

    /// <summary>
    /// The standing instruction that decides this period (<c>PAY_AUTO</c>, <c>DO_NOT_RENEW</c>, <c>PAID_OTHER_CHANNEL</c>), or null when none
    /// does: ASK, a period below the instruction's first period, or a right whose provider decides (Monitor only).
    /// </summary>
    internal string? StandingCode { get; init; }

    /// <summary>
    /// The client's standing instruction is not to renew this period (task 405c, owner 2026-12-19): its only Task is the closed do-not-pay
    /// record. A period paid by another channel is not one (parameter 14b goes first: there is nothing to decide).
    /// </summary>
    internal bool DoNotRenew => !PaidOtherChannel && string.Equals(StandingCode, CyclePlanner.DoNotRenewCode, StringComparison.Ordinal);

    /// <summary>The period is due before the renewal service start date: W3 records it as paid by another channel (parameter 14b).</summary>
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
/// <para><b>Standing instruction.</b> Read for every Engine-managed cycle, whether or not the rule declares an instruction Task type: Do not
/// renew changes the plan of any rule. For a rule with no instruction Task type, neither the scope nor the instruction is in the derivation
/// trace unless Do not renew decided the plan, so every other plan of it, Monitor only included, is byte for byte the one planned before task
/// 405c. For a rule that declares one, the trace names Monitor only, which takes the instruction Task away, in place of the instruction.</para>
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
    internal const string ServiceStartFact = "asset.renewalInstruction.serviceStartDate";
    internal const string InstructionCodeFact = "asset.renewalInstruction.code";
    internal const string InstructionFromFact = "asset.renewalInstruction.fromPeriod";
    internal const string ScopeFact = "asset.renewalScope.code";

    /// <summary>The scope code of a right the engine manages (contract 1.5.0; the default).</summary>
    internal const string ScopeEngineManagedCode = "ENGINE_MANAGED";

    /// <summary>The scope code of a right whose provider decides: tracked, never instructed.</summary>
    internal const string ScopeMonitorOnlyCode = "MONITOR_ONLY";

    /// <summary>The scope code of a right with no renewal planning.</summary>
    internal const string ScopeOffCode = "OFF";

    /// <summary>The standing instruction not to renew.</summary>
    internal const string DoNotRenewCode = "DO_NOT_RENEW";

    // A forward roll moves a date over closed days only: never anywhere near a month. Periods whose final day is further before the
    // as-of date are past without rolling them (their years may lie outside the calendar's coverage).
    private const int RollReachDays = 31;

    // Standing instructions that decide a period without an instruction Task (contract 1.2.0: "creates no instruction task").
    private static readonly HashSet<string> StandingDecisions = new(StringComparer.Ordinal) { "PAY_AUTO", DoNotRenewCode, "PAID_OTHER_CHANNEL" };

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

        // Parameter 14b: the renewal service start date (null: none). Reached only once the refusal above is lifted.
        var serviceStart = cycle.PaidOtherChannelBeforeServiceStart ? OptionalDate(ServiceStartFact, facts, missing) : null;

        // The standing instruction decides whether the instruction Task is created, and Do not renew decides the whole period, so it is read
        // for every rule. Monitor only ignores it: the provider decides.
        string? instructionCode = null;
        long? instructionFrom = null;
        if (!monitorOnly)
        {
            var instructionFacts = cycle.InstructionTaskType is not null ? facts : untraced;
            instructionCode = Text(InstructionCodeFact, instructionFacts, missing);
            instructionFrom = Integer(InstructionFromFact, null, instructionFacts, missing);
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

        var paidOtherChannel = serviceStart is { } serviceDate && selected.Due < serviceDate;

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

        var decidedByStanding = instructionCode is not null && StandingDecisions.Contains(instructionCode)
            && (instructionFrom is not { } fromPeriod || selected.FirstTerm >= fromPeriod);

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
            InstructionTask = cycle.InstructionTaskType is not null && instruction is not null && !decidedByStanding && !monitorOnly,
            StandingCode = decidedByStanding ? instructionCode : null,
            PaidOtherChannel = paidOtherChannel,
            Calendar = view?.Name,
        };
        if (plan.DoNotRenew)
        {
            // It decided the plan, so the trace names it (already read there when the rule declares an instruction Task type).
            facts.TryRead(InstructionCodeFact, out _);
            facts.TryRead(InstructionFromFact, out _);
        }

        return plan;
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
