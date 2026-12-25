using NodaTime;
using Spaarke.Rules.Dates;
using Xunit;

namespace Spaarke.Rules.Tests.Properties;

/// <summary>
/// Properties of the date operators (design 13.2, NFR-10, task 113), each checked on seeded samples biased towards month ends, leap
/// days and year ends. A property names a law the legal arithmetic must keep whatever the content: a later base date never gives an
/// earlier due date, bounds bound, a period's month part is one step.
/// </summary>
public sealed class DateOperatorProperties
{
    /// <summary>The sample count of every property here; the must-fire controls reuse it.</summary>
    internal const int Samples = 2000;

    /// <summary>The seed of the one-step month property, shared with its must-fire control.</summary>
    internal const int MonthPartSeed = 103;

    private static readonly LocalDate Min = new(1990, 1, 1);
    private static readonly LocalDate Max = new(2080, 12, 31);

    /// <summary>The generator of the one-step month property, shared with its must-fire control (review K-4b-1).</summary>
    internal static (LocalDate D, int Y, int M, int A, int B, int W) MonthPartSample(Gen g) =>
        (g.Date(Min, Max), g.Int(1, 25), g.Int(1, 11), g.Int(1, 200), g.Int(1, 200), g.Int(1, 10));

    [Fact(DisplayName = "Property: plus and minus are monotone in the date (a later base date never gives an earlier result)")]
    public void PlusAndMinus_AreMonotoneInTheDate() => Property.ForAll(
        101,
        Samples,
        g => (Dates: g.DatePair(Min, Max), P: g.Period()),
        s =>
        {
            var (early, late) = s.Dates;
            Assert.True(DateOperators.Plus(early, s.P) <= DateOperators.Plus(late, s.P));
            Assert.True(DateOperators.Minus(early, s.P) <= DateOperators.Minus(late, s.P));
            Assert.True(DateOperators.GraceAfter(early, s.P) <= DateOperators.GraceAfter(late, s.P));
        });

    [Fact(DisplayName = "Property: plus is strictly later and monotone in the period (a longer offset never gives an earlier date)")]
    public void Plus_IsMonotoneInThePeriod() => Property.ForAll(
        102,
        Samples,
        g => (D: g.Date(Min, Max), P: g.Period(), ExtraMonths: g.Int(0, 6), ExtraDays: g.Int(0, 20)),
        s =>
        {
            var longer = DatePeriod.Parse("P" + (s.P.TotalMonths + s.ExtraMonths) + "M" + (s.P.TotalDays + s.ExtraDays) + "D");
            Assert.True(DateOperators.Plus(s.D, s.P) > s.D);
            Assert.True(DateOperators.Minus(s.D, s.P) < s.D);
            Assert.True(DateOperators.Plus(s.D, s.P) <= DateOperators.Plus(s.D, longer));
        });

    [Fact(DisplayName = "Property: a period's month part is one step (PnYmM = P(12n+m)M) and its day part adds (PaD then PbD = P(a+b)D, PnW = P7nD)")]
    public void Period_MonthPartIsOneStep_DayPartAdds() => Property.ForAll(
        MonthPartSeed,
        Samples,
        MonthPartSample,
        s =>
        {
            Assert.Equal(DateOperators.Plus(s.D, DatePeriod.Parse("P" + (12 * s.Y + s.M) + "M")), DateOperators.Plus(s.D, DatePeriod.Parse("P" + s.Y + "Y" + s.M + "M")));
            Assert.Equal(DateOperators.Plus(s.D, DatePeriod.FromDays(s.A + s.B)), DateOperators.Plus(DateOperators.Plus(s.D, DatePeriod.FromDays(s.A)), DatePeriod.FromDays(s.B)));
            Assert.Equal(DateOperators.Plus(s.D, DatePeriod.FromDays(7 * s.W)), DateOperators.Plus(s.D, DatePeriod.Parse("P" + s.W + "W")));
        });

