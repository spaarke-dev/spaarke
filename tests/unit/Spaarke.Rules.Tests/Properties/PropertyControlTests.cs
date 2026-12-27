using NodaTime;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Tests.Evaluation.Fixtures;
using Spaarke.Rules.Tests.Metamorphic;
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

    [Fact(DisplayName = "Control: the samples take every Action type of a rule whose trigger is a list, and the one of a single trigger")]
    public void Triggers_ReadsBothForms()
    {
        var rule = RenewalFixtures.ContentRule("US-TM-RENEWAL-NEXT");
        Assert.Equal(["US.TM.RENEWAL.FILED", "US.TM.RENEWAL.NOT_PAYABLE"], SuiteInputs.Triggers(rule));

        rule["match"]!["trigger"] = "US.TM.RENEWAL.FILED";
        Assert.Equal(["US.TM.RENEWAL.FILED"], SuiteInputs.Triggers(rule));
    }

    [Fact(DisplayName = "Control (must fire): the one-step month property, with its own seed and generator, falsifies years-then-months arithmetic, and the message names seed and sample")]
    public void OneStepProperty_FalsifiesChainedArithmetic()
    {
        // The production property's seed, sample count and generator (review K-4b-1): the control proves that generator reaches 29 February.
        var failure = Assert.Throws<PropertyFalsifiedException>(() => Property.ForAll(
            DateOperatorProperties.MonthPartSeed,
            DateOperatorProperties.Samples,
            DateOperatorProperties.MonthPartSample,
            s => Assert.Equal(DateOperators.Plus(s.D, DatePeriod.Parse("P" + (12 * s.Y + s.M) + "M")), ChainedPlus(s.D, s.Y, s.M))));

        Assert.Contains("(seed 103)", failure.Message, StringComparison.Ordinal);
        Assert.Contains("-02-29", failure.Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Control (must fire): the bitemporal roll property falsifies a calendar lookup that ignores recordedAt")]
    [InlineData(SuiteInputs.Uspto)]
    [InlineData(SuiteInputs.Epo)]
    public void BitemporalProperty_FalsifiesALookupThatIgnoresRecordedAt(string calendarId)
    {
        // Wrong on purpose: every instant sees every closure on record now, whenever it was recorded.
        var failure = Assert.Throws<PropertyFalsifiedException>(() =>
            RollProperties.CheckBitemporal(calendarId, _ => SuiteInputs.ProductionCalendars.AsOf(calendarId, SuiteInputs.KnownAtNow)));

        Assert.Contains("(seed 205)", failure.Message, StringComparison.Ordinal);
        Assert.Contains("though it was recorded only at", failure.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Control (must fire): MR-6 falsifies calendars whose lookup ignores recordedAt")]
    public void AddingAClosureRelation_FalsifiesALookupThatIgnoresRecordedAt()
    {
        // Wrong on purpose: the closed day is visible at every instant, as if recordedAt were not read (recorded before any lookup).
        var always = Instant.FromUtc(1990, 1, 1, 0, 0);
        var failure = Assert.Throws<PropertyFalsifiedException>(() =>
            MetamorphicRelationTests.CheckAddingAClosure((closed, _) => SuiteInputs.WeekendOnly([SuiteInputs.Uspto], (closed, always))));

        Assert.Contains("(seed 406)", failure.Message, StringComparison.Ordinal);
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
