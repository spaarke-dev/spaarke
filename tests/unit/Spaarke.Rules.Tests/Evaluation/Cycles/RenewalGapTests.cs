using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Timeline;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.RenewalFixtures;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// Tasks 405ak and 405al, review: a fee that is or may be owed is never left out without a word. The rights are European patents, over the authored
/// drafts, in both ways a renewal is worked out: the answer of the daily check and the evaluation of the recorded grant.
/// </summary>
public sealed class RenewalGapTests
{
    private const string Grant = "asset.dates.grant";
    private const string Open = "asset.renewal.openPeriodNumber";
    private const string FirstType = IpFactDocument.FirstApplicationFilingTypeFact;
    private const string FirstDate = IpFactDocument.FirstApplicationFilingDateFact;
    private const string GrantRecorded = "ASSET.GRANT.RECORDED";
    private const string FeePaid = "COMPLETION.PAY_ANNUAL_MAINTENANCE_FEE";

    private static readonly Lazy<IReadOnlyList<JsonObject>> Drafts = new(() =>
        EveryRenewalRule().Where(r => r.Where.Contains("authored", StringComparison.Ordinal)).Select(r => r.Rule).ToList());

    /// <summary>The national part of a European patent; for EP, its unitary patent. Counted from the European application's filing date.</summary>
    private static Dictionary<string, FactValue> Part(string office, string filed, string? grant) => Patent(grant).Without("asset.parent")
        .With("asset.office.st3Code", office).With("asset.filingType.code", office == "EP" ? "EP-PAT-UP" : "XX-PAT-VAL").With("asset.dates.filing", Day(filed))
        .With("asset.parent.filingTypeCode", "EP-PAT-APP").With("asset.parent.dates.filing", Day(filed)).With("asset.parent.lastPaidPeriod", Whole(5))
        .With(FirstType, "EP-PAT-APP").With(FirstDate, Day(filed));

    private static ExpectedRenewalResult Expected(Dictionary<string, FactValue> facts, string asOf, IEnumerable<JsonObject>? rules = null) =>
        Assert.Single(ExpectedRenewal.For(Right(facts, rules ?? Drafts.Value, Date(asOf))));

    private static OutcomePlan Run(Dictionary<string, FactValue> facts, string asOf, string baseDate, string action = GrantRecorded, IEnumerable<JsonObject>? rules = null)
    {
        var right = Right(facts, rules ?? Drafts.Value, Date(asOf));
        var plan = Evaluator.Evaluate(new EvaluationContext
        {
            Action = Action(action, Date(baseDate)),
            Facts = right.Facts,
            Rules = right.Rules,
            Calendars = right.Calendars,
            Parameters = right.Parameters,
            Settings = right.Settings,
            AsOf = right.AsOf,
            CalendarKnownAt = right.CalendarKnownAt,
            Catalog = right.Catalog,
            OpenBlocks = [],
        });
        plan.Validate();
        return plan;
    }

    /// <summary>What the plan says, one entry each: the kind, the member it is about and the facts it names.</summary>
    private static string Said(IEnumerable<PlanDiagnostic> diagnostics) => string.Join("; ", diagnostics.Select(d =>
        d.Kind + (d.MemberKey is null ? "" : " " + d.MemberKey) + (d.MissingFacts.Count == 0 ? "" : " " + string.Join(",", d.MissingFacts))));

    private static int? PeriodOf(OutcomePlan plan) => plan.Intents.OfType<RaiseRenewalIntent>().SingleOrDefault()?.PeriodNumber;

    private static string PassedOver(IEnumerable<RenewalPeriodPassedOver> periods) =>
        string.Join(" ", periods.Select(p => p.Period + ":" + (p.LastPayableDay is { } day ? Iso(day) : "not known") + (p.NotRolled ? " (not rolled)" : "")));

