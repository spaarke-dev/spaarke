using NodaTime;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Tests.Explanation;

/// <summary>
/// The inputs of the snapshot tests: one case for every operator (and every anchor kind and variant), every kind of match test, every
/// outcome type, every trace operator and every intent kind. Built in code, with fixed dates, so a snapshot depends on nothing but the
/// renderer. The coverage tests (<c>ExplanationCoverageTests</c>) fail when a type is added to the model without a case here.
/// </summary>
internal static class ExplanationCases
{
    internal static readonly IReadOnlyDictionary<string, RuleStep> Steps = new SortedDictionary<string, RuleStep>(StringComparer.Ordinal)
    {
        ["anchor.actionBaseDate"] = new AnchorStep { Kind = RuleDateRefKind.ActionBaseDate },
        ["anchor.assetDate"] = new AnchorStep { Kind = RuleDateRefKind.AssetDate, Fact = "asset.dates.filing" },
        ["anchor.firstNonEmpty"] = new AnchorStep { Kind = RuleDateRefKind.FirstNonEmpty, Fact = "asset.dates.priority", OrElse = "asset.dates.filing" },
        ["anchor.memberDate-due-computed"] = new AnchorStep { Kind = RuleDateRefKind.MemberDate, Member = "ssp", Date = RuleMemberDateKind.Due, Basis = RuleDateBasis.Computed },
        ["anchor.memberDate-due-rolled"] = new AnchorStep { Kind = RuleDateRefKind.MemberDate, Member = "ssp", Date = RuleMemberDateKind.Due, Basis = RuleDateBasis.Rolled },
        ["anchor.memberDate-completion"] = new AnchorStep { Kind = RuleDateRefKind.MemberDate, Member = "ssp", Date = RuleMemberDateKind.Completion },
        ["anchor.linkDate"] = new AnchorStep { Kind = RuleDateRefKind.LinkDate, LinkTypeCode = "PCT_PARENT", Select = RuleLinkSelect.Earliest },
        ["anchor.ruleOutput"] = new AnchorStep { Kind = RuleDateRefKind.RuleOutput, RuleKey = "XX-ORG-INTERNAL-TARGET", Member = "target", Basis = RuleDateBasis.Rolled },
        ["anchor.actionFactDate-reserved"] = new AnchorStep { Kind = RuleDateRefKind.ActionFactDate },
        ["plus.period"] = new PlusStep { Period = "P3M" },
        ["plus.period-years-months"] = new PlusStep { Period = "P1Y6M" },
        ["plus.period-days"] = new PlusStep { Period = "P14D" },
        ["plus.param"] = new PlusStep { Param = "HAGUE.REFUSAL_PERIOD" },
        ["minus.period"] = new MinusStep { Period = "P1M" },
        ["minus.param"] = new MinusStep { Param = "PCT.NATIONAL_PHASE_PERIOD" },
        ["graceAfter.period"] = new GraceAfterStep { Period = "P6M" },
        ["graceAfter.param"] = new GraceAfterStep { Param = "GRACE.PERIOD" },
        ["shiftDays.earlier"] = new ShiftDaysStep { Days = -1 },
        ["shiftDays.later"] = new ShiftDaysStep { Days = 2 },
        ["endOfMonth"] = new EndOfMonthStep(),
        ["anniversary.feb28"] = new AnniversaryStep { Of = "asset.dates.filing", Strict = true, LeapDay = RuleLeapDay.Feb28 },
        ["anniversary.mar1"] = new AnniversaryStep { Of = "asset.dates.filing", Strict = false, LeapDay = RuleLeapDay.Mar1 },
        ["earliestOf.assetDate-ignore"] = new EarliestOfStep { Kind = RuleDateRefKind.AssetDate, Fact = "asset.dates.expiry", WhenNull = RuleWhenNull.Ignore },
        ["earliestOf.offset-cannotEvaluate"] = new EarliestOfStep { Kind = RuleDateRefKind.ActionBaseDate, Sign = RuleSign.Plus, Period = "P1Y", WhenNull = RuleWhenNull.CannotEvaluate },
        ["latestOf.linkDate-offset"] = new LatestOfStep { Kind = RuleDateRefKind.LinkDate, LinkTypeCode = "PCT_PARENT", Select = RuleLinkSelect.Earliest, Sign = RuleSign.Plus, Period = "P6M", WhenNull = RuleWhenNull.CannotEvaluate },
        ["latestOf.param-minus"] = new LatestOfStep { Kind = RuleDateRefKind.AssetDate, Fact = "asset.dates.filing", Sign = RuleSign.Minus, Param = "BAR.OFFSET", WhenNull = RuleWhenNull.Ignore },
        ["cap.actionBaseDate"] = new CapStep { Kind = RuleDateRefKind.ActionBaseDate, WhenNull = RuleWhenNull.CannotEvaluate },
        ["cap.memberDate"] = new CapStep { Kind = RuleDateRefKind.MemberDate, Member = "bar", Date = RuleMemberDateKind.Due, Basis = RuleDateBasis.Computed, WhenNull = RuleWhenNull.Ignore },
        ["window.before-anchor"] = new WindowStep { Edge = RuleWindowEdge.Open, Sign = RuleSign.Minus, Period = "P6M", From = RuleWindowFrom.Anchor },
        ["window.after-value"] = new WindowStep { Edge = RuleWindowEdge.Open, Sign = RuleSign.Plus, Param = "WINDOW.OFFSET", From = RuleWindowFrom.Value },
        ["roll.forward"] = new RollStep { Mode = RuleRollMode.Forward, Calendar = "USPTO" },
        ["roll.backward"] = new RollStep { Mode = RuleRollMode.Backward, Calendar = "EPO" },
        ["roll.none"] = new RollStep { Mode = RuleRollMode.None },
        ["notificationFiction"] = new NotificationFictionStep { Fiction = "EPO.R126", Calendar = "EPO" },
        ["reserved.plusBusinessDays"] = new ReservedPlusBusinessDaysStep(),
        ["reserved.nextFixedDate"] = new ReservedNextFixedDateStep(),
        ["reserved.statedPeriod"] = new ReservedStatedPeriodStep(),
    };

