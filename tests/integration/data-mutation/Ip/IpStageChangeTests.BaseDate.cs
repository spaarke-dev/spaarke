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
/// needs none, and neither does a right whose filing type has an empty <c>sprk_creatingactioncode</c> (EP-PAT-UP). A refusal writes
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
    public async Task BaseDate_PlannedToPending_WithNoDate_Is400BaseDateRequired_AndSendsNoPatch()
    {
        NoBaseDate();

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        var problem = Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);
        problem.ProblemDetails.Detail.Should().Contain("Set the filing date before moving the right out of Planned. Nothing was changed.");
        _caller.Patches.Should().BeEmpty("a refused move writes nothing");
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
        IpErrorCodes.BaseDateRequired.Should().Be("ip_base_date_required");
    }

    [Fact]
    public async Task BaseDate_PlannedToInForce_WithNoDate_IsRefusedToo()
    {
        NoBaseDate();

        Problem(await Change(new { sprk_stageid = Granted.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);

        _caller.Patches.Should().BeEmpty();
    }

    private const string FilingCode = "ASSET.FILING.RECORDED";
    private const string NpeCode = "ASSET.NATIONAL_PHASE_ENTRY.RECORDED";

    [Fact]
    public async Task BaseDate_AFilingCodeRightWithAFilingDate_IsAllowed_AndTheCodeIsAlwaysRead()
    {
        NoBaseDate();
        StoredRight["sprk_filingdate"] = "2026-03-14";

        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();

        _caller.Patches.Should().ContainSingle();
        FilingTypeCodeWasRead.Should().BeTrue("the code names the date that is needed, so it is read even when a date is set");
    }

    [Fact]
    public async Task BaseDate_AnNpeCodeRightWithOnlyItsNationalPhaseEntryDate_IsAllowed()
    {
        NoBaseDate();
        StoredFilingType[CreatingCodeColumn] = NpeCode;
        StoredRight["sprk_nationalphaseentrydate"] = "2026-06-01";

        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();

        _caller.Patches.Should().ContainSingle();
    }

    [Fact]
    public async Task BaseDate_AFilingCodeRightWithOnlyTheNationalPhaseEntryDate_IsRefused_NamingTheFilingDate()
    {
        NoBaseDate();
        StoredRight["sprk_nationalphaseentrydate"] = "2026-06-01";

        var problem = Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);

        problem.ProblemDetails.Detail.Should().Contain("Set the filing date before moving the right out of Planned. Nothing was changed.");
        _caller.Patches.Should().BeEmpty("the raise reads the filing date only, so this right would leave Planned and never be docketed");
    }

    [Fact]
    public async Task BaseDate_AnNpeCodeRightWithOnlyAFilingDate_IsRefused_NamingTheNationalPhaseEntryDate()
    {
        NoBaseDate();
        StoredFilingType[CreatingCodeColumn] = NpeCode;
        StoredRight["sprk_filingdate"] = "2026-03-14";

        var problem = Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);

        problem.ProblemDetails.Detail.Should().Contain("Set the national-phase entry date before moving the right out of Planned. Nothing was changed.");
        _caller.Patches.Should().BeEmpty();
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
            _caller, _appOnly.Object, log, "trace-062c", CancellationToken.None, new FixedClock(Now));

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty("fail closed: nothing is written");
        var line = log.Entries.Should().ContainSingle(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning).Subject.Message;
        line.Should().Contain("ip_creating_action.unknown_code").And.Contain(RightId.ToString("D")).And.NotContain(code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BaseDate_AFilingTypeWithAnEmptyCreatingCode_EpPatUp_IsAllowedWithNoDate(string? code)
    {
        NoBaseDate();
        StoredFilingType[CreatingCodeColumn] = code;

        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();

        _caller.Patches.Should().ContainSingle();
        FilingTypeCodeWasRead.Should().BeTrue("with no date the code decides");
    }

    [Fact]
    public async Task BaseDate_ARoutineCloseOfAPlannedRight_NeedsNoDate()
    {
        NoBaseDate();

        var result = await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") });

        result.Should().BeOfType<NoContent>();
        _caller.Patches.Should().ContainSingle();
        FilingTypeCodeWasRead.Should().BeFalse("a close is not a move out of Planned");
    }

    [Fact]
    public async Task BaseDate_PlannedToPlanned_NeedsNoDate()
    {
        NoBaseDate();

        (await Change(new { sprk_stageid = ApprovedToFile.ToString("D") })).Should().BeOfType<NoContent>();

        _caller.Patches.Should().ContainSingle();
    }

    [Fact]
    public async Task BaseDate_ARightAlreadyPast_Planned_NeedsNoDate()
    {
        NoBaseDate();
        StoredAt(Filed, Pending);

        (await Change(new { sprk_stageid = Granted.ToString("D") })).Should().BeOfType<NoContent>();

        _caller.Patches.Should().ContainSingle();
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
            failing.Object, _appOnly.Object, NullLogger.Instance, "trace-062b", CancellationToken.None, new FixedClock(Now));

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty("fail closed: a check that cannot decide writes nothing");
    }

    [Fact]
    public async Task BaseDate_AFilingTypeAnswerWithoutTheCodeColumn_IsCheckFailed_NotTreatedAsEmpty()
    {
        NoBaseDate();
        StoredFilingType.Remove(CreatingCodeColumn);

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task BaseDate_ARightWithNoFilingType_AndNoDate_IsCheckFailed()
    {
        NoBaseDate();
        StoredRight["_sprk_filingtypeid_value"] = null;

        var result = await Change(new { sprk_stageid = Filed.ToString("D") });

        // Either an earlier check or this one refuses it: nothing is written, and it is never allowed.
        result.Should().BeAssignableTo<ProblemHttpResult>();
        _caller.Patches.Should().BeEmpty();
    }
}