    // ── a fact that is null ─────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "405al: a European patent in force with no grant date: the date is missing, in every office alike, never 'nothing due'")]
    [InlineData("EP")] // the rule tests the grant date itself, so a null one fails its test
    [InlineData("DE")] // controls, these three: the rules do not test the grant date, and the planner names it
    [InlineData("FR")]
    [InlineData("GB")]
    public void NoGrantDate_IsNamed(string office)
    {
        var right = Part(office, "2020-03-15", null);
        var expected = Expected(right, "2024-06-01");
        Assert.Equal((ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact), (expected.Status, expected.Code));
        Assert.Equal([Grant], expected.MissingFacts);

        // The rule for the next year, once a year is paid.
        var next = Run(right.Recorded(5, 5), "2024-06-01", "2024-05-20", FeePaid);
        Assert.Equal((null, "MissingFact " + Grant), (PeriodOf(next), Said(next.Diagnostics)));

        // Not granted yet: the milestone has not happened.
        var pending = Expected(right.With("asset.status.lifecycle", "PENDING"), "2024-06-01");
        Assert.Equal((ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.NotStarted), (pending.Status, pending.Code));
    }

    [Theory(DisplayName = "405al: a part of a European patent whose first application is not known: the fact is missing, never 'nothing due'")]
    [InlineData("DE", "2023-06-10")]
    [InlineData("FR", "2023-06-10")]
    [InlineData("GB", "2023-06-10")]
    [InlineData("EP", "2023-06-10")]
    [InlineData("DE", "2019-06-10")] // before the drafts are in force: the date of the period is not known, so nobody can say that none of them governs it
    public void NoFirstApplication_IsNamed(string office, string grant)
    {
        var right = Part(office, "2018-03-15", grant).With(FirstType, FactValue.Null).With(FirstDate, FactValue.Null);
        var expected = Expected(right, "2023-06-10");
        Assert.Equal((ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact), (expected.Status, expected.Code));
        Assert.Equal([FirstType], expected.MissingFacts);

        var plan = Run(right, "2023-06-10", grant);
        Assert.Equal((null, "MissingFact " + FirstType), (PeriodOf(plan), Said(plan.Diagnostics)));
    }

    [Theory(DisplayName = "405al: the first application is known and is none the rule counts from: a code of its own that a person sees")]
    [InlineData("DE", "EP-PAT-EPCT")]
    [InlineData("FR", "EP-PAT-DIV")]
    [InlineData("GB", "EP-PAT-EPCT")]
    [InlineData("EP", "EP-PAT-DIV")]
    public void AnotherFirstApplication_HasItsCode(string office, string type)
    {
        var right = Part(office, "2020-03-15", "2023-06-10").With(FirstType, type);
        var expected = Expected(right, "2023-06-10");
        Assert.Equal((ExpectedRenewalStatus.CouldNotPlan, "first_application_type_not_counted"), (expected.Status, expected.Code));
        Assert.Empty(expected.MissingFacts);

        var plan = Run(right, "2023-06-10", "2023-06-10");
        Assert.Equal((null, "FirstApplicationTypeNotCounted"), (PeriodOf(plan), Said(plan.Diagnostics)));

        // Not granted yet: nothing is due before the grant, whatever the first application is.
        Assert.Equal(ExpectedRenewalCodes.NotStarted, Expected(right.With(Grant, FactValue.Null).With("asset.status.lifecycle", "PENDING"), "2023-06-10").Code);

        // A missing fact beside it: both are said, and the answer names the fact.
        var both = right.With("asset.parent.filingTypeCode", FactValue.Null);
        Assert.Equal("MissingFact asset.parent.filingTypeCode; FirstApplicationTypeNotCounted", Said(Run(both, "2023-06-10", "2023-06-10").Diagnostics));
        Assert.Equal(["asset.parent.filingTypeCode"], Expected(both, "2023-06-10").MissingFacts);
    }

