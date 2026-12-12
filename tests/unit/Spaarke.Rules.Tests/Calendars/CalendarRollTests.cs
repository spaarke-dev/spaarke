using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Model;
using Xunit;
using static Spaarke.Rules.Tests.Calendars.CalendarTestData;

namespace Spaarke.Rules.Tests.Calendars;

/// <summary>
/// Bitemporal lookup (NFR-05), union calendars (EPC R.134(1)) and the roll (forward, none, backward; FR-02, SV-01), on synthetic
/// 2027 calendars: 2027-06-12 is a Saturday, 2027-06-14 a Monday, 2027-06-10 a Thursday.
/// </summary>
public sealed class CalendarRollTests
{
    private static readonly Instant Before = Instant.FromUtc(2027, 1, 1, 0, 0);
    private static readonly Instant Recorded = Instant.FromUtc(2027, 3, 1, 0, 0);
    private static readonly Instant After = Instant.FromUtc(2027, 6, 1, 0, 0);

    [Fact(DisplayName = "NFR-05 negative: a closed day recorded after the as-of instant does not affect the result")]
    public void Roll_ClosureRecordedAfterAsOf_IsIgnored()
    {
        var set = Set(Office("OA", Closed("2027-06-14", Recorded)));

        var before = set.AsOf("OA", Before).Roll(Date("2027-06-12"), RuleRollMode.Forward);
        var atRecord = set.AsOf("OA", Recorded).Roll(Date("2027-06-12"), RuleRollMode.Forward);
        var after = set.AsOf("OA", After).Roll(Date("2027-06-12"), RuleRollMode.Forward);

        Assert.Equal("2027-06-14", Iso(before.Rolled));
        Assert.Equal(["2027-06-12", "2027-06-13"], before.Reason.SkippedDays.Select(d => Iso(d.Date)));
        Assert.False(set.AsOf("OA", Before).IsClosed(Date("2027-06-14")));
        Assert.Equal("2027-06-15", Iso(atRecord.Rolled));
        Assert.Equal("2027-06-15", Iso(after.Rolled));
        Assert.Equal(Before, before.Reason.CalendarKnownAt);
    }

    [Fact(DisplayName = "NFR-05: a withdrawn closure counts only between its record and its withdrawal")]
    public void Roll_WithdrawnClosure_CountsOnlyUntilWithdrawn()
    {
        var set = Set(Office("OA", Closed("2027-06-10", Recorded, withdrawnAt: After)));

        Assert.False(set.AsOf("OA", Before).IsClosed(Date("2027-06-10")));
        Assert.True(set.AsOf("OA", Recorded).IsClosed(Date("2027-06-10")));
        Assert.False(set.AsOf("OA", After).IsClosed(Date("2027-06-10")));
    }

    [Theory(DisplayName = "EPC R.134(1): a union calendar treats a day closed at any member office as closed")]
    [InlineData("OA")]
    [InlineData("OB")]
    [InlineData("OC")]
    public void Union_DayClosedAtOneMember_IsClosed(string closedMember)
    {
        var members = new[] { "OA", "OB", "OC" };
        var calendars = members.Select(m => m == closedMember ? Office(m, Closed("2027-06-10", label: "closed at " + m)) : Office(m)).ToList();
        calendars.Add(Union("UN", members));
        var view = Set([.. calendars]).AsOf("UN", After);

        var closures = view.ClosuresOn(Date("2027-06-10"));
        var roll = view.Roll(Date("2027-06-10"), RuleRollMode.Forward);

        Assert.True(view.IsClosed(Date("2027-06-10")));
        var closure = Assert.Single(closures);
        Assert.Equal(closedMember, closure.CalendarId);
        Assert.Equal(CalendarClosureKind.ClosedDay, closure.Kind);
        Assert.Equal("closed at " + closedMember, closure.Label);
        Assert.Equal("2027-06-11", Iso(roll.Rolled));
        Assert.Equal("UN", roll.Reason.CalendarId);
        Assert.Equal("2027.1", roll.Reason.CalendarVersion);
        Assert.Equal("EP", roll.Reason.Office);
        Assert.Equal("Europe/Berlin", roll.Reason.TimeZoneId);
    }

