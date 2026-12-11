using Spaarke.Rules.Dates;
using Xunit;

namespace Spaarke.Rules.Tests.Dates;

/// <summary>Parsing and rendering of ISO-8601 date periods (task 103).</summary>
public sealed class DatePeriodTests
{
    [Theory(DisplayName = "Parse: the golden notation's periods give their month and day totals")]
    [InlineData("P3M", 3, 0)]
    [InlineData("P10Y", 120, 0)]
    [InlineData("P3Y6M", 42, 0)]
    [InlineData("P1W", 0, 7)]
    [InlineData("P3W", 0, 21)]
    [InlineData("P30D", 0, 30)]
    [InlineData("P1M1D", 1, 1)]
    [InlineData("P0Y6M", 6, 0)]
    public void Parse_ValidPeriod_GivesMonthAndDayTotals(string text, int totalMonths, int totalDays)
    {
        var period = DatePeriod.Parse(text);

        Assert.Equal(totalMonths, period.TotalMonths);
        Assert.Equal(totalDays, period.TotalDays);
    }

    [Theory(DisplayName = "Parse: anything but an unsigned, non-zero P[nY][nM][nW][nD] is refused")]
    [InlineData("")]
    [InlineData("P")]
    [InlineData("P0D")]
    [InlineData("P0Y0M")]
    [InlineData("3M")]
    [InlineData("p3m")]
    [InlineData("P-3M")]
    [InlineData("P3")]
    [InlineData("PM")]
    [InlineData("P6M3Y")] // units out of order
    [InlineData("P3M3M")] // unit repeated
    [InlineData("P1DT2H")] // time part
    [InlineData("P3M ")]
    [InlineData("P٣M")] // Arabic-Indic digit: only ASCII digits count
    [InlineData("P99999999999M")] // overflow
    [InlineData("P200000000Y")] // 12 x years overflows
    public void TryParse_InvalidPeriod_ReturnsFalse(string text)
    {
        Assert.False(DatePeriod.TryParse(text, out _));
        Assert.Throws<FormatException>(() => DatePeriod.Parse(text));
    }

    [Theory(DisplayName = "ToString: renders the non-zero components in Y, M, W, D order, culture-independent")]
    [InlineData("P3Y6M", "P3Y6M")]
    [InlineData("P0Y6M", "P6M")]
    [InlineData("P12M", "P12M")]
    [InlineData("P2W3D", "P2W3D")]
    public void ToString_ParsedPeriod_RendersIsoText(string text, string expected)
    {
        var original = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
            Assert.Equal(expected, DatePeriod.Parse(text).ToString());
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }

    [Fact(DisplayName = "Factories: a zero or negative length is refused")]
    public void FromMonths_ZeroOrNegative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DatePeriod.FromMonths(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DatePeriod.FromDays(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DatePeriod.FromYears(0));
    }
}