    [Fact(DisplayName = "Property: month arithmetic clamps, never overshoots (d + nM - nM <= d, equal when the day is at most 28)")]
    public void MonthArithmetic_ClampsAndNeverOvershoots() => Property.ForAll(
        104,
        Samples,
        g => (D: g.Date(Min, Max), N: g.Int(1, 240)),
        s =>
        {
            var months = DatePeriod.FromMonths(s.N);
            var forward = DateOperators.Plus(s.D, months);
            var back = DateOperators.Minus(forward, months);
            Assert.True(back <= s.D);
            if (s.D.Day <= 28)
            {
                Assert.Equal(s.D, back);
            }

            // One step: the day number is kept, or clamped to the end of the shorter month.
            Assert.Equal(Math.Min(s.D.Day, CalendarSystem.Iso.GetDaysInMonth(forward.Year, forward.Month)), forward.Day);
        });

    [Fact(DisplayName = "Property: earliestOf <= every input <= latestOf; both are inputs; the order of the inputs does not matter")]
    public void EarliestAndLatestOf_BoundTheirInputs() => Property.ForAll(
        105,
        Samples,
        g => Enumerable.Range(0, g.Int(1, 6)).Select(_ => g.Date(Min, Max)).ToArray(),
        dates =>
        {
            var earliest = DateOperators.EarliestOf(dates);
            var latest = DateOperators.LatestOf(dates);
            Assert.True(earliest <= latest);
            Assert.All(dates, d => Assert.InRange(d, earliest, latest));
            Assert.Contains(earliest, dates);
            Assert.Contains(latest, dates);
            Assert.Equal(earliest, DateOperators.EarliestOf(dates.Reverse()));
            Assert.Equal(latest, DateOperators.LatestOf(dates.Reverse()));
        });

    [Fact(DisplayName = "Property: cap never exceeds its bar or the date (cap(d, bar) = min(d, bar))")]
    public void Cap_HoldsTheBar() => Property.ForAll(
        106,
        Samples,
        g => (D: g.Date(Min, Max), Bar: g.Date(Min, Max)),
        s =>
        {
            var capped = DateOperators.Cap(s.D, s.Bar);
            Assert.True(capped <= s.Bar && capped <= s.D);
            Assert.Equal(s.D <= s.Bar ? s.D : s.Bar, capped);
            Assert.Equal(capped, DateOperators.Cap(capped, s.Bar));
        });

    [Fact(DisplayName = "Property: endOfMonth is idempotent, stays in the month, is never earlier, and the next day starts a month")]
    public void EndOfMonth_IsIdempotent() => Property.ForAll(
        107,
        Samples,
        g => g.Date(Min, Max),
        d =>
        {
            var end = DateOperators.EndOfMonth(d);
            Assert.Equal(end, DateOperators.EndOfMonth(end));
            Assert.Equal((d.Year, d.Month), (end.Year, end.Month));
            Assert.True(end >= d);
            Assert.Equal(1, end.PlusDays(1).Day);
        });

    [Fact(DisplayName = "Property: the anniversary is plus whole years; 29 February goes to 28 February, or to 1 March under leapDay mar1, and nothing else differs")]
    public void Anniversary_IsPlusYears() => Property.ForAll(
        108,
        Samples,
        g => (D: g.Chance(20) ? new LocalDate(4 * g.Int(498, 519), 2, 29) : g.Date(Min, Max), N: g.Int(1, 30)),
        s =>
        {
            var feb28 = DateOperators.Anniversary(s.D, s.N);
            var mar1 = DateOperators.Anniversary(s.D, s.N, LeapDayPolicy.March1);
            Assert.Equal(DateOperators.Plus(s.D, DatePeriod.FromYears(s.N)), feb28);
            Assert.Equal(s.D.Year + s.N, feb28.Year);
            var leapDayLost = s.D is { Month: 2, Day: 29 } && !CalendarSystem.Iso.IsLeapYear(s.D.Year + s.N);
            Assert.Equal(leapDayLost ? feb28.PlusDays(1) : feb28, mar1);
        });

