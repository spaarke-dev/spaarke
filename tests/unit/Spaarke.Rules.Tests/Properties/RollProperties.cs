using NodaTime;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Properties;

/// <summary>
/// Properties of the roll on the production calendars (task 204): USPTO, an office calendar, and EPO, a union of its filing offices
/// (EPC R.134(1)). Dates are drawn inside each calendar's coverage with a margin, so a roll never leaves it.
/// </summary>
public sealed class RollProperties
{
    private const int Samples = 1500;

    public static TheoryData<string> CalendarIds() => new() { SuiteInputs.Uspto, SuiteInputs.Epo };

    private static CalendarView View(string calendarId) => SuiteInputs.ProductionCalendars.AsOf(calendarId, SuiteInputs.KnownAtNow);

    private static LocalDate InCoverage(Gen g, CalendarView view) =>
        g.Date(view.Calendar.Coverage.Start.PlusDays(30), view.Calendar.Coverage.End.PlusDays(-30));

    [Theory(DisplayName = "Property: roll is idempotent (rolling a rolled date does not move it), forward and backward")]
    [MemberData(nameof(CalendarIds))]
    public void Roll_IsIdempotent(string calendarId)
    {
        var view = View(calendarId);
        Property.ForAll(201, Samples, g => (D: InCoverage(g, view), Mode: g.Chance(50) ? RuleRollMode.Forward : RuleRollMode.Backward), s =>
        {
            var once = view.Roll(s.D, s.Mode).Rolled!.Value;
            var twice = view.Roll(once, s.Mode);
            Assert.Equal(once, twice.Rolled);
            Assert.False(twice.Reason.Moved);
        });
    }

    [Theory(DisplayName = "Property: roll lands on the nearest open day in its direction (every day passed over is closed); none never moves")]
    [MemberData(nameof(CalendarIds))]
    public void Roll_LandsOnTheNearestOpenDay(string calendarId)
    {
        var view = View(calendarId);
        Property.ForAll(202, Samples, g => InCoverage(g, view), d =>
        {
            var forward = view.Roll(d, RuleRollMode.Forward).Rolled!.Value;
            var backward = view.Roll(d, RuleRollMode.Backward).Rolled!.Value;
            Assert.True(backward <= d && d <= forward);
            Assert.False(view.IsClosed(forward));
            Assert.False(view.IsClosed(backward));
            for (var day = backward.PlusDays(1); day < forward; day = day.PlusDays(1))
            {
                if (day != d || view.IsClosed(d))
                {
                    Assert.True(view.IsClosed(day), day + " is open but the roll passed over it");
                }
            }

            Assert.Equal(d, view.Roll(d, RuleRollMode.None).Rolled);
            Assert.Equal(view.IsClosed(d), forward != d);
        });
    }

    [Theory(DisplayName = "Property: roll is monotone (a later date never rolls to an earlier day), forward and backward")]
    [MemberData(nameof(CalendarIds))]
    public void Roll_IsMonotone(string calendarId)
    {
        var view = View(calendarId);
        Property.ForAll(203, Samples, g => g.DatePair(view.Calendar.Coverage.Start.PlusDays(30), view.Calendar.Coverage.End.PlusDays(-30)), s =>
        {
            var (early, late) = s;
            Assert.True(view.Roll(early, RuleRollMode.Forward).Rolled <= view.Roll(late, RuleRollMode.Forward).Rolled);
            Assert.True(view.Roll(early, RuleRollMode.Backward).Rolled <= view.Roll(late, RuleRollMode.Backward).Rolled);
        });
    }

    [Fact(DisplayName = "Property: the EPO union is closed exactly on the days one of its member offices is closed")]
    public void Union_IsClosedWhenAnyMemberIsClosed()
    {
        var union = View(SuiteInputs.Epo);
        Assert.NotEmpty(union.Members);
        var members = union.Members.Select(m => SuiteInputs.ProductionCalendars.AsOf(m.CalendarId, SuiteInputs.KnownAtNow)).ToList();
        Property.ForAll(204, Samples, g => InCoverage(g, union), d => Assert.Equal(members.Any(m => m.IsClosed(d)), union.IsClosed(d)));
    }

    [Theory(DisplayName = "Property: a closure recorded later is invisible before it is recorded (an earlier as-of instant never sees more closed days)")]
    [MemberData(nameof(CalendarIds))]
    public void Bitemporal_EarlierAsOfSeesNoMoreClosures(string calendarId)
    {
        var now = View(calendarId);
        var recorded = now.Calendar.ClosedDays.Select(c => c.RecordedAt).Concat(now.Members.SelectMany(m => m.ClosedDays).Select(c => c.RecordedAt)).Where(i => i < now.AsOf).Distinct().Order().ToList();
        Assert.NotEmpty(recorded);
        Property.ForAll(205, Samples, g => (D: InCoverage(g, now), At: g.Pick(recorded) + Duration.FromSeconds(g.Int(-1, 0))), s =>
        {
            // Closures are only ever added in the production files (none is withdrawn), so the set seen grows with the instant;
            // the instants are drawn around the recording instants, where the set changes.
            var earlier = SuiteInputs.ProductionCalendars.AsOf(calendarId, s.At);
            if (earlier.IsClosed(s.D))
            {
                Assert.True(now.IsClosed(s.D));
            }

            Assert.True(earlier.Roll(s.D, RuleRollMode.Forward).Rolled <= now.Roll(s.D, RuleRollMode.Forward).Rolled);
        });
    }
}
