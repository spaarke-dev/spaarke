using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 023 (FR-06, FR-14; owner E1): the typed stage change (<see cref="IpStageChange.ApplyAsync"/>, the handler of
/// <c>PATCH /api/ip/rights/{id}/stage</c>) over the caller's Dataverse. It reads the right as the caller, runs the classification and
/// status cores on the right as it will be, derives the lifecycle and ST.27 columns from the stage row (the state of a Closed right
/// from the closed-reason row), stamps the approval, and writes ONCE conditional on the version it read; a refusal writes nothing.
/// </summary>
/// <remarks>The caller's client is the module boundary (a scripted <see cref="IDataverseUserClient"/> that answers by path and records
/// each write); the same script the key-field change tests use.</remarks>
public partial class IpStageChangeTests
{
    private const long Patent = 100000000;
    private const long Planned = 659490000, Pending = 659490001, InForce = 659490002, Closed = 659490003;
    private const long Active = 659490000, NotActive = 659490001, Terminated = 659490002, Unspecified = 659490003;
    private const long Version = 7;

    private static readonly Guid RightId = Guid.Parse("a0230000-0000-4000-8000-0000000000d1");
    private static readonly Guid Office = Guid.Parse("a0230000-0000-4000-8000-0000000000d2");
    private static readonly Guid FilingType = Guid.Parse("a0230000-0000-4000-8000-0000000000d3");
    private static readonly Guid Family = Guid.Parse("a0230000-0000-4000-8000-0000000000d4");
    private static readonly Guid Draft = Guid.Parse("a0230000-0000-4000-8000-0000000000e1");
    private static readonly Guid Filed = Guid.Parse("a0230000-0000-4000-8000-0000000000e2");
    private static readonly Guid ApprovedToFile = Guid.Parse("a0230000-0000-4000-8000-0000000000e3");
    private static readonly Guid ClosedStage = Guid.Parse("a0230000-0000-4000-8000-0000000000e4");
    private static readonly Guid Granted = Guid.Parse("a0230000-0000-4000-8000-0000000000e5");
    private static readonly Guid NotFiled = Guid.Parse("a0230000-0000-4000-8000-0000000000f1");
    private static readonly Guid Abandoned = Guid.Parse("a0230000-0000-4000-8000-0000000000f2");
    private static readonly Guid NationalPhaseFiled = Guid.Parse("a0230000-0000-4000-8000-0000000000f3");
    private static readonly Guid ActingUser = Guid.Parse("a0230000-0000-4000-8000-0000000000b1");
    private static readonly Guid ClientContact = Guid.Parse("a0230000-0000-4000-8000-0000000000b3");

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private readonly IpKeyFieldChangeTests.ScriptedCaller _caller = new();
    private readonly Mock<IGenericEntityService> _appOnly = new(MockBehavior.Strict);

    public IpStageChangeTests()
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_officeid_value"] = Office.ToString("D"),
            ["sprk_iptype"] = Patent,
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            ["_sprk_stageid_value"] = Draft.ToString("D"),
            ["sprk_lifecycle"] = Planned,
            ["_sprk_familyid_value"] = Family.ToString("D"),
            ["_owningteam_value"] = Guid.NewGuid().ToString("D"),
            ["versionnumber"] = Version,
            // Task 062 (owner decision 2026-12-17): leaving Planned needs a base date, so the default right has its filing date.
            ["sprk_filingdate"] = "2026-03-14",
            ["sprk_nationalphaseentrydate"] = null,
        };
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_creatingactioncode"] = "ASSET.FILING.RECORDED";
        _caller.Rows[$"sprk_countryregion_refs({Office:D})"] = IpKeyFieldChangeTests.OfficeRow("TT");
        _caller.Rows["sprk_iprightlinks"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        _caller.Rows["WhoAmI()"] = new Dictionary<string, object?> { ["UserId"] = ActingUser.ToString("D") };

        Stage(Draft, "DRAFT", Planned, Unspecified, 659490006);
        Stage(Filed, "FILED", Pending, Active, 659490000);
        Stage(ApprovedToFile, "APPROVED_TO_FILE", Planned, Unspecified, 659490006);
        Stage(ClosedStage, "CLOSED", Closed, Unspecified, 659490005);
        Stage(Granted, "GRANTED", InForce, Active, 659490003);
        Reason(NotFiled, "NOT_FILED", false, Unspecified);
        Reason(Abandoned, "ABANDONED", true, NotActive);
        Reason(NationalPhaseFiled, "NATIONAL_PHASE_FILED", false, Terminated);
    }

    private void Stage(Guid id, string code, long lifecycle, long state, long stage) =>
        _caller.Rows[$"sprk_ipstage_refs({id:D})"] = new Dictionary<string, object?>
        {
            ["sprk_code"] = code,
            ["sprk_iptype"] = Patent,
            ["sprk_lifecycle"] = lifecycle,
            ["sprk_st27state"] = state,
            ["sprk_st27stage"] = stage,
        };

    private void Reason(Guid id, string code, bool nonRoutine, long state) =>
        _caller.Rows[$"sprk_ipclosedreason_refs({id:D})"] = new Dictionary<string, object?>
        {
            ["sprk_code"] = code,
            ["sprk_nonroutine"] = nonRoutine,
            ["sprk_st27state"] = state,
            ["sprk_continuedinlaterfilings"] = false,
        };

    private Task<IResult> Change(object body) =>
        IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, NullLogger.Instance, "trace-023",
            CancellationToken.None, new FixedClock(Now));

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static ProblemHttpResult Problem(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        return problem;
    }

    private JsonElement Written()
    {
        var (path, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        path.Should().Be($"sprk_iprights({RightId:D})");
        version.Should().Be(Version, "a write in between must answer 412, never be overwritten");
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    // =====================================================================================
    // The move: lifecycle and ST.27 derived from the stage row (acceptance 1, 5)
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_MovingToFiled_WritesTheStage_AndTheDerivedLifecycleAndSt27_InOneConditionalPatch()
    {
        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();

        var written = Written();
        written.GetProperty("sprk_StageId@odata.bind").GetString().Should().Be($"/sprk_ipstage_refs({Filed:D})");
        written.GetProperty("sprk_lifecycle").GetInt64().Should().Be(Pending);
        written.GetProperty("sprk_st27state").GetInt64().Should().Be(Active);
        written.GetProperty("sprk_st27stage").GetInt64().Should().Be(659490000);
        written.GetProperty("sprk_ClosedReasonId@odata.bind").ValueKind.Should().Be(JsonValueKind.Null, "a stage that does not close carries no reason");
        written.TryGetProperty("sprk_ApprovedByUserId@odata.bind", out _).Should().BeFalse("only Approved to file stamps");
    }

    [Fact]
    public async Task ApplyAsync_ALifecycleInTheBody_Is400LifecycleWrittenDirectly_AndReadsNothing()
    {
        Problem(await Change(new { sprk_stageid = Filed.ToString("D"), sprk_lifecycle = InForce }), StatusCodes.Status400BadRequest,
            IpErrorCodes.LifecycleWrittenDirectly);

        _caller.Reads.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"sprk_applicationnumber\":\"17/1\"}")]
    [InlineData("{\"sprk_stageid\":\"not-a-guid\"}")]
    [InlineData("{\"sprk_stageid\":null}")]
    [InlineData("{\"sprk_approvedtofileon\":\"09/12/2026\"}")]
    public async Task ApplyAsync_ABadShape_Is400KeyChangeInvalid_BeforeAnyRead(string json)
    {
        var body = JsonDocument.Parse(json).RootElement;
        var result = await IpStageChange.ApplyAsync(RightId, body, _caller, _appOnly.Object, NullLogger.Instance, "trace-023", CancellationToken.None);

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Reads.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AStageOfAnotherIpType_Is400StageIpTypeMismatch()
    {
        _caller.Rows[$"sprk_ipstage_refs({Filed:D})"]["sprk_iptype"] = 100000001;

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.StageIpTypeMismatch);
        _caller.Patches.Should().BeEmpty();
    }

    // =====================================================================================
    // Closing (acceptance 3, 4)
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_ClosingWithoutAReason_Is400CloseWithoutReason_AndWritesNothing()
    {
        Problem(await Change(new { sprk_stageid = ClosedStage.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.CloseWithoutReason);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AClosedReasonOnAStageThatDoesNotClose_Is400ClosedReasonWithoutClose()
    {
        Problem(await Change(new { sprk_stageid = Filed.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") }),
            StatusCodes.Status400BadRequest, IpErrorCodes.ClosedReasonWithoutClose);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ARoutineClose_NotFiled_WritesClosed_WithTheReasonsSt27State_AndNoDecision()
    {
        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") })).Should().BeOfType<NoContent>();

        var written = Written();
        written.GetProperty("sprk_lifecycle").GetInt64().Should().Be(Closed);
        written.GetProperty("sprk_st27state").GetInt64().Should().Be(Unspecified);
        written.GetProperty("sprk_ClosedReasonId@odata.bind").GetString().Should().Be($"/sprk_ipclosedreason_refs({NotFiled:D})");
    }

    [Fact]
    public async Task ApplyAsync_AClose_NationalPhaseFiled_WritesTerminated_FromTheClosedReasonRow()
    {
        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NationalPhaseFiled.ToString("D") }))
            .Should().BeOfType<NoContent>();

        Written().GetProperty("sprk_st27state").GetInt64().Should().Be(Terminated);
    }

    [Fact]
    public async Task ApplyAsync_ANonRoutineClose_WithNoCloseWriter_IsRefusedFailClosed_NothingWritten()
    {
        // Task 023 c4 slice B: a non-routine close is the writer's transaction after a caller access check
        // (IpStageChangeNonRoutineCloseTests); with no writer wired the access is unverified, so it fails closed.
        Problem(await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = Abandoned.ToString("D") }),
            StatusCodes.Status403Forbidden, IpErrorCodes.CloseAccessUnverified);

        _caller.Patches.Should().BeEmpty("a non-routine close is never the caller's PATCH, and never written without its Decision Record");
    }

    [Fact]
    public async Task ApplyAsync_ReopeningAClosedRight_ClearsTheClosedReason()
    {
        var right = _caller.Rows[$"sprk_iprights({RightId:D})"];
        right["_sprk_stageid_value"] = ClosedStage.ToString("D");
        right["_sprk_closedreasonid_value"] = NotFiled.ToString("D");
        right["sprk_lifecycle"] = Closed;

        (await Change(new { sprk_stageid = Granted.ToString("D") })).Should().BeOfType<NoContent>();

        var written = Written();
        written.GetProperty("sprk_lifecycle").GetInt64().Should().Be(InForce);
        written.GetProperty("sprk_ClosedReasonId@odata.bind").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // =====================================================================================
    // The approval stamp (acceptance 6)
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_MovingToApprovedToFile_StampsTheActingUser_AndToday()
    {
        (await Change(new { sprk_stageid = ApprovedToFile.ToString("D") })).Should().BeOfType<NoContent>();

        var written = Written();
        written.GetProperty("sprk_ApprovedByUserId@odata.bind").GetString().Should().Be($"/systemusers({ActingUser:D})");
        written.GetProperty("sprk_ApprovedByContactId@odata.bind").ValueKind.Should().Be(JsonValueKind.Null);
        written.GetProperty("sprk_approvedtofileon").GetString().Should().Be("2026-12-09");
        written.GetProperty("sprk_lifecycle").GetInt64().Should().Be(Planned);
    }

    [Fact]
    public async Task ApplyAsync_MovingToApprovedToFile_KeepsTheContactAndDateTheCallerGave_AndNeverAsksWhoTheCallerIs()
    {
        (await Change(new
        {
            sprk_stageid = ApprovedToFile.ToString("D"),
            sprk_approvedbycontactid = ClientContact.ToString("D"),
            sprk_approvedtofileon = "2026-12-01",
        })).Should().BeOfType<NoContent>();

        var written = Written();
        written.GetProperty("sprk_ApprovedByContactId@odata.bind").GetString().Should().Be($"/contacts({ClientContact:D})");
        written.GetProperty("sprk_ApprovedByUserId@odata.bind").ValueKind.Should().Be(JsonValueKind.Null, "at most one approver");
        written.GetProperty("sprk_approvedtofileon").GetString().Should().Be("2026-12-01");
        _caller.Reads.Should().NotContain("WhoAmI()");
    }

    [Fact]
    public async Task ApplyAsync_ReSendingTheStageAlreadyHeld_StampsNothing_AndKeepsTheApprover()
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = ApprovedToFile.ToString("D");

        (await Change(new { sprk_stageid = ApprovedToFile.ToString("D") })).Should().BeOfType<NoContent>();

        var written = Written();
        written.TryGetProperty("sprk_ApprovedByUserId@odata.bind", out _).Should().BeFalse("a retry must not replace the approver");
        written.TryGetProperty("sprk_approvedtofileon", out _).Should().BeFalse();
        _caller.Reads.Should().NotContain("WhoAmI()");
    }

    [Fact]
    public async Task ApplyAsync_BothAnApproverUserAndContact_Is400()
    {
        Problem(await Change(new
        {
            sprk_stageid = ApprovedToFile.ToString("D"),
            sprk_approvedbyuserid = ActingUser.ToString("D"),
            sprk_approvedbycontactid = ClientContact.ToString("D"),
        }), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Patches.Should().BeEmpty();
    }

    // =====================================================================================
    // The classification on the move out of Planned (task 022 DEF-8)
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_LeavingPlanned_WithARequiredLinkMissing_Is400RequiredLinkMissing_AndWritesNothing()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] =
            IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null, requiredLinks: "MADRID_BASIC");
        // Leaving Planned always reads the code (task 062): this type's code names the filing date, which the right has.
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_creatingactioncode"] = "ASSET.FILING.RECORDED";

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredLinkMissing);
        _caller.Patches.Should().BeEmpty();

        // The same right with the link on it moves.
        _caller.Rows["sprk_iprightlinks"]["value"] = new[]
        {
            new Dictionary<string, object?> { ["sprk_LinkTypeId"] = new Dictionary<string, object?> { ["sprk_code"] = "MADRID_BASIC" } },
        };
        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ApplyAsync_AMoveWithinPlanned_NeedsNoRequiredLink()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] =
            IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null, requiredLinks: "MADRID_BASIC");

        (await Change(new { sprk_stageid = ApprovedToFile.ToString("D") })).Should().BeOfType<NoContent>();
    }

    // =====================================================================================
    // Fail closed; the row is the caller's
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_AStageThatCannotBeRead_IsRefused_AndWritesNothing()
    {
        _caller.Faulted.Add("sprk_ipstage_refs");

        var result = await Change(new { sprk_stageid = Filed.ToString("D") });

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().BeOneOf(
            StatusCodes.Status500InternalServerError, StatusCodes.Status503ServiceUnavailable);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ARightTheCallerCannotRead_IsTheUniform404_AndWritesNothing()
    {
        _caller.Denied.Add($"sprk_iprights({RightId:D})");

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AWriteInBetween_Is409ChangeConflict()
    {
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
    }
}
