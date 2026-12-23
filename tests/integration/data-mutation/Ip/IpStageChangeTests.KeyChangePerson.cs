using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 "last changed by" (uac-r2's rulings, 2026-12-23): the stage change names the checked caller
/// (<see cref="IpKeyChangePerson"/>) in its ONE application write, under the row version it read, whenever that write changes the stage, the closed
/// reason, the derived status or the filing approval; a write that restates what is stored leaves the name. The non-routine close's transaction is in
/// <see cref="IpStageChangeNonRoutineCloseTests"/>.
/// </summary>
public partial class IpStageChangeTests
{
    /// <summary>The stored right holds every column the stage change writes, as Dataverse returns them.</summary>
    private void StoredStatus(Guid stage, long lifecycle, long state, long st27Stage, Guid? reason = null, Guid? approver = null, string? approvedOn = null)
    {
        var right = _caller.Rows[RightPath];
        right["_sprk_stageid_value"] = stage.ToString("D");
        right["_sprk_closedreasonid_value"] = reason?.ToString("D");
        right["sprk_lifecycle"] = lifecycle;
        right["sprk_st27state"] = state;
        right["sprk_st27stage"] = st27Stage;
        StoredApproval(user: approver, on: approvedOn);
    }

    private static readonly Guid ThirdUser = Guid.Parse("a0230000-0000-4000-8000-0000000000b3");

    private static void ShouldNameTheCaller(Entity written) =>
        written.Attributes.Should().Contain(IpKeyChangePerson.Column, Ref("systemuser", ActingUser), "the change and who made it are one write");

    [Fact(DisplayName = "Key change person: a move, a close and a reopen each name the checked caller in the one conditional write")]
    public async Task KeyChangePerson_AMoveACloseAndAReopen_NameTheCaller()
    {
        StoredStatus(Draft, Planned, Unspecified, 659490006);
        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();
        ShouldNameTheCaller(Written());

        _writes.Clear();
        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") })).Should().BeOfType<NoContent>();
        ShouldNameTheCaller(Written());

        _writes.Clear();
        StoredStatus(ClosedStage, Closed, Unspecified, 659490005, reason: NotFiled);
        (await Change(new { sprk_stageid = Granted.ToString("D") })).Should().BeOfType<NoContent>();
        ShouldNameTheCaller(Written());
    }

    [Fact(DisplayName = "Key change person: a change that restates the stored stage, status and approval leaves the name alone")]
    public async Task KeyChangePerson_RestatingWhatIsStored_LeavesTheName()
    {
        StoredStatus(ApprovedToFile, Planned, Unspecified, 659490006, approver: OtherUser, approvedOn: "2026-12-01");

        (await Change(ToApprovedToFile(("sprk_approvedbyuserid", OtherUser.ToString("D")), ("sprk_approvedtofileon", "2026-12-01"))))
            .Should().BeOfType<NoContent>();

        Written().Attributes.Should().ContainKeys("sprk_stageid", "sprk_approvedbyuserid", "sprk_approvedtofileon")
            .And.NotContainKey(IpKeyChangePerson.Column);
    }

    [Theory(DisplayName = "Key change person: a re-send of the stage that changes the approver, the date or a derived column names the caller")]
    [InlineData("approver")]
    [InlineData("another approver")]
    [InlineData("date")]
    [InlineData("derived")]
    public async Task KeyChangePerson_AReSendThatChangesOneWatchedColumn_NamesTheCaller(string changed)
    {
        StoredStatus(ApprovedToFile, Planned, changed == "derived" ? Active : Unspecified, 659490006, approver: OtherUser, approvedOn: "2026-12-01");

        (await Change(changed switch
        {
            "approver" => ToApprovedToFile(("sprk_approvedbyuserid", null)),
            "another approver" => ToApprovedToFile(("sprk_approvedbyuserid", ThirdUser.ToString("D")), ("sprk_approvedtofileon", "2026-12-01")),
            "date" => ToApprovedToFile(("sprk_approvedtofileon", "2026-12-02")),
            _ => ToApprovedToFile(),
        })).Should().BeOfType<NoContent>();

        ShouldNameTheCaller(Written());
    }

    [Fact(DisplayName = "Key change person: the first read of the right selects every column the write compares, so a re-send is judged on stored values")]
    public async Task KeyChangePerson_TheFirstReadSelectsEveryComparedColumn()
    {
        StoredStatus(ApprovedToFile, Planned, Unspecified, 659490006, approver: OtherUser, approvedOn: "2026-12-01");

        (await Change(ToApprovedToFile())).Should().BeOfType<NoContent>();

        var read = _caller.Reads.First(r => r.StartsWith(RightPath + "?", StringComparison.Ordinal));
        var selected = Uri.UnescapeDataString(read[(read.IndexOf("$select=", StringComparison.Ordinal) + "$select=".Length)..]).Split('&')[0].Split(',');
        IpStageChange.StageChangeColumns.Except([IpKeyChangePerson.Column])
            .Where(c => !selected.Contains(c) && !selected.Contains($"_{c}_value")).Should().BeEmpty("a column that is not read counts as changed");
    }

    [Fact(DisplayName = "Key change person: a watched column that was not read counts as changed; one that was read and is restated does not")]
    public void KeyChangePerson_AColumnThatWasNotRead_CountsAsChanged()
    {
        var fields = new Dictionary<string, object> { ["sprk_approvedtofileon"] = new DateTime(2026, 12, 1) };

        IpKeyChangePerson.Changes(JsonSerializer.SerializeToElement(new { sprk_title = "x" }), fields).Should().BeTrue();
        IpKeyChangePerson.Changes(JsonSerializer.SerializeToElement(new { sprk_approvedtofileon = "2026-12-01" }), fields).Should().BeFalse();
    }

    [Theory(DisplayName = "Key change person: a request body that names the column is refused, before any read")]
    [InlineData("sprk_keychangebyid")]
    [InlineData("SPRK_KeyChangeById")]
    [InlineData("sprk_KeyChangeById@odata.bind")]
    public async Task KeyChangePerson_NamedInTheBody_IsRefused(string property)
    {
        var body = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["sprk_stageid"] = Filed.ToString("D"),
            [property] = OtherUser.ToString("D"),
        });

        Problem(await IpStageChange.ApplyAsync(RightId, body, _caller, _appOnly.Object, Access, NullLogger.Instance, "trace-023", CancellationToken.None),
            StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Reads.Should().BeEmpty();
        _writes.Should().BeEmpty();
    }
}