    internal static readonly IReadOnlyDictionary<string, RuleTest> Tests = new SortedDictionary<string, RuleTest>(StringComparer.Ordinal)
    {
        ["in.codes"] = new InTest { Attr = "asset.ipType", Values = [RuleTestValue.FromText("PATENT"), RuleTestValue.FromText("DESIGN")] },
        ["in.integers"] = new InTest { Attr = "asset.claimCount", Values = [RuleTestValue.FromInteger(1), RuleTestValue.FromInteger(20)] },
        ["notIn.matchesNull"] = new NotInTest { Attr = "asset.parent.routeCode", Values = [RuleTestValue.FromText("PCT_INTL")], MatchesNull = true },
        ["notIn.doesNotMatchNull"] = new NotInTest { Attr = "asset.parent.routeCode", Values = [RuleTestValue.FromText("PCT_INTL")], MatchesNull = false },
        ["bool.true"] = new BoolTest { Attr = "derived.isSmallEntity", Value = true },
        ["bool.false"] = new BoolTest { Attr = "derived.isSmallEntity", Value = false },
        ["isNull.true"] = new IsNullTest { Attr = "asset.parent.routeCode", Value = true },
        ["isNull.false"] = new IsNullTest { Attr = "asset.parent.routeCode", Value = false },
        ["range.integers-inclusive"] = new RangeTest { Attr = "asset.claimCount", Min = RuleBound.FromInteger(1), Max = RuleBound.FromInteger(15), MinInclusive = true, MaxInclusive = true },
        ["range.integers-exclusive"] = new RangeTest { Attr = "asset.claimCount", Min = RuleBound.FromInteger(1), Max = RuleBound.FromInteger(15), MinInclusive = false, MaxInclusive = false },
        ["range.date-min-only"] = new RangeTest { Attr = "asset.dates.filing", Min = RuleBound.FromDate(new LocalDate(1995, 6, 8)), MinInclusive = true },
        ["range.date-max-only"] = new RangeTest { Attr = "asset.dates.filing", Max = RuleBound.FromDate(new LocalDate(2013, 3, 15)), MaxInclusive = false },
        ["range.inclusivity-not-stated"] = new RangeTest { Attr = "asset.claimCount", Min = RuleBound.FromInteger(3) },
    };

