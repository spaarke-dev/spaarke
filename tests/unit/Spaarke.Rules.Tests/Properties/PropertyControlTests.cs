using NodaTime;
using Spaarke.Rules.Dates;
using Xunit;

namespace Spaarke.Rules.Tests.Properties;

/// <summary>
/// Must-fire controls for the property harness (task 113): a property checked against a deliberately wrong implementation must be
/// falsified, with a reproducible message, or the green properties prove nothing.
/// </summary>
public sealed class PropertyControlTests
{
    private static readonly LocalDate Min = new(1990, 1, 1);
    private static readonly LocalDate Max = new(2080, 12, 31);

    /// <summary>Years then months as two steps: NodaTime's own Period behaviour, which <see cref="DatePeriod"/> rejects (29 Feb + 1Y6M).</summary>
    private static LocalDate ChainedPlus(LocalDate date, int years, int months) => date.PlusYears(years).PlusMonths(months);

    [Fact(DisplayName = "Control (must fire): the one-step month property falsifies years-then-months arithmetic, and the message names seed and sample")]
    public void OneStepProperty_FalsifiesChainedArithmetic()
    {
        var failure = Assert.Throws<PropertyFalsifiedException>(() => Property.ForAll(
            103,
            2000,
            g => (D: g.Chance(30) ? new LocalDate(4 * g.Int(498, 519), 2, 29) : g.Date(Min, Max), Y: g.Int(1, 25), M: g.Int(1, 11)),
            s => Assert.Equal(DateOperators.Plus(s.D, DatePeriod.Parse("P" + (12 * s.Y + s.M) + "M")), ChainedPlus(s.D, s.Y, s.M))));

        Assert.Contains("(seed 103)", failure.Message, StringComparison.Ordinal);
        Assert.Contains("-02-29", failure.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Control (must fire): the monotonicity property falsifies a plus that wraps at month end")]
    public void MonotonicityProperty_FalsifiesAWrappingPlus() => Assert.Throws<PropertyFalsifiedException>(() => Property.ForAll(
        101,
        2000,
        g => (Dates: g.DatePair(Min, Max), N: g.Int(1, 12)),
        s =>
        {
            // Wrong on purpose: overflow days spill into the next month (31 Jan 2025 + 1M = 3 Mar), so 31 Jan lands after 1 Feb (1 Mar).
            static LocalDate Wrapping(LocalDate d, int months) => new LocalDate(d.Year, d.Month, 1).PlusMonths(months).PlusDays(d.Day - 1);

            var (early, late) = s.Dates;
            Assert.True(Wrapping(early, s.N) <= Wrapping(late, s.N));
        }));
}
