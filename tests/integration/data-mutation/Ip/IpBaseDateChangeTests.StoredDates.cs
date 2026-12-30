using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the base-date change goes by the dates as they are stored (the application's read, after the caller's own read of the right): the
/// comparison with the date named, "holds no date" and the date the change request names as replaced. The copy to a right below goes by the same.
/// </summary>
public sealed partial class IpBaseDateChangeTests
{
    /// <summary>The caller's reads of a right come without its filing date; the row as stored keeps it.</summary>
    private void TheCallersReadHasNoFilingDate() => _caller.Masked.Add("sprk_filingdate");

    [Theory]
    [InlineData("WO-PAT-PCT")]
    [InlineData("EP-PAT-APP")]
    public async Task StoredDates_AStoredDateTheCallersReadDoesNotHold_IsNotAFirstDate_WithTheSettingOff(string code)
    {
        PctWorld();
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_code"] = code;
        TheCallersReadHasNoFilingDate();

        Problem(await Correct(setting: null), StatusCodes.Status503ServiceUnavailable, "ip_pct_filing_date_not_available");

        NothingStored();
        StoredRight["sprk_filingdate"].Should().Be("2026-03-14");
    }

    [Fact]
    public async Task StoredDates_TheChangeRequestNamesTheStoredDateAsReplaced()
    {
        TheCallersReadHasNoFilingDate();

        (await Change(Corrected)).Should().BeOfType<NoContent>();

        _jobs.Single().Change.ReplacedDate.Should().Be(new DateOnly(2026, 3, 14));
    }

    [Fact]
    public async Task StoredDates_TheStoredDateSentAgain_ChangesNothing_AndNamesNobody()
    {
        TheCallersReadHasNoFilingDate();

        (await Change("""{"sprk_filingdate":"2026-03-14"}""")).Should().BeOfType<NoContent>();

        Written().Should().NotContainKey(IpKeyChangePerson.Column);
        _jobs.Stored.Should().BeEmpty();
    }

    [Theory]
    [InlineData("2026-03-15", "OTHER_DATE")]
    [InlineData("2026-03-14", "FOLLOWED")]
    [InlineData(null, "FOLLOWED")]
    public async Task StoredDates_ARightBelow_IsWrittenByTheDateItHolds(string? held, string outcome)
    {
        PctWorld();
        Below(Phase(1), held);
        TheCallersReadHasNoFilingDate();

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), outcome));

        _phaseWrites.Should().HaveCount(outcome == "FOLLOWED" ? 1 : 0);
        _caller.Rows[$"sprk_iprights({Phase(1):D})"]["sprk_filingdate"].Should().Be(outcome == "FOLLOWED" ? "2026-04-01" : held);
    }

    /// <summary>A date that is in the caller's read and not in the application's, on one version: which of the two holds is not known, so it is no first date.</summary>
    [Theory]
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    public async Task StoredDates_ADateTheApplicationsReadDoesNotHold_IsCheckFailed_AndNothingIsWritten(string column)
    {
        var date = StoredRight[column];
        StoredRight[column] = null;
        var stored = new Dictionary<string, object?>(StoredRight) { [column] = date };
        _caller.OnGet = path => path.StartsWith($"{RightPath}?", StringComparison.Ordinal)
            ? DataverseUserResponse.Ok(200, System.Text.Json.JsonSerializer.SerializeToElement(stored))
            : null;

        foreach (var body in new[] { """{"sprk_filingdate":"2026-04-01"}""", """{"sprk_nationalphaseentrydate":"2026-06-01"}""", """{"sprk_filingdate":null}""" })
        {
            Problem(await Change(body), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
                .ProblemDetails.Detail.Should().Be("The record could not be checked, so nothing was changed. Ask your administrator to check the record.");
        }

        NothingStored();
    }

    /// <summary>The two reads of a right below are of one version, or it is not written now.</summary>
    [Fact]
    public async Task StoredDates_ARightBelowThatChangesBetweenItsTwoReads_IsNotYet()
    {
        PctWorld();
        var row = Below(Phase(1));
        var read = false;
        _caller.OnGet = path =>
        {
            if (read || !path.StartsWith($"sprk_iprights({Phase(1):D})", StringComparison.Ordinal))
                return null;

            // Changed after the caller's read of the right, before the application's.
            read = true;
            var asRead = System.Text.Json.JsonSerializer.SerializeToElement(row);
            row["versionnumber"] = 41L;
            row["sprk_filingdate"] = "2026-02-02";
            return DataverseUserResponse.Ok(200, asRead);
        };

        Saved(await Correct()).Rights.Should().Equal(Row(Phase(1), "NOT_YET"));

        read.Should().BeTrue();
        _phaseWrites.Should().BeEmpty();
    }
}
