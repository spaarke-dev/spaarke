using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the key-field change goes by the right's base dates as they are stored (the application's read, after the caller's own read of the
/// right): the comparison with the date the new parent or type brings, "holds no date" and the date the change request names as replaced.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    /// <summary>The caller's read of the right comes without this date; the row as stored keeps it.</summary>
    private void TheCallersReadHasNo(string column) => _caller.MaskedOn.Add((RightRow(RightId), column));

    [Fact]
    public async Task StoredDates_AStoredDateTheCallersReadDoesNotHold_IsNotAFirstDate_WithTheSettingOff()
    {
        FirstDateWorld(onPhase: true, PctOne);
        StoredRightRow["sprk_filingdate"] = "2023-06-01";
        TheCallersReadHasNo("sprk_filingdate");

        Refused(await ChangePct(Body(Parent(PctTwo)), on: false), "ip_pct_filing_date_not_available", StatusCodes.Status503ServiceUnavailable);

        NothingSaved();
    }

    [Fact]
    public async Task StoredDates_TheChangeRequestNamesTheStoredDateAsReplaced()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        TheCallersReadHasNo("sprk_filingdate");

        (await Change(Body(Parent(PctTwo)))).Should().BeOfType<NoContent>();

        WrittenFilingDate().Should().Be("2023-07-01");
        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2023, 6, 1));
    }

    [Fact]
    public async Task StoredDates_TheRecordedDateThatIsStoredAlready_IsKept()
    {
        PhaseWorld(onPhase: false, PctOne, "2023-06-01");
        TheCallersReadHasNo("sprk_filingdate");

        (await Change(Body(Type(PhaseType)))).Should().BeOfType<NoContent>();

        WrittenFilingDate().Should().Be("kept");
    }

    /// <summary>The entry date is asked where an active right's new filing type needs it, and in the check of a filing date against it.</summary>
    [Fact]
    public async Task StoredDates_TheEntryDate_IsTheStoredOne()
    {
        PhaseWorld(onPhase: false, parent: null, "2025-01-10", active: true, entryDate: "2025-01-10");
        TheCallersReadHasNo("sprk_nationalphaseentrydate");

        Refused(await Change(Body(Type(PhaseType), Filed("2025-01-10"))), "ip_filing_date_is_entry_date");
        (await Change(Body(Type(PhaseType), Filed("2024-01-10")))).Should().BeOfType<NoContent>("the entry date the new type needs is there");
    }

    [Theory]
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    public async Task StoredDates_AStoredDateThatCannotBeRead_IsCheckFailed_AndNothingIsWritten(string column)
    {
        FirstDateWorld(onPhase: true, PctOne);
        StoredRightRow[column] = "1 June";

        foreach (var on in new[] { false, true })
            Refused(await ChangePct(Body(Parent(PctTwo)), on), IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError);

        NothingSaved();
    }

    /// <summary>No write of the right, by the person or the application, and no change request.</summary>
    private void NothingSaved()
    {
        _caller.Patches.Should().BeEmpty();
        _jobs.Stored.Should().BeEmpty();
    }
}