    [Fact(DisplayName = "Property: a window exists exactly when it opens on or before the day it closes (a one-day window included)")]
    public void Window_OpensOnOrBeforeItCloses() => Property.ForAll(
        110,
        Samples,
        g => (Open: g.Date(Min, Max), Days: g.Int(-3, 3)),
        s =>
        {
            var close = s.Open.PlusDays(s.Days);
            if (s.Days < 0)
            {
                Assert.Throws<ArgumentException>(() => DateOperators.Window(s.Open, close));
                return;
            }

            var window = DateOperators.Window(s.Open, close);
            Assert.Equal((s.Open, close), (window.Open, window.Close));
        });

    [Fact(DisplayName = "Property: period text is accepted exactly when it matches P[nY][nM][nW][nD], is not zero and its month and day totals fit (a regex oracle)")]
    public void PeriodParse_MatchesTheGrammar() => Property.ForAll(
        111,
        5000,
        g =>
        {
            const string alphabet = "PPYMWD0123456789";
            return g.Int(0, 3) switch
            {
                0 => new string(Enumerable.Range(0, g.Int(0, 8)).Select(_ => alphabet[g.Int(0, alphabet.Length - 1)]).ToArray()),
                1 => "P" + g.Int(0, 3) + "Y" + g.Int(0, 3) + "M",
                2 => "P" + (g.Chance(50) ? "2147483647" : "306783379") + g.Pick(["Y", "M", "W", "D"]) + (g.Chance(50) ? "1D" : string.Empty),
                _ => g.Period().ToString().Insert(g.Int(0, 2), g.Pick(["", "0", "P", "D", "X"])),
            };
        },
        text =>
        {
            var match = System.Text.RegularExpressions.Regex.Match(text, "^P(?=[0-9])(?:([0-9]+)Y)?(?:([0-9]+)M)?(?:([0-9]+)W)?(?:([0-9]+)D)?$");
            var expected = false;
            if (match.Success)
            {
                var parts = Enumerable.Range(1, 4).Select(i => match.Groups[i].Success ? decimal.Parse(match.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture) : 0m).ToArray();
                expected = parts.Any(p => p != 0) && parts.All(p => p <= int.MaxValue)
                    && (parts[0] * 12) + parts[1] <= int.MaxValue && (parts[2] * 7) + parts[3] <= int.MaxValue;
            }

            Assert.Equal(expected, DatePeriod.TryParse(text, out var period));
            if (expected)
            {
                Assert.True(period!.TotalMonths >= 0 && period.TotalDays >= 0);
            }
        });

    [Fact(DisplayName = "Property: two periods are equal exactly when every component is equal, and equal periods hash alike")]
    public void PeriodEquality_IsComponentEquality() => Property.ForAll(
        112,
        Samples,
        g =>
        {
            var p = g.Period();
            var q = g.Int(0, 2) switch
            {
                0 => DatePeriod.Parse(p.ToString()),
                1 => DatePeriod.Parse(g.Pick(Mutation.ContentMutationTests.PeriodNeighbours(p.ToString()))),
                _ => g.Period(),
            };
            return (P: p, Q: q);
        },
        s =>
        {
            var same = (s.P.Years, s.P.Months, s.P.Weeks, s.P.Days) == (s.Q.Years, s.Q.Months, s.Q.Weeks, s.Q.Days);
            Assert.Equal(same, s.P.Equals(s.Q));
            Assert.Equal(same, s.Q.Equals((object)s.P));
            if (same)
            {
                Assert.Equal(s.P.GetHashCode(), s.Q.GetHashCode());
            }
        });

    [Fact(DisplayName = "Property: shiftDays is invertible and a period's text round-trips (Parse(ToString(p)) = p)")]
    public void ShiftDaysInverts_PeriodTextRoundTrips() => Property.ForAll(
        109,
        Samples,
        g => (D: g.Date(Min, Max), N: g.Chance(50) ? g.Int(1, 400) : -g.Int(1, 400), P: g.Period()),
        s =>
        {
            Assert.Equal(s.D, DateOperators.ShiftDays(DateOperators.ShiftDays(s.D, s.N), -s.N));
            Assert.Equal(s.P, DatePeriod.Parse(s.P.ToString()));
            Assert.Equal(s.P.ToString(), DatePeriod.Parse(s.P.ToString()).ToString());
        });
}
