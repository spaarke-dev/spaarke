using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (c) (uac-r2 rulings 2026-12-22): the stage change is checked AS THE CALLER, then written by the application. Who the
/// caller is and their Write and Append on the right, then the comparison of the stored status with the application's read of it
/// (<c>IpStoredStatusCheckTests</c>), come before any rule; AppendTo on every row the write binds comes after the rules; one 403 for
/// denied, unknown and faulted; one answer for an approver who does not exist or is out of the caller's reach; then one write, conditional on the
/// version read first.
/// </summary>
public partial class IpStageChangeTests
{
    private const string OneRefusal = "Your permission to make this change could not be confirmed, so nothing was changed.";

    private static readonly Guid UnknownUser = Guid.Parse("a0230000-0000-4000-8000-0000000000b9");

    private readonly IpCreatingActionRaiseTests.ListLogger<object> _log = new();

    private Task<IResult> ChangeLogged(object body, IpBaseDateChange.WriteAccess? access) =>
        IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, access, _log, "trace-def40c",
            CancellationToken.None, new FixedClock(Now));

    private Task<IResult> ChangeLogged(object body) => ChangeLogged(body, Access);

    private static object To(Guid stage) => new { sprk_stageid = stage.ToString("D") };

    private int FirstRead(string prefix) => _caller.Reads.FindIndex(r => r.StartsWith(prefix, StringComparison.Ordinal));

    private void TheOne403(IResult result, string why)
    {
        Problem(result, StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode).ProblemDetails.Detail.Should().Be(OneRefusal);
        _writes.Should().BeEmpty("a refused change writes nothing");
        _caller.Reads.Should().NotContain(ApplicationWrote);
        var line = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
        line.Should().Contain($"Access: {why} |").And.Contain(RightId.ToString("D"), "the log tells the reasons apart, by code and id");
    }

    // =====================================================================================
    // The order: read, who, Write and Append, the stored status compared, rules, AppendTo, one write
    // =====================================================================================

    [Fact]
    public async Task Access_TheOrder_IsRead_ThenTheCallersRights_ThenTheStoredStatus_ThenTheRules_ThenAppendTo_ThenTheOneWrite()
    {
        (await Change(To(Filed))).Should().BeOfType<NoContent>();

        int[] order =
        [
            FirstRead(RightPath),
            FirstRead("WhoAmI()"),
            FirstRead(ProbeAsked),
            FirstRead(IpKeyFieldChangeTests.ApplicationRead),
            FirstRead("sprk_ipfilingtype_refs"), // the classification
            _caller.Reads.FindLastIndex(r => r.Contains($"$select={CreatingCodeColumn}", StringComparison.Ordinal)), // the base-date rule
            FirstRead($"systemusers({ActingUser:D})/Microsoft.Dynamics.CRM.RetrievePrincipalAccess"), // AppendTo
            FirstRead(ApplicationWrote),
        ];

        order.Should().OnlyContain(i => i >= 0).And.BeInAscendingOrder();
        _caller.Reads.Count(r => r == ApplicationWrote).Should().Be(1);
        _caller.Reads.Last().Should().Be(ApplicationWrote);
        _asked.Should().Equal(("sprk_iprights", RightId));
    }

    [Fact]
    public async Task Access_ACallerWithoutWrite_IsRefusedBeforeARuleThatWouldRefuseToo()
    {
        _rightsOnRight = AccessRights.Read;
        _caller.Rows[$"sprk_ipstage_refs({Filed:D})"]["sprk_iptype"] = 100000001; // the status rule would answer 400

        TheOne403(await ChangeLogged(To(Filed)), IpStageChange.RightDeniedCode);

        FirstRead(IpKeyFieldChangeTests.ApplicationRead).Should().Be(-1, "the comparison is made only for a caller who may make the change");
        FirstRead("sprk_ipfilingtype_refs").Should().Be(-1, "no rule was read");
        FirstRead("sprk_ipstage_refs").Should().Be(-1);
    }

    [Fact]
    public async Task Access_TheVersionSent_IsTheOneReadBeforeTheCheck_EvenWhenTheRowMovesAfterTheStoredStatusWasCompared()
    {
        // The row moves while the rules are read: the write still names the version read first, so Dataverse refuses it. (A row that moves before the
        // comparison is refused there: IpStoredStatusCheckTests.)
        _caller.OnGet = path =>
        {
            if (path.StartsWith("sprk_ipfilingtype_refs", StringComparison.Ordinal))
                _caller.Rows[RightPath]["versionnumber"] = Version + 1;
            return null;
        };

        (await Change(To(Filed))).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle().Which.Version.Should().Be("7");
    }

    // =====================================================================================
    // Write and Append on the right: denied, unknown and faulted are one 403
    // =====================================================================================

    [Theory]
    [InlineData(AccessRights.None)]
    [InlineData(AccessRights.Read)]
    [InlineData(AccessRights.Read | AccessRights.Append | AccessRights.AppendTo)] // no Write
    [InlineData(AccessRights.Read | AccessRights.Write | AccessRights.AppendTo)] // no Append: the write binds lookups
    public async Task Access_ACallerWithoutWriteAndAppendOnTheRight_IsTheOne403(AccessRights rights)
    {
        _rightsOnRight = rights;

        TheOne403(await ChangeLogged(To(Filed)), IpStageChange.RightDeniedCode);
    }

    [Fact]
    public async Task Access_AnUnknownAnswer_IsTheOne403()
    {
        _rightsOnRight = null;

        TheOne403(await ChangeLogged(To(Filed)), IpStageChange.RightUnknownCode);
    }

    [Fact]
    public async Task Access_AFaultedQuestion_IsTheOne403_AndTheLogNamesTheTypeOnly()
    {
        _probeFault = new HttpRequestException("transport detail");

        TheOne403(await ChangeLogged(To(Filed)), IpStageChange.RightFaultedCode);

        _log.Messages.Should().Contain(m => m.Contains(nameof(HttpRequestException))).And.NotContain(m => m.Contains("transport detail"));
    }

    [Fact]
    public async Task Access_ACallerWhoCannotBeIdentified_IsTheOne403()
    {
        _caller.Rows.Remove("WhoAmI()");

        TheOne403(await ChangeLogged(To(Filed)), IpStageChange.RightUnknownCode);
        _asked.Should().BeEmpty();
    }

    [Fact]
    public async Task Access_NotWired_IsTheOne403()
    {
        TheOne403(await ChangeLogged(To(Filed), access: null), IpStageChange.RightUnknownCode);
    }

    // =====================================================================================
    // AppendTo on every row the write binds
    // =====================================================================================

    [Fact]
    public async Task Access_NoAppendToOnTheStage_IsTheOne403_AndTheLogNamesTheColumnAndRow()
    {
        _caller.NoAppendToPrivilege.Add("sprk_ipstage_ref");

        TheOne403(await ChangeLogged(To(Filed)), IpStageChange.AppendToRefusedCode);

        _log.Messages.Should().Contain(m => m.Contains("Column: sprk_stageid") && m.Contains(Filed.ToString("D")));
    }

    [Fact]
    public async Task Access_NoAppendToOnTheClosedReason_IsTheOne403_OnARoutineClose()
    {
        _caller.NoAppendToPrivilege.Add("sprk_ipclosedreason_ref");

        TheOne403(await ChangeLogged(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") }),
            IpStageChange.AppendToRefusedCode);

        _log.Messages.Should().Contain(m => m.Contains("Column: sprk_closedreasonid") && m.Contains(NotFiled.ToString("D")));
    }

    [Fact]
    public async Task Access_AnAppendToQuestionThatFaults_IsTheOne403()
    {
        _caller.OnGet = path => path.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal)
            ? throw new HttpRequestException("transport")
            : null;

        TheOne403(await ChangeLogged(To(Filed)), IpStageChange.AppendToFaultedCode);
    }

    [Fact]
    public async Task Access_AnAppendToQuestionDataverseDoesNotAnswer_IsTheOne403_NeverAllowed()
    {
        _caller.OnGet = path => path.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal)
            ? DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "Scripted fault.")
            : null;

        // Known limit: the shared AppendTo check reads an unanswered question as "not held", so the log cannot tell the two apart.
        TheOne403(await ChangeLogged(To(Filed)), IpStageChange.AppendToRefusedCode);
    }

    // =====================================================================================
    // The approver: one answer the person can act on
    // =====================================================================================

    private static object ApprovedBy(string column, Guid id) =>
        new Dictionary<string, object> { ["sprk_stageid"] = ApprovedToFile.ToString("D"), [column] = id.ToString("D") };

    [Fact]
    public async Task Access_AnApprovingUser_InReach_IsWritten()
    {
        (await Change(ApprovedBy("sprk_approvedbyuserid", OtherUser))).Should().BeOfType<NoContent>();

        var written = Written();
        written["sprk_approvedbyuserid"].Should().Be(Ref("systemuser", OtherUser));
        ShouldClear(written, "sprk_approvedbycontactid", "at most one approver");
    }

    [Fact]
    public async Task Access_AnApproverWhoIsUnknown_AndOneOutOfReach_GetTheSameAnswer_ForAUserAndForAContact()
    {
        var unknownUser = await ChangeLogged(ApprovedBy("sprk_approvedbyuserid", UnknownUser));
        _caller.NoAppendToPrivilege.Add("systemuser");
        var userOutOfReach = await ChangeLogged(ApprovedBy("sprk_approvedbyuserid", OtherUser));
        _caller.NoAppendTo.Add(ClientContact);
        var contactOutOfReach = await ChangeLogged(ApprovedBy("sprk_approvedbycontactid", ClientContact));

        foreach (var result in new[] { unknownUser, userOutOfReach, contactOutOfReach })
        {
            Problem(result, StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound).ProblemDetails.Detail.Should().Be(
                "The approver was not found, or you do not have permission to name them as the approver, so nothing was changed. "
                + "Choose another approver, or ask your administrator for access.");
        }

        _writes.Should().BeEmpty();
        _log.Entries.Where(e => e.Level == LogLevel.Warning).Should().HaveCount(3);
        _log.Messages.Should().Contain(m => m.Contains("Column: sprk_approvedbyuserid") && m.Contains(UnknownUser.ToString("D")))
            .And.Contain(m => m.Contains("Column: sprk_approvedbycontactid") && m.Contains(ClientContact.ToString("D")));
    }

    // =====================================================================================
    // The write's answers, and who did it
    // =====================================================================================

    [Theory]
    [InlineData("the right was deleted in between")]
    [InlineData("Dataverse throttled the application")]
    public async Task Write_AnyOtherFailure_Is500_ThatSaysToReloadBeforeTryingAgain(string because)
    {
        _writeFault = new InvalidOperationException(because);

        Problem(await ChangeLogged(To(Filed)), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().Be(
            "The change could not be confirmed. Reload the record to see whether it was saved before trying again.");

        _log.Messages.Should().Contain(m => m.Contains(nameof(InvalidOperationException))).And.NotContain(m => m.Contains(because));
    }

    [Fact]
    public async Task Write_TheMovedLine_NamesTheActingPerson_BecauseTheRowsModifiedByIsTheApplication()
    {
        (await ChangeLogged(To(Filed))).Should().BeOfType<NoContent>();

        _log.Entries.Should().ContainSingle(e => e.Message.Contains("moved to stage FILED"))
            .Which.Message.Should().Contain($"by {ActingUser:D}").And.Contain(RightId.ToString("D"));
    }

    [Fact]
    public async Task Write_AStageWithNoSt27Values_ClearsBoth()
    {
        _caller.Rows[$"sprk_ipstage_refs({Filed:D})"]["sprk_st27state"] = null;
        _caller.Rows[$"sprk_ipstage_refs({Filed:D})"]["sprk_st27stage"] = null;

        (await Change(To(Filed))).Should().BeOfType<NoContent>();

        var written = Written();
        ShouldClear(written, "sprk_st27state");
        ShouldClear(written, "sprk_st27stage");
    }

    // =====================================================================================
    // A stored stage without a readable lifecycle, or the reverse: refused at the read, before the caller's access and any rule
    // =====================================================================================

    [Theory]
    [InlineData(null)]
    [InlineData("not a number")]
    public async Task Stored_AStageWithNoReadableLifecycle_IsCheckFailed_BeforeAnyRule_AndWritesNothing(string? lifecycle)
    {
        StoredRight["sprk_lifecycle"] = lifecycle;

        Problem(await Change(To(Filed)), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().StartWith("The record has a stage but its lifecycle could not be read, so nothing was changed.");

        _writes.Should().BeEmpty();
        _asked.Should().BeEmpty();
        FirstRead("sprk_ipfilingtype_refs").Should().Be(-1, "no rule was read");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not an id")]
    public async Task Stored_ALifecycleWithNoReadableStage_IsCheckFailed_BeforeAnyRule_AndWritesNothing(string? stage)
    {
        StoredRight["_sprk_stageid_value"] = stage;

        Problem(await Change(To(Filed)), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().StartWith("The record has a lifecycle but its stage could not be read, so nothing was changed.");

        _writes.Should().BeEmpty();
        _asked.Should().BeEmpty();
        FirstRead("sprk_ipfilingtype_refs").Should().Be(-1, "no rule was read");
    }
}