    internal static readonly IReadOnlyDictionary<string, RuleOutcome> Outcomes = new SortedDictionary<string, RuleOutcome>(StringComparer.Ordinal)
    {
        ["CreateEvent"] = new CreateEventOutcome { Gate = ContentGate.Auto, EventKind = RuleEventKind.SystemAction, ActionTypeCode = "SYS.HAGUE.REFUSAL_PERIOD.LAPSED" },
        ["CloseEvent"] = new CloseEventOutcome { Gate = ContentGate.Confirm, TaskTypes = ["PAT.RESP.OA", "PAT.RESP.OA.INTERNAL"], CloseOutcome = ContentCompletionOutcome.Completed },
        ["SupersedeEvent"] = new SupersedeEventOutcome { Gate = ContentGate.Confirm, TaskTypes = ["PAT.RESP.OA"] },
        ["UpdateField.code"] = new UpdateFieldOutcome { Gate = ContentGate.Confirm, Field = "asset.status.stageCode", ValueKind = RuleValueKind.Code, Value = RuleOutcomeValue.FromText("GRANTED") },
        ["UpdateField.boolean"] = new UpdateFieldOutcome { Gate = ContentGate.Auto, Field = "asset.flags.hasParent", ValueKind = RuleValueKind.Boolean, Value = RuleOutcomeValue.FromBoolean(true) },
        ["UpdateField.integer"] = new UpdateFieldOutcome { Gate = ContentGate.Auto, Field = "asset.counts.priorities", ValueKind = RuleValueKind.Integer, Value = RuleOutcomeValue.FromInteger(3) },
        ["UpdateField.date"] = new UpdateFieldOutcome
        {
            Gate = ContentGate.Confirm,
            Field = "asset.dates.expiry",
            ValueKind = RuleValueKind.Date,
            Formula =
            [
                new AnchorStep { Kind = RuleDateRefKind.AssetDate, Fact = "asset.dates.filing" },
                new PlusStep { Period = "P20Y" },
                new RollStep { Mode = RuleRollMode.None },
            ],
        },
        ["CreateRecord"] = new CreateRecordOutcome { Gate = ContentGate.Confirm, RecordKind = "ip.right", FilingTypeCode = "US-PAT-CON", Relation = "continuation" },
        ["CreateRecord.no-filing-type"] = new CreateRecordOutcome { Gate = ContentGate.Confirm, RecordKind = "ip.right", Relation = "continuation" },
        ["CreateFamilyMembers"] = new CreateFamilyMembersOutcome
        {
            Gate = ContentGate.Confirm,
            Purpose = "pct-national-entry",
            MemberSource = "action.designatedOffices",
            MemberKey = RuleFamilyMemberKey.Office,
            FilingTypeCode = "XX-PAT-NP",
            FilingTypeOverrides = [new RuleFilingTypeOverride { Office = "EP", FilingTypeCode = "EP-PAT-RP" }],
            Relation = "national-phase",
        },
        ["CreateFamilyMembers.no-overrides"] = new CreateFamilyMembersOutcome
        {
            Gate = ContentGate.Confirm,
            Purpose = "divisional",
            MemberSource = "action.designNumbers",
            MemberKey = RuleFamilyMemberKey.DesignNumber,
            FilingTypeCode = "XX-DES-DIV",
            Relation = "divisional",
        },
        ["Notify.inApp"] = new NotifyOutcome { Gate = ContentGate.Auto, Template = "PAT-GRANT-INTERNAL", RecipientRole = "assignedAttorney1", Channel = RuleNotifyChannel.InApp },
        ["Notify.digest"] = new NotifyOutcome { Gate = ContentGate.Auto, Template = "PAT-GRANT-INTERNAL", RecipientRole = "assignedParalegal1", Channel = RuleNotifyChannel.Digest },
        ["Email.external"] = new EmailOutcome { Gate = ContentGate.Draft, Template = "PAT-GRANT-CLIENT", RecipientRole = "assignedToExternal", External = true },
        ["Email.internal"] = new EmailOutcome { Gate = ContentGate.Draft, Template = "PAT-GRANT-INTERNAL", RecipientRole = "assignedAttorney1", External = false },
        ["reserved.UpdateRecordFamily"] = new ReservedUpdateRecordFamilyOutcome(),
        ["reserved.CalendarEntry"] = new ReservedCalendarEntryOutcome(),
        ["reserved.CreateTodo"] = new ReservedCreateTodoOutcome(),
    };