    [Fact(DisplayName = "EPC R.134(1) negative: a union is open on a weekday no member closes, and names each member closed on a shared day")]
    public void Union_OpenWhenNoMemberCloses_AndNamesEveryClosedMember()
    {
        var view = Set(Office("OA", Closed("2027-06-11")), Office("OB", Closed("2027-06-11")), Union("UN", "OA", "OB")).AsOf("UN", After);

        Assert.False(view.IsClosed(Date("2027-06-10")));
        Assert.Equal(["OA", "OB"], view.ClosuresOn(Date("2027-06-11")).Select(c => c.CalendarId));
        var weekend = Assert.Single(view.ClosuresOn(Date("2027-06-12")));
        Assert.Equal(new CalendarClosure("UN", "EP", CalendarClosureKind.Weekend, null, null, false), weekend);
    }

    [Fact(DisplayName = "FR-02: roll none returns the computed date unchanged, even on a closed day")]
    public void Roll_None_ReturnsComputedUnchanged()
    {
        var view = Set(Office("OA", Closed("2027-06-14"))).AsOf("OA", After);

        var viaView = view.Roll(Date("2027-06-12"), RuleRollMode.None);
        var viaChain = DateChain.Empty.Anchor(Anchor.Of("due", Date("2027-06-12"))).Roll(RuleRollMode.None, null).ToResult();

        Assert.Equal("2027-06-12", Iso(viaView.Rolled));
        Assert.Same(RollReason.NotRolled, viaView.Reason);
        Assert.Equal(DateOutcome.Date, viaChain.Outcome);
        Assert.Equal(viaChain.Computed, viaChain.Rolled);
        Assert.Equal(RuleRollMode.None, viaChain.RollReason!.Mode);
        Assert.Null(viaChain.RollReason.CalendarId);
        Assert.False(viaChain.RollReason.Moved);
        Assert.Equal(["anchor 2027-06-12"], viaChain.RenderTrace());
    }

    [Fact(DisplayName = "FR-02: roll forward goes to the next open day; backward to the previous one (SV-01); an open day does not move")]
    public void Roll_ForwardAndBackward_FindTheNearestOpenDay()
    {
        var view = Set(Office("OA", Closed("2027-06-14", label: "Holiday"), Closed("2027-06-11"))).AsOf("OA", After);

        var forward = view.Roll(Date("2027-06-12"), RuleRollMode.Forward);
        var backward = view.Roll(Date("2027-06-13"), RuleRollMode.Backward);
        var open = view.Roll(Date("2027-06-10"), RuleRollMode.Forward);

        Assert.Equal("2027-06-15", Iso(forward.Rolled));
        Assert.Equal(["2027-06-12", "2027-06-13", "2027-06-14"], forward.Reason.SkippedDays.Select(d => Iso(d.Date)));
        Assert.Equal(CalendarClosureKind.Weekend, forward.Reason.SkippedDays[0].Closures[0].Kind);
        Assert.Equal("Holiday", forward.Reason.SkippedDays[2].Closures[0].Label);
        Assert.Equal(CalendarTestData.SourceId, forward.Reason.SkippedDays[2].Closures[0].SourceRef);
        Assert.Equal("2027-06-10", Iso(backward.Rolled));
        Assert.Equal(["2027-06-13", "2027-06-12", "2027-06-11"], backward.Reason.SkippedDays.Select(d => Iso(d.Date)));
        Assert.Equal("2027-06-10", Iso(open.Rolled));
        Assert.False(open.Reason.Moved);
    }