    [Fact(DisplayName = "405al (must not fire): a right the rules are not about is not matched, also when a fact they test is null; so it is with a test that fails on a value beside one that fails on a null")]
    public void AnotherRight_IsNotMatched()
    {
        var part = Part("DE", "2020-03-15", "2023-06-10");
        foreach (var other in new[]
        {
            part.With("asset.filingType.code", "XX-PAT-DIV").With(FirstType, FactValue.Null),
            part.With("asset.filingType.code", "XX-PAT-DIV").With(FirstType, "EP-PAT-DIV"),
            Part("EP", "2020-03-15", "2023-05-31").With(FirstType, FactValue.Null), // before the unitary system began
        })
        {
            Assert.Equal((ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.RuleNotMatched), (Expected(other, "2023-06-10").Status, Expected(other, "2023-06-10").Code));
            Assert.All(Run(other, "2023-06-10", "2023-06-10").Diagnostics, d => Assert.Equal(PlanDiagnosticKind.RuleNotMatched, d.Kind));
        }

        // Another office: no rule at all.
        Assert.Equal(ExpectedRenewalCodes.NoRule, Expected(part.With("asset.office.st3Code", "IT").With(FirstType, FactValue.Null), "2023-06-10").Code);
    }

    // ── a null fact, and a right whose state decides ────────────────────────────────────────────────────────────────

    /// <summary>The two rights a null fact keeps out of their rule, each with that fact and the Action that starts its renewals.</summary>
    private static (Dictionary<string, FactValue> Right, string Null, FactValue There, string Date, string Action) WithANullFact(string right) => right == "PCT"
        ? (Patent(null).Without("asset.parent").With("asset.office.st3Code", "DE").With("asset.filingType.code", "XX-PAT-NP")
            .With("asset.dates.filing", Day("2020-03-15")).With("asset.dates.nationalPhaseEntry", Day("2022-09-10"))
            .With("asset.parent.filingTypeCode", "WO-PAT-PCT").With("asset.parent.dates.filing", Day("2020-03-15")),
            "asset.priorityClaim.code", FactValue.OfText("CLAIMED"), "2022-09-10", "ASSET.NATIONAL_PHASE_ENTRY.RECORDED")
        : (Part("DE", "2020-03-15", "2023-06-10").With(FirstType, FactValue.Null), FirstType, FactValue.OfText("EP-PAT-APP"), "2023-06-10", GrantRecorded);

