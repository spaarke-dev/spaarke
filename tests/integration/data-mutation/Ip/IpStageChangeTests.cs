using System.Data;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 023 (FR-06, FR-14; owner E1): the typed stage change (<see cref="IpStageChange.ApplyAsync"/>, the handler of
/// <c>PATCH /api/ip/rights/{id}/stage</c>) over the caller's Dataverse. It reads the right as the caller, runs the classification and
/// status cores on the right as it will be, derives the lifecycle and ST.27 columns from the stage row (the state of a Closed right
/// from the closed-reason row), stamps the approval, and writes ONCE, as the application, conditional on the version it read; a refusal writes
/// nothing. The caller's access is asked as the caller first (DEF-40 (c): <c>IpStageChangeTests.CallerAccess.cs</c>).
/// </summary>
/// <remarks>The caller's client is the module boundary (a scripted <c>IDataverseUserClient</c> that answers by path); the same script the
/// key-field change tests use. A write as the user throws. The one write of the right is captured in <see cref="_writes"/> and read back through
/// the real Dataverse mapping (<see cref="Written"/>): the application's, or for a change into, out of or within Closed the update in the writer
/// identity's transaction (<c>IpStageChangeTests.ClosedState.cs</c>). Each refuses the other's change.</remarks>
public partial class IpStageChangeTests
{
    private const long Patent = 100000000;
    private const long Planned = 659490000, Pending = 659490001, InForce = 659490002, Closed = 659490003;
    private const long Active = 659490000, NotActive = 659490001, Terminated = 659490002, Unspecified = 659490003;
    private const long Version = 7;

    // Markers in the caller's reads, so one list holds the order of reads, the access question and the write.
    private const string ProbeAsked = "[probe: the caller's rights on the right]";
    private const string ApplicationWrote = "[application write]";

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
    private static readonly Guid OtherUser = Guid.Parse("a0230000-0000-4000-8000-0000000000b2");
    private static readonly Guid ClientContact = Guid.Parse("a0230000-0000-4000-8000-0000000000b3");

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private readonly IpKeyFieldChangeTests.ScriptedCaller _caller = new();
    private readonly Mock<IGenericEntityService> _appOnly = new(MockBehavior.Strict);

    private const string CallerToken = "stage-access-token";
    private const AccessRights WriteAndAppend = AccessRights.Read | AccessRights.Write | AccessRights.Append;

    /// <summary>The writes of the right that committed: the application's, and the updates of <see cref="_recorded"/>.</summary>
    private readonly List<(string Table, Guid Id, string Version, Dictionary<string, object> Fields)> _writes = [];
    private Exception? _writeFault;

    /// <summary>What the caller's probe answers for the right: rights, <c>null</c> (unknown) or <see cref="_probeFault"/>.</summary>
    private AccessRights? _rightsOnRight = WriteAndAppend;
    private Exception? _probeFault;
    private readonly List<(string EntitySet, Guid RecordId)> _asked = [];
    private readonly Mock<CallerRecordAccessProbe> _probe = new(
        MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);

    private IpBaseDateChange.WriteAccess Access => new(_probe.Object, CallerToken);

    public IpStageChangeTests()
    {
        _caller.OnPatch = () => throw new InvalidOperationException("the stage change never writes as the user (DEF-40 (c))");
        _probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(CallerToken, It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string? _, string entitySet, Guid id, CancellationToken _) =>
            {
                _asked.Add((entitySet, id));
                _caller.Reads.Add(ProbeAsked);
                if (_probeFault is not null)
                    throw _probeFault;
                return Task.FromResult(_rightsOnRight);
            });
        _appOnly.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                _caller.Reads.Add(ApplicationWrote);
                if (_writeFault is not null)
                    throw _writeFault;
                IsOfClosed(fields).Should().BeFalse("the application writes no change into, out of or within Closed");
                _writes.Add((table, id, version, fields));
                return Task.CompletedTask;
            });
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(_appOnly, _caller, RightId);
        TheRightIsReadAfterAConflict();
        TheWriterRecordsTheClosedState();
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
        foreach (var user in new[] { ActingUser, OtherUser, ThirdUser })
            _caller.Rows[$"systemusers({user:D})"] = new Dictionary<string, object?> { ["_businessunitid_value"] = IpKeyFieldChangeTests.ScriptedCaller.RootBusinessUnit.ToString("D") };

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

    private Task<IResult> Change(object body, bool wired = true) =>
        IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, Access, NullLogger.Instance, "trace-023",
            CancellationToken.None, new FixedClock(Now), wired ? _records : null);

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

    /// <summary>The one write, as Dataverse gets it: the real mapping of the fields sent
    /// (<see cref="DataverseServiceClientImpl.BuildConditionalUpdate"/>: a <c>null</c> is skipped, a <see cref="DBNull"/> clears).</summary>
    private Entity Written()
    {
        var (table, id, version, fields) = _writes.Should().ContainSingle().Subject;
        (table, id).Should().Be(("sprk_ipright", RightId));
        version.Should().Be("7", "the write is conditional on the version the server read before any check, never a later one");
        fields.Keys.Should().BeSubsetOf(IpStageChange.StageChangeColumns);
        return DataverseServiceClientImpl.BuildConditionalUpdate(table, id, version, fields).Target;
    }

    private static void ShouldClear(Entity written, string column, string because = "")
    {
        written.Attributes.Should().ContainKey(column, because);
        written[column].Should().BeNull(because);
    }

    private static long Choice(Entity written, string column) => written.GetAttributeValue<OptionSetValue>(column).Value;

    private static EntityReference Ref(string table, Guid id) => new(table, id);

    // =====================================================================================
    // The move: lifecycle and ST.27 derived from the stage row (acceptance 1, 5)
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_MovingToFiled_WritesTheStage_AndTheDerivedLifecycleAndSt27_InOneConditionalApplicationWrite()
    {
        (await Change(new { sprk_stageid = Filed.ToString("D") })).Should().BeOfType<NoContent>();

        var written = Written();
        written["sprk_stageid"].Should().Be(Ref("sprk_ipstage_ref", Filed));
        Choice(written, "sprk_lifecycle").Should().Be(Pending);
        Choice(written, "sprk_st27state").Should().Be(Active);
        Choice(written, "sprk_st27stage").Should().Be(659490000);
        ShouldClear(written, "sprk_closedreasonid", "a stage that does not close carries no reason");
        written.Attributes.Keys.Should().BeEquivalentTo(IpStageChange.NonRoutineCloseColumns, "only Approved to file stamps the approval");
    }

    [Fact]
    public async Task ApplyAsync_ALifecycleInTheBody_Is400LifecycleWrittenDirectly_AndReadsNothing()
    {
        Problem(await Change(new { sprk_stageid = Filed.ToString("D"), sprk_lifecycle = InForce }), StatusCodes.Status400BadRequest,
            IpErrorCodes.LifecycleWrittenDirectly);

        _caller.Reads.Should().BeEmpty();
        _writes.Should().BeEmpty();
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
        var result = await IpStageChange.ApplyAsync(RightId, body, _caller, _appOnly.Object, Access, NullLogger.Instance, "trace-023", CancellationToken.None);

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Reads.Should().BeEmpty();
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AStageOfAnotherIpType_Is400StageIpTypeMismatch()
    {
        _caller.Rows[$"sprk_ipstage_refs({Filed:D})"]["sprk_iptype"] = 100000001;

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.StageIpTypeMismatch);
        _writes.Should().BeEmpty();
    }

    // =====================================================================================
    // Closing (acceptance 3, 4)
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_ClosingWithoutAReason_Is400CloseWithoutReason_AndWritesNothing()
    {
        Problem(await Change(new { sprk_stageid = ClosedStage.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.CloseWithoutReason);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AClosedReasonOnAStageThatDoesNotClose_Is400ClosedReasonWithoutClose()
    {
        Problem(await Change(new { sprk_stageid = Filed.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") }),
            StatusCodes.Status400BadRequest, IpErrorCodes.ClosedReasonWithoutClose);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ARoutineClose_NotFiled_WritesClosed_WithTheReasonsSt27State_AndItsDecisionRecord()
    {
        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") })).Should().BeOfType<NoContent>();

        var written = Written();
        Choice(written, "sprk_lifecycle").Should().Be(Closed);
        Choice(written, "sprk_st27state").Should().Be(Unspecified);
        written["sprk_closedreasonid"].Should().Be(Ref("sprk_ipclosedreason_ref", NotFiled));
        RecordOfTheChange().GetAttributeValue<string>("sprk_actioncode").Should().Be(DecisionActionCatalog.IpRightClosedCode);
    }

    [Fact]
    public async Task ApplyAsync_AClose_NationalPhaseFiled_WritesTerminated_FromTheClosedReasonRow()
    {
        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NationalPhaseFiled.ToString("D") }))
            .Should().BeOfType<NoContent>();

        Choice(Written(), "sprk_st27state").Should().Be(Terminated);
        RecordOfTheChange();
    }

    [Fact]
    public async Task ApplyAsync_ANonRoutineClose_WithNoCloseWriter_IsRefusedFailClosed_NothingWritten()
    {
        // Task 023 c4 slice B: a non-routine close is the writer's transaction (IpStageChangeNonRoutineCloseTests); with no writer wired it cannot
        // be recorded as a Decision, so nothing is written, least of all by the routine write.
        Problem(await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = Abandoned.ToString("D") }, wired: false),
            StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _writes.Should().BeEmpty("a non-routine close is never written without its Decision Record");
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
        Choice(written, "sprk_lifecycle").Should().Be(InForce);
        ShouldClear(written, "sprk_closedreasonid", "a reopened right keeps no reason: a null would be skipped and the old one kept");
        RecordOfTheChange().GetAttributeValue<string>("sprk_actioncode").Should().Be(DecisionActionCatalog.IpRightReopenedCode);
    }

    // =====================================================================================
    // The approval stamp (acceptance 6)
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_MovingToApprovedToFile_StampsTheActingUser_AndToday()
    {
        (await Change(new { sprk_stageid = ApprovedToFile.ToString("D") })).Should().BeOfType<NoContent>();

        var written = Written();
        written["sprk_approvedbyuserid"].Should().Be(Ref("systemuser", ActingUser));
        ShouldClear(written, "sprk_approvedbycontactid", "at most one approver");
        written["sprk_approvedtofileon"].Should().Be(new DateTime(2026, 12, 9));
        Choice(written, "sprk_lifecycle").Should().Be(Planned);
    }

    [Fact]
    public async Task ApplyAsync_MovingToApprovedToFile_KeepsTheContactAndDateTheCallerGave_AndClearsTheOtherApprover()
    {
        (await Change(new
        {
            sprk_stageid = ApprovedToFile.ToString("D"),
            sprk_approvedbycontactid = ClientContact.ToString("D"),
            sprk_approvedtofileon = "2026-12-01",
        })).Should().BeOfType<NoContent>();

        var written = Written();
        written["sprk_approvedbycontactid"].Should().Be(Ref("contact", ClientContact));
        ShouldClear(written, "sprk_approvedbyuserid", "at most one approver");
        written["sprk_approvedtofileon"].Should().Be(new DateTime(2026, 12, 1));
    }

    [Fact]
    public async Task ApplyAsync_ReSendingTheStageAlreadyHeld_StampsNothing_AndKeepsTheApprover()
    {
        StoredStatus(ApprovedToFile, Planned, Unspecified, 659490006);

        (await Change(new { sprk_stageid = ApprovedToFile.ToString("D") })).Should().BeOfType<NoContent>();

        var written = Written();
        written.Attributes.Keys.Should().BeEquivalentTo(IpStageChange.NonRoutineCloseColumns.Except([IpKeyChangePerson.Column]),
            "a retry must not replace the approver, the date or the person who made the last change");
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
        _writes.Should().BeEmpty();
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
        _writes.Should().BeEmpty();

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
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ARightTheCallerCannotRead_IsTheUniform404_AndWritesNothing()
    {
        _caller.Denied.Add($"sprk_iprights({RightId:D})");

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        _writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AWriteInBetween_Is409ChangeConflict()
    {
        _writeFault = new DBConcurrencyException("the row version moved");

        Problem(await Change(new { sprk_stageid = Filed.ToString("D") }), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict)
            .ProblemDetails.Detail.Should().Contain("Reload it and try again");
        _writes.Should().BeEmpty();
    }
}