    [Fact(DisplayName = "FR-02: the chain keeps the computed date, sets the rolled date and reason, and traces a roll that moves")]
    public void Chain_Roll_SetsTheComputedRolledPair()
    {
        var view = Set(Office("OA")).AsOf("OA", After);

        var result = DateChain.Empty
            .Anchor(Anchor.Of("documentDate", Date("2027-02-10")))
            .Plus(DatePeriod.Parse("P4M"))
            .ShiftDays(2)
            .Roll(RuleRollMode.Forward, view)
            .ToResult();

        Assert.Equal(DateOutcome.Date, result.Outcome);
        Assert.Equal("2027-06-12", Iso(result.Computed));
        Assert.Equal("2027-06-14", Iso(result.Rolled));
        Assert.True(result.RollReason!.Moved);
        Assert.Equal("roll forward -> 2027-06-14", result.RenderTrace()[^1]);
        Assert.Same(result.RollReason, result.Trace[^1].Roll);
    }

    [Fact(DisplayName = "FR-02 negative: a roll that leaves the calendar's coverage gives no rolled date, never a guess")]
    public void Roll_LeavesCoverage_IsOutsideCalendarCoverage()
    {
        var view = Set(Office("OA")).AsOf("OA", After);

        var midRoll = view.Roll(Date("2027-12-31"), RuleRollMode.Backward);
        var leaves = DateChain.Empty.Anchor(Anchor.Of("due", Date("2027-12-31"))).ShiftDays(1).Roll(RuleRollMode.Forward, view).ToResult();
        var saturdayAtEdge = Set(Office("OB", Closed("2027-01-01"))).AsOf("OB", After).Roll(Date("2027-01-02"), RuleRollMode.Backward);

        Assert.Equal("2027-12-31", Iso(midRoll.Rolled));
        Assert.Equal(DateOutcome.OutsideCalendarCoverage, leaves.Outcome);
        Assert.Equal("2028-01-01", Iso(leaves.Computed));
        Assert.Null(leaves.Rolled);
        Assert.Equal("2028-01-01", Iso(leaves.RollReason!.OutsideCoverageOn));
        Assert.False(leaves.RollReason.Moved);
        Assert.Equal("roll forward -> outside calendar coverage", leaves.RenderTrace()[^1]);
        Assert.Null(saturdayAtEdge.Rolled);
        Assert.Equal("2026-12-31", Iso(saturdayAtEdge.Reason.OutsideCoverageOn));
    }

    [Fact(DisplayName = "FR-02 negative: the roll is the last step and names a calendar exactly when it is not none")]
    public void Chain_Roll_IsLastAndMatchesItsCalendar()
    {
        var view = Set(Office("OA")).AsOf("OA", After);
        var anchored = DateChain.Empty.Anchor(Anchor.Of("due", Date("2027-06-10")));
        var rolled = anchored.Roll(RuleRollMode.Forward, view);

        Assert.Throws<InvalidOperationException>(() => rolled.Plus(DatePeriod.Parse("P1M")));
        Assert.Throws<InvalidOperationException>(() => rolled.Roll(RuleRollMode.Forward, view));
        Assert.Throws<ArgumentException>(() => anchored.Roll(RuleRollMode.None, view));
        Assert.Throws<ArgumentException>(() => anchored.Roll(RuleRollMode.Backward, null));
        Assert.Throws<InvalidOperationException>(() => DateChain.Empty.Roll(RuleRollMode.None, null));
    }

    [Fact(DisplayName = "FR-03: a chain that cannot evaluate stays so through the roll, with no rolled date")]
    public void Chain_Roll_AfterMissingAnchor_CannotEvaluate()
    {
        var view = Set(Office("OA")).AsOf("OA", After);

        var result = DateChain.Empty
            .Anchor(Anchor.From("grantDate", new Dictionary<string, LocalDate?>(StringComparer.Ordinal) { ["grantDate"] = null }))
            .Plus(DatePeriod.Parse("P3Y6M"))
            .Roll(RuleRollMode.Forward, view)
            .ToResult();

        Assert.Equal(DateOutcome.CannotEvaluate, result.Outcome);
        Assert.Null(result.Rolled);
        Assert.Null(result.RollReason);
        Assert.Equal(["grantDate"], result.MissingAttributes);
    }
}
