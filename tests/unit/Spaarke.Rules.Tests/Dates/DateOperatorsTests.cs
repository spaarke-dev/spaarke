using NodaTime;
using Spaarke.Rules.Dates;
using Xunit;

namespace Spaarke.Rules.Tests.Dates;

/// <summary>The date operators of FR-01/FR-02 (task 103). Month semantics follow the task 002 golden corpus.</summary>
public sealed class DateOperatorsTests
{
    private static LocalDate D(int year, int month, int day) => new(year, month, day);

    private static DatePeriod P(string text) => DatePeriod.Parse(text);

    [Theory(DisplayName = "plus: month and year periods keep the day number and clamp to a shorter month's end")]
    [InlineData(2027, 3, 31, "P3M", 2027, 6, 30)] // 31st into a 30-day month (case-001)
    [InlineData(2027, 1, 31, "P1M", 2027, 2, 28)] // into February, common year (case-002)
    [InlineData(2028, 1, 31, "P1M", 2028, 2, 29)] // into February, leap year
    [InlineData(2027, 2, 28, "P3M", 2027, 5, 28)] // 28 Feb keeps the 28th, month end is not sticky (case-003)
    [InlineData(2028, 2, 29, "P12M", 2029, 2, 28)] // 29 Feb + 12 months
    [InlineData(2026, 11, 30, "P3M", 2027, 2, 28)] // MPEP 710.02(e): Nov 30 + 3 months
    [InlineData(2026, 11, 30, "P4M", 2027, 3, 30)] // ... + 4 months is Mar 30, never Mar 28
    [InlineData(2023, 8, 15, "P3Y6M", 2027, 2, 15)] // composite years and months (case-028)
    [InlineData(2027, 3, 10, "P1W", 2027, 3, 17)] // weeks across a DST change are calendar days (case-007)
    [InlineData(2027, 3, 10, "P30D", 2027, 4, 9)]
    public void Plus_Period_FollowsCalendarMonthArithmetic(int y, int m, int d, string period, int ey, int em, int ed)
    {
        Assert.Equal(D(ey, em, ed), DateOperators.Plus(D(y, m, d), P(period)));
    }

    [Fact(DisplayName = "plus: a month period is one step from its anchor; chaining two steps gives a different date (task 007)")]
    public void Plus_TwoMonthsFromJanuary31_IsOneStepNotTwoChainedSteps()
    {
        var anchor = D(2027, 1, 31);

        var oneStep = DateOperators.Plus(anchor, P("P2M"));
        var chained = DateOperators.Plus(DateOperators.Plus(anchor, P("P1M")), P("P1M"));

        Assert.Equal(D(2027, 3, 31), oneStep);
        Assert.Equal(D(2027, 3, 28), chained);
    }

    [Fact(DisplayName = "plus: years and months are one addition of 12Y+M months, unlike NodaTime's Period (years, then months)")]
    public void Plus_YearsAndMonthsFromLeapDay_AppliesThemAsOneMonthAddition()
    {
        var leapDay = D(2020, 2, 29);

        var result = DateOperators.Plus(leapDay, P("P1Y1M"));

        // 13 months from 29 Feb 2020 is 29 Mar 2021. NodaTime's Period adds 1 year (28 Feb 2021) and then 1 month (28 Mar 2021);
        // the rule schema defines P1Y1M as ONE addition of 13 months, so the library must not use Period here.
        Assert.Equal(D(2021, 3, 29), result);
        Assert.Equal(D(2021, 3, 28), leapDay + (Period.FromYears(1) + Period.FromMonths(1)));
    }

    [Theory(DisplayName = "minus: backward offsets clamp like forward ones (case-039)")]
    [InlineData(2027, 9, 10, "P3W", 2027, 8, 20)]
    [InlineData(2027, 3, 31, "P1M", 2027, 2, 28)]
    [InlineData(2028, 2, 29, "P1Y", 2027, 2, 28)]
    public void Minus_Period_CountsBackward(int y, int m, int d, string period, int ey, int em, int ed)
    {
        Assert.Equal(D(ey, em, ed), DateOperators.Minus(D(y, m, d), P(period)));
    }