    private static Dictionary<string, FactValue> InState(Dictionary<string, FactValue> right, string state) => state switch
    {
        "off" => right.With("asset.renewalScope.code", "OFF"),
        "scope unknown" => right.With("asset.renewalScope.code", "SOMETHING_ELSE"),
        "scope missing" => right.Without("asset.renewalScope.code"),
        "lapsed" => right.With("asset.status.lifecycle", "LAPSED").With("asset.status.stageCode", "LAPSED"),
        "drafting" => right.With("asset.status.lifecycle", "PENDING").With("asset.status.stageCode", "DRAFTING"),
        "abandoned" => right.Recorded(5, 4),
        "abandoned, stage missing" => right.Recorded(5, 4).Without("asset.status.stageCode"),
        "abandoned, then reinstated" => right.Recorded(5, 4).With("asset.renewal.reinstatement.hasDesignItemRows", FactValue.OfBoolean(false))
            .With("asset.renewal.reinstatement.reinstatedOn", Day("2023-06-01")).With("asset.renewal.reinstatement.skippedThroughPeriod", Whole(5)),
        "in force" => right,
        "lapsed, scope missing" => InState(right, "lapsed").Without("asset.renewalScope.code"),
        "lapsed, last recorded missing" => InState(right, "lapsed").Without("asset.renewal.lastRecordedPeriod"),
        "lapsed, last paid missing" => InState(right, "lapsed").Without("asset.renewal.lastPaidPeriod"),
        "lapsed, design items missing" => InState(InState(right, "abandoned, then reinstated"), "lapsed").Without("asset.renewal.reinstatement.hasDesignItemRows"),
        "lapsed, reinstated on missing" => InState(InState(right, "abandoned, then reinstated"), "lapsed").Without("asset.renewal.reinstatement.reinstatedOn"),
        "lapsed, skipped through missing" => InState(InState(right, "abandoned, then reinstated"), "lapsed").Without("asset.renewal.reinstatement.skippedThroughPeriod"),
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    [Theory(DisplayName = "405al: a right whose scope is off, that is outside the start stages or that was abandoned gets that answer when a fact its rule tests is null, as when it is there")]
    [InlineData("PCT", "off", "ScopeOff", "scope_off")]
    [InlineData("PCT", "lapsed", "NotStarted", "not_started")]
    [InlineData("PCT", "drafting", "NotStarted", "not_started")]
    [InlineData("PCT", "abandoned", "Abandoned", "abandoned")]
    [InlineData("validation", "off", "ScopeOff", "scope_off")]
    [InlineData("validation", "lapsed", "NotStarted", "not_started")]
    [InlineData("validation", "drafting", "NotStarted", "not_started")]
    [InlineData("validation", "abandoned", "Abandoned", "abandoned")]
    public void TheStateDecides_WhateverFactIsNull(string which, string state, string kind, string code)
    {
        var (withNull, fact, there, date, action) = WithANullFact(which);
        var right = InState(withNull, state);
        foreach (var facts in new[]
        {
            right.With(fact, there), // the answer to be the same as
            right,
            right.With(FirstDate, FactValue.Null).With("asset.parent.dates.filing", FactValue.Null), // and the date the cycle counts from is not there either
        })
        {
            var plan = Run(facts, "2023-06-10", date, action);
            Assert.Equal((null, kind), (PeriodOf(plan), Said(plan.Diagnostics)));
            var expected = Expected(facts, "2023-06-10");
            Assert.Equal((ExpectedRenewalStatus.NothingDue, code), (expected.Status, expected.Code));
            Assert.Empty(expected.MissingFacts);
            Assert.Empty(expected.Review);
        }
    }

    [Theory(DisplayName = "405al (must not fire): a right in force with the scope on, and one whose state is not known or was put right by a reinstatement, still names the null fact for review")]
    [InlineData("PCT", "in force", "missing_fact")]
    [InlineData("PCT", "scope unknown", "scope_not_known")]
    [InlineData("PCT", "scope missing", "missing_fact")]
    [InlineData("PCT", "abandoned, stage missing", "missing_fact")]
    [InlineData("PCT", "abandoned, then reinstated", "missing_fact")]
    [InlineData("validation", "in force", "missing_fact")]
    [InlineData("validation", "scope unknown", "scope_not_known")]
    [InlineData("validation", "scope missing", "missing_fact")]
    [InlineData("validation", "abandoned, stage missing", "missing_fact")]
    [InlineData("validation", "abandoned, then reinstated", "missing_fact")]
    [InlineData("PCT", "lapsed, scope missing", "missing_fact")]
    [InlineData("PCT", "lapsed, last recorded missing", "missing_fact")]
    [InlineData("PCT", "lapsed, last paid missing", "missing_fact")]
    [InlineData("PCT", "lapsed, design items missing", "missing_fact")]
    [InlineData("PCT", "lapsed, reinstated on missing", "missing_fact")]
    [InlineData("PCT", "lapsed, skipped through missing", "missing_fact")]
    [InlineData("validation", "lapsed, scope missing", "missing_fact")]
    [InlineData("validation", "lapsed, last recorded missing", "missing_fact")]
    [InlineData("validation", "lapsed, last paid missing", "missing_fact")]
    [InlineData("validation", "lapsed, design items missing", "missing_fact")]
    [InlineData("validation", "lapsed, reinstated on missing", "missing_fact")]
    [InlineData("validation", "lapsed, skipped through missing", "missing_fact")]
    public void TheStateDoesNotDecide_TheFactIsNamed(string which, string state, string code)
    {
        var (withNull, fact, _, date, action) = WithANullFact(which);
        foreach (var facts in new[] { InState(withNull, state), InState(withNull, state).With(FirstDate, FactValue.Null).With("asset.parent.dates.filing", FactValue.Null) })
        {
            var plan = Run(facts, "2023-06-10", date, action);
            Assert.Equal((null, "MissingFact " + fact), (PeriodOf(plan), Said(plan.Diagnostics)));
            var expected = Expected(facts, "2023-06-10");
            Assert.Equal((ExpectedRenewalStatus.CouldNotPlan, code), (expected.Status, expected.Code));
            Assert.Equal(code == "missing_fact" ? [fact] : [], expected.MissingFacts);
        }
    }

    [Theory(DisplayName = "405al (must not fire): the right is outside the start stages of one version alone: the other version still names the null fact")]
    [InlineData(1)]
    [InlineData(2)]
    public void TheStateDecides_ForOneVersionAlone(int version)
    {
        // Granted before either version is in force, and the date of the period is not known: both versions are asked.
        var right = Part("DE", "2018-03-15", "2019-06-10").With(FirstType, FactValue.Null).With(FirstDate, FactValue.Null);
        var rules = new[] { 1, 2 }.Select(number =>
        {
            var rule = AuthoredRule("DE-PAT-ANNUITY-VALIDATION");
            rule["version"] = number;
            rule["effective"] = number == 1 ? new JsonObject { ["from"] = "2024-01-01", ["to"] = "2024-12-31" } : new JsonObject { ["from"] = "2025-01-01" };
            if (number == version)
            {
                rule["cycle"]!["startStageCodes"] = new JsonArray("IN_GRACE_PERIOD");
            }

            return rule;
        }).ToList();

        Assert.Equal("MissingFact " + FirstType, Said(Run(right, "2023-06-10", "2019-06-10", rules: rules).Diagnostics));
        Assert.Equal((ExpectedRenewalStatus.CouldNotPlan, ExpectedRenewalCodes.MissingFact), (Expected(right, "2023-06-10", rules).Status, Expected(right, "2023-06-10", rules).Code));

        // Control: outside the stages of both.
        Assert.Equal("NotStarted", Said(Run(InState(right, "lapsed"), "2023-06-10", "2019-06-10", rules: rules).Diagnostics));
    }

    [Fact(DisplayName = "405al: a first application of a type the rule does not count from says nothing for a right whose state decides")]
    public void TheStateDecides_WhateverTheFirstApplicationIs()
    {
        var right = InState(Part("DE", "2020-03-15", "2023-06-10").With(FirstType, "EP-PAT-EPCT"), "lapsed");
        Assert.Equal("NotStarted", Said(Run(right, "2023-06-10", "2023-06-10").Diagnostics));
        Assert.Equal(ExpectedRenewalCodes.NotStarted, Expected(right, "2023-06-10").Code);
    }

    [Fact(DisplayName = "405al (must not fire): a rule ruled out by a null fact says nothing while another rule of its slot applies")]
    public void AnotherRuleOfTheSlot_Applies()
    {
        // The rule for a small or micro entity tests a size that is null for a large one; the undiscounted rule takes the right.
        var plan = Run(Patent("2023-08-15"), "2026-12-08", "2023-08-15", "US.PAT.GRANTED", RenewalRules());
        Assert.Equal((1, ""), (PeriodOf(plan), Said(plan.Diagnostics)));
        Assert.Equal(1, Assert.Single(ExpectedRenewal.For(Right(Patent("2023-08-15"))), r => r.Slot == PatentSlot).Period);
    }

    [Fact(DisplayName = "405al (must not fire): a rule with no cycle keeps the plain meaning of its tests: a null fact that fails one says nothing")]
    public void ARuleWithNoCycle_IsAsBefore()
    {
        var rule = NonFinal();
        rule["match"]!["tests"]!.AsArray().Add(new JsonObject { ["attr"] = "asset.entitySize", ["test"] = "in", ["values"] = new JsonArray("SMALL") });
        var plan = Evaluator.Evaluate(Context(Action("US.PAT.OA.NONFINAL.MAILED", Mailed), UsPatent(("asset.entitySize", FactValue.Null)), [Compile(rule)]));
        Assert.Empty(plan.Intents);
        Assert.Empty(plan.Diagnostics);
    }

    // ── years with no record ────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "405al: a national year that can no longer be paid and has no record is passed over and said, and the plan is the one before")]
    [InlineData("DE", "2018-03-15", "2023-03-08", "2023-10-15", 7, "6:2023-09-30")]
    [InlineData("FR", "2018-03-15", "2023-03-08", "2023-10-15", 7, "6:2023-09-30")]
    [InlineData("GB", "2018-03-15", "2023-03-08", "2023-10-15", 7, "6:2023-09-30")]
    [InlineData("DE", "2020-03-15", "2024-02-14", "2024-10-15", 6, "5:2024-09-30")]
    [InlineData("GB", "2018-03-15", "2023-03-08", "2025-10-15", 9, "6:2023-09-30 7:2024-09-30 8:2025-09-30")]
    [InlineData("EP", "2018-06-20", "2023-06-10", "2024-01-15", 7, "6:2024-01-02")] // 2023-12-31, moved by closed days
    [InlineData("DE", "2018-03-15", "2023-03-08", "2023-09-30", 6, "")] // must not fire: the last day of the late period
    [InlineData("GB", "2020-03-15", "2022-05-04", "2023-10-15", 5, "")] // must not fire: no year before the first the office charges
    public void AYearWithNoRecord_IsPassedOverAndSaid(string office, string filed, string grant, string asOf, int period, string passed)
    {
        var right = Part(office, filed, grant);
        var said = string.Join("; ", passed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => "RenewalPeriodPassedOver period:" + p.Split(':')[0]));

        var plan = Run(right, asOf, grant);
        Assert.Equal((period, passed, said), (PeriodOf(plan), PassedOver(plan.PassedOver), Said(plan.Diagnostics)));

        var expected = Expected(right, asOf);
        Assert.Equal((ExpectedRenewalStatus.Planned, period), (expected.Status, expected.Period));
        Assert.Equal((passed, said), (PassedOver(expected.PassedOver), Said(expected.Review)));
    }

