using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 062, owner decision 2026-12-17 ("yes required to move out of planned"): a routine move OUT of Planned needs
/// the stored right's <c>sprk_filingdate</c> or <c>sprk_nationalphaseentrydate</c> (the base date its creating Action runs from). A close
/// needs none, and neither does a right whose filing type's <c>sprk_creatingactioncode</c> is <c>NONE</c> (EP-PAT-UP). A null, empty or whitespace
/// code is a missing value, never the exemption (500, fail closed); a right with no filing type is 400 <c>ip_filing_type_required</c>. A refusal writes
/// nothing; a check that cannot decide fails closed. Over the same scripted caller as the other stage change tests.
/// </summary>
public partial class IpStageChangeTests
{
    private const string CreatingCodeColumn = "sprk_creatingactioncode";

    private string RightPath => $"sprk_iprights({RightId:D})";

    private Dictionary<string, object?> StoredRight => _caller.Rows[RightPath];

    private Dictionary<string, object?> StoredFilingType => _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"];

    private void NoBaseDate()
    {
        StoredRight["sprk_filingdate"] = null;
        StoredRight["sprk_nationalphaseentrydate"] = null;
    }

    private bool FilingTypeCodeWasRead => _caller.Reads.Any(r => r.Contains($"sprk_ipfilingtype_refs({FilingType:D})?$select={CreatingCodeColumn}", StringComparison.Ordinal));