    [Fact(DisplayName = "Property: plus(n days) then minus(n days) returns the original date")]
    public void PlusThenMinus_DayPeriods_ReturnTheOriginalDate()
    {
        int[] lengths = [1, 2, 6, 7, 10, 14, 28, 29, 30, 31, 59, 60, 90, 91, 180, 182, 365, 366, 731, 1000, 3653];
        var failures = new List<string>();

        for (var date = D(2023, 1, 1); date <= D(2029, 12, 31); date = date.PlusDays(1))
        {
            foreach (var days in lengths)
            {
                foreach (var period in new[] { DatePeriod.FromDays(days), P("P" + days + "D"), days % 7 == 0 ? P("P" + (days / 7) + "W") : null })
                {
                    if (period is null)
                    {
                        continue;
                    }

                    var back = DateOperators.Minus(DateOperators.Plus(date, period), period);
                    if (back != date)
                    {
                        failures.Add(NodaTime.Text.LocalDatePattern.Iso.Format(date) + " " + period);
                    }
                }
            }
        }

        Assert.Empty(failures);
    }

    [Fact(DisplayName = "Property: a later anchor never gives an earlier date for the same month period (FR-03)")]
    public void Plus_LaterAnchor_NeverGivesAnEarlierDate()
    {
        for (var months = 1; months <= 30; months++)
        {
            var period = DatePeriod.FromMonths(months);
            var previous = DateOperators.Plus(D(2026, 1, 1), period);
            for (var date = D(2026, 1, 2); date <= D(2029, 12, 31); date = date.PlusDays(1))
            {
                var due = DateOperators.Plus(date, period);
                Assert.True(due >= previous, "Monotonicity broken at " + NodaTime.Text.LocalDatePattern.Iso.Format(date) + " + " + period);
                previous = due;
            }
        }
    }

    [Theory(DisplayName = "endOfMonth: the last day of the month, leap years included")]
    [InlineData(2026, 9, 5, 2026, 9, 30)]
    [InlineData(2027, 2, 1, 2027, 2, 28)]
    [InlineData(2028, 2, 10, 2028, 2, 29)]
    [InlineData(2027, 12, 31, 2027, 12, 31)]
    public void EndOfMonth_AnyDay_ReturnsTheLastDayOfItsMonth(int y, int m, int d, int ey, int em, int ed)
    {
        Assert.Equal(D(ey, em, ed), DateOperators.EndOfMonth(D(y, m, d)));
    }

    [Theory(DisplayName = "anniversary: same month and day; 29 February follows the leap-day policy in a common year")]
    [InlineData(2018, 9, 5, 8, LeapDayPolicy.February28, 2026, 9, 5)]
    [InlineData(2020, 2, 29, 8, LeapDayPolicy.February28, 2028, 2, 29)] // leap to leap (case-043)
    [InlineData(2020, 2, 29, 1, LeapDayPolicy.February28, 2021, 2, 28)]
    [InlineData(2020, 2, 29, 1, LeapDayPolicy.March1, 2021, 3, 1)]
    [InlineData(2020, 2, 29, 4, LeapDayPolicy.March1, 2024, 2, 29)]
    [InlineData(2021, 2, 28, 3, LeapDayPolicy.March1, 2024, 2, 28)] // only 29 Feb is affected by the policy
    public void Anniversary_Years_KeepsMonthAndDay(int y, int m, int d, int years, LeapDayPolicy policy, int ey, int em, int ed)
    {
        Assert.Equal(D(ey, em, ed), DateOperators.Anniversary(D(y, m, d), years, policy));
    }

