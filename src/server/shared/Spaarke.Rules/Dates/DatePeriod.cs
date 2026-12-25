using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Spaarke.Rules.Dates;

/// <summary>
/// An unsigned, non-zero ISO-8601 date period (<c>P3M</c>, <c>P3Y6M</c>, <c>P3W</c>, <c>P30D</c>): years, months, weeks and
/// days, no time part (spec FR-01, FR-02).
/// </summary>
/// <remarks>
/// <para><b>One step, never chained.</b> <see cref="DateOperators.Plus"/> applies the month part as ONE addition of
/// <see cref="TotalMonths"/> (12 × years + months), then the day part as one addition of <see cref="TotalDays"/>
/// (7 × weeks + days). Month addition clamps to the last day of a shorter month and is not associative
/// (Jan 31 + 1 month + 1 month = Mar 28, Jan 31 + 2 months = Mar 31; task 007), so <c>P1Y6M</c> is 18 months in one step, as
/// the rule schema defines it (<c>content/docketing/schema/rule.schema.json</c>, <c>$defs/period</c>). NodaTime's own
/// <c>Period</c> adds years and then months as two steps, which differs from a 29 February start, so it is not used here.</para>
/// <para>Parsing accepts the golden-case notation (<c>^P(?=[0-9])([0-9]+Y)?([0-9]+M)?([0-9]+W)?([0-9]+D)?$</c>), a superset of
/// the rule schema's canonical spelling. Canonical normalisation (one spelling per length) belongs to the canonical layer, not
/// here: <see cref="ToString"/> renders the components as given, minus zero components.</para>
/// </remarks>
public sealed class DatePeriod : IEquatable<DatePeriod>
{
    private static readonly char[] Units = ['Y', 'M', 'W', 'D'];

    private DatePeriod(int years, int months, int weeks, int days)
    {
        Years = years;
        Months = months;
        Weeks = weeks;
        Days = days;
        TotalMonths = checked((years * 12) + months);
        TotalDays = checked((weeks * 7) + days);
    }

    /// <summary>The years component.</summary>
    public int Years { get; }

    /// <summary>The months component.</summary>
    public int Months { get; }

    /// <summary>The weeks component.</summary>
    public int Weeks { get; }

    /// <summary>The days component.</summary>
    public int Days { get; }

    /// <summary>12 × <see cref="Years"/> + <see cref="Months"/>: the month part, applied as one step.</summary>
    public int TotalMonths { get; }

    /// <summary>7 × <see cref="Weeks"/> + <see cref="Days"/>: the day part, applied as one step after the month part.</summary>
    public int TotalDays { get; }

    /// <summary>A period of <paramref name="months"/> months (at least 1).</summary>
    public static DatePeriod FromMonths(int months) => new(0, Positive(months, nameof(months)), 0, 0);

    /// <summary>A period of <paramref name="years"/> years (at least 1).</summary>
    public static DatePeriod FromYears(int years) => new(Positive(years, nameof(years)), 0, 0, 0);

    /// <summary>A period of <paramref name="days"/> days (at least 1).</summary>
    public static DatePeriod FromDays(int days) => new(0, 0, 0, Positive(days, nameof(days)));

    /// <summary>Parses an ISO-8601 date period; throws <see cref="FormatException"/> when it is not one.</summary>
    public static DatePeriod Parse(string text) =>
        TryParse(text, out var period)
            ? period
            : throw new FormatException("'" + text + "' is not an unsigned, non-zero ISO-8601 date period (P[nY][nM][nW][nD]).");

    /// <summary>Parses an ISO-8601 date period: <c>P</c>, then at least one of <c>nY</c>, <c>nM</c>, <c>nW</c>, <c>nD</c> in that order, not all zero.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out DatePeriod? period)
    {
        period = null;
        if (string.IsNullOrEmpty(text) || text[0] != 'P' || text.Length < 3)
        {
            return false;
        }

        var values = new int[Units.Length];
        var nextUnit = 0;
        var position = 1;
        while (position < text.Length)
        {
            var digitsStart = position;
            long value = 0;
            while (position < text.Length && text[position] is >= '0' and <= '9')
            {
                value = (value * 10) + (text[position] - '0');
                if (value > int.MaxValue)
                {
                    return false;
                }

                position++;
            }

            if (position == digitsStart || position == text.Length)
            {
                return false;
            }

            var unit = Array.IndexOf(Units, text[position], nextUnit);
            if (unit < 0)
            {
                return false;
            }

            values[unit] = (int)value;
            nextUnit = unit + 1;
            position++;
        }

        if (values.All(v => v == 0))
        {
            return false;
        }

        try
        {
            period = new DatePeriod(values[0], values[1], values[2], values[3]);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>The ISO-8601 text, invariant: the non-zero components in Y, M, W, D order (<c>P3Y6M</c>).</summary>
    public override string ToString()
    {
        var text = new StringBuilder("P");
        Append(text, Years, 'Y');
        Append(text, Months, 'M');
        Append(text, Weeks, 'W');
        Append(text, Days, 'D');
        return text.ToString();
    }

    /// <inheritdoc />
    public bool Equals(DatePeriod? other) =>
        other is not null && Years == other.Years && Months == other.Months && Weeks == other.Weeks && Days == other.Days;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as DatePeriod);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Years, Months, Weeks, Days);

    private static int Positive(int value, string parameterName) =>
        value >= 1 ? value : throw new ArgumentOutOfRangeException(parameterName, "A date period is unsigned and non-zero.");

    private static void Append(StringBuilder text, int value, char unit)
    {
        if (value != 0)
        {
            text.Append(value.ToString(CultureInfo.InvariantCulture)).Append(unit);
        }
    }
}