    [Theory(DisplayName = "405al: beside an open year every earlier year of the right with no record is said, whether or not it can still be paid")]
    [InlineData("DE", "2023-10-15", null, "6:2023-09-30")]
    [InlineData("GB", "2023-10-15", null, "6:2023-09-30")]
    [InlineData("DE", "2023-04-20", null, "6:2023-09-30")]
    [InlineData("DE", "2023-10-15", 6L, "")] // must not fire: the year is recorded
    public void BesideAnOpenYear_TheOnesBeforeAreSaid(string office, string asOf, long? recorded, string passed)
    {
        // Year 7 was opened for a grant entered as 2023-03-28; then the date was corrected.
        var right = Part(office, "2018-03-15", "2023-03-08").With(Open, Whole(7)).Recorded(recorded, recorded);
        var said = passed.Length == 0 ? "" : "RenewalPeriodPassedOver period:6";

        var plan = Run(right, asOf, "2023-03-08");
        Assert.Equal((7, passed, said), (PeriodOf(plan), PassedOver(plan.PassedOver), Said(plan.Diagnostics)));

        var expected = Expected(right, asOf);
        Assert.Equal((7, passed, said), (expected.Period, PassedOver(expected.PassedOver), Said(expected.Review)));

        // Must not fire: with the grant as it was entered first, year 6 is no year of the right.
        Assert.Empty(Expected(right.With(Grant, Day("2023-03-28")), asOf).PassedOver);
    }