    [Fact(DisplayName = "anniversary: fewer than one year is refused")]
    public void Anniversary_ZeroYears_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DateOperators.Anniversary(D(2027, 1, 1), 0));
    }

    [Fact(DisplayName = "earliestOf / latestOf: pick the earliest or latest date whatever the order")]
    public void EarliestOfAndLatestOf_UnorderedDates_PickTheExtremes()
    {
        LocalDate[] dates = [D(2027, 6, 30), D(2027, 4, 19), D(2028, 1, 1), D(2027, 4, 19)];

        Assert.Equal(D(2027, 4, 19), DateOperators.EarliestOf(dates));
        Assert.Equal(D(2028, 1, 1), DateOperators.LatestOf(dates));
        Assert.Throws<ArgumentException>(() => DateOperators.EarliestOf([]));
    }

    [Theory(DisplayName = "cap: a date after the maximum becomes the maximum; an earlier one is kept")]
    [InlineData(2027, 8, 11, 2027, 7, 11)]
    [InlineData(2027, 6, 11, 2027, 6, 11)]
    [InlineData(2027, 7, 11, 2027, 7, 11)]
    public void Cap_AgainstStatutoryBar_NeverExceedsIt(int y, int m, int d, int ey, int em, int ed)
    {
        Assert.Equal(D(ey, em, ed), DateOperators.Cap(D(y, m, d), D(2027, 7, 11)));
    }

    [Fact(DisplayName = "window: open on or before close; an inverted window is refused")]
    public void Window_OpenAfterClose_Throws()
    {
        var window = DateOperators.Window(D(2026, 8, 15), D(2027, 2, 15));

        Assert.Equal(D(2026, 8, 15), window.Open);
        Assert.Equal(D(2027, 2, 15), window.Close);
        Assert.Throws<ArgumentException>(() => DateOperators.Window(D(2027, 2, 16), D(2027, 2, 15)));
    }

    [Fact(DisplayName = "graceAfter: the grace period runs from the unrolled due date (case-029)")]
    public void GraceAfter_SixMonths_EndsSixMonthsAfterTheDueDate()
    {
        Assert.Equal(D(2028, 1, 11), DateOperators.GraceAfter(D(2027, 7, 11), P("P6M")));
    }

    [Theory(DisplayName = "shiftDays: moves by whole days across month and leap boundaries (case-041)")]
    [InlineData(2027, 3, 1, -1, 2027, 2, 28)]
    [InlineData(2028, 3, 1, -1, 2028, 2, 29)]
    [InlineData(2027, 12, 31, 1, 2028, 1, 1)]
    public void ShiftDays_NonZero_MovesByDays(int y, int m, int d, int days, int ey, int em, int ed)
    {
        Assert.Equal(D(ey, em, ed), DateOperators.ShiftDays(D(y, m, d), days));
    }

    [Fact(DisplayName = "shiftDays: a zero shift is refused")]
    public void ShiftDays_Zero_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DateOperators.ShiftDays(D(2027, 1, 1), 0));
    }

    [Fact(DisplayName = "Negative: plusBusinessDays is reserved in v1 and throws ReservedOperatorException")]
    public void PlusBusinessDays_ReservedInV1_ThrowsReservedOperatorException()
    {
        var thrown = Assert.Throws<ReservedOperatorException>(() => DateOperators.PlusBusinessDays(D(2027, 5, 24), 10, "FIX-USPTO"));

        Assert.Equal("plusBusinessDays", thrown.OperatorName);
    }

    [Fact(DisplayName = "Negative: nextFixedDate, statedPeriod and the actionFactDate anchor are reserved in v1")]
    public void OtherReservedOperators_ReservedInV1_ThrowReservedOperatorException()
    {
        Assert.Equal("nextFixedDate", Assert.Throws<ReservedOperatorException>(() => DateOperators.NextFixedDate(D(2027, 5, 10), 4, 1)).OperatorName);
        Assert.Equal("statedPeriod", Assert.Throws<ReservedOperatorException>(() => DateOperators.PlusStatedPeriod(D(2027, 3, 15), "statedPeriod")).OperatorName);
        Assert.Equal("actionFactDate", Assert.Throws<ReservedOperatorException>(() => Anchor.ActionFactDate("hearingDate")).OperatorName);
    }
}
