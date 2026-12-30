using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.EvaluationFixtures;
using static Spaarke.Rules.Tests.Evaluation.Fixtures.RenewalFixtures;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>
/// Task 405d: what the planner does for a right that was reinstated (IP fact contract 1.9.0, <c>renewal.reinstatement</c>). The right is a US patent granted on
/// 2019-02-19 unless a test says otherwise, so its fees are due on 2022-08-19, 2026-08-19 and 2030-08-19 and can be paid through 2023-02-21 (2023-02-19 is a
/// Sunday and the next day a federal holiday), 2027-02-19 and 2031-02-19.
/// </summary>
public sealed class ReinstatedRightPlanTests
{
    private const string Reinstatement = "asset.renewal.reinstatement";
    private const string Limit = Reinstatement + ".skippedThroughPeriod";
    private const string On = Reinstatement + ".reinstatedOn";
    private const string DesignItems = Reinstatement + ".hasDesignItemRows";
    private const string Unavailable = "asset.unavailableFacts";
    private const string Open = "asset.renewal.openPeriodNumber";
    private const string Grant = "2019-02-19";
    private const string Fee = "US-PAT-MAINT-FEE";

    private static Dictionary<string, FactValue> Reinstated(Dictionary<string, FactValue> facts, long? limit, string on = "2022-12-01") =>
        facts.With(Limit, Whole(limit)).With(On, Day(on)).With(DesignItems, FactValue.OfBoolean(false));

    private static Dictionary<string, FactValue> NotTrusted(Dictionary<string, FactValue> facts) =>
        facts.With(Unavailable, FactValue.OfCodes(["parent.lastPaidPeriod", "renewal.reinstatement"]));

    private static ActionRegarding Abandoned(string member) => new() { BlockId = "block", MemberKey = member, Outcome = ContentCompletionOutcome.Abandoned };

    /// <summary>The plan of the right under the rule. A rule that answers several Actions gives the same one after each (task 405ad).</summary>
    private static OutcomePlan Run(
        Dictionary<string, FactValue> facts, Action<JsonObject>? cycle = null, string rule = Fee, ActionRegarding? regarding = null, LocalDate? asOf = null,
        CalendarSet? calendars = null)
    {
        var json = ContentRule(rule);
        cycle?.Invoke(json["cycle"]!.AsObject());
        var right = Right(facts, [json], asOf);
        var start = facts["asset.dates.registration"].Date ?? (facts.TryGetValue("asset.dates.grant", out var grant) ? grant.Date : null) ?? Date(Grant);
        var plans = ((ActionTypeTrigger)right.Rules[0].Document.Match.Trigger).Codes.Select(trigger => Evaluator.Evaluate(new EvaluationContext
        {
            Action = Action(trigger, start, "reinstated-right", regarding: regarding),
            Facts = right.Facts,
            Rules = right.Rules,
            Calendars = calendars ?? right.Calendars,
            Parameters = [],
            Settings = right.Settings,
            AsOf = right.AsOf,
            CalendarKnownAt = right.CalendarKnownAt,
            OpenBlocks = [],
        })).ToList();
        Assert.All(plans, plan => Assert.Equal(PlanJson.Canonical(plans[0]), PlanJson.Canonical(plan)));
        return plans[0];
    }