    /// <summary>
    /// One trace step per operator the date library writes (<c>DateChain</c>) and the two it does not write yet (roll and
    /// notificationFiction, task 104), with the argument text each writes, plus the variants that change the sentence.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, TraceStep> TraceSteps = new SortedDictionary<string, TraceStep>(StringComparer.Ordinal)
    {
        ["anchor"] = Step("anchor", "action.baseDate", "mailed", new LocalDate(2026, 11, 30)),
        ["anchor.missing"] = Step("anchor", "action.baseDate|asset.dates.filing", null, null),
        ["plus"] = Step("plus", "P3M", null, new LocalDate(2027, 2, 28)),
        ["plus.years-months-saved"] = Step("plus", "P1Y6M", "tier1", new LocalDate(2028, 5, 30)),
        ["minus"] = Step("minus", "P14D", null, new LocalDate(2027, 2, 14)),
        ["graceAfter"] = Step("graceAfter", "P6M", "graceEnd", new LocalDate(2027, 8, 31)),
        ["shiftDays.earlier"] = Step("shiftDays", "-1", null, new LocalDate(2027, 2, 27)),
        ["shiftDays.later"] = Step("shiftDays", "2", null, new LocalDate(2027, 3, 2)),
        ["endOfMonth"] = Step("endOfMonth", null, null, new LocalDate(2026, 9, 30)),
        ["anniversary"] = Step("anniversary", "8", null, new LocalDate(2026, 9, 5)),
        ["anniversary.mar1"] = Step("anniversary", "4 leapDay=mar1", null, new LocalDate(2027, 3, 1)),
        ["earliestOf"] = Step("earliestOf", "a,b,c", null, new LocalDate(2027, 1, 15)),
        ["latestOf"] = Step("latestOf", "a,b", null, new LocalDate(2027, 3, 15)),
        ["cap"] = Step("cap", "bar", null, new LocalDate(2027, 5, 31)),
        ["window"] = Step("window", "open..due", "due", new LocalDate(2027, 2, 15)),
        ["roll.forward"] = Step("roll", "forward USPTO 2027.1", null, new LocalDate(2027, 3, 1)),
        ["roll.backward"] = Step("roll", "backward EPO 2027.1", null, new LocalDate(2027, 2, 26)),
        ["roll.none"] = Step("roll", "none", null, new LocalDate(2027, 2, 28)),
        ["roll.unreadable-argument"] = Step("roll", "by hand", null, new LocalDate(2027, 3, 1)),
        ["notificationFiction"] = Step("notificationFiction", "EPO.R126", null, new LocalDate(2027, 3, 8)),
        ["unknown-operator"] = Step("futureOperator", "x", null, new LocalDate(2027, 3, 8)),
    };

    private static TraceStep Step(string op, string? argument, string? savedAs, LocalDate? value) =>
        new() { Operator = op, Argument = argument, SavedAs = savedAs, Value = value };

    /// <summary>The valid rule examples of the schema folder, by file name without the extension.</summary>
    internal static IEnumerable<string> RuleExampleNames() =>
        Model.RuleTestContent.RuleExamples("valid").Select(file => Path.GetFileNameWithoutExtension(file));
}
