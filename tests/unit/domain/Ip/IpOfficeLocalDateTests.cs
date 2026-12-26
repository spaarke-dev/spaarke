using FluentAssertions;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064g-1 (rules-engine: office-local calendar dates; uac-r2 final ruling): <see cref="IpOfficeLocalDate.HasPassed"/>,
/// the one judgement W5's lapse-date close and the will-lapse sweep (064f) share. Each zoned case is one a UTC reading gets wrong.
/// KEEP path: tests/unit/domain (ADR-038).
/// </summary>
public sealed class IpOfficeLocalDateTests
{
    private static DateTime Utc(string value) =>
        DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);

    [Theory]
    // East of UTC: Tokyo (UTC+9). 2026-12-01 ends at 15:00 UTC; a UTC reading waits until midnight UTC.
    [InlineData("Asia/Tokyo", "2026-12-01", "2026-12-01T14:59:59Z", false)]
    [InlineData("Asia/Tokyo", "2026-12-01", "2026-12-01T15:00:00Z", true)]
    // West of UTC: New York (UTC-5 in December). uac-r2's pair: 23:30 local on the date is not passed; just after local midnight is.
    [InlineData("America/New_York", "2026-12-01", "2026-12-02T04:30:00Z", false)]
    [InlineData("America/New_York", "2026-12-01", "2026-12-02T05:00:30Z", true)]
    // Los Angeles (UTC-8 in December).
    [InlineData("America/Los_Angeles", "2026-12-01", "2026-12-02T07:30:00Z", false)]
    [InlineData("America/Los_Angeles", "2026-12-01", "2026-12-02T08:00:00Z", true)]
    // DST: New York springs forward on 2026-03-08 (a 23-hour day); it ends at 04:00 UTC, not at 05:00 as on a standard day.
    [InlineData("America/New_York", "2026-03-08", "2026-03-09T03:59:59Z", false)]
    [InlineData("America/New_York", "2026-03-08", "2026-03-09T04:30:00Z", true)]
    // DST: New York falls back on 2026-11-01 (a 25-hour day); it ends at 05:00 UTC, not at 04:00 as on a summer day.
    [InlineData("America/New_York", "2026-11-01", "2026-11-02T04:30:00Z", false)]
    [InlineData("America/New_York", "2026-11-01", "2026-11-02T05:00:00Z", true)]
    public void ADatePasses_AtTheOfficesLocalMidnight(string zone, string date, string now, bool passed) =>
        IpOfficeLocalDate.HasPassed(DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), Utc(now), zone).Should().Be(passed);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("Tokyo Standard Time")] // a Windows id is not an IANA id
    public void WithNoUsableZone_NoDateEverPasses(string? zone)
    {
        IpOfficeLocalDate.HasZone(zone).Should().BeFalse();
        IpOfficeLocalDate.HasPassed(new DateOnly(2020, 1, 1), Utc("2030-01-01T00:00:00Z"), zone).Should().BeFalse();
    }

    /// <summary>The ids come from the pinned time zone data, whatever the machine knows.</summary>
    [Fact]
    public void EveryPinnedZoneId_IsUsable() =>
        Spaarke.Rules.PinnedTimeZoneData.Zones.Ids.Where(id => !IpOfficeLocalDate.HasZone(id)).Should().BeEmpty();

    /// <summary>The not-confirmed zone: a date has passed only once it has ended everywhere, 12:00 UTC on the next day.</summary>
    [Theory]
    [InlineData("2026-12-02T11:59:59Z", false)]
    [InlineData("2026-12-02T12:00:00Z", true)]
    public void UnderAnOfficeZoneNotConfirmed_ADatePasses_OnlyOnceItHasPassedEverywhere(string now, bool passed) =>
        IpOfficeLocalDate.HasPassed(new DateOnly(2026, 12, 1), Utc(now), IpOfficeLocalDate.UnconfirmedOfficeZoneId).Should().Be(passed);

    [Fact]
    public void NoZoneOnEarth_EndsADayAfterTheNotConfirmedOne()
    {
        var now = Utc("2026-12-02T12:00:00Z");
        foreach (var id in Spaarke.Rules.PinnedTimeZoneData.Zones.Ids.Where(IpOfficeLocalDate.HasZone))
            IpOfficeLocalDate.HasPassed(new DateOnly(2026, 12, 1), now, id).Should().BeTrue(id);
    }

    [Theory]
    [InlineData("Asia/Tokyo", true, true)]
    [InlineData("UTC", true, true)]
    [InlineData(IpOfficeLocalDate.UnconfirmedOfficeZoneId, true, false)]
    [InlineData("Mars/Olympus_Mons", false, false)]
    [InlineData(null, false, false)]
    public void TheNotConfirmedZone_IsUsableForADatePassing_AndIsNotTheOfficesOwn(string? zone, bool usable, bool confirmed)
    {
        IpOfficeLocalDate.HasZone(zone).Should().Be(usable);
        IpOfficeLocalDate.HasConfirmedZone(zone).Should().Be(confirmed);
        IpRenewalPeriodRules.OfficeZoneOf(zone).Should().Be(usable ? zone : null, "W3 stores exactly what the reader can use");
    }
}