    [Fact]
    public async Task BaseDate_PlannedToPending_WithNoDate_Is400BaseDateRequired_AndWritesNothing()
    {
        NoBaseDate();

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        var problem = Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);
        problem.ProblemDetails.Detail.Should().Contain("Set the filing date before moving the right into an active stage. Nothing was changed.");
        _writes.Should().BeEmpty("a refused move writes nothing");
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
        IpErrorCodes.BaseDateRequired.Should().Be("ip_base_date_required");
    }

    /// <summary>The date that counts is the stored one, by the application's read: a move of a right that has it is not refused.</summary>
    [Fact]
    public async Task BaseDate_AStoredDateTheCallersReadDoesNotHold_Counts()
    {
        _caller.Masked.Add("sprk_filingdate");

        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.NoContent>();

        _writes.Should().ContainSingle();
    }

    [Fact]
    public async Task BaseDate_PlannedToInForce_WithNoDate_IsRefusedToo()
    {
        NoBaseDate();

        Problem(await Change(new { sprk_stageid = Granted.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);

        _writes.Should().BeEmpty();
    }

    private const string FilingCode = "ASSET.FILING.RECORDED";
    private const string NpeCode = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";

    [Fact]
    public async Task BaseDate_AFilingCodeRightWithAFilingDate_IsAllowed_AndTheCodeIsAlwaysRead()
    {
        NoBaseDate();
        StoredRight["sprk_filingdate"] = "2026-03-14";

        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle();
        FilingTypeCodeWasRead.Should().BeTrue("the code names the date that is needed, so it is read even when a date is set");
    }

    [Fact]
    public async Task BaseDate_AnNpeCodeRightWithOnlyItsNationalPhaseEntryDate_IsAllowed()
    {
        NoBaseDate();
        StoredFilingType[CreatingCodeColumn] = NpeCode;
        StoredRight["sprk_nationalphaseentrydate"] = "2026-06-01";

        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle();
    }

    [Fact]
    public async Task BaseDate_AFilingCodeRightWithOnlyTheNationalPhaseEntryDate_IsRefused_NamingTheFilingDate()
    {
        NoBaseDate();
        StoredRight["sprk_nationalphaseentrydate"] = "2026-06-01";

        var problem = Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);

        problem.ProblemDetails.Detail.Should().Contain("Set the filing date before moving the right into an active stage. Nothing was changed.");
        _writes.Should().BeEmpty("the raise reads the filing date only, so this right would leave Planned and never be docketed");
    }

    [Fact]
    public async Task BaseDate_AnNpeCodeRightWithOnlyAFilingDate_IsRefused_NamingTheNationalPhaseEntryDate()
    {
        NoBaseDate();
        StoredFilingType[CreatingCodeColumn] = NpeCode;
        StoredRight["sprk_filingdate"] = "2026-03-14";

        var problem = Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);

        problem.ProblemDetails.Detail.Should().Contain("Set the national-phase entry date before moving the right into an active stage. Nothing was changed.");
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task BaseDate_ACodePaddedWithWhitespace_StillNamesItsDate()
    {
        NoBaseDate();
        StoredFilingType[CreatingCodeColumn] = "  " + NpeCode + " ";
        StoredRight["sprk_nationalphaseentrydate"] = "2026-06-01";

        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();
    }

    [Theory]
    [InlineData("SOMETHING.ELSE")]
    [InlineData("asset.filing.recorded")]
    public async Task BaseDate_ANonEmptyCodeThatNamesNoKnownDate_IsRefusedAsCheckFailed_AndLogged_EvenWithADate(string code)
    {
        // Such a right could never be docketed, so it must not leave Planned silently; the default stored right even has a filing date.
        StoredFilingType[CreatingCodeColumn] = code;
        var log = new IpCreatingActionRaiseTests.ListLogger<object>();

        var result = await IpStageChange.ApplyAsync(RightId, System.Text.Json.JsonSerializer.SerializeToElement(new { sprk_stageid = Filed.ToString("D") }),
            _caller, _appOnly.Object, Access, log, "trace-062c", CancellationToken.None, new FixedClock(Now));

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _writes.Should().BeEmpty("fail closed: nothing is written");
        var line = log.Entries.Should().ContainSingle(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning).Subject.Message;
        line.Should().Contain("ip_creating_action.unknown_code").And.Contain(RightId.ToString("D")).And.NotContain(code);
    }

    [Theory]
    [InlineData("NONE")]
    [InlineData("  NONE ")]
    public async Task BaseDate_AFilingTypeWithTheNoneCode_EpPatUp_IsAllowedWithNoDate(string code)
    {
        NoBaseDate();
        StoredFilingType[CreatingCodeColumn] = code;

        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle();
        FilingTypeCodeWasRead.Should().BeTrue("with no date the code decides");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BaseDate_AFilingTypeWithANullOrEmptyCreatingCode_IsCheckFailed_NeverTheExemption_AndLogged(string? code)
    {
        // uac-r2 pass 2 item 3: a missing code must fail closed. It is no longer read as the deliberate "no Action" exemption, with or without a date.
        NoBaseDate();
        StoredFilingType[CreatingCodeColumn] = code;
        var log = new IpCreatingActionRaiseTests.ListLogger<object>();

        var result = await IpStageChange.ApplyAsync(RightId, System.Text.Json.JsonSerializer.SerializeToElement(new { sprk_stageid = Filed.ToString("D") }),
            _caller, _appOnly.Object, Access, log, "trace-062d", CancellationToken.None, new FixedClock(Now));

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _writes.Should().BeEmpty("fail closed: nothing is written");
        var line = log.Entries.Should().ContainSingle(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning).Subject.Message;
        line.Should().Contain("ip_creating_action.no_code").And.Contain(RightId.ToString("D"));
    }

    [Fact]
    public async Task BaseDate_ANullCreatingCode_IsCheckFailed_EvenWhenTheRightHasADate()
    {
        StoredFilingType[CreatingCodeColumn] = null;

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _writes.Should().BeEmpty();
    }

    [Fact]
    public void BaseDate_TheNoneSentinel_MapsToNoDate()
    {
        Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser.NoActionSentinel.Should().Be("NONE");
        Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser.BaseDateColumnOf("NONE").Should().BeNull();
        Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser.BaseDateColumnOf("  NONE ").Should().BeNull();
    }

    [Fact]
    public async Task BaseDate_ARoutineCloseOfAPlannedRight_NeedsNoDate()
    {
        NoBaseDate();

        var result = await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") });

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
        FilingTypeCodeWasRead.Should().BeFalse("a close is not a move out of Planned");
    }

    [Fact]
    public async Task BaseDate_PlannedToPlanned_NeedsNoDate()
    {
        NoBaseDate();

        (await Change(new { sprk_stageid = ApprovedToFile.ToString("D") })).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle();
    }

    [Fact]
    public async Task BaseDate_ARightAlreadyPast_Planned_NeedsNoDate()
    {
        NoBaseDate();
        StoredAt(Filed, Pending);

        (await Change(new { sprk_stageid = Granted.ToString("D") })).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle();
    }

    [Fact]
    public async Task BaseDate_AFilingTypeReadThatFails_IsCheckFailed_AndWritesNothing()
    {
        NoBaseDate();
        var failing = new Mock<IDataverseUserClient>(MockBehavior.Strict);
        failing.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string path, CancellationToken ct) => path.Contains(CreatingCodeColumn, StringComparison.Ordinal)
                ? Task.FromResult(DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.BadRequest, "Scripted fault."))
                : ((IDataverseUserClient)_caller).GetAsync(path, ct));

        var result = await IpStageChange.ApplyAsync(RightId, System.Text.Json.JsonSerializer.SerializeToElement(new { sprk_stageid = Filed.ToString("D") }),
            failing.Object, _appOnly.Object, Access, NullLogger.Instance, "trace-062b", CancellationToken.None, new FixedClock(Now));

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _writes.Should().BeEmpty("fail closed: a check that cannot decide writes nothing");
    }

    [Fact]
    public async Task BaseDate_AFilingTypeAnswerWithoutTheCodeColumn_IsCheckFailed_NotTreatedAsEmpty()
    {
        NoBaseDate();
        StoredFilingType.Remove(CreatingCodeColumn);

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task BaseDate_APlannedRightWithADateButNoFilingType_Is400FilingTypeRequired_AndWritesNothing()
    {
        // sprk_filingtypeid is not required on a right: the type decides which date the move needs, so the user must set it first.
        StoredRight["_sprk_filingtypeid_value"] = null;

        var problem = Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.FilingTypeRequired);

        problem.ProblemDetails.Detail.Should().Be("Set the filing type before moving the right into an active stage. Nothing was changed.");
        _writes.Should().BeEmpty();
        FilingTypeCodeWasRead.Should().BeFalse("there is no filing type to read");
        IpErrorCodes.FilingTypeRequired.Should().Be("ip_filing_type_required");
    }

    [Fact]
    public async Task BaseDate_ARightWithNoStageAndNoFilingType_Is400FilingTypeRequired_OnItsFirstMoveIntoAnActiveStage()
    {
        _caller.Rows[RightPath]["_sprk_stageid_value"] = null;
        _caller.Rows[RightPath]["sprk_lifecycle"] = null;
        StoredRight["_sprk_filingtypeid_value"] = null;

        var problem = Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.FilingTypeRequired);

        problem.ProblemDetails.Detail.Should().Contain("Set the filing type before moving the right into an active stage.");
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task BaseDate_ARightWithNoFilingType_MayStillBeClosed()
    {
        StoredRight["_sprk_filingtypeid_value"] = null;

        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") })).Should().BeOfType<NoContent>();
    }

    // =====================================================================================
    // B3 (uac-r2 item 4; owner rule 2026-12-17, an active right has its date): a Closed right reopened into an active stage
    // =====================================================================================

    private void StoredClosed()
    {
        StoredRight["_sprk_stageid_value"] = ClosedStage.ToString("D");
        StoredRight["_sprk_closedreasonid_value"] = NotFiled.ToString("D");
        StoredRight["sprk_lifecycle"] = Closed;
    }

    [Theory]
    [InlineData("FILED")]
    [InlineData("GRANTED")]
    public async Task BaseDate_AClosedRightReopenedIntoAnActiveStage_WithoutTheDate_Is400BaseDateRequired_AndWritesNothing(string stage)
    {
        StoredClosed();
        NoBaseDate();

        var result = await ChangeAndRaise(new { sprk_stageid = (stage == "FILED" ? Filed : Granted).ToString("D") }, RaiserForStage());

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);
        _writes.Should().BeEmpty("a reopen into an active stage needs the base date, as leaving Planned does");
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task BaseDate_AClosedRightReopenedWithNoFilingType_Is400FilingTypeRequired_AndWritesNothing()
    {
        StoredClosed();
        StoredRight["_sprk_filingtypeid_value"] = null;

        Problem(await Change(new { sprk_stageid = Granted.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.FilingTypeRequired);

        _writes.Should().BeEmpty();
        FilingTypeCodeWasRead.Should().BeFalse("there is no filing type to read");
    }

    [Fact]
    public async Task BaseDate_AMoveBetweenActiveStages_RunsNoCheck_EvenWithNoDate()
    {
        StoredRight["_sprk_stageid_value"] = Filed.ToString("D");
        StoredRight["sprk_lifecycle"] = Pending;
        NoBaseDate();

        (await Change(new { sprk_stageid = Granted.ToString("D") })).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle();
        FilingTypeCodeWasRead.Should().BeFalse("only a move from a not-active lifecycle into an active one runs the base-date rule");
    }
}
