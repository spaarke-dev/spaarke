using FluentAssertions;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the change requests of first filing dates that were saved while the setting was off. They wait as they are; the first runs after it is
/// on give the date the right holds then to the rights below it that hold none, and overwrite no other date.
/// </summary>
public sealed partial class IpFactsChangedJobTests
{
    /// <summary>The row of a first date: it says that nothing was replaced.</summary>
    private void FirstDateRow(Guid? id = null) =>
        _rows.Seed(id ?? ChangeId, row => row["sprk_payload"] = new IpFactsChange(Pct, [IpFactsChangeKind.FilingDate], Person).ToContent());

    /// <summary>The rows wait for ten days, with a run of the disabled follow-up on each.</summary>
    private async Task WaitWithTheSettingOff()
    {
        var before = _rows.Stored.ToDictionary(r => r.Key, r => (r.Value["sprk_payload"], r.Value["sprk_status"], r.Value["versionnumber"]));
        for (var day = 0; day < 10; day++)
        {
            _time.Advance(TimeSpan.FromDays(1));
            (await Run(setting: null)).Skipped.Should().BeTrue();
        }

        _rows.Stored.ToDictionary(r => r.Key, r => (r.Value["sprk_payload"], r.Value["sprk_status"], r.Value["versionnumber"])).Should().Equal(before);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AFirstDateThatWaitedForDays_IsGivenToTheRightsBelowThatHoldNone_AndTheRowCloses()
    {
        var other = new DateOnly(2025, 1, 1);
        Right(N(1), Pct, NationalType, null);
        Right(N(2), Pct, NationalType, New);
        Right(N(3), Pct, RegionalType, other);
        Right(N(4), Pct, DirectType, null); // does not take the date
        FirstDateRow();
        await WaitWithTheSettingOff();

        await Run();

        _writes.Select(w => w.Id).Should().Equal(N(1));
        new[] { N(1), N(2), N(3), N(4) }.Select(DateOf).Should().Equal(New, New, other, null);
        Told().Should().Equal(Pct, N(1), N(2), N(3), N(4));
        StatusOf().Should().Be(ProcessingJobStatus.Completed, "a row older than a day is closed by its first complete pass");
    }

    [Fact]
    public async Task AFirstDateThatWaitedForDays_GoesThroughTheEuropeanPatent_ToItsParts()
    {
        WithActions();
        Right(N(1), Pct, EuroPctType, null);
        Right(N(2), N(1), ValidationType, null);
        Right(N(3), N(1), UnitaryType, null);
        Right(N(4), N(1), ValidationType, Old);
        FirstDateRow();
        await WaitWithTheSettingOff();

        await Run();

        new[] { N(1), N(2), N(3), N(4) }.Select(DateOf).Should().Equal(New, New, New, Old);
        StatusOf().Should().Be(ProcessingJobStatus.Pending, "a right that others take the date from got it just now");

        _time.Advance(IpFactsChangedJob.RareInterval);
        await Run();
        StatusOf().Should().Be(ProcessingJobStatus.Completed);
        _writes.Should().HaveCount(3);
    }

    /// <summary>Two change requests of a first date: that of a change that did not happen, and that of the same change sent again.</summary>
    [Fact]
    public async Task TwoRowsOfAFirstDate_EndInOneResult()
    {
        Right(N(1), Pct, NationalType, null);
        Right(N(2), Pct, NationalType, Old);
        FirstDateRow();
        _time.Advance(TimeSpan.FromMinutes(1));
        FirstDateRow(SecondChangeId);
        await WaitWithTheSettingOff();

        (await UntilClosed(TimeSpan.FromMinutes(10))).Should().BeLessThanOrEqualTo(TimeSpan.FromMinutes(10));

        _writes.Select(w => w.Id).Should().Equal(new[] { N(1) }, "it is given once");
        new[] { N(1), N(2) }.Select(DateOf).Should().Equal(New, Old);
    }

    /// <summary>The date was corrected after the setting was on and before the first run: both rows give the date the right holds now.</summary>
    [Fact]
    public async Task AFirstDateAndItsCorrection_GiveTheDateTheRightHoldsNow()
    {
        var other = new DateOnly(2025, 1, 1);
        Right(N(1), Pct, NationalType, null);
        Right(N(2), Pct, NationalType, New); // got the first date when it was entered
        Right(N(3), Pct, NationalType, Newer);
        Right(N(4), Pct, NationalType, other);
        FirstDateRow();
        await WaitWithTheSettingOff();
        Right(Pct, null, PctType, Newer);
        Changed(SecondChangeId, replaced: New);

        await Run();
        new[] { N(1), N(2), N(3), N(4) }.Select(DateOf).Should().Equal(Newer, Newer, Newer, other);
        await UntilClosed(TimeSpan.FromHours(1));

        _writes.Select(w => w.Id).Should().BeEquivalentTo([N(1), N(2)]);
        new[] { N(1), N(2), N(3), N(4) }.Select(DateOf).Should().Equal(Newer, Newer, Newer, other);
    }
}
