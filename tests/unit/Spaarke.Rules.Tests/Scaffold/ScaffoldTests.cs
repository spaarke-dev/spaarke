using NodaTime;
using NodaTime.Testing;
using NodaTime.Text;
using Xunit;

namespace Spaarke.Rules.Tests.Scaffold;

/// <summary>
/// The scaffold's one real behaviour: the time-zone pin (spaarke-rules-engine-r1 task 100, notes/nodatime-net10.md).
/// </summary>
public class ScaffoldTests
{
    [Fact(DisplayName = "The pinned TZDB version equals the TZDB embedded in the referenced NodaTime package")]
    public void PinnedTzdbVersionMatchesTheEmbeddedTzdb()
    {
        // A NodaTime bump that silently moves TZDB fails here until PinnedTzdbVersion, the bundle manifest and the
        // golden corpus are updated together.
        Assert.Equal(PinnedTimeZoneData.PinnedTzdbVersion, NodaTime.TimeZones.TzdbDateTimeZoneSource.Default.TzdbVersion);
    }

    [Fact(DisplayName = "Zones come from the embedded TZDB, not the host OS")]
    public void ZonesComeFromTheEmbeddedTzdb()
    {
        Assert.StartsWith("TZDB:", PinnedTimeZoneData.Zones.VersionId, StringComparison.Ordinal);

        // 2026-06-30T20:00Z is already 2026-07-01 in Tokyo: the office-zone date differs from the UTC date.
        var instant = Instant.FromUtc(2026, 6, 30, 20, 0);
        var tokyo = PinnedTimeZoneData.Zones["Asia/Tokyo"];

        Assert.Equal(new LocalDate(2026, 7, 1), instant.InZone(tokyo).Date);
        Assert.Equal(new LocalDate(2026, 6, 30), instant.InUtc().Date);
    }

    [Fact(DisplayName = "Dates format with the invariant ISO pattern whatever the thread culture")]
    public void IsoPatternIsCultureIndependent()
    {
        var original = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("2026-02-28", LocalDatePattern.Iso.Format(new LocalDate(2026, 2, 28)));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
        }
    }

    [Fact(DisplayName = "Time enters as an argument: a FakeClock gives a stable office-zone date")]
    public void TimeEntersAsAnArgument()
    {
        // 2026-03-01T04:30Z is still 2026-02-28 in New York.
        var clock = new FakeClock(Instant.FromUtc(2026, 3, 1, 4, 30));
        var newYork = PinnedTimeZoneData.Zones["America/New_York"];

        Assert.Equal(new LocalDate(2026, 2, 28), clock.GetCurrentInstant().InZone(newYork).Date);
    }
}
