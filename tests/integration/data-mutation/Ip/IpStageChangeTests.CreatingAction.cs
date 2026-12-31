using System.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23; contract §2.1 "Planned → Pending"): the typed stage change raises the right's creating Action
/// (CONFIRMED) after a committed move out of Planned into an active stage, through <see cref="IpCreatingActionRaiser"/> with the acting user
/// the route read, and never changes the route's answer. Over the same scripted caller as the stage change tests; the raiser's application
/// Dataverse, the access probe and the engine (<see cref="StubRulesEngine"/>) are scripted here.
/// </summary>
public partial class IpStageChangeTests
{
    private const string RaiseToken = "stage-caller-token";

    private readonly StubRulesEngine _raiseEngine = new();
    private readonly List<Entity> _raiseActions = [];
    private readonly List<string> _raiseSteps = [];
    private AccessRights _raiseRights = AccessRights.Read | AccessRights.Write | AccessRights.AppendTo;
    private DateTime? _raiseFilingDate = new DateTime(2026, 3, 14);

    /// <summary>The raiser over an application Dataverse holding the right (its filing date as scripted) and the filing type's code.</summary>
    private IpCreatingActionRaiser RaiserForStage()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        var me = Guid.Parse("a0620000-0000-4000-8000-0000000000ee");
        entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(me);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                if (q.EntityName == "sprk_event")
                    return new EntityCollection([.. _raiseActions.Where(a => IpCreatingActionRaiseTests.EventIdsAsked(q).Contains(a.Id))]);
                var id = (Guid)q.Criteria.Conditions.Single().Values.Single();
                Entity? row = q.EntityName switch
                {
                    "sprk_ipright" when id == RightId => RightRow(),
                    "sprk_ipfilingtype_ref" when id == FilingType => new Entity("sprk_ipfilingtype_ref", id)
                    {
                        ["sprk_creatingactioncode"] = IpCreatingActionRaiser.FilingCode,
                    },
                    _ => null,
                };
                return row is null ? new EntityCollection() : new EntityCollection([row]);
            });
        entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) =>
            {
                _raiseSteps.Add($"action after {_writes.Count} write(s)");
                if (_raiseActions.Any(a => a.Id == row.Id))
                    throw new InvalidOperationException("Duplicate key.");
                row["createdby"] = new EntityReference("systemuser", me);
                _raiseActions.Add(row);
                return row.Id;
            });

        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Loose, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? token, string set, Guid id, CancellationToken _) =>
                token == RaiseToken && set == "sprk_iprights" && id == RightId ? _raiseRights : AccessRights.None);

        _raiseEngine.Assets[RightId] = new StubAsset(new DateOnly(2026, 3, 14), 20, "PAT.ANNUITY", "PAT.ANNUITY.PAID");
        return new IpCreatingActionRaiser(entities.Object, probe.Object,
            new IpCreatingActionWriter(entities.Object, new RecordOwnershipResolverDouble(), new CoreAncestorStamping.StampWorld().AfterWriteRestamp,
                NullLogger<IpCreatingActionWriter>.Instance),
            _raiseEngine, NullLogger<IpCreatingActionRaiser>.Instance);
    }

    private Entity RightRow()
    {
        var row = new Entity("sprk_ipright", RightId)
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family),
            ["sprk_filingtypeid"] = new EntityReference("sprk_ipfilingtype_ref", FilingType),
        };
        if (_raiseFilingDate is { } filed)
            row["sprk_filingdate"] = filed;
        return row;
    }

    private Task<IResult> ChangeAndRaise(object body, IpCreatingActionRaiser raiser, CancellationToken ct = default, ILogger? log = null) =>
        IpStageChange.ApplyAsync(RightId, System.Text.Json.JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, Access, log ?? NullLogger.Instance,
            "trace-062", ct, new FixedClock(Now), confirmed: new IpStageChange.ConfirmedRaise(() => raiser, RaiseToken));

    private void StoredAt(Guid stage, long lifecycle)
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = stage.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = lifecycle;
    }

    [Fact]
    public async Task Raise_PlannedToPending_WithAFilingDate_Is204_AndRaisesConfirmedOnce_AfterTheWrite_WithTheActingUser()
    {
        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
        _raiseSteps.Should().ContainSingle().Which.Should().Be("action after 1 write(s)", "the Action is written after the commit, never before");
        _raiseEngine.Calls.Should().ContainSingle().Which.Should().Be(new StubRaiseCall(
            IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode), RightId, Family, IpCreatingTrigger.Confirmed, ActingUser));
    }

    [Fact]
    public async Task Raise_WhenTheCallerDisconnectsDuringTheWrite_IsStillMade_AndTheMoveIsLogged()
    {
        using var request = new CancellationTokenSource();
        var log = new IpCreatingActionRaiseTests.ListLogger<IpStageChangeTests>();
        // Dataverse commits, the caller goes away, and the call answers as the SDK does for the token it was given.
        _appOnly.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken token) =>
            {
                _writes.Add((table, id, version, fields));
                request.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });

        (await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage(), request.Token, log)).Should().BeOfType<NoContent>();

        request.IsCancellationRequested.Should().BeTrue();
        _writes.Should().ContainSingle();
        _raiseEngine.Calls.Should().ContainSingle().Which.ActingUserId.Should().Be(ActingUser);
        log.Messages.Should().ContainSingle(m => m.Contains("moved to stage FILED") && m.Contains(ActingUser.ToString("D")));
    }

    [Fact]
    public async Task Raise_ASecondMoveOutOfPlanned_OrARedelivery_RaisesNoSecondAction()
    {
        var raiser = RaiserForStage();
        await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, raiser);

        // The right went back to Planned and leaves it again (the same row read as before: the script keeps the stored stage).
        var again = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, raiser);

        again.Should().BeOfType<NoContent>();
        _writes.Should().HaveCount(2);
        _raiseActions.Should().ContainSingle("the Action's id is the right's and the trigger's");
        // The existing Action is handed to the engine again (idempotent there): same id both times.
        var id = IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode);
        _raiseEngine.Calls.Should().HaveCount(2).And.OnlyContain(c => c.ActionEventId == id);
    }

    [Fact]
    public async Task Raise_WhenTheServerReadFindsNoBaseDate_TheMoveStands_AndRaisesNothing()
    {
        // Owner decision 2026-12-17: the caller's read of the stored right must show a base date for a move out of Planned (see
        // IpStageChangeTests.BaseDate.cs). This is the narrow window after it: the application's later read finds none (the date was
        // cleared in between), the move stands and the raiser declines with no_base_date.
        _raiseFilingDate = null;

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Raise_PendingToRegistered_RaisesNothing()
    {
        StoredAt(Filed, Pending);

        var result = await ChangeAndRaise(new { sprk_stageid = Granted.ToString("D") }, RaiserForStage());

        result.Should().BeOfType<NoContent>();
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Raise_PlannedToPlanned_OrAClose_RaisesNothing()
    {
        var raiser = RaiserForStage();

        (await ChangeAndRaise(new { sprk_stageid = ApprovedToFile.ToString("D") }, raiser)).Should().BeOfType<NoContent>();
        (await ChangeAndRaise(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") }, raiser))
            .Should().BeOfType<NoContent>();

        _writes.Should().HaveCount(2);
        _raiseActions.Should().BeEmpty("a close of a Planned right is not a confirmation");
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Raise_ADeniedAppendTo_WritesNoAction_AndTheResultIsUnchanged()
    {
        _raiseRights = AccessRights.Read | AccessRights.Write;

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle("the move itself is committed and stands");
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Raise_AFailingEngine_LeavesTheResultUnchanged()
    {
        _raiseEngine.Fault = new HttpRequestException("down");

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
        _raiseActions.Should().ContainSingle("the Action stands; only the engine call failed");
    }

    [Fact]
    public async Task Raise_AnUnavailableEngine_LeavesTheResultUnchanged()
    {
        // Owner decision B, 2026-12-17: a retryable engine fault is logged like a refusal and never changes the move's 204.
        _raiseEngine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, "rules.ip_entry.unavailable");

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
        _raiseEngine.Calls.Should().ContainSingle();
        _raiseActions.Should().ContainSingle("the Action stands");
    }

    [Fact]
    public async Task Raise_ARaiserThatThrows_LeavesTheResultUnchanged()
    {
        // A raiser whose application Dataverse faults on every call: the hook swallows it (the raiser's own catch logs a code first).
        var broken = new Mock<IGenericEntityService>(MockBehavior.Loose);
        broken.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("down"));
        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Loose, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        var raiser = new IpCreatingActionRaiser(broken.Object, probe.Object,
            new IpCreatingActionWriter(broken.Object, new RecordOwnershipResolverDouble(), new CoreAncestorStamping.StampWorld().AfterWriteRestamp,
                NullLogger<IpCreatingActionWriter>.Instance),
            _raiseEngine, NullLogger<IpCreatingActionRaiser>.Instance);

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, raiser);

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public void LeavesPlanned_ARightWithAStageButNoReadableLifecycle_IsNotTreatedAsHavingNoStage()
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["sprk_stageid"] = Guid.NewGuid() };

        IpStageChange.LeavesPlanned(values, new IpStatusRules.Derived(Pending, null, null)).Should().BeFalse();
        values["sprk_lifecycle"] = null;
        IpStageChange.LeavesPlanned(values, new IpStatusRules.Derived(Pending, null, null)).Should().BeFalse();
    }

    private void NoStage()
    {
        // A right created with no stage derives nothing (IpStatus.Evaluate): no stage, no lifecycle.
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = null;
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = null;
    }

    [Fact]
    public async Task Raise_NoStageToPending_WithoutTheMatchingDate_IsRefused_And400BaseDateRequired()
    {
        NoStage();
        NoBaseDate();

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);
        _writes.Should().BeEmpty("the first move into an active stage is a move out of Planned: it needs the base date");
        _raiseActions.Should().BeEmpty();
    }

    [Fact]
    public async Task Raise_NoStageToPending_WithTheDate_Is204_AndRaisesExactlyOneConfirmed()
    {
        NoStage();

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
        var id = IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode);
        _raiseActions.Should().ContainSingle().Which.Id.Should().Be(id);
        _raiseEngine.Calls.Should().ContainSingle().Which.Should().Be(new StubRaiseCall(id, RightId, Family, IpCreatingTrigger.Confirmed, ActingUser));
    }

    [Fact]
    public async Task Raise_NoStageToPlanned_OrToAClose_RaisesNothing_AndNeedsNoDate()
    {
        NoStage();
        NoBaseDate();
        var raiser = RaiserForStage();

        (await ChangeAndRaise(new { sprk_stageid = ApprovedToFile.ToString("D") }, raiser)).Should().BeOfType<NoContent>();
        NoStage();
        (await ChangeAndRaise(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") }, raiser))
            .Should().BeOfType<NoContent>();

        _writes.Should().HaveCount(2);
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Raise_AResolutionThatThrows_IsLoggedAndTheMoveStillAnswers()
    {
        // uac-r2 pass 1 F3: the raiser is resolved inside the hook's try, so a construction fault never 500s the stage move.
        var result = await IpStageChange.ApplyAsync(RightId, System.Text.Json.JsonSerializer.SerializeToElement(new { sprk_stageid = Filed.ToString("D") }),
            _caller, _appOnly.Object, Access, NullLogger.Instance, "trace-062", CancellationToken.None, new FixedClock(Now),
            confirmed: new IpStageChange.ConfirmedRaise(() => throw new InvalidOperationException("container broke"), RaiseToken));

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle("the move is committed before the raise is attempted");
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Raise_AResolutionThatThrows_IsLoggedWithACodeAndIdsOnly()
    {
        var log = new IpCreatingActionRaiseTests.ListLogger<IpCreatingActionRaiser>();

        await IpCreatingActionRaiser.AfterStageMoveHookAsync(
            () => throw new InvalidOperationException("container broke: secret"), RightId, ActingUser, _caller, RaiseToken, log);

        log.Entries.Should().ContainSingle().Which.Message.Should()
            .Contain(IpCreatingActionRaiser.FaultCode).And.Contain(RightId.ToString()).And.NotContain("secret");
    }

    [Fact]
    public async Task Raise_ARefusedMove_RaisesNothing()
    {
        _caller.Rows[$"sprk_ipstage_refs({Filed:D})"]["sprk_iptype"] = 100000001;

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.StageIpTypeMismatch);
        _writes.Should().BeEmpty();
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Raise_AFailedWrite_RaisesNothing()
    {
        _writeFault = new DBConcurrencyException("the row version moved");

        var result = await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage());

        Problem(result, StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(Planned, Pending, false, true)]
    [InlineData(Planned, InForce, false, true)]
    [InlineData(Planned, Planned, false, false)]
    [InlineData(Planned, Closed, true, false)]
    [InlineData(Pending, InForce, false, false)]
    [InlineData(null, Pending, false, true)]
    [InlineData(null, InForce, false, true)]
    [InlineData(null, Planned, false, false)]
    [InlineData(null, Closed, true, false)]
    [InlineData(Closed, Pending, false, true)]
    [InlineData(Closed, InForce, false, true)]
    [InlineData(Closed, Planned, false, false)]
    [InlineData(Closed, Closed, true, false)]
    [InlineData(InForce, Pending, false, false)]
    public void LeavesPlanned_IsAStoredNotActiveRight_PlannedClosedOrNoStage_MovedToAnActiveStage(long? stored, long moved, bool closed, bool leaves)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (stored is { } lifecycle)
            values["sprk_lifecycle"] = lifecycle;

        var derived = new IpStatusRules.Derived(moved, null, null);
        derived.IsClosed.Should().Be(closed);
        IpStageChange.LeavesPlanned(values, derived).Should().Be(leaves);
    }

    // =====================================================================================
    // B3 (uac-r2 item 4): a Closed right reopened into an active stage is a CONFIRMED move (contract §2.1, v1 PATCH clarification)
    // =====================================================================================

    private void StoredClosedForRaise()
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = ClosedStage.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_closedreasonid_value"] = NotFiled.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = Closed;
    }

    [Fact]
    public async Task Raise_AReopen_WithTheDate_AndNoActionYet_WritesAndRaisesOneConfirmed()
    {
        // E.g. a right created Closed (CREATED decides `closed` and writes nothing): its reopen is its first active status.
        StoredClosedForRaise();

        var result = await ChangeAndRaise(new { sprk_stageid = Granted.ToString("D") }, RaiserForStage());

        result.Should().BeOfType<NoContent>();
        _writes.Should().ContainSingle();
        var id = IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode);
        _raiseActions.Should().ContainSingle().Which.Id.Should().Be(id);
        _raiseEngine.Calls.Should().ContainSingle().Which.Should().Be(new StubRaiseCall(id, RightId, Family, IpCreatingTrigger.Confirmed, ActingUser));
    }

    [Fact]
    public async Task Raise_AReopen_OfARightThatAlreadyHasItsAction_IsAlreadyRaised_AndASecondReopenRaisesNothingNew()
    {
        var raiser = RaiserForStage();
        (await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, raiser)).Should().BeOfType<NoContent>();
        var id = IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode);
        _raiseActions.Should().ContainSingle().Which.Id.Should().Be(id);

        // Closed later, then reopened, twice (the script keeps the stored row, so each reopen starts from Closed).
        StoredClosedForRaise();
        (await ChangeAndRaise(new { sprk_stageid = Granted.ToString("D") }, raiser)).Should().BeOfType<NoContent>();
        (await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, raiser)).Should().BeOfType<NoContent>();

        _writes.Should().HaveCount(3);
        _raiseActions.Should().ContainSingle("the writer adds at most one Action per right: a reopen meets the existing one (AlreadyRaised)");
        _raiseEngine.Calls.Should().HaveCount(3, "AlreadyRaised still hands the existing Action to the engine (idempotent there)")
            .And.OnlyContain(c => c.ActionEventId == id && c.Trigger == IpCreatingTrigger.Confirmed);
    }

    [Fact]
    public async Task Raise_AReopen_WithoutTheDate_IsRefused_AndRaisesNothing()
    {
        StoredClosedForRaise();
        NoBaseDate();
        _raiseFilingDate = null;

        var result = await ChangeAndRaise(new { sprk_stageid = Granted.ToString("D") }, RaiserForStage());

        Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);
        _writes.Should().BeEmpty();
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Raise_AMoveBetweenActiveStages_RaisesNothing_EvenWhenAnActionCouldBeWritten()
    {
        StoredAt(Filed, Pending);

        (await ChangeAndRaise(new { sprk_stageid = Granted.ToString("D") }, RaiserForStage())).Should().BeOfType<NoContent>();
        StoredAt(Granted, InForce);
        (await ChangeAndRaise(new { sprk_stageid = Filed.ToString("D") }, RaiserForStage())).Should().BeOfType<NoContent>();

        _writes.Should().HaveCount(2);
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    // =====================================================================================
    // The hook's own question who the caller is (asked when the route did not)
    // =====================================================================================

    private async Task<(IpCreatingRaiseResult? Result, IReadOnlyList<string> Log)> HookThatAsksWhoTheCallerIs()
    {
        var raiser = RaiserForStage();
        var log = new IpCreatingActionRaiseTests.ListLogger<IpCreatingActionRaiser>();
        var result = await IpCreatingActionRaiser.AfterStageMoveHookAsync(() => raiser, RightId, Guid.Empty, _caller, RaiseToken, log);
        return (result, [.. log.Messages]);
    }

    [Theory]
    [InlineData(503, null)]
    [InlineData(429, null)]
    [InlineData(401, null)]
    [InlineData(null, null)]
    [InlineData(200, "{}")]
    public async Task Raise_WhoTheCallerIs_WithoutAnAnswer_IsTheFaultCode_NeverNotAuthorized(int? status, string? body)
    {
        Answers(path => path == "WhoAmI()", status, body);

        var (result, log) = await HookThatAsksWhoTheCallerIs();

        result.Should().Be(new IpCreatingRaiseResult(IpCreatingActionRaiser.FaultCode, CallerNotAnswered: true));
        log.Should().ContainSingle().Which.Should().Contain(IpCreatingActionRaiser.FaultCode).And.NotContain(IpCreatingActionRaiser.NotAuthorizedCode);
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public async Task Raise_WhoTheCallerIs_Refused_IsNotAuthorized(int status)
    {
        Answers(path => path == "WhoAmI()", status);

        var (result, _) = await HookThatAsksWhoTheCallerIs();

        result.Should().Be(new IpCreatingRaiseResult(IpCreatingActionRaiser.NotAuthorizedCode));
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }
}
