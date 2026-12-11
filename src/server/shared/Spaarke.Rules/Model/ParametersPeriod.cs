using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Spaarke.Rules.Model;

/// <summary>
/// A period value in a parameter set, in the schema's one canonical spelling (<c>$defs/period</c>): years with an optional 1-11
/// months (<c>P1Y6M</c>), or 1-11 months (<c>P6M</c>), or days (<c>P30D</c>). Unsigned, non-zero, and month-based and day-based
/// units never mix. Twelve months is written <c>P1Y</c>, so one length has one spelling.
/// </summary>
/// <remarks>
/// <para><b>Seam with task 103.</b> This type only carries a validated period out of a content file. The date arithmetic, which
/// applies <see cref="TotalMonths"/> as one addition, is task 103's <c>Dates.DatePeriod</c>; convert with
/// <c>DatePeriod.Parse(period.Text)</c>. It is kept separate on purpose: <c>DatePeriod</c> accepts a superset of this spelling
/// (weeks), and this type must reject it so a parameter file stays canonical (FR-01).</para>
/// </remarks>
/// <param name="Years">Years (0 when the period is months or days).</param>
/// <param name="Months">Months, 1-11 beside years, 1-11 alone, or 0.</param>
/// <param name="Days">Days (0 when the period is years or months).</param>
public readonly record struct ParametersPeriod(int Years, int Months, int Days)
{
    /// <summary>12 x years + months: the month part, applied as one addition.</summary>
    public int TotalMonths => (Years * 12) + Months;

    /// <summary>The canonical text (<c>P3Y6M</c>, <c>P6M</c>, <c>P14D</c>).</summary>
    public string Text
    {
        get
        {
            if (Days > 0)
            {
                return "P" + Days.ToString(CultureInfo.InvariantCulture) + "D";
            }

            return "P"
                + (Years > 0 ? Years.ToString(CultureInfo.InvariantCulture) + "Y" : string.Empty)
                + (Months > 0 ? Months.ToString(CultureInfo.InvariantCulture) + "M" : string.Empty);
        }
    }

    /// <summary>Parses the canonical spelling only. Returns false for anything else, including <c>P12M</c>, <c>P0D</c>, <c>P1W</c> and <c>P1M1D</c>.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out ParametersPeriod period)
    {
        period = default;
        if (text is null || text.Length > 16)
        {
            return false;
        }

        var match = ContentPatterns.Period.Match(text);
        if (!match.Success)
        {
            return false;
        }

        var years = Group(match, "y");
        var months = match.Groups["ym"].Success ? Group(match, "ym") : Group(match, "m");
        var days = Group(match, "d");
        period = new ParametersPeriod(years, months, days);
        return true;
    }

    /// <summary>Parses the canonical spelling; throws <see cref="FormatException"/> for anything else.</summary>
    public static ParametersPeriod Parse(string text) =>
        TryParse(text, out var period) ? period : throw new FormatException("'" + text + "' is not a canonical period (P3Y6M, P6M or P30D).");

    /// <inheritdoc />
    public override string ToString() => Text;

    private static int Group(System.Text.RegularExpressions.Match match, string name) =>
        match.Groups[name].Success ? int.Parse(match.Groups[name].Value, NumberStyles.None, CultureInfo.InvariantCulture) : 0;
}