    [Fact(DisplayName = "405al: years with no record are said too when no year is left")]
    public void NoYearLeft_TheOnesBeforeAreSaid()
    {
        var expected = Expected(Part("DE", "2003-03-15", "2021-03-08"), "2023-10-15");
        Assert.Equal((ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.SeriesComplete), (expected.Status, expected.Code));
        Assert.Equal("19:2021-09-30 20:2022-09-30", PassedOver(expected.PassedOver));
        Assert.Equal("RenewalPeriodPassedOver period:19; RenewalPeriodPassedOver period:20", Said(expected.Review));
    }

    [Fact(DisplayName = "405al: a person reads which year has no record and until when it could or can be paid; no text says 'missed'")]
    public void WhatAPersonReads()
    {
        string Read(string asOf, long? open = null, string filed = "2018-03-15") => Assert.Single(Expected(Part("DE", filed, "2023-03-08").With(Open, Whole(open)), asOf).Review).Message;

        Assert.Equal(
            "Renewal period 6 of the right has no record, and nothing is planned for it. Date passed: it could be paid until 2023-09-30. Check whether it was paid.",
            Read("2023-10-15"));
        Assert.Equal(
            "Renewal period 6 of the right has no record, and nothing is planned for it. It can be paid until 2023-09-30. Check whether it was paid.",
            Read("2023-04-20", 7));

        // The calendar does not cover the day: the computed one, said as such; none when closed days could still move it to the day of the plan.
        var rolled = Variant(AuthoredRule("DE-PAT-ANNUITY-VALIDATION"), "TEST-DE-ROLLED", rule =>
        {
            rule["effective"]!["from"] = "2000-01-01";
            rule["cycle"]!["roll"] = new JsonObject { ["mode"] = "forward", ["calendar"] = "EPO" }; // covered from 2015-01-01
        });
        var old = Part("DE", "2009-06-20", "2013-06-10");
        var about = Expected(old, "2015-07-10", [rolled]);
        Assert.Equal((7, "5:2013-12-31 (not rolled) 6:2014-12-31 (not rolled)"), (about.Period, PassedOver(about.PassedOver)));
        Assert.Contains("Date passed: it could be paid until about 2014-12-31; closed days may have moved that day.", about.Review[1].Message, StringComparison.Ordinal);

        var unknown = Expected(old.With(Open, Whole(7)), "2015-01-10", [rolled]);
        Assert.Equal((7, "5:2013-12-31 (not rolled) 6:not known"), (unknown.Period, PassedOver(unknown.PassedOver)));
        Assert.Contains("The last day it can be paid is not known.", unknown.Review[1].Message, StringComparison.Ordinal);

        var type = Assert.Single(Run(Part("DE", "2020-03-15", "2023-06-10").With(FirstType, "EP-PAT-EPCT"), "2023-06-10", "2023-06-10").Diagnostics).Message;
        Assert.Contains("of the type EP-PAT-EPCT", type, StringComparison.Ordinal);
        Assert.Contains("may not be recorded", type, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405al: the text of a plan with a period names the years without a record under their own heading, never as a reason that nothing was decided")]
    public void ThePlansText_HasAHeadingForThem()
    {
        const string Heading = "Renewal periods without a record, for review (1):";
        const string Reasons = "Reasons nothing was decided";
        string Text(OutcomePlan plan) => RuleExplainer.ExplainPlan(plan, _ => null);

        var planned = Text(Run(Part("DE", "2018-03-15", "2023-03-08"), "2023-10-15", "2023-03-08"));
        Assert.Contains(Heading, planned, StringComparison.Ordinal);
        Assert.Contains("1. Renewal period without a record (rule DE-PAT-ANNUITY-VALIDATION, member period:6)", planned, StringComparison.Ordinal);
        Assert.DoesNotContain(Reasons, planned, StringComparison.Ordinal);
        Assert.DoesNotContain("Planned, and for review", planned, StringComparison.Ordinal);

        // With no period left there is a reason, and the years are still beside it.
        var ended = Text(Run(Part("DE", "2003-03-15", "2022-03-08"), "2023-10-15", "2022-03-08"));
        Assert.Contains(Reasons + " (1):", ended, StringComparison.Ordinal);
        Assert.Contains(Heading, ended, StringComparison.Ordinal);

        // Must not fire: nothing passed over.
        Assert.DoesNotContain("without a record", Text(Run(Part("DE", "2018-03-15", "2023-03-08"), "2023-09-30", "2023-03-08")), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405al: the timeline says each of the two with a kind of its own, not as a rule that cannot be evaluated")]
    public void TheTimeline_HasAKindForEach()
    {
        TimelineProjection Project(Dictionary<string, FactValue> facts, string asOf)
        {
            var right = Right(facts, Drafts.Value, Date(asOf));
            return TimelineProjector.Project(
                new ProjectionContext
                {
                    Facts = right.Facts,
                    Rules = right.Rules,
                    Calendars = right.Calendars,
                    Parameters = right.Parameters,
                    Settings = right.Settings,
                    AsOf = right.AsOf,
                    CalendarKnownAt = right.CalendarKnownAt,
                    Catalog = right.Catalog,
                    RecordedActions = [Action(GrantRecorded, facts[Grant].Date!.Value)],
                },
                new ProjectionSettings { Horizon = Spaarke.Rules.Dates.DatePeriod.Parse("P2Y"), MaxSteps = 20 });
        }

        var passed = Project(Part("DE", "2018-03-15", "2023-03-08"), "2023-10-15");
        var note = Assert.Single(passed.Diagnostics);
        Assert.Equal((ProjectionDiagnosticKind.RenewalPeriodPassedOver, "period:6"), (note.Kind, note.MemberKey));
        Assert.Contains(passed.Items, item => item.PeriodNumber == 7);
        Assert.Contains("\"kind\":\"RenewalPeriodPassedOver\"", System.Text.Encoding.UTF8.GetString(TimelineJson.Canonical(passed)), StringComparison.Ordinal);

        var type = Project(Part("DE", "2020-03-15", "2023-06-10").With(FirstType, "EP-PAT-EPCT"), "2023-06-10");
        Assert.Equal(ProjectionDiagnosticKind.FirstApplicationTypeNotCounted, Assert.Single(type.Diagnostics).Kind);
        Assert.Contains("\"kind\":\"FirstApplicationTypeNotCounted\"", System.Text.Encoding.UTF8.GetString(TimelineJson.Canonical(type)), StringComparison.Ordinal);
    }

    // ── a filing on 29 February ─────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "405al: filed on 29 February, the anniversary counts as 1 March in a year without that day, for the comparison with the grant alone; the due day stays")]
    [InlineData("2016-02-29", "2023-03-01", 8, "2023-02-28")] // the one row that turns on 1 March; the others are controls: the same with 28 February
    [InlineData("2016-02-29", "2023-02-28", 8, "2023-02-28")] // control: the day before
    [InlineData("2016-02-29", "2023-03-02", 9, "2024-02-29")] // control: the day after
    [InlineData("2016-02-29", "2024-03-01", 10, "2025-02-28")] // control: a leap year has the day itself
    [InlineData("2016-02-28", "2023-03-01", 9, "2024-02-29")] // control: filed on the 28th
    public void FiledOn29February(string filed, string grant, int period, string due)
    {
        foreach (var office in new[] { "DE", "FR", "GB" })
        {
            var plan = Run(Part(office, filed, grant), grant, grant);
            var raise = Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>());
            Assert.Equal((period, Date(due)), (raise.PeriodNumber, raise.DueDate));
            Assert.Empty(plan.Diagnostics);
        }
    }
}
