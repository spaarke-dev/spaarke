using NodaTime;

namespace Spaarke.Rules.Dates;

/// <summary>What the anniversary of 29 February is in a year without one.</summary>
public enum LeapDayPolicy
{
    /// <summary>28 February: the day number clamps to the end of the shorter month (NodaTime <c>PlusYears</c>; the golden corpus default).</summary>
    February28 = 0,

    /// <summary>1 March: the day after 28 February (rule schema <c>anniversary.leapDay = "mar1"</c>; counsel decides per office, SV-09).</summary>
    March1 = 1,
}

/// <summary>An open and a close date, open on or before close (the <c>window</c> operator).</summary>
public sealed class DateWindow
{
    internal DateWindow(LocalDate open, LocalDate close)
    {
        Open = open;
        Close = close;
    }

    /// <summary>The first day of the window.</summary>
    public LocalDate Open { get; }

    /// <summary>The last day of the window.</summary>
    public LocalDate Close { get; }
}

/// <summary>
/// The date operators of the closed operator set (spec FR-01, FR-02; design 6.1, 6.4) as pure functions on NodaTime
/// <see cref="LocalDate"/>. No clock, no zone, no calendar: a date goes in, a date comes out.
/// </summary>
/// <remarks>
/// <para><b>Month and year arithmetic</b> keeps the day number and clamps to the last day of a shorter month (EPC R.131(4),
/// PCT R.80.2, MPEP 710.01(a)); month end is never sticky, a rule that wants it says <see cref="EndOfMonth"/>. A period's month
/// part is applied in one step, never chained (see <see cref="DatePeriod"/>).</para>
/// <para><b>Not here.</b> <c>roll</c> and <c>notificationFiction</c> need calendars and belong to task 104. The step trace and the
/// computed/rolled pair are built by <see cref="DateChain"/>, which calls these functions.</para>
/// </remarks>
public static class DateOperators
{
    /// <summary><c>plus</c>: <paramref name="date"/> + the period's months in one step, then + its days in one step.</summary>
    public static LocalDate Plus(LocalDate date, DatePeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        return AddDays(AddMonths(date, period.TotalMonths), period.TotalDays);
    }

    /// <summary>
    /// <c>minus</c> (backward offset, legacy review R6 a): <paramref name="date"/> − the period's months in one step, then − its
    /// days. 31 March − 1 month = 28 February; 29 February 2028 − 1 year = 28 February 2027.
    /// </summary>
    public static LocalDate Minus(LocalDate date, DatePeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        return AddDays(AddMonths(date, -period.TotalMonths), -period.TotalDays);
    }

    /// <summary><c>endOfMonth</c>: the last day of <paramref name="date"/>'s month.</summary>
    public static LocalDate EndOfMonth(LocalDate date) => date.With(DateAdjusters.EndOfMonth);

    /// <summary>
    /// <c>anniversary</c>: the <paramref name="years"/>-th anniversary of <paramref name="date"/>, same month and day number; for
    /// 29 February in a common year, <paramref name="leapDay"/> decides between 28 February and 1 March.
    /// </summary>
    public static LocalDate Anniversary(LocalDate date, int years, LeapDayPolicy leapDay = LeapDayPolicy.February28)
    {
        if (years < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(years), "An anniversary is at least one year after the date.");
        }

        var anniversary = date.PlusYears(years);
        return leapDay == LeapDayPolicy.March1 && date.Month == 2 && date.Day == 29 && anniversary.Day != 29
            ? anniversary.PlusDays(1)
            : anniversary;
    }

    /// <summary><c>earliestOf</c>: the earliest of <paramref name="dates"/> (at least one).</summary>
    public static LocalDate EarliestOf(IEnumerable<LocalDate> dates) => Select(dates, preferEarlier: true);

    /// <summary><c>latestOf</c>: the latest of <paramref name="dates"/> (at least one).</summary>
    public static LocalDate LatestOf(IEnumerable<LocalDate> dates) => Select(dates, preferEarlier: false);

    /// <summary><c>cap</c>: <paramref name="date"/>, but never later than <paramref name="maximum"/> (a statutory bar).</summary>
    public static LocalDate Cap(LocalDate date, LocalDate maximum) => date <= maximum ? date : maximum;

    /// <summary><c>window</c>: the window from <paramref name="open"/> to <paramref name="close"/>; an inverted window is a content defect.</summary>
    public static DateWindow Window(LocalDate open, LocalDate close)
    {
        if (open > close)
        {
            throw new ArgumentException("A window opens on or before the day it closes.", nameof(open));
        }

        return new DateWindow(open, close);
    }

    /// <summary><c>graceAfter</c>: the end of a grace period of <paramref name="grace"/> after the (unrolled) due date <paramref name="due"/>.</summary>
    public static LocalDate GraceAfter(LocalDate due, DatePeriod grace) => Plus(due, grace);

    /// <summary><c>shiftDays</c>: <paramref name="date"/> moved by a non-zero number of days ("filing date − 1 day").</summary>
    public static LocalDate ShiftDays(LocalDate date, int days)
    {
        if (days == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(days), "A day shift is non-zero.");
        }

        return date.PlusDays(days);
    }

    /// <summary>Reserved in schema v1 (R6 c): always throws <see cref="ReservedOperatorException"/>.</summary>
    public static LocalDate PlusBusinessDays(LocalDate date, int days, string calendarId) =>
        throw new ReservedOperatorException("plusBusinessDays");

    /// <summary>Reserved in schema v1 (R6 d): always throws <see cref="ReservedOperatorException"/>.</summary>
    public static LocalDate NextFixedDate(LocalDate date, int month, int day) =>
        throw new ReservedOperatorException("nextFixedDate");

    /// <summary>Reserved in schema v1 (R6 e, a <c>plus</c> whose period is an Action fact): always throws <see cref="ReservedOperatorException"/>.</summary>
    public static LocalDate PlusStatedPeriod(LocalDate date, string periodFact) =>
        throw new ReservedOperatorException("statedPeriod");

    private static LocalDate AddMonths(LocalDate date, int months) => months == 0 ? date : date.PlusMonths(months);

    private static LocalDate AddDays(LocalDate date, int days) => days == 0 ? date : date.PlusDays(days);

    private static LocalDate Select(IEnumerable<LocalDate> dates, bool preferEarlier)
    {
        ArgumentNullException.ThrowIfNull(dates);
        using var enumerator = dates.GetEnumerator();
        if (!enumerator.MoveNext())
        {
            throw new ArgumentException("At least one date is needed.", nameof(dates));
        }

        var selected = enumerator.Current;
        while (enumerator.MoveNext())
        {
            var candidate = enumerator.Current;
            if (preferEarlier ? candidate < selected : candidate > selected)
            {
                selected = candidate;
            }
        }

        return selected;
    }
}