    private static int PeriodOf(OutcomePlan plan)
    {
        Assert.Empty(plan.Diagnostics);
        return Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>()).PeriodNumber;
    }

    /// <summary>The plan holds nothing but the one reason <paramref name="kind"/>, and passed nothing over.</summary>
    private static PlanDiagnostic Only(PlanDiagnosticKind kind, OutcomePlan plan)
    {
        Assert.Empty(plan.Intents);
        var said = Assert.Single(plan.Diagnostics);
        Assert.Equal(kind, said.Kind);
        return said;
    }

    private static string PassedOver(OutcomePlan plan) =>
        string.Join(" ", plan.PassedOver.Select(p => p.Period + (p.ThroughPeriod == p.Period ? "" : "-" + p.ThroughPeriod) + ":"
            + (p.LastPayableDay is { } day ? Iso(day) : "not known") + (p.NotRolled ? " (not rolled)" : "")));

    /// <summary>The calendar of the release, from 2015, as <paramref name="edit"/> changes it.</summary>
    private static CalendarSet Released(Action<JsonObject>? edit = null)
    {
        var calendar = JsonNode.Parse(File.ReadAllText(RepoPath("content", "docketing", "calendars", "USPTO.json")))!.AsObject();
        edit?.Invoke(calendar);
        var loaded = CalendarSet.Load([new CatalogSource("USPTO.json", calendar.ToJsonString())]);
        return loaded.Value ?? throw new InvalidOperationException(string.Join("; ", loaded.Errors));
    }

    // ── a reinstatement the planner cannot use ──

    [Fact(DisplayName = "405d: a reinstatement that is not trusted plans nothing and says so, before the open period, a missing fact or the stage is looked at; only the scope goes first")]
    public void NotTrusted_BeforeEverythingElse()
    {
        var facts = NotTrusted(Patent(Grant).Recorded(1, 1));
        Assert.Equal(Fee, Only(PlanDiagnosticKind.ReinstatementNotTrusted, Run(facts)).RuleKey);
        Only(PlanDiagnosticKind.ReinstatementNotTrusted, Run(facts.With(Open, Whole(2))));
        Only(PlanDiagnosticKind.ReinstatementNotTrusted, Run(facts.Without("asset.dates.grant").Without("asset.renewal.lastPaidPeriod")));
        Only(PlanDiagnosticKind.ReinstatementNotTrusted, Run(facts.With("asset.status.stageCode", "LAPSED")));
        Only(PlanDiagnosticKind.ReinstatementNotTrusted, Run(facts, regarding: Abandoned("period:1/due")));
        Only(PlanDiagnosticKind.ScopeOff, Run(facts.With("asset.renewalScope.code", "OFF")));

        // Another fact the source could not give is no reinstatement.
        Assert.Equal(2, PeriodOf(Run(Patent(Grant).Recorded(1, 1).With(Unavailable, FactValue.OfCodes(["parent.lastPaidPeriod"])))));
    }

    [Fact(DisplayName = "405d: a reinstated right with renewal rows of a design item plans nothing and says so, before the open period, a missing fact or the stage is looked at")]
    public void DesignItemRows_BeforeEverythingElse()
    {
        var facts = Reinstated(Patent(Grant).Recorded(1, 1), 1).With(DesignItems, FactValue.OfBoolean(true));
        Assert.Equal(Fee, Only(PlanDiagnosticKind.ReinstatementDesignItems, Run(facts)).RuleKey);
        Only(PlanDiagnosticKind.ReinstatementDesignItems, Run(facts.With(Open, Whole(2))));
        Only(PlanDiagnosticKind.ReinstatementDesignItems, Run(facts.Without("asset.dates.grant").Without(Limit)));
        Only(PlanDiagnosticKind.ReinstatementDesignItems, Run(facts.With("asset.status.stageCode", "LAPSED")));
        Assert.Equal(2, PeriodOf(Run(facts.With(DesignItems, FactValue.OfBoolean(false)))));
    }

    [Theory(DisplayName = "405d: a reinstatement with a fact left out is a missing fact, by name; a value of another kind is a content defect")]
    [InlineData(Limit)]
    [InlineData(On)]
    [InlineData(DesignItems)]
    public void APartOfAReinstatement_IsMissing(string fact)
    {
        var facts = Reinstated(Patent(Grant), 1);
        Assert.Equal([fact], Only(PlanDiagnosticKind.MissingFact, Run(facts.Without(fact))).MissingFacts);
        Only(PlanDiagnosticKind.ContentDefect, Run(facts.With(fact, "OTHER")));
        if (fact != Limit) // the limit is null when no period had lapsed
        {
            Assert.Equal([fact], Only(PlanDiagnosticKind.MissingFact, Run(facts.With(fact, FactValue.Null))).MissingFacts);
        }
    }

    // ── the two abandoned stops ──

    [Theory(DisplayName = "405d: a period recorded and not paid stops the series only above the limit of the reinstatement")]
    [InlineData(1L, null, 1L, 2)]
    [InlineData(2L, 1L, 2L, 3)]
    [InlineData(1L, null, 2L, 3)]
    [InlineData(2L, 1L, 1L, null)] // one above the limit
    [InlineData(2L, null, 1L, null)]
    [InlineData(1L, null, null, null)] // no period had lapsed
    public void AbandonedByHistory(long recorded, long? paid, long? limit, int? planned)
    {
        var plan = Run(Reinstated(Patent(Grant).Recorded(recorded, paid), limit));
        if (planned is { } period)
        {
            Assert.Equal(period, PeriodOf(plan));
        }
        else
        {
            Only(PlanDiagnosticKind.Abandoned, plan);
        }

        Only(PlanDiagnosticKind.Abandoned, Run(Patent(Grant).Recorded(recorded, paid)));
    }

    [Theory(DisplayName = "405d: an Action about an abandoned Task stops the series, unless the Task is of a renewal period at or below the limit of the reinstatement")]
    [InlineData("period:1/due", 1L, 2)]
    [InlineData("period:1/do-not-pay", 1L, 2)]
    [InlineData("period:1", 2L, 3)]
    [InlineData("period:2/due", 1L, null)] // one above the limit
    [InlineData("period:99/due", 1L, null)] // no period of the cycle
    [InlineData("period:1/due", null, null)] // no period had lapsed
    [InlineData("bar", 1L, null)] // no renewal period
    [InlineData("period:", 1L, null)]
    [InlineData("period:x/due", 1L, null)]
    [InlineData("other/period:1", 1L, null)]
    public void AbandonedByTheAction(string member, long? limit, int? planned)
    {
        var plan = Run(Reinstated(Patent(Grant), limit), regarding: Abandoned(member));
        if (planned is { } period)
        {
            Assert.Equal(period, PeriodOf(plan));
        }
        else
        {
            Only(PlanDiagnosticKind.Abandoned, plan);
        }

        Only(PlanDiagnosticKind.Abandoned, Run(Patent(Grant), regarding: Abandoned(member)));
    }

    [Theory(DisplayName = "405d: an Action about an abandoned payment for several periods is measured by the last period it covers")]
    [InlineData(1L, null)]
    [InlineData(2L, 3)]
    public void AbandonedByTheAction_OfSeveralPeriods(long limit, int? planned)
    {
        var plan = Run(Reinstated(Trademark("2017-03-01"), limit), rule: "US-TM-RENEWAL", regarding: Abandoned("period:1/due"), cycle: c =>
        {
            c["termsPerBlock"] = 2;
            c["roll"] = new JsonObject { ["mode"] = "none" };
        });
        if (planned is { } period)
        {
            Assert.Equal(period, PeriodOf(plan));
        }
        else
        {
            Only(PlanDiagnosticKind.Abandoned, plan);
        }
    }

    // ── the next period ──

    [Theory(DisplayName = "405d: what counts as done is the highest of the last recorded period, the parent's last paid one and the limit")]
    [InlineData(null, null, 1L, 2)]
    [InlineData(null, null, 2L, 3)]
    [InlineData(2L, null, 1L, 3)]
    [InlineData(1L, null, 2L, 3)]
    [InlineData(null, 2L, 1L, 3)]
    [InlineData(null, 1L, 2L, 3)]
    [InlineData(1L, 2L, 1L, 3)]
    [InlineData(null, null, null, 1)]
    [InlineData(1L, null, null, 2)]
    public void Done_IsTheHighest(long? recorded, long? parentPaid, long? limit, int planned)
    {
        var facts = Reissue("2024-06-04", Grant).Recorded(recorded, recorded).With("asset.parent.lastPaidPeriod", Whole(parentPaid));
        Assert.Equal(planned, PeriodOf(Run(Reinstated(facts, limit), rule: "US-PAT-MAINT-FEE-REISSUE", asOf: Date("2022-12-01"))));
    }

    [Fact(DisplayName = "405d: a period the parent paid counts as done and is no record of the right: it is neither planned nor listed, and the periods after it are judged on the as-of date")]
    public void WhatTheParentPaid_IsDone_AndDoesNotFixTheDay()
    {
        // Four fees: the third can be paid through 2023-02-15, after the reinstatement and before the as-of date, the fourth through 2027-02-16.
        var facts = Reissue("2024-06-04", "2011-02-15").With("asset.parent.lastPaidPeriod", Whole(2));
        var plan = Run(Reinstated(facts, 1), rule: "US-PAT-MAINT-FEE-REISSUE", cycle: c =>
        {
            c["instalments"]!.AsArray().Add(new JsonObject { ["term"] = 4, ["offset"] = "P15Y6M" });
            c["until"]!["count"] = 4;
        });

        Assert.Equal((4, "3:2023-02-15"), (PeriodOf(plan), PassedOver(plan)));
    }

    [Theory(DisplayName = "405d: a plan made on the day of the reinstatement: the next period is the first that could still be paid on that day, the day itself included; the ones before it are passed over, each with its last payable day")]
    [InlineData("2022-08-20", 1, "")] // in grace
    [InlineData("2023-02-20", 1, "")] // the last day is moved to the 21st
    [InlineData("2023-02-21", 1, "")]
    [InlineData("2023-02-22", 2, "1:2023-02-21")]
    [InlineData("2027-02-19", 2, "1:2023-02-21")]
    [InlineData("2027-02-20", 3, "1:2023-02-21 2:2027-02-19")]
    [InlineData("2031-02-20", null, "1:2023-02-21 2:2027-02-19 3:2031-02-19")]
    public void TheFirstPeriodStillPayable(string on, int? planned, string passed)
    {
        var plan = Run(Reinstated(Patent(Grant), null, on), asOf: Date(on));
        if (planned is { } period)
        {
            Assert.Equal(period, PeriodOf(plan));
        }
        else
        {
            Only(PlanDiagnosticKind.SeriesComplete, plan);
        }

        Assert.Equal(passed, PassedOver(plan));
        Assert.All(plan.PassedOver, p => Assert.Equal(Fee, p.RuleKey));
    }

    [Fact(DisplayName = "405d: without grace the last payable day is the due date; a cycle that moves to the month end moves it too; periods paid together are passed over together")]
    public void TheLastPayableDay_FollowsTheCycle()
    {
        static void NoGrace(JsonObject c) => c.Remove("grace");
        Assert.Equal(1, PeriodOf(Run(Reinstated(Patent(Grant), null, "2022-08-19"), NoGrace, asOf: Date("2022-08-19"))));
        var late = Run(Reinstated(Patent(Grant), null, "2022-08-20"), NoGrace, asOf: Date("2022-08-20"));
        Assert.Equal((2, "1:2022-08-19"), (PeriodOf(late), PassedOver(late)));

        static void MonthEnd(JsonObject c) => c["endOfMonth"] = true;
        Assert.Equal(1, PeriodOf(Run(Reinstated(Patent(Grant), null, "2023-02-28"), MonthEnd, asOf: Date("2023-02-28"))));
        Assert.Equal("1:2023-02-28", PassedOver(Run(Reinstated(Patent(Grant), null, "2023-03-01"), MonthEnd)));

        var together = Run(Reinstated(Trademark("2006-03-01"), null, "2026-10-01"), rule: "US-TM-RENEWAL", cycle: c =>
        {
            c["termsPerBlock"] = 2;
            c["roll"] = new JsonObject { ["mode"] = "none" };
        });
        Assert.Equal((3, "1-2:2016-09-01"), (PeriodOf(together), PassedOver(together)));
    }

    [Fact(DisplayName = "405d: periods passed over come after what counts as done: a period at or below the limit is not among them")]
    public void PassedOver_StartsAfterTheLimit()
    {
        var plan = Run(Reinstated(Patent("2011-02-15").Recorded(1, null), 1, "2026-10-01"));
        Only(PlanDiagnosticKind.SeriesComplete, plan);
        Assert.Equal("2:2019-02-15 3:2023-02-15", PassedOver(plan));
    }

    [Theory(DisplayName = "405d: with a period of the right recorded above the limit, or any when there is no limit, the period does not depend on the day the plan is made")]
    [InlineData(1L, null)]
    [InlineData(2L, null)]
    [InlineData(2L, 1L)]
    public void WithARecordAboveTheLimit_ThePlanIsTheSameEveryDay(long recorded, long? limit)
    {
        var facts = Reinstated(Patent(Grant).Recorded(recorded, recorded), limit);
        foreach (var day in new[] { "2022-12-01", "2026-12-08", "2032-01-05" })
        {
            var plan = Run(facts, asOf: Date(day));
            Assert.Equal((recorded + 1, ""), (PeriodOf(plan), PassedOver(plan)));
        }

        // The day is then the one of the reinstatement, so a period that had passed on it is still passed over.
        Assert.Equal(recorded == 1 ? "2:2027-02-19" : "", PassedOver(Run(facts.With(On, Day("2027-02-20")), asOf: Date("2032-01-05"))));
    }

    [Theory(DisplayName = "405d: with nothing recorded above the limit the next period is the first that can still be paid on the later of the day of the reinstatement and the as-of date, that day included; every one before it is listed")]
    [InlineData(null, "2023-02-20", "2023-02-21", 1, "")] // the as-of date is the last payable day itself
    [InlineData(null, "2023-02-20", "2023-02-22", 2, "1:2023-02-21")]
    [InlineData(null, "2023-02-22", "2023-02-21", 2, "1:2023-02-21")] // seen before the day of the reinstatement
    [InlineData(null, "2022-12-01", "2022-11-01", 1, "")]
    [InlineData(1L, "2022-12-01", "2027-02-19", 2, "")]
    [InlineData(1L, "2022-12-01", "2027-02-20", 3, "2:2027-02-19")]
    [InlineData(1L, "2022-12-01", "2031-02-20", null, "2:2027-02-19 3:2031-02-19")]
    public void WithNothingAboveTheLimit_TheLaterDayDecides(long? limit, string on, string asOf, int? planned, string passed)
    {
        // What is recorded at the limit is not above it, whether it was paid or not.
        foreach (var facts in limit is null ? [Patent(Grant)] : new[] { Patent(Grant), Patent(Grant).Recorded(1, null), Patent(Grant).Recorded(1, 1) })
        {
            var plan = Run(Reinstated(facts, limit, on), asOf: Date(asOf));
            if (planned is { } period)
            {
                Assert.Equal(period, PeriodOf(plan));
            }
            else
            {
                Only(PlanDiagnosticKind.SeriesComplete, plan);
            }

            Assert.Equal(passed, PassedOver(plan));
        }
    }

    [Fact(DisplayName = "405d: a US patent of 2015-02-17, reinstated on 2019-06-03, with no renewal rows, seen on 2026-12-24: its third fee is planned, which can be paid through 2027-02-17; the first two are listed")]
    public void ARightReinstatedLongAgo_GetsItsCurrentPeriod()
    {
        var plan = Run(Reinstated(Patent("2015-02-17"), null, "2019-06-03"), asOf: Date("2026-12-24"));

        Assert.Equal((3, "1:2019-02-19 2:2023-02-17"), (PeriodOf(plan), PassedOver(plan)));
        Assert.Equal(Date("2027-02-17"), Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>()).GraceEnd);
    }

    [Theory(DisplayName = "405d: a last payable day the calendar does not cover (it starts in 2015): the period has passed only when that day and the 31 days a roll can move it are before the day the plan judges by, whether that is the day of the reinstatement or the as-of date; one day less and the plan stops with that reason")]
    [InlineData("2014-07-15", "2014-01-15", null, "")]
    [InlineData("2014-07-16", "2014-01-15", null, "")] // 2014-06-15 and 31 days
    [InlineData("2014-07-17", "2014-01-15", 2, "1:2014-06-15 (not rolled)")]
    [InlineData("2014-01-15", "2014-07-15", null, "")]
    [InlineData("2014-01-15", "2014-07-16", null, "")]
    [InlineData("2014-01-15", "2014-07-17", 2, "1:2014-06-15 (not rolled)")]
    public void ALastPayableDayOutsideTheCalendar(string on, string asOf, int? planned, string passed)
    {
        var plan = Run(Reinstated(Patent("2010-06-15"), null, on), asOf: Date(asOf), calendars: Released());
        if (planned is { } period)
        {
            Assert.Equal(period, PeriodOf(plan));
        }
        else
        {
            Assert.Equal("period:1", Only(PlanDiagnosticKind.OutsideCalendarCoverage, plan).MemberKey);
        }

        Assert.Equal(passed, PassedOver(plan));
    }

    [Fact(DisplayName = "405d: a patent of 2005 with a calendar from 2015: the old periods are passed over with the day that is not rolled, one the calendar covers is rolled, and a later period is planned; a day after the calendar's end stops the plan")]
    public void OldPeriods_ArePassedOver()
    {
        const string Old = "1:2009-02-15 (not rolled) 2:2013-02-15 (not rolled)";
        var planned = Run(Reinstated(Patent("2005-02-15"), null, "2016-01-04"), asOf: Date("2016-01-04"), calendars: Released());
        Assert.Equal((3, Old), (PeriodOf(planned), PassedOver(planned)));

        // Of a patent granted on 2005-02-19 the third last payable day is a Sunday, and the Monday after it is a holiday.
        var complete = Run(Reinstated(Patent("2005-02-19"), null, "2017-02-22"), asOf: Date("2017-02-22"), calendars: Released());
        Only(PlanDiagnosticKind.SeriesComplete, complete);
        Assert.Equal("1:2009-02-19 (not rolled) 2:2013-02-19 (not rolled) 3:2017-02-21", PassedOver(complete));
        Assert.Equal(3, PeriodOf(Run(Reinstated(Patent("2005-02-19"), null, "2017-02-21"), asOf: Date("2017-02-21"), calendars: Released()))); // where the calendar covers it, the roll decides

        // The first period can be judged and the second one's last payable day cannot.
        var second = Run(Reinstated(Trademark("2017-09-01"), null, "2037-12-15"), rule: "US-TM-RENEWAL");
        Assert.Equal("period:2", Only(PlanDiagnosticKind.OutsideCalendarCoverage, second).MemberKey);
        Assert.Empty(second.PassedOver);
    }

    [Theory(DisplayName = "405d: a roll never moves a date by more than 31 days: a calendar that does, or that ends in such a closure, is a content defect, never a period that has passed")]
    [InlineData("2023-03-21", null, "1:2023-03-22")] // 31 days
    [InlineData("2023-03-22", null, null)]
    [InlineData("2023-03-25", "2023-03-25", null)]
    [InlineData("2023-03-15", "2023-03-15", "1:2023-02-19 (not rolled)")] // it ends within the 31 days
    public void ARoll_HasItsReach(string closedThrough, string? coveredThrough, string? passed)
    {
        var plan = Run(Reinstated(Patent(Grant), null, "2023-06-01"), asOf: Date("2023-06-01"), calendars: Released(Close));

        if (passed is null)
        {
            Assert.Contains("31 days", Only(PlanDiagnosticKind.ContentDefect, plan).Message, StringComparison.Ordinal);
        }
        else if (coveredThrough is null)
        {
            Assert.Equal(2, PeriodOf(plan));
        }
        else
        {
            Assert.Equal("period:2", Only(PlanDiagnosticKind.OutsideCalendarCoverage, plan).MemberKey);
        }

        Assert.Equal(coveredThrough is null ? passed ?? "" : "", PassedOver(plan));

        void Close(JsonObject calendar)
        {
            var days = calendar["closedDays"]!.AsArray();
            var known = days.Select(d => d!["date"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            for (var day = Date("2023-02-21"); day <= Date(closedThrough); day = day.PlusDays(1))
            {
                if (!known.Contains(Iso(day)))
                {
                    var closed = days[0]!.DeepClone();
                    closed["date"] = Iso(day);
                    days.Add(closed);
                }
            }

            if (coveredThrough is not null)
            {
                calendar["coverage"]!["to"] = coveredThrough;
                foreach (var later in days.Where(d => string.CompareOrdinal(d!["date"]!.GetValue<string>(), coveredThrough) > 0).ToList())
                {
                    days.Remove(later);
                }
            }
        }
    }

    [Fact(DisplayName = "405d: an open period is planned again whatever the day of the reinstatement; the periods between what counts as done and the open one that could no longer be paid on that day are listed beside it, and only those")]
    public void AnOpenPeriod_IsPlannedAgain()
    {
        static string Beside(long? limit, string on, Dictionary<string, FactValue>? facts = null, long open = 3)
        {
            var plan = Run(Reinstated(facts ?? Patent(Grant), limit, on).With(Open, Whole(open)));
            Assert.Equal(PassedOver(plan), PassedOver(Run(Reinstated(facts ?? Patent(Grant), limit, on).With(Open, Whole(open)), asOf: Date("2032-01-05")))); // the as-of date is not used
            Assert.Equal(open, PeriodOf(plan));
            return PassedOver(plan);
        }

        Assert.Equal("", Beside(1, "2031-02-20", open: 2)); // nothing between the limit and the open period, which is not listed itself
        Assert.Equal("1:2023-02-21 2:2027-02-19", Beside(null, "2027-02-20"));
        Assert.Equal("1:2023-02-21", Beside(null, "2027-02-19")); // the second one could still be paid
        Assert.Equal("2:2027-02-19", Beside(1, "2027-02-20"));
        Assert.Equal("2:2027-02-19", Beside(null, "2027-02-20", Patent(Grant).Recorded(1, 1)));
        Assert.Equal("", Beside(2, "2027-02-20"));
        Assert.Empty(Run(Patent(Grant).With(Open, Whole(3))).PassedOver); // no reinstatement, no list

        var reissue = Run(Reinstated(Reissue("2024-06-04", Grant).With("asset.parent.lastPaidPeriod", Whole(1)), null, "2027-02-20").With(Open, Whole(3)), rule: "US-PAT-MAINT-FEE-REISSUE");
        Assert.Equal((3, "2:2027-02-19"), (PeriodOf(reissue), PassedOver(reissue)));
    }

    [Theory(DisplayName = "405d: beside an open period a last payable day that cannot be worked out stops nothing: the period is listed without a day, unless it has passed for certain")]
    [InlineData("2014-07-16", "1:not known")]
    [InlineData("2014-07-17", "1:2014-06-15 (not rolled)")]
    public void BesideAnOpenPeriod_ADayThatIsNotKnown(string on, string listed)
    {
        var plan = Run(Reinstated(Patent("2010-06-15"), null, on).With(Open, Whole(2)));

        Assert.Equal((2, listed), (PeriodOf(plan), PassedOver(plan)));
        Assert.All(plan.PassedOver, p => Assert.Equal(p.LastPayableDay is null, !p.NotRolled));
    }

    [Theory(DisplayName = "405d: a plan that plans nothing because another rule covers the cycle date lists the periods passed over too, also beside an open period")]
    [InlineData(false)]
    [InlineData(true)]
    public void OutsideTheRulesRange_ListsThemToo(bool open)
    {
        var facts = Reinstated(Patent(Grant), null, "2023-02-22");
        var plan = Run(open ? facts.With(Open, Whole(2)) : facts, c => c["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2020-12-31" });

        Only(PlanDiagnosticKind.OutsideRuleRange, plan);
        Assert.Equal("1:2023-02-21", PassedOver(plan));
    }

    [Fact(DisplayName = "405d: the derivation names the limit and the day; the periods passed over are beside the plan and not in its JSON")]
    public void TraceAndJson()
    {
        var plan = Run(Reinstated(Patent(Grant), null, "2023-02-22"));
        var facts = Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>()).Trace.Facts.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal);
        Assert.Equal("2023-02-22", facts[On]);
        Assert.Null(facts[Limit]);
        Assert.DoesNotContain(DesignItems, facts.Keys);
        Assert.DoesNotContain(Run(Patent(Grant)).Intents[0].Trace.Facts, f => f.Name.StartsWith(Reinstatement, StringComparison.Ordinal));

        Assert.NotEmpty(plan.PassedOver);
        var json = Encoding.UTF8.GetString(PlanJson.Canonical(plan));
        Assert.DoesNotContain("passedOver", json, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(PlanJson.Parse(json).PassedOver);
    }

    [Fact(DisplayName = "405d: the sample document of a reinstated right plans its second fee: the first one is at the limit")]
    public void TheSample_PlansItsSecondFee()
    {
        var facts = GoldenFacts("renewal-due-patent-us-reinstated");
        var plan = Run(facts.Names.ToDictionary(name => name, name => facts.TryGet(name, out var value) ? value : FactValue.Null, StringComparer.Ordinal));
        Assert.Equal(2, PeriodOf(plan));
        Assert.Equal((Date("2026-08-19"), Date("2027-02-19")), (Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>()).DueDate, Assert.Single(plan.Intents.OfType<RaiseRenewalIntent>()).GraceEnd));
        Assert.Empty(plan.PassedOver);
    }

    // ── ExpectedRenewal ──

    private static ExpectedRenewalResult Expected(Dictionary<string, FactValue> facts, IEnumerable<JsonObject>? rules = null) =>
        Assert.Single(ExpectedRenewal.For(Right(facts, rules)), r => r.Slot == PatentSlot);

    [Fact(DisplayName = "405d: the expected period of a reinstated right comes with the periods passed over, also when none is left; the two states nobody can plan are \"could not plan\" with their own codes")]
    public void Expected_SaysIt()
    {
        var planned = Expected(Reinstated(Patent(Grant), null, "2023-02-22"));
        Assert.Equal((ExpectedRenewalStatus.Planned, 2, 1), (planned.Status, planned.Period, Assert.Single(planned.PassedOver).Period));

        var complete = Expected(Reinstated(Patent(Grant), 1, "2031-02-20"));
        Assert.Equal((ExpectedRenewalStatus.NothingDue, ExpectedRenewalCodes.SeriesComplete), (complete.Status, complete.Code));
        Assert.Equal([2, 3], complete.PassedOver.Select(p => p.Period));

        var untrusted = Expected(NotTrusted(Patent(Grant)));
        Assert.Equal((ExpectedRenewalStatus.CouldNotPlan, "reinstatement_not_trusted"), (untrusted.Status, untrusted.Code));
        var designItems = Expected(Reinstated(Patent(Grant), 1).With(DesignItems, FactValue.OfBoolean(true)));
        Assert.Equal((ExpectedRenewalStatus.CouldNotPlan, "reinstatement_design_items"), (designItems.Status, designItems.Code));

        // Abandoned means a period above the limit.
        Assert.Equal(ExpectedRenewalCodes.Abandoned, Expected(Reinstated(Patent(Grant).Recorded(2, 1), 1)).Code);
        Assert.Equal(3, Expected(Reinstated(Patent(Grant).Recorded(2, 1), 2)).Period);
    }

    [Theory(DisplayName = "405d: a state has one code, whether the plan says it or, when no version of the rule is in force on the date, the cycle itself")]
    [InlineData("missing")]
    [InlineData("abandoned")]
    [InlineData("complete")]
    [InlineData("outside the rule's range")]
    [InlineData("not started")]
    [InlineData("outside the calendar")]
    [InlineData("not trusted")]
    [InlineData("design items")]
    public void BothWaysToACode_Agree(string state)
    {
        var facts = state switch
        {
            "missing" => Patent(Grant).Without("asset.renewal.lastPaidPeriod"),
            "abandoned" => Patent(Grant).Recorded(1, null),
            "complete" => Patent(Grant).Recorded(3, 3),
            "not started" => Patent(Grant).With("asset.status.stageCode", "LAPSED"),
            "outside the calendar" => Reinstated(Patent("2010-06-15"), null, "2014-07-16"),
            "not trusted" => NotTrusted(Patent(Grant)),
            "design items" => Reinstated(Patent(Grant), 1).With(DesignItems, FactValue.OfBoolean(true)),
            _ => Patent(Grant),
        };
        var rule = ContentRule(Fee);
        if (state == "outside the rule's range")
        {
            rule["cycle"]!["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2020-12-31" };
        }

        var notInForce = rule.DeepClone().AsObject();
        notInForce["governingDate"] = new JsonObject { ["kind"] = "actionBaseDate" };
        notInForce["effective"] = new JsonObject { ["from"] = "2024-01-01" };

        var (said, asked) = (Expected(facts, [rule]), Expected(facts, [notInForce]));

        Assert.NotEqual(ExpectedRenewalCodes.RuleNotMatched, said.Code);
        Assert.NotEqual(ExpectedRenewalCodes.ContentDefect, said.Code);
        Assert.Equal((said.Status, said.Code), (asked.Status, asked.Code));
    }

    [Fact(DisplayName = "405d: every kind of diagnostic but a content defect has a code of its own: one that nobody added would read as a content defect")]
    public void EveryKind_HasItsCode()
    {
        var codeOf = typeof(ExpectedRenewal).GetMethod("CodeOf", BindingFlags.Static | BindingFlags.NonPublic)!;
        // A period passed over is said beside an answer and is never the reason for one (RenewalGapTests), nor is a block's left-out Task, so they have no code.
        var codes = Enum.GetValues<PlanDiagnosticKind>().Where(kind => kind is not (PlanDiagnosticKind.RenewalPeriodPassedOver or PlanDiagnosticKind.LeftOutByPerson)).Select(kind => (Kind: kind, (((ExpectedRenewalStatus Status, string Code))codeOf.Invoke(null, [kind])!).Code)).ToList();
        Assert.Equal([PlanDiagnosticKind.ContentDefect], codes.Where(c => c.Code == ExpectedRenewalCodes.ContentDefect).Select(c => c.Kind));
        Assert.Equal(codes.Count, codes.Select(c => c.Code).Distinct(StringComparer.Ordinal).Count());
    }
}
