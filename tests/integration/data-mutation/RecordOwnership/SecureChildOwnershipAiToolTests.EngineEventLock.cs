using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-rules-engine-r1 task 408b, uac-r2 pass 1 on the lock:
/// <list type="bullet">
/// <item>F3: <c>PATCH /api/v1/events/{id}/filing</c> (<see cref="Sprk.Bff.Api.Api.Events.EventEndpoints.RefileEventAsync"/>) takes the IP
/// right and family binds (they pass the filing-shape check: <c>sprk_regarding*</c>). A person's event (origin 0) is re-filed to a
/// right; an engine event (origin 5) is 409 <c>record_update.regarding_locked</c> and nothing is written.</item>
/// <item>F1-a: a row the lock's read does not find gets the writer's usual not-found answer (the route's 404, the chat tool's
/// caller-read error), the same answer as a missing id naming no locked column; never the retryable 503.</item>
/// <item>F1-b: the chat tool words a lock refusal as what it is: "The update was NOT written: {reason} ({code})."</item>
/// <item>Task 405ag, an Action deadlines were made from, and the type on the filing route: <c>SecureChildOwnershipAiToolTests.EngineEventDeadlines.cs</c>.</item>
/// </list>
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid IpRight = Guid.Parse("e408b000-0000-4000-8000-0000000f3011");
    private static readonly Guid IpFamily = Guid.Parse("e408b000-0000-4000-8000-0000000f3012");
    private static readonly Guid MissingEvent = Guid.Parse("e408b000-0000-4000-8000-0000000f30ff");

    /// <summary>The stored origin (<c>sprk_source</c>) of each event, as the app reads it for the lock.</summary>
    private readonly Dictionary<Guid, int> _eventOrigins = new();

    /// <summary>Task 405b: the renewal Tasks, as the app reads them for the completion check.</summary>
    private readonly TestInfrastructure.RenewalStampReads _renewalTasks = new();

    /// <summary>Events the lock's app-only read does not find.</summary>
    private readonly HashSet<Guid> _eventsTheAppDoesNotFind = new();

    /// <summary>This harness's app-only reader (<see cref="AppEntities"/>), answering the engine-event lock's origin read too.</summary>
    private IGenericEntityService EngineEventLockReader()
    {
        var app = Mock.Get(AppEntities());
        app.Setup(a => a.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == EngineEventColumns.Table && q.ColumnSet.Columns.Contains(EngineEventColumns.Source)),
                It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                if (_actions.Events.Count > 0 && TestInfrastructure.ActionLockReads.IsOne(query))
                    return _actions.Answer(query);
                return Task.FromResult(Origin(query));
            });
        app.Setup(a => a.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => _actions.Events.Count > 0 && !q.ColumnSet.Columns.Contains(EngineEventColumns.Source)
                    && TestInfrastructure.ActionLockReads.IsOne(q)),
                It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => _actions.Answer(query));
        app.Setup(a => a.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(TestInfrastructure.ActionLockReads.App);
        _renewalTasks.On(app);
        return app.Object;

        EntityCollection Origin(QueryExpression query)
        {
            var id = (Guid)query.Criteria.Conditions.First(c => c.AttributeName == EngineEventColumns.Table + "id").Values[0];
            if (_eventsTheAppDoesNotFind.Contains(id))
                return new EntityCollection();
            var row = new Entity(EngineEventColumns.Table, id);
            if (_eventOrigins.TryGetValue(id, out var origin))
                row[EngineEventColumns.Source] = new OptionSetValue(origin);
            return new EntityCollection(new List<Entity> { row });
        }
    }

    private Task<IResult> RefileEventWithTheLock(Guid id, Dictionary<string, object?> payload, Microsoft.Extensions.Logging.ILogger<Program>? logger = null) =>
        Sprk.Bff.Api.Api.Events.EventEndpoints.RefileEventAsync(
            id, Payload(payload), _user, _world.Resolver(), Restamper(), Children(), HttpContextOfCaller(),
            logger ?? NullLogger<Program>.Instance, CancellationToken.None, appOnlyEntities: EngineEventLockReader());

    private static Dictionary<string, object?> ToAnIpRight() => new()
    {
        ["sprk_RegardingIPRight@odata.bind"] = $"/sprk_iprights({IpRight:D})",
        ["sprk_RegardingIPFamily@odata.bind"] = $"/sprk_ipfamilies({IpFamily:D})",
    };

    private static Dictionary<string, object?> ToAnOrdinaryMatter() => new()
    {
        ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
    };

    private void AnEventOfOrigin(int origin)
    {
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        _eventOrigins[Event] = origin;
    }

    // ── F3: the event filing route and the IP right ───────────────────────────────────────────────────────────────

    [Fact(DisplayName = "408b F3 must not fire: PATCH /api/v1/events/{id}/filing re-files a person's event (origin 0) to an IP right and family (204, written)")]
    public async Task EventFiling_APersonsEvent_IsFiledToAnIpRight()
    {
        AnEventOfOrigin(0);
        // Merge with spaarke-ip-module-r1 task 030 (2026-12-17): the IP right and family are ownership parents of an event filed under
        // them (SecureChildLineage IpRegarding), so the re-file reads them; both are ordinary rows in the event's business unit.
        _world.WithRecord("sprk_ipfamily", IpFamily, Directory.ChildBu, isSecure: false);
        _world.WithRecord("sprk_ipright", IpRight, Directory.ChildBu, isSecure: false);

        var result = await RefileEventWithTheLock(Event, ToAnIpRight());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        var patch = _user.Patches.Should().ContainSingle().Subject;
        patch.Path.Should().Be($"sprk_events({Event:D})");
        var body = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(patch.Body)!;
        body["sprk_RegardingIPRight@odata.bind"].GetString().Should().Be($"/sprk_iprights({IpRight:D})");
        body["sprk_RegardingIPFamily@odata.bind"].GetString().Should().Be($"/sprk_ipfamilies({IpFamily:D})");
    }

    [Fact(DisplayName = "408b F3 must fire: PATCH /api/v1/events/{id}/filing of an engine event (origin 5) to an IP right is 409 regarding_locked, nothing written")]
    public async Task EventFiling_AnEngineEvent_ToAnIpRight_Is409_AndNothingIsWritten()
    {
        AnEventOfOrigin(EngineEventColumns.EngineSourceValue);

        var result = await RefileEventWithTheLock(Event, ToAnIpRight());

        Status(result).Should().Be(StatusCodes.Status409Conflict, Detail(result));
        ReasonCode(result).Should().Be(EngineEventRegardingLock.LockedReasonCode);
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    // ── F1-a: a missing row is the writer's usual not-found ─────────────────────────────────────────────────────────

    [Fact(DisplayName = "408b F1-a: PATCH /api/v1/events/{id}/filing of a missing id naming a locked column gets the same 404 as one naming none")]
    public async Task EventFiling_AMissingId_GetsTheSameAnswer_WithOrWithoutALockedColumn()
    {
        _user.MissingRows.Add(MissingEvent);
        _eventsTheAppDoesNotFind.Add(MissingEvent);

        var withLocked = await RefileEventWithTheLock(MissingEvent, ToAnIpRight());
        var without = await RefileEventWithTheLock(MissingEvent, ToAnOrdinaryMatter());

        Status(without).Should().Be(StatusCodes.Status404NotFound, Detail(without));
        (Status(withLocked), ReasonCode(withLocked), Detail(withLocked)).Should().Be((Status(without), ReasonCode(without), Detail(without)));
        _user.Patches.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b F1-a must fire: an event gone between the caller's read and the lock's read is the route's 404 child_record.not_found, never 503")]
    public async Task EventFiling_ARowTheLockDoesNotFind_IsTheRoutes404()
    {
        AnEventOfOrigin(0);
        _eventsTheAppDoesNotFind.Add(Event);

        var result = await RefileEventWithTheLock(Event, ToAnIpRight());

        Status(result).Should().Be(StatusCodes.Status404NotFound, Detail(result));
        ReasonCode(result).Should().Be(ChildRecordEndpoints.NotFoundCode);
        Detail(result).Should().Be("The event was not found.");
        _user.Patches.Should().BeEmpty();
    }

    // ── The chat update tool (F1-a, F1-b) ───────────────────────────────────────────────────────────────────────

    private Task<ToolResult> ChatUpdateOfAnEvent(
        Guid id, string column, object value, Microsoft.Extensions.Logging.ILogger<DataverseUpdateRecordHandler>? logger = null) =>
        new DataverseUpdateRecordHandler(
                _user, new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp,
                logger ?? CreateLogger<DataverseUpdateRecordHandler>(), _world.Resolver(),
                Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure(),
                scopes: Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                    .GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(LockedWriteServices()),
                appOnlyEntities: EngineEventLockReader(), renewals: _renewalTasks.Renewals, releases: _renewalTasks.Releases)
            .ExecuteChatAsync(
                BuildChatInvocationContext(toolArgumentsJson: JsonSerializer.Serialize(new
                {
                    tablename = "sprk_event",
                    recordId = id,
                    item = new Dictionary<string, object> { [column] = value },
                })) with
                { UserId = Guid.NewGuid().ToString() },
                BuildAnalysisTool(nameof(DataverseUpdateRecordHandler)), CancellationToken.None);

    [Fact(DisplayName = "408b F1-a: the chat update tool answers a missing id naming a locked column as one naming none (the caller's not-found)")]
    public async Task UpdateTool_AMissingId_GetsTheSameAnswer_WithOrWithoutALockedColumn()
    {
        _user.MissingRows.Add(MissingEvent);
        _eventsTheAppDoesNotFind.Add(MissingEvent);

        var withLocked = await ChatUpdateOfAnEvent(MissingEvent, "sprk_eventtypecode", "US-PAT-OTHER");
        var without = await ChatUpdateOfAnEvent(MissingEvent, "sprk_description", "client called");

        without.Success.Should().BeFalse();
        without.ErrorCode.Should().Be(DataverseUserClientErrorCodes.NotFound);
        (withLocked.Success, withLocked.ErrorCode, withLocked.ErrorMessage).Should().Be((without.Success, without.ErrorCode, without.ErrorMessage));
        withLocked.ErrorCode.Should().NotStartWith(EngineEventRegardingLock.LockedReasonCode);
        _user.Patches.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b F1-b: the chat update tool words a lock refusal as 'The update was NOT written: {reason} ({code}).', never an owner question")]
    public async Task UpdateTool_ALockedEvent_IsWordedAsTheLock()
    {
        AnEventOfOrigin(EngineEventColumns.EngineSourceValue);

        var result = await ChatUpdateOfAnEvent(Event, "sprk_eventtypecode", "US-PAT-OTHER");

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        result.ErrorMessage.Should().Be(
            "The update was NOT written: sprk_eventtypecode of an engine or system event is set when it is created and cannot be changed " +
            $"({EngineEventRegardingLock.LockedReasonCode}).");
        result.ErrorMessage.Should().NotContain("owner could not be decided");
        _user.Patches.Should().BeEmpty();
    }

    [Theory(DisplayName = "405b (#4428): the chat update tool cannot complete a renewal Task, worded as the rule and never as an owner question; one the caller cannot read gets their usual not-found")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateTool_ARenewalTask_IsNotCompleted(bool unreadable)
    {
        if (unreadable)
            _user.MissingRows.Add(Event);
        else
            AnEventOfOrigin(EngineEventColumns.EngineSourceValue);
        _renewalTasks.MemberKeys[Event] = TestInfrastructure.RenewalStampReads.RenewalDue;

        var result = await ChatUpdateOfAnEvent(Event, "statuscode", "659490002");

        result.Success.Should().BeFalse();
        _user.Patches.Should().BeEmpty();
        if (unreadable)
        {
            result.ErrorCode.Should().Be(DataverseUserClientErrorCodes.NotFound);
            return;
        }

        result.ErrorCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        result.ErrorMessage.Should().StartWith("The update was NOT written: a renewal task is completed in the docket task list with Close")
            .And.NotContain("owner could not be decided");
    }

    [Theory(DisplayName = "#4428: the chat update tool cannot complete an engine Task whose type records an Action, in both positions of the renewals switch; one the caller cannot read gets their usual not-found, one whose type records nothing is completed")]
    [InlineData(TestInfrastructure.RenewalStampReads.RecordsAnAction, true, false)]
    [InlineData(TestInfrastructure.RenewalStampReads.RecordsAnAction, false, false)]
    [InlineData(TestInfrastructure.RenewalStampReads.RecordsAnAction, true, true)]
    [InlineData(TestInfrastructure.RenewalStampReads.RecordsNothing, true, false)]
    public async Task UpdateTool_AnEngineTask_FollowsWhatItsTypeRecords(string type, bool renewalsOn, bool unreadable)
    {
        if (unreadable)
            _user.MissingRows.Add(Event);
        else
            AnEventOfOrigin(EngineEventColumns.EngineSourceValue);
        _renewalTasks.MemberKeys[Event] = TestInfrastructure.RenewalStampReads.BlockMember;
        _renewalTasks.TypeCodes[Event] = type;
        _renewalTasks.RenewalsOn = renewalsOn;

        var result = await ChatUpdateOfAnEvent(Event, "statuscode", "659490002");

        if (type == TestInfrastructure.RenewalStampReads.RecordsNothing)
        {
            result.Success.Should().BeTrue(result.ErrorMessage);
            _user.Patches.Should().ContainSingle();
            return;
        }

        result.Success.Should().BeFalse();
        _user.Patches.Should().BeEmpty();
        if (unreadable)
        {
            result.ErrorCode.Should().Be(DataverseUserClientErrorCodes.NotFound);
            result.ErrorMessage.Should().NotContain("docket task list");
            return;
        }

        result.ErrorCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        result.ErrorMessage.Should().Be(
            "The update was NOT written: this task is completed in the docket task list with Close, so that its next steps are started (rules.close.use_closure_route).");
    }

    [Fact(DisplayName = "405b switch off: the chat update tool completes a renewal Task as before; its stamps are read once, for whether it is a notice on a right (task 405d)")]
    public async Task UpdateTool_ARenewalTask_WhileRenewalsAreOff_IsCompleted()
    {
        AnEventOfOrigin(EngineEventColumns.EngineSourceValue);
        _renewalTasks.MemberKeys[Event] = TestInfrastructure.RenewalStampReads.RenewalDue;
        _renewalTasks.RenewalsOn = false;

        var result = await ChatUpdateOfAnEvent(Event, "statuscode", "659490002");

        result.Success.Should().BeTrue(result.ErrorMessage);
        _user.Patches.Should().ContainSingle();
        _renewalTasks.Asked.Should().ContainSingle();
    }

    [Theory(DisplayName = "405h: the chat update tool cannot change the base date of an engine event, and says so; a person's and a System event's it changes")]
    [InlineData(5, false)]
    [InlineData(1, true)]
    [InlineData(0, true)]
    public async Task UpdateTool_ABaseDate(int origin, bool written)
    {
        AnEventOfOrigin(origin);

        var result = await ChatUpdateOfAnEvent(Event, "sprk_basedate", "2027-03-01");

        result.Success.Should().Be(written, result.ErrorMessage);
        _user.Patches.Should().HaveCount(written ? 1 : 0);
        if (!written)
        {
            result.ErrorCode.Should().Be(EngineEventRegardingLock.BaseDateReasonCode);
            result.ErrorMessage.Should().Be($"The update was NOT written: {EngineEventRegardingLock.BaseDateReason} ({EngineEventRegardingLock.BaseDateReasonCode}).");
        }
    }

    [Fact(DisplayName = "408b must not fire: the chat update tool re-types a person's event")]
    public async Task UpdateTool_APersonsEvent_IsRetyped()
    {
        AnEventOfOrigin(0);

        var result = await ChatUpdateOfAnEvent(Event, "sprk_eventtypecode", "US-PAT-OTHER");

        result.Success.Should().BeTrue(result.ErrorMessage);
        _user.Patches.Should().ContainSingle();
    }
}
