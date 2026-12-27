using FluentAssertions;
using Microsoft.AspNetCore.Http.HttpResults;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (c) (uac-r2, 2026-12-22): the filing approval on a re-send of the stage the right is at (what the request names is
/// written as given, and a null clears) and on a real move to Approved to file (the approver and date of the request, else the acting user and
/// today, replace whatever the right held).
/// </summary>
public partial class IpStageChangeTests
{
    private void StoredApproval(Guid? user = null, Guid? contact = null, string? on = null)
    {
        _caller.Rows[RightPath]["_sprk_approvedbyuserid_value"] = user?.ToString("D");
        _caller.Rows[RightPath]["_sprk_approvedbycontactid_value"] = contact?.ToString("D");
        _caller.Rows[RightPath]["sprk_approvedtofileon"] = on;
    }

    private static Dictionary<string, object?> ToApprovedToFile(params (string Column, object? Value)[] named) =>
        named.Append(("sprk_stageid", ApprovedToFile.ToString("D"))).ToDictionary(n => n.Item1, n => n.Item2);

    [Theory]
    [InlineData("sprk_approvedbyuserid")]
    [InlineData("sprk_approvedbycontactid")]
    public async Task Approval_AReSendNamingANullApprover_ClearsTheApprover_AndLeavesTheDate(string column)
    {
        _caller.Rows[RightPath]["_sprk_stageid_value"] = ApprovedToFile.ToString("D");
        StoredApproval(user: OtherUser, on: "2026-12-01");

        (await Change(ToApprovedToFile((column, null)))).Should().BeOfType<NoContent>();

        var written = Written();
        ShouldClear(written, "sprk_approvedbyuserid", "the request says there is no approver");
        ShouldClear(written, "sprk_approvedbycontactid", "at most one approver, and none is named");
        written.Attributes.Should().NotContainKey("sprk_approvedtofileon", "the request does not name the date");
    }

    [Fact]
    public async Task Approval_AReSendNamingANullDate_ClearsTheDate_AndLeavesTheApprover()
    {
        _caller.Rows[RightPath]["_sprk_stageid_value"] = ApprovedToFile.ToString("D");
        StoredApproval(user: OtherUser, on: "2026-12-01");

        (await Change(ToApprovedToFile(("sprk_approvedtofileon", null)))).Should().BeOfType<NoContent>();

        var written = Written();
        ShouldClear(written, "sprk_approvedtofileon", "the request says there is no date");
        written.Attributes.Should().NotContainKeys("sprk_approvedbyuserid", "sprk_approvedbycontactid");
    }

    [Theory]
    [InlineData("sprk_approvedbyuserid")]
    [InlineData("sprk_approvedbycontactid")]
    [InlineData("sprk_approvedtofileon")]
    public async Task Approval_AMoveToApprovedToFileNamingANull_StampsTheActingUserAndToday(string column)
    {
        (await Change(ToApprovedToFile((column, null)))).Should().BeOfType<NoContent>();

        var written = Written();
        written["sprk_approvedbyuserid"].Should().Be(Ref("systemuser", ActingUser));
        ShouldClear(written, "sprk_approvedbycontactid", "at most one approver");
        written["sprk_approvedtofileon"].Should().Be(new DateTime(2026, 12, 9));
    }

    // ── A Planned right may hold an approver and a date already (planning data): a move to Approved to file replaces them ──

    [Fact]
    public async Task Approval_AMoveNamingNeither_ReplacesAStoredUserAndDate_WithTheActingUserAndToday()
    {
        StoredApproval(user: OtherUser, on: "2026-11-01");

        (await Change(ToApprovedToFile())).Should().BeOfType<NoContent>();

        var written = Written();
        written["sprk_approvedbyuserid"].Should().Be(Ref("systemuser", ActingUser));
        ShouldClear(written, "sprk_approvedbycontactid", "the move writes both approver columns");
        written["sprk_approvedtofileon"].Should().Be(new DateTime(2026, 12, 9));
    }

    [Fact]
    public async Task Approval_AMoveNamingAUser_ReplacesAStoredContact()
    {
        StoredApproval(contact: ClientContact, on: "2026-11-01");

        (await Change(ToApprovedToFile(("sprk_approvedbyuserid", OtherUser.ToString("D"))))).Should().BeOfType<NoContent>();

        var written = Written();
        written["sprk_approvedbyuserid"].Should().Be(Ref("systemuser", OtherUser));
        ShouldClear(written, "sprk_approvedbycontactid", "at most one approver");
        written["sprk_approvedtofileon"].Should().Be(new DateTime(2026, 12, 9));
    }

    [Fact]
    public async Task Approval_AMoveNamingOnlyADate_ReplacesAStoredUser_WithTheActingUser_AndTakesThatDate()
    {
        StoredApproval(user: OtherUser, on: "2026-11-01");

        (await Change(ToApprovedToFile(("sprk_approvedtofileon", "2026-12-05")))).Should().BeOfType<NoContent>();

        var written = Written();
        written["sprk_approvedbyuserid"].Should().Be(Ref("systemuser", ActingUser));
        ShouldClear(written, "sprk_approvedbycontactid", "the move writes both approver columns");
        written["sprk_approvedtofileon"].Should().Be(new DateTime(2026, 12, 5));
    }
}
