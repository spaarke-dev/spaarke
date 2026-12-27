using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 "last changed by" (uac-r2's rulings, 2026-12-23): the base-date change names the checked caller
/// (<see cref="IpKeyChangePerson"/>) in the write that changes a date, conditional on the same row version, in the plain update and in the transaction
/// that keeps the creating Action in step (<c>IpBaseDateChangeTests.ActionSync.cs</c>). A date sent as it is stored leaves the name; a caller who is not
/// identified changes nothing.
/// </summary>
public sealed partial class IpBaseDateChangeTests
{
    [Theory(DisplayName = "Key change person: a corrected, a first and a cleared date each name the checked caller in the one conditional write")]
    [InlineData("""{"sprk_filingdate":"2026-03-15"}""")]
    [InlineData("""{"sprk_nationalphaseentrydate":null}""")]
    [InlineData("""{"sprk_filingdate":"2026-03-14","sprk_nationalphaseentrydate":"2026-05-02"}""")]
    public async Task KeyChangePerson_AChangedDate_NamesTheCaller(string json)
    {
        (await Change(json)).Should().BeOfType<NoContent>();

        Written().Should().Contain(IpKeyChangePerson.Column, new EntityReference("systemuser", ActingUser));
    }

    [Fact(DisplayName = "Key change person: dates sent as they are stored leave the name alone")]
    public async Task KeyChangePerson_RestatingTheStoredDates_LeavesTheName()
    {
        StoredRight["sprk_nationalphaseentrydate"] = null;

        (await Change("""{"sprk_filingdate":"2026-03-14","sprk_nationalphaseentrydate":null}""")).Should().BeOfType<NoContent>();

        Written().Keys.Should().BeEquivalentTo(["sprk_filingdate", "sprk_nationalphaseentrydate"]);
    }

    [Fact(DisplayName = "Key change person: a caller who is not identified is refused as an unverified one, and nothing is written")]
    public async Task KeyChangePerson_AnUnidentifiedCaller_ChangesNothing()
    {
        _caller.Rows["WhoAmI()"] = new Dictionary<string, object?> { ["UserId"] = Guid.Empty.ToString("D") };

        Problem(await Change("""{"sprk_filingdate":"2026-04-01"}"""), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().StartWith("Your permission to change this record could not be verified");
        _writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "Key change person: a request body that names the column is refused, before any read")]
    public async Task KeyChangePerson_NamedInTheBody_IsRefused()
    {
        Problem(await Change($$"""{"sprk_filingdate":"2026-04-01","sprk_keychangebyid":"{{Guid.NewGuid():D}}"}"""),
            StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Reads.Should().BeEmpty();
        _writes.Should().BeEmpty();
    }
}
