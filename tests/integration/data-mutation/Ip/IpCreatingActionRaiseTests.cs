using System.Collections.Concurrent;
using System.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Ip.IpLogLines;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23; owner decision B and uac-r2 ruling 1, 2026-12-16): a right's creating Action, raised in the request
/// after the right's write. The raiser (<see cref="IpCreatingActionRaiser"/>), its fixed-body app-only writer (<see cref="IpCreatingActionWriter"/>)
/// and the stub engine (<see cref="StubRulesEngine"/>) or the no-engine default (<see cref="NoEngineGateway"/>), over a scripted application
/// Dataverse that holds the rows as state and refuses a second create of one id (a create never overwrites), and the acting user's access
/// probe. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class IpCreatingActionRaiseTests
{
    private static readonly Guid Right = Guid.Parse("06200000-0000-4000-8000-0000000000a1");
    private static readonly Guid Family = Guid.Parse("06200000-0000-4000-8000-0000000000f1");
    private static readonly Guid FilingTypeFiling = Guid.Parse("06200000-0000-4000-8000-0000000000c1");
    private static readonly Guid FilingTypeNpe = Guid.Parse("06200000-0000-4000-8000-0000000000c2");
    private static readonly Guid FilingTypeUp = Guid.Parse("06200000-0000-4000-8000-0000000000c3");
    private static readonly Guid FilingTypeUnknown = Guid.Parse("06200000-0000-4000-8000-0000000000c4");
    private static readonly Guid FilingTypeNoCode = Guid.Parse("06200000-0000-4000-8000-0000000000c5");
    private static readonly Guid Me = Guid.Parse("06200000-0000-4000-8000-0000000000ee");
    private static readonly Guid ActingUser = Guid.Parse("06200000-0000-4000-8000-0000000000d1");
    private static readonly Guid SomeoneElse = Guid.Parse("06200000-0000-4000-8000-0000000000bb");
    private static readonly DateOnly FilingDay = new(2026, 3, 14);
    private const string Token = "caller-token";

    private readonly ConcurrentDictionary<Guid, Entity> _rights = new();
    private readonly ConcurrentDictionary<Guid, Entity> _events = new();
    private readonly List<string> _steps = [];
    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
    private readonly Mock<CallerRecordAccessProbe> _probe;
    private readonly RecordOwnershipResolverDouble _resolver = new();
    private readonly StubRulesEngine _engine = new();
    private readonly ListLogger<IpCreatingActionRaiser> _log = new();
    private readonly ListLogger<IpCreatingActionWriter> _writerLog = new();
    private AccessRights _callerRights = AccessRights.Read | AccessRights.Write | AccessRights.AppendTo;

    /// <summary>#4948: the after-create step; by default one over an empty world, which writes nothing.</summary>
    private CoreAncestorAfterWriteRestamp _step = new StampWorld().AfterWriteRestamp;

    /// <summary>What happens to the rows directly after the Action is created, before the raiser goes on.</summary>
    private Action? _afterTheCreate;

    public IpCreatingActionRaiseTests()
    {
        _entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Me);
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => Query(q));
        _entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) =>
            {
                _steps.Add("write");
                if (row.Id == Guid.Empty || !_events.TryAdd(row.Id, Stored(row)))
                    throw new InvalidOperationException("Duplicate key: a record with that id already exists.");
                _afterTheCreate?.Invoke();
                return row.Id;
            });

        _probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Loose, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        _probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? token, string set, Guid id, CancellationToken _) =>
            {
                _steps.Add("check");
                return token == Token && set == "sprk_iprights" && id == Right ? _callerRights : AccessRights.None;
            });
        _probe.Setup(p => p.GetCallerSystemUserIdAsync(Token, It.IsAny<CancellationToken>())).ReturnsAsync(ActingUser);

        _engine.Assets[Right] = new StubAsset(FilingDay, 10, "TM.RENEWAL", "TM.RENEWAL.FILED");
    }

    private IpCreatingActionRaiser Raiser(IIpRulesEngineGateway? gateway = null) =>
        new(_entities.Object, _probe.Object, Writer(), gateway ?? new RecordingGateway(_engine, _steps), _log);

    private IpCreatingActionRaiser Raiser(IpDeletedActionMark mark) => new(_entities.Object, _probe.Object,
        new IpCreatingActionWriter(_entities.Object, _resolver, _step, _writerLog) { DeletedMark = mark }, new RecordingGateway(_engine, _steps), _log);

    private IpCreatingActionWriter Writer() => new(_entities.Object, _resolver, _step, _writerLog);

    private const long PlannedLifecycle = Spaarke.Dataverse.Ip.Registration.IpFilingTypeReader.PlannedLifecycle;

    /// <summary>A right created in an active stage (Pending): the default. <c>lifecycle: null</c> is a right with no stage, so no lifecycle.</summary>
    private const long ActiveLifecycle = PlannedLifecycle + 1;

    private void AddRight(Guid filingType, DateOnly? filing = null, DateOnly? npe = null, long? lifecycle = ActiveLifecycle)
    {
        var row = new Entity("sprk_ipright", Right)
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family),
            ["sprk_filingtypeid"] = new EntityReference("sprk_ipfilingtype_ref", filingType),
            ["sprk_targetfilingdate"] = FilingDay.AddDays(30).ToDateTime(TimeOnly.MinValue),
        };
        if (lifecycle is { } l)
            row["sprk_lifecycle"] = new OptionSetValue((int)l);
        if (filing is { } f)
            row["sprk_filingdate"] = f.ToDateTime(TimeOnly.MinValue);
        if (npe is { } n)
            row["sprk_nationalphaseentrydate"] = n.ToDateTime(TimeOnly.MinValue);
        _rights[Right] = row;
    }

    private EntityCollection Query(QueryExpression q)
    {
        if (q.EntityName == "sprk_event")
            return new EntityCollection([.. EventIdsAsked(q).Select(asked => _events.GetValueOrDefault(asked)).OfType<Entity>()]);
        var id = (Guid)q.Criteria.Conditions.Single().Values.Single();
        return q.EntityName switch
        {
            "sprk_ipright" => _rights.TryGetValue(id, out var r) ? r : null,
            "sprk_ipfilingtype_ref" => FilingType(id),
            _ => throw new InvalidOperationException($"Unexpected read of {q.EntityName}"),
        } is { } row ? new EntityCollection([row]) : new EntityCollection();
    }

    /// <summary>The Action ids one read asks: by primary key only.</summary>
    internal static IEnumerable<Guid> EventIdsAsked(QueryExpression q)
    {
        var condition = q.Criteria.Conditions.Should().ContainSingle().Subject;
        condition.AttributeName.Should().Be("sprk_eventid");
        condition.Operator.Should().Be(ConditionOperator.In);
        return condition.Values.Cast<Guid>();
    }

    private static Entity? FilingType(Guid id)
    {
        var code = id == FilingTypeFiling ? IpCreatingActionRaiser.FilingCode
            : id == FilingTypeNpe ? IpCreatingActionRaiser.NationalPhaseEntryCode
            : id == FilingTypeUp ? IpCreatingActionRaiser.NoActionSentinel
            : id == FilingTypeNoCode ? null
            : id == FilingTypeUnknown ? "SOMETHING.ELSE"
            : "missing";
        if (code == "missing")
            return null;
        var row = new Entity("sprk_ipfilingtype_ref", id);
        if (code is not null)
            row["sprk_creatingactioncode"] = code;
        return row;
    }

    /// <summary>The row as Dataverse stores an app-only create: the written columns plus <c>createdby</c> (the BFF identity) and its version, no on-behalf-of.</summary>
    private static Entity Stored(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var (k, v) in row.Attributes)
            copy[k] = v;
        copy["createdby"] = new EntityReference("systemuser", Me);
        copy["versionnumber"] = 1L;
        return copy;
    }

    private Entity TheAction => _events.Values.Should().ContainSingle().Subject;

    // =====================================================================================
    // Raised exactly once
    // =====================================================================================

    [Fact]
    public async Task ACreatedAction_CarriesItsRightsFamilyStamp_AndTheCreatedBodyIsAsItWas()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var world = IpFamilyStampTests.World().Row("sprk_ipright", Right,
            [("sprk_familyid", "sprk_ipfamily", Family), ("sprk_regardingipfamily", "sprk_ipfamily", Family)]);
        _step = world.AfterWriteRestamp;
        _afterTheCreate = () => world.Store(TheAction, TheAction.Id);

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        TheAction.Attributes.Keys.Should().BeEquivalentTo([.. IpCreatingActionWriter.BodyColumns, "ownerid", "createdby", "versionnumber"]);
        world.Lookup("sprk_event", TheAction.Id, "sprk_regardingipfamily").Should().Be(Family);
        world.Patches.Should().ContainSingle().Which.Fields.Keys.Should().Equal("sprk_regardingipfamily");
    }

    [Theory]
    [InlineData(AfterCreateSteps.Throws)]
    [InlineData(AfterCreateSteps.Fails)]
    [InlineData(AfterCreateSteps.DoesNotEnd)]
    public async Task ACreatedAction_WhoseAfterCreateStepDoesNotFinish_IsStillRaised_WithOneWarning(string state)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        _step = AfterCreateSteps.Of(state);

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        result.ActionId.Should().Be(TheAction.Id);
        _writerLog.Entries.Where(e => e.Message.Contains("core-ancestor stamp")).Should().ContainSingle().Which.Should().Match<(LogLevel Level, string Message)>(
            e => e.Level == LogLevel.Warning && e.Message.Contains(TheAction.Id.ToString()) && !e.Message.Contains(AfterCreateSteps.FaultText));
    }

    [Fact]
    public async Task ASingleCreate_WithAFilingDate_RaisesItsCreatingActionExactlyOnce_WithTheActingUser()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        var actionId = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode);
        result.ActionId.Should().Be(actionId);
        TheAction.Id.Should().Be(actionId);
        TheAction.GetAttributeValue<string>("sprk_eventtypecode").Should().Be("ASSET.FILING.RECORDED");
        TheAction.GetAttributeValue<DateTime>("sprk_basedate").Should().Be(new DateTime(2026, 3, 14));
        TheAction.GetAttributeValue<EntityReference>("sprk_regardingipright").Should().Be(new EntityReference("sprk_ipright", Right));
        _engine.Calls.Should().ContainSingle().Which.Should().Be(new StubRaiseCall(actionId, Right, Family, IpCreatingTrigger.Created, ActingUser));
    }

    [Fact]
    public async Task ANationalPhaseEntry_IsRaisedOnItsEntryDate()
    {
        AddRight(FilingTypeNpe, filing: FilingDay.AddMonths(-30), npe: FilingDay);

        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        TheAction.GetAttributeValue<string>("sprk_eventtypecode").Should().Be("ASSET.NATIONAL_PHASE_ENTRY.RECORDED");
        TheAction.GetAttributeValue<DateTime>("sprk_basedate").Should().Be(new DateTime(2026, 3, 14));
    }

    [Fact]
    public async Task APlannedCreate_WithOnlyATargetDate_RaisesNothing_AndAsksNoAccess()
    {
        AddRight(FilingTypeFiling);

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NoBaseDateCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
        _steps.Should().BeEmpty("nothing to raise: no access question, no write");
    }

    [Fact]
    public async Task AConfirm_RaisesConfirmedOnce_WithTheRoutesActingUser_WithoutAskingTheTokenWhoItIs()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var routeUser = Guid.Parse("06200000-0000-4000-8000-0000000000d2");

        var result = await Raiser().AfterConfirmAsync(Right, routeUser, Token, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        TheAction.Id.Should().Be(IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode));
        _engine.Calls.Should().ContainSingle().Which.Should().Be(new StubRaiseCall(
            IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode), Right, Family, IpCreatingTrigger.Confirmed, routeUser));
        _probe.Verify(p => p.GetCallerSystemUserIdAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ADuplicateDelivery_RaisesNoSecondAction_AndAsksTheEngineAgainAboutTheSameAction()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);
        var again = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        again.Code.Should().Be(StubRulesEngine.EnqueuedCode, "the existing Action is handed to the engine again");
        again.ActionId.Should().Be(IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode));
        _events.Should().ContainSingle();
        _steps.Count(s => s == "write").Should().Be(1, "the second delivery finds the writer's Action before any create");
        // uac-r2 pass 1 F3: the engine is asked again about the existing Action (idempotent there), so a transient Unavailable is retried.
        _engine.Calls.Should().HaveCount(2).And.OnlyContain(c => c.ActionEventId == IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode));
    }

    [Fact]
    public async Task ASecondConfirm_RaisesNoSecondAction_AndAsksTheEngineAgainAboutTheSameAction()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);
        var again = await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        again.Code.Should().Be(StubRulesEngine.EnqueuedCode, "the existing Action is handed to the engine again");
        _events.Should().ContainSingle();
        _engine.Calls.Should().HaveCount(2).And.OnlyContain(c => c.ActionEventId == IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode));
    }

    [Fact]
    public async Task AConcurrentRaise_ThatWinsTheCreate_IsJudgedAsAlreadyRaised()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var id = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode);
        var reads = 0;
        _entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                // The first read sees no row; then the other delivery's create lands before ours.
                if (reads++ == 0)
                {
                    _events[id] = Stored(new Entity("sprk_event", id)
                    {
                        ["sprk_eventtypecode"] = "ASSET.FILING.RECORDED",
                        ["sprk_regardingipright"] = new EntityReference("sprk_ipright", Right),
                    });
                    return new EntityCollection();
                }

                return Query(q);
            });

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        _events.Should().ContainSingle("the other delivery's row is the one Action");
        _engine.Calls.Should().ContainSingle("this delivery hands the existing Action to the engine; the engine is idempotent per Action")
            .Which.ActionEventId.Should().Be(id);
    }

    // =====================================================================================
    // The right's date changes while its Action is created
    // =====================================================================================

    private static readonly DateOnly OtherDay = new(2026, 4, 2);
    private static readonly DateOnly ThirdDay = new(2026, 5, 3);

    private string BaseDateCodes() => string.Join(", ", _log.Entries
        .Where(e => e.Message.Contains("ip_creating_action.base_date_", StringComparison.Ordinal))
        .Select(e => e.Level + " " + e.Message.Split("Code: ")[1].Split(' ')[0]));

    private DateTime BaseDate => TheAction.GetAttributeValue<DateTime>("sprk_basedate");

    private void SetRight(string column, DateOnly? date) => _rights[Right][column] = date?.ToDateTime(TimeOnly.MinValue);

    /// <summary>The application's update of the Action, on its version; <paramref name="before"/> runs first, with the number of the try.</summary>
    private void TheActionCanBeSet(Action<int>? before = null)
    {
        var tries = 0;
        _entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                before?.Invoke(++tries);
                var update = requests.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Subject;
                update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
                update.Target.Attributes.Keys.Should().Equal("sprk_basedate");
                var row = _events[update.Target.Id];
                if (update.Target.RowVersion != row.GetAttributeValue<long>("versionnumber").ToString(System.Globalization.CultureInfo.InvariantCulture))
                    throw new DBConcurrencyException("scripted");
                _steps.Add("set");
                row["sprk_basedate"] = update.Target["sprk_basedate"];
                row["versionnumber"] = row.GetAttributeValue<long>("versionnumber") + 1;
                return Task.CompletedTask;
            });
    }

    [Theory]
    [InlineData("sprk_filingdate")]
    [InlineData("sprk_nationalphaseentrydate")]
    public async Task ADateThatChangedWhileTheActionWasCreated_IsSetOnTheAction_BeforeTheEngineIsTold(string column)
    {
        AddRight(column == "sprk_filingdate" ? FilingTypeFiling : FilingTypeNpe, filing: FilingDay, npe: FilingDay);
        _afterTheCreate = () => SetRight(column, OtherDay);
        TheActionCanBeSet();

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        BaseDate.Should().Be(new DateTime(2026, 4, 2));
        _steps.Should().Equal("check", "write", "set", "raise");
        BaseDateCodes().Should().Be("Information ip_creating_action.base_date_followed");
    }

    /// <summary>The date the Action runs from is the same: nothing is written, whatever the right's other date is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADateThatDidNotChange_WritesNothingMore(bool otherDateChanges)
    {
        AddRight(FilingTypeNpe, filing: FilingDay, npe: FilingDay);
        _afterTheCreate = otherDateChanges ? () => SetRight("sprk_filingdate", OtherDay) : null;

        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        _steps.Should().Equal("check", "write", "raise");
        BaseDate.Should().Be(new DateTime(2026, 3, 14));
        BaseDateCodes().Should().BeEmpty();
    }

    /// <summary>Somebody changes the Action in between: the right and the Action are read once more. After a second time the Action stays, and the log says so.</summary>
    [Theory]
    [InlineData(1, "Information ip_creating_action.base_date_followed")]
    [InlineData(2, "Warning ip_creating_action.base_date_conflict")]
    public async Task AnActionThatWasChangedMeanwhile_IsReadOnceMore(int conflicts, string code)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        _afterTheCreate = () => SetRight("sprk_filingdate", OtherDay);
        TheActionCanBeSet(before: attempt =>
        {
            attempt.Should().BeLessThanOrEqualTo(2);
            if (attempt > conflicts)
                return;
            TheAction["versionnumber"] = TheAction.GetAttributeValue<long>("versionnumber") + 1;
            SetRight("sprk_filingdate", ThirdDay);
        });

        (await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None)).Code.Should().Be(StubRulesEngine.EnqueuedCode);

        BaseDate.Should().Be(conflicts == 1 ? new DateTime(2026, 5, 3) : new DateTime(2026, 3, 14));
        BaseDateCodes().Should().Be(code);
        _steps.Should().EndWith("raise");
    }

    /// <summary>The right goes back to the first date before the second try, and somebody else gave the Action the other one: it gets the right's date.</summary>
    [Fact]
    public async Task ADateThatGoesBackMeanwhile_IsTheOneTheActionGets()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        _afterTheCreate = () => SetRight("sprk_filingdate", OtherDay);
        TheActionCanBeSet(before: attempt =>
        {
            if (attempt != 1)
                return;
            TheAction["versionnumber"] = 2L;
            TheAction["sprk_basedate"] = new DateTime(2026, 4, 2);
            SetRight("sprk_filingdate", FilingDay);
        });

        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        BaseDate.Should().Be(new DateTime(2026, 3, 14));
    }

    [Theory]
    [InlineData("no date")]
    [InlineData("no right")]
    [InlineData("the read faults")]
    [InlineData("the write faults")]
    public async Task ADateThatCanNotBeFollowed_LeavesTheAction_AndTheRaiseGoesOn(string what)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var fail = false;
        _entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) => fail ? Task.FromException<EntityCollection>(new TimeoutException("scripted")) : Task.FromResult(Query(q)));
        _afterTheCreate = () =>
        {
            fail = what == "the read faults";
            SetRight("sprk_filingdate", what == "no date" ? null : OtherDay);
            if (what == "no right")
                _rights.Clear();
        };
        TheActionCanBeSet(before: _ => throw new TimeoutException("scripted"));

        (await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None)).Code.Should().Be(StubRulesEngine.EnqueuedCode);

        BaseDate.Should().Be(new DateTime(2026, 3, 14));
        BaseDateCodes().Should().Be(what.StartsWith("no ", StringComparison.Ordinal)
            ? "Warning ip_creating_action.base_date_gone"
            : "Warning ip_creating_action.base_date_not_checked");
        _log.Entries.Should().NotContain(e => e.Message.Contains("scripted", StringComparison.Ordinal) || NamesYear(e.Message, "2026"));
    }

    /// <summary>An Action that was there before is told to the engine again; its date is the date change's to keep, and the right is not read again for it.</summary>
    [Fact]
    public async Task AnActionThatWasThereBefore_KeepsItsDate()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);
        SetRight("sprk_filingdate", OtherDay);
        _entities.Invocations.Clear();

        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        BaseDate.Should().Be(new DateTime(2026, 3, 14));
        _steps.Count(s => s == "raise").Should().Be(2);
        _entities.Verify(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()), Times.Once);
    }

    // =====================================================================================
    // A row at the id that the writer did not create
    // =====================================================================================

    [Theory]
    [InlineData("another_creator", IpCreatingActionWriter.IdForeignCode)]
    [InlineData("on_behalf_of_a_user", IpCreatingActionWriter.IdForeignCode)]
    [InlineData("another_right", IpCreatingActionWriter.IdTakenCode)]
    [InlineData("another_code", IpCreatingActionWriter.OtherCodeCode)]
    public async Task AForeignRowAtTheActionsId_IsLeftUntouched_NeverCounted_NeverRaised_AndCountedApart(string shape, string expectedCode)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var id = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode);
        var foreign = Stored(new Entity("sprk_event", id)
        {
            ["sprk_eventtypecode"] = shape == "another_code" ? "SOMETHING.ELSE" : "ASSET.FILING.RECORDED",
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", shape == "another_right" ? SomeoneElse : Right),
        });
        if (shape == "another_creator")
            foreign["createdby"] = new EntityReference("systemuser", SomeoneElse);
        if (shape == "on_behalf_of_a_user")
            foreign["createdonbehalfby"] = new EntityReference("systemuser", ActingUser);
        _events[id] = foreign;

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(expectedCode);
        result.ActionId.Should().Be(id);
        _events.Should().ContainSingle().Which.Value.Should().BeSameAs(foreign, "left untouched");
        _steps.Should().NotContain("write");
        _engine.Calls.Should().BeEmpty();
        _writerLog.Entries.Should().Contain(e => e.Level == LogLevel.Warning
                                                 && e.Message.Contains(expectedCode, StringComparison.Ordinal)
                                                 && e.Message.Contains(Right.ToString(), StringComparison.Ordinal));
        IpCreatingActionWriter.IdForeignCode.Should().Be("ip_creating_action.id_foreign").And.NotBe(IpCreatingActionWriter.IdTakenCode);
    }

    [Fact]
    public async Task AForeignRowAtTheConfirmedId_IsCountedAsForeignToo_AndNothingIsRaised()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var id = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode);
        var foreign = Stored(new Entity("sprk_event", id)
        {
            ["sprk_eventtypecode"] = "ASSET.FILING.RECORDED",
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", Right),
        });
        foreign["createdby"] = new EntityReference("systemuser", SomeoneElse);
        _events[id] = foreign;

        var result = await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionWriter.IdForeignCode);
        _engine.Calls.Should().BeEmpty();
        _events.Should().ContainSingle();
    }

    // =====================================================================================
    // The as-user check: first, fail closed, one answer
    // =====================================================================================

    [Fact]
    public async Task TheOrder_IsTheAsUserCheck_ThenTheAction_ThenTheEngine()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        _steps.Should().Equal("check", "write", "raise");
    }

    [Theory]
    [InlineData(AccessRights.None)]
    [InlineData(AccessRights.Read | AccessRights.Write)]
    public async Task ADeniedAsUserCheck_WritesNoAction_AndCallsNoEngine(AccessRights rights)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        _callerRights = rights;

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NotAuthorizedCode);
        _steps.Should().Equal("check");
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
        _log.Messages.Should().OnlyContain(m => !m.Contains("caller-token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnUnknownRight_AndADeniedOne_LookTheSame()
    {
        var unknown = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);
        AddRight(FilingTypeFiling, filing: FilingDay);
        _callerRights = AccessRights.None;
        var denied = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        unknown.Should().Be(denied);
        unknown.Code.Should().Be(IpCreatingActionRaiser.NotAuthorizedCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ACallerWhoCannotBeNamed_IsRefusedLikeADeniedOne()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        _probe.Setup(p => p.GetCallerSystemUserIdAsync(Token, It.IsAny<CancellationToken>())).ReturnsAsync((Guid?)null);

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NotAuthorizedCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
    }

    // =====================================================================================
    // No engine, a failing engine, an empty code
    // =====================================================================================

    [Fact]
    public async Task WithNoEngine_TheActionIsWritten_NoTaskAppears_AndNothingIsLoggedAsAWarningOrError()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var gatewayLog = new ListLogger<NoEngineGateway>();
        var noEngine = new NoEngineGateway(gatewayLog);

        var result = await Raiser(noEngine).AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(IpRaiseOutcome.NoEngineCode);
        result.Raise!.Kind.Should().Be(IpRaiseOutcomeKind.NoEngine);
        _events.Should().ContainSingle("the creating Action only: no engine, so no task");
        gatewayLog.Entries.Should().ContainSingle().Which.Should().Be((LogLevel.Information, "[IP-ENGINE] rules engine seam: none"),
            "one line when the default is built, nothing per raise");
        _log.Entries.Concat(_writerLog.Entries).Should().OnlyContain(e => e.Level < LogLevel.Warning);
    }

    [Fact]
    public async Task AFailingEngine_LeavesTheAction_AndIsLoggedWithACodeAndIdsOnly_WithoutAThrow()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        _engine.Fault = new HttpRequestException("engine down: secret detail");

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.RaiseFailedCode);
        _events.Should().ContainSingle("the Action was written before the engine was asked");
        _engine.Calls.Should().ContainSingle();
        var line = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
        line.Should().Contain(IpCreatingActionRaiser.RaiseFailedCode).And.Contain(Right.ToString()).And.NotContain("secret detail");
    }

    [Theory]
    [InlineData("create")]
    [InlineData("confirm")]
    public async Task AFilingTypeWithTheNoneCode_EpPatUp_DecidesNoAction_AndRaisesNothing(string hook)
    {
        AddRight(FilingTypeUp, filing: FilingDay);

        var result = hook == "create"
            ? await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None)
            : await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NoActionCode).And.Be("ip_creating_action.no_action");
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
        _steps.Should().BeEmpty("nothing to raise: no access question, no write");
        var line = _log.Entries.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Information);
        line.Message.Should().Contain(IpCreatingActionRaiser.NoActionCode);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("confirm")]
    public async Task AFilingTypeWithANullCode_FailsClosed_RaisesNothing_AndLogsAWarning(string hook)
    {
        // A missing code is no longer the "no Action" exemption (uac-r2 pass 2 item 3): it is a Warning, nothing is written or raised.
        AddRight(FilingTypeNoCode, filing: FilingDay);

        var result = hook == "create"
            ? await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None)
            : await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NoCodeCode).And.Be("ip_creating_action.no_code");
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
        _steps.Should().BeEmpty();
        var line = _log.Entries.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Message.Should().Contain(IpCreatingActionRaiser.NoCodeCode).And.Contain(Right.ToString());
    }

    [Fact]
    public async Task ARightWithNoFilingType_FailsClosed_LikeANullCode()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        _rights[Right].Attributes.Remove("sprk_filingtypeid");

        var result = await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NoCodeCode);
        _events.Should().BeEmpty();
        _log.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
    }

    // =====================================================================================
    // The Action's body and owner
    // =====================================================================================

    [Fact]
    public async Task TheAction_CarriesExactlyItsFixedBody_AndTheResolversOwner_AndNoneOfTheNeverWrittenColumns()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        var written = TheAction.Attributes.Keys.Where(k => k is not ("createdby" or "versionnumber")).Order(StringComparer.Ordinal).ToArray();
        written.Should().Equal("ownerid", "sprk_basedate", "sprk_eventname", "sprk_eventtypecode", "sprk_regardingipright");
        IpCreatingActionWriter.BodyColumns.Should().BeEquivalentTo(written.Where(c => c != "ownerid"));

        string[] neverWritten =
        [
            EngineEventColumns.Source, "sprk_engineright", "sprk_eventtype_ref", "sprk_regardingevent", "sprk_assignedto",
            "sprk_createdbyperson", "sprk_sourcesystem", "sprk_sourceid", "createdonbehalfby", .. EngineEventColumns.WriterOnly,
        ];
        written.Should().NotIntersectWith(neverWritten);
        TheAction.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", RecordOwnershipResolverDouble.DefaultTeamId));
    }

    [Fact]
    public async Task TheOwner_IsRouted_ForASecureFamily_AsTheRightsChild()
    {
        var secureTeam = Guid.Parse("06200000-0000-4000-8000-0000000005ec");
        _resolver.AnswerFor = c => c.ChildEntityLogicalName == "sprk_event" && c.Parents.Contains(new RecordOwnershipParent("sprk_ipright", Right))
            ? RecordOwnerResolution.Owned(secureTeam) with { IsSecureOwner = true }
            : null;
        AddRight(FilingTypeFiling, filing: FilingDay);

        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        TheAction.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", secureTeam));
        _resolver.Requests.Should().ContainSingle().Which.ChildEntityLogicalName.Should().Be("sprk_event");
    }

    [Fact]
    public async Task ARefusedOwner_WritesNothing_AndRaisesNothing()
    {
        _resolver.TeamId = null;
        AddRight(FilingTypeFiling, filing: FilingDay);

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.FaultCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
    }

    // =====================================================================================
    // One creating Action per right (uac-r2 pass 1 F1, coordinator rule 2026-12-17)
    // =====================================================================================

    [Fact]
    public async Task ACreateInPlanned_WithADate_RaisesNothing_ThenLeavingPlannedRaisesExactlyOneConfirmed()
    {
        AddRight(FilingTypeFiling, filing: FilingDay, lifecycle: PlannedLifecycle);

        var created = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        created.Code.Should().Be(IpCreatingActionRaiser.PlannedCode);
        _events.Should().BeEmpty("an Action raised at create would be evaluated against Planned facts, and never again");
        _engine.Calls.Should().BeEmpty();
        _steps.Should().BeEmpty("nothing to raise: no access question, no write");
        _log.Entries.Should().OnlyContain(e => e.Level < LogLevel.Warning, "a Planned create is the expected path, not a fault");

        // The right leaves Planned (the stage route then holds an active lifecycle).
        AddRight(FilingTypeFiling, filing: FilingDay, lifecycle: PlannedLifecycle + 1);
        var confirmed = await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        confirmed.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        var action = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode);
        TheAction.Id.Should().Be(action);
        _engine.Calls.Should().ContainSingle().Which.Should().Be(new StubRaiseCall(action, Right, Family, IpCreatingTrigger.Confirmed, ActingUser));
    }

    [Fact]
    public async Task ACreateWithNoStage_HasNoLifecycle_DecidesNothing_AndAConfirmStillRaises()
    {
        // A stage is optional at create (IpStatus.Evaluate: "a right with no stage has no status"), so the right has no sprk_lifecycle.
        AddRight(FilingTypeFiling, filing: FilingDay, lifecycle: null);

        var created = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        created.Code.Should().Be(IpCreatingActionRaiser.NoLifecycleCode).And.Be("ip_creating_action.no_lifecycle");
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
        _steps.Should().BeEmpty("nothing to raise: no access question, no write");
        _log.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Information);

        // The first stage / the move out of Planned covers it.
        var confirmed = await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);
        confirmed.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        _events.Should().ContainSingle();
    }

    [Fact]
    public async Task ACreateAlreadyClosed_WithAFilingDate_DecidesNothing_AndWritesAndRaisesNothing()
    {
        // Create admits routine closed stages (a dead right): CREATED must not docket it (uac-r2 pass 2 item 1).
        AddRight(FilingTypeFiling, filing: FilingDay, lifecycle: Spaarke.Dataverse.Ip.IpStatus.ClosedLifecycle);

        var created = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        created.Code.Should().Be(IpCreatingActionRaiser.ClosedCode).And.Be("ip_creating_action.closed");
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
        _steps.Should().BeEmpty("nothing to raise: no access question, no write");
        _log.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Information);
    }

    [Fact]
    public async Task AConfirmOfARightStillInPlannedFacts_IsNotBlockedByThePlannedRule()
    {
        // The Planned rule is for CREATED only: a CONFIRMED raise for a right whose row still reads Planned (a stale read) is decided by its date.
        AddRight(FilingTypeFiling, filing: FilingDay, lifecycle: PlannedLifecycle);

        var result = await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
    }

    [Fact]
    public async Task ACreateActive_ThenBackToPlannedAndOutAgain_WritesNoSecondAction_AndHandsTheCreatedIdToTheEngine()
    {
        AddRight(FilingTypeFiling, filing: FilingDay, lifecycle: PlannedLifecycle + 1);
        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);
        var createdId = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode);
        _events.Should().ContainSingle().Which.Key.Should().Be(createdId);

        // Back to Planned and out again: CONFIRMED is raised for the move out.
        var again = await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        again.ActionId.Should().Be(createdId);
        _events.Should().ContainSingle("no second creating Action for the right").Which.Key.Should().Be(createdId);
        _events.ContainsKey(IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode)).Should().BeFalse();
        _steps.Count(s => s == "write").Should().Be(1);
        _engine.Calls.Should().HaveCount(2);
        _engine.Calls.Last().Should().Be(new StubRaiseCall(createdId, Right, Family, IpCreatingTrigger.Created, ActingUser),
            "the engine is called with the CREATED Action's id (and its trigger), so its per-Action idempotency holds");
    }

    [Fact]
    public async Task AConfirmedActionAlreadyThere_IsNotFollowedByACreated()
    {
        // The other direction: the writer already holds the CONFIRMED Action, then a CREATED raise arrives for the same right.
        AddRight(FilingTypeFiling, filing: FilingDay, lifecycle: PlannedLifecycle + 1);
        await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        var created = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        created.ActionId.Should().Be(IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.FilingCode));
        _events.Should().ContainSingle();
    }

    [Theory]
    [InlineData("another_creator")]
    [InlineData("on_behalf_of_a_user")]
    public async Task AForeignRowAtTheCreatedId_DoesNotStopAConfirmed(string shape)
    {
        // The CREATED id holds a row that is not ours (another creator, or the application acting on a user's behalf): the quiet look at the
        // other id finds no Action of ours, so CONFIRMED is written. The on-behalf-of case is the second half of "written by the application".
        AddRight(FilingTypeFiling, filing: FilingDay, lifecycle: PlannedLifecycle + 1);
        var createdId = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode);
        var foreign = Stored(new Entity("sprk_event", createdId)
        {
            ["sprk_eventtypecode"] = "ASSET.FILING.RECORDED",
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", Right),
        });
        if (shape == "another_creator")
        {
            foreign["createdby"] = new EntityReference("systemuser", SomeoneElse);
        }
        else
        {
            // Created by the application's identity, but on a user's behalf.
            foreign["createdonbehalfby"] = new EntityReference("systemuser", SomeoneElse);
        }

        _events[createdId] = foreign;

        var result = await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        _events.Should().HaveCount(2);
        _writerLog.Entries.Should().BeEmpty("the other id is looked at quietly");
    }

    // =====================================================================================
    // At most one of ours per right, whatever its code
    // =====================================================================================

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnActionOfAnotherCode_IsNotFollowedByASecond_AndIsNotRaised(bool createdFirst)
    {
        AddRight(FilingTypeFiling, filing: FilingDay, npe: FilingDay.AddMonths(3));
        await (createdFirst ? Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None)
            : Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None));
        var first = TheAction;

        AddRight(FilingTypeNpe, filing: FilingDay, npe: FilingDay.AddMonths(3));
        var again = await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        again.Code.Should().Be(IpCreatingActionWriter.OtherCodeCode).And.Be("ip_creating_action.other_code");
        TheAction.Id.Should().Be(first.Id);
        _engine.Calls.Should().ContainSingle("the Action of the earlier code is not raised again");
        _writerLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(IpCreatingActionWriter.OtherCodeCode)
                                                       && e.Message.Contains(first.Id.ToString()));

        // The type is changed back: the Action is this raise's own again.
        AddRight(FilingTypeFiling, filing: FilingDay, npe: FilingDay.AddMonths(3));
        (await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None)).ActionId.Should().Be(first.Id);
        TheAction.Id.Should().Be(first.Id);
        _engine.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task AForeignRowAtAnIdOfTheOtherCode_IsSkippedQuietly()
    {
        AddRight(FilingTypeNpe, npe: FilingDay);
        var id = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode);
        _events[id] = AnActionRow(id, IpCreatingActionRaiser.FilingCode);
        _events[id]["createdby"] = new EntityReference("systemuser", SomeoneElse);

        (await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None)).Code.Should().Be(StubRulesEngine.EnqueuedCode);

        _events.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoRaisesAtOnce_WithDifferentCodes_AreAnErrorWithBothIds_AndAFaultedLookNeverLosesTheRaise(bool faulted)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var own = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode);
        var other = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed, IpCreatingActionRaiser.NationalPhaseEntryCode);
        var reads = 0;
        _entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                if (reads++ == 0)
                    return new EntityCollection();
                // The other raise's Action landed under its own id: neither create fails.
                _events[other] = AnActionRow(other, IpCreatingActionRaiser.NationalPhaseEntryCode);
                return faulted
                    ? throw new TimeoutException("down")
                    : new EntityCollection([.. EventIdsAsked(q).Select(id => _events.GetValueOrDefault(id)).OfType<Entity>()]);
            });

        var result = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        result.ActionId.Should().Be(own);
        var line = _writerLog.Entries.Should().ContainSingle(e => e.Level >= LogLevel.Warning).Subject;
        line.Level.Should().Be(faulted ? LogLevel.Warning : LogLevel.Error);
        line.Message.Should().Contain(faulted ? IpCreatingActionWriter.NotCountedCode : IpCreatingActionWriter.TwoHeldCode).And.Contain(own.ToString());
        if (!faulted)
            line.Message.Should().Contain(other.ToString());
    }

    [Theory]
    [InlineData("Created")]
    [InlineData("Confirmed")]
    public async Task ACodeWhoseActionAPersonDeleted_IsNeverWrittenAgain_WhicheverTriggerHadRaisedIt(string deleted)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var marked = IpCreatingActionWriter.ActionIdOf(Right, Enum.Parse<IpCreatingTrigger>(deleted), IpCreatingActionRaiser.FilingCode);
        var raiser = Raiser((_, id, _) => Task.FromResult(id == marked));

        var result = await raiser.AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);

        result.Code.Should().Be("ip_creating_action.deleted_earlier");
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();

        // The mark is of its code only.
        AddRight(FilingTypeNpe, npe: FilingDay);
        (await raiser.AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None)).Code.Should().Be(StubRulesEngine.EnqueuedCode);
    }

    /// <summary>A creating Action of the right as the application stored it.</summary>
    private static Entity AnActionRow(Guid id, string code) => new("sprk_event", id)
    {
        ["sprk_eventtypecode"] = code,
        ["sprk_regardingipright"] = new EntityReference("sprk_ipright", Right),
        ["createdby"] = new EntityReference("systemuser", Me),
    };

    // =====================================================================================
    // Retry reaches the engine; every non-success is a Warning (uac-r2 pass 1 F3)
    // =====================================================================================

    [Fact]
    public async Task ATransientUnavailable_IsRetriedByTheNextDelivery_ThroughTheExistingAction()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, "rules.ip_entry.unavailable");
        var first = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);
        first.Code.Should().Be("rules.ip_entry.unavailable");

        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Enqueued, StubRulesEngine.EnqueuedCode);
        var retry = await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        retry.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        retry.Raise!.Kind.Should().Be(IpRaiseOutcomeKind.Enqueued);
        _events.Should().ContainSingle("the retry found the Action and wrote no second one");
        var id = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode);
        _engine.Calls.Should().HaveCount(2).And.OnlyContain(c => c.ActionEventId == id);
    }

    [Theory]
    [InlineData("not_authorized")]
    [InlineData("unknown_code")]
    [InlineData("refused")]
    [InlineData("unavailable")]
    [InlineData("no_base_date_on_confirmed")]
    [InlineData("no_base_date_on_created")]
    [InlineData("no_code")]
    public async Task EveryNonSuccess_IsLoggedAtWarning_WithItsCodeAndIdsOnly(string shape)
    {
        var noDate = shape is "no_base_date_on_confirmed" or "no_base_date_on_created";
        AddRight(shape == "unknown_code" ? FilingTypeUnknown : shape == "no_code" ? FilingTypeNoCode : FilingTypeFiling, filing: noDate ? null : FilingDay);
        if (shape == "not_authorized")
            _callerRights = AccessRights.Read;
        if (shape == "refused")
            _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Refused, "rules.ip_entry.refused");
        if (shape == "unavailable")
            _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, "rules.ip_entry.unavailable");
        var code = shape switch
        {
            "not_authorized" => IpCreatingActionRaiser.NotAuthorizedCode,
            "unknown_code" => IpCreatingActionRaiser.UnknownCodeCode,
            "refused" => "rules.ip_entry.refused",
            "unavailable" => "rules.ip_entry.unavailable",
            "no_code" => IpCreatingActionRaiser.NoCodeCode,
            _ => IpCreatingActionRaiser.NoBaseDateCode,
        };

        if (shape == "no_base_date_on_confirmed")
            await Raiser().AfterConfirmAsync(Right, ActingUser, Token, CancellationToken.None);
        else
            await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        var line = _log.Entries.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Message.Should().Contain(code).And.Contain(Right.ToString()).And.NotContain(Token);
    }

    [Theory]
    [InlineData("enqueued")]
    [InlineData("already_enqueued")]
    [InlineData("no_action")]
    [InlineData("planned_at_create")]
    [InlineData("closed_at_create")]
    public async Task SuccessAndTheExpectedQuietCases_AreLoggedAtInformation(string shape)
    {
        AddRight(shape == "no_action" ? FilingTypeUp : FilingTypeFiling, filing: FilingDay,
            lifecycle: shape == "planned_at_create" ? PlannedLifecycle : shape == "closed_at_create" ? Spaarke.Dataverse.Ip.IpStatus.ClosedLifecycle : ActiveLifecycle);
        if (shape == "already_enqueued")
            _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.AlreadyEnqueued, "rules.ip_entry.already_enqueued");

        await Raiser().AfterCreateAsync(Right, Token, ActingUser, CancellationToken.None);

        _log.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Information);
    }

    // =====================================================================================
    // The code to date mapping, shared by the raise and the stage rule (uac-r2 pass 1 F1, F3)
    // =====================================================================================

    [Theory]
    [InlineData("ASSET.FILING.RECORDED", "sprk_filingdate")]
    [InlineData("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", "sprk_nationalphaseentrydate")]
    [InlineData("  ASSET.FILING.RECORDED ", "sprk_filingdate")]
    [InlineData("\tASSET.NATIONAL_PHASE_ENTRY.RECORDED\n", "sprk_nationalphaseentrydate")]
    [InlineData("asset.filing.recorded", null)]
    [InlineData("SOMETHING.ELSE", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void TheCodeToBaseDateColumnMapping_IsOneFunction_TrimsAndIsCaseSensitive(string? code, string? column) =>
        IpCreatingActionRaiser.BaseDateColumnOf(code).Should().Be(column);

    [Theory]
    [InlineData("  ASSET.FILING.RECORDED ", true)]
    [InlineData("ASSET.NATIONAL_PHASE_ENTRY.RECORDED  ", false)]
    public void Decide_MapsACodeThatArrivesPaddedWithWhitespace(string padded, bool filing)
    {
        var facts = new IpRightRaiseFacts(Right, Family, FilingTypeFiling,
            filing ? FilingDay : null, filing ? null : FilingDay, ActiveLifecycle);

        var decision = IpCreatingActionRaiser.Decide(facts, padded, IpCreatingTrigger.Created);

        decision.Raises.Should().BeTrue("the code is trimmed before it is matched");
        decision.BaseDate.Should().Be(FilingDay);
        decision.Code.Should().Be(IpCreatingActionRaiser.RaiseCode);
    }

    [Fact]
    public void Decide_ReadsOnlyTheMatchingDate()
    {
        var onlyNpe = new IpRightRaiseFacts(Right, Family, FilingTypeFiling, null, FilingDay);
        var onlyFiling = new IpRightRaiseFacts(Right, Family, FilingTypeNpe, FilingDay, null);

        IpCreatingActionRaiser.Decide(onlyNpe, IpCreatingActionRaiser.FilingCode, IpCreatingTrigger.Confirmed).Code.Should().Be(IpCreatingActionRaiser.NoBaseDateCode);
        IpCreatingActionRaiser.Decide(onlyFiling, IpCreatingActionRaiser.NationalPhaseEntryCode, IpCreatingTrigger.Confirmed).Code.Should().Be(IpCreatingActionRaiser.NoBaseDateCode);
    }

    // =====================================================================================
    // The hooks: sprk_ipright only, never throw, never touch the response
    // =====================================================================================

    [Fact]
    public async Task AnUnavailableEngine_IsLoggedByItsCode_AndTheCreateHookLeavesTheResponseUnchanged()
    {
        // Owner decision B, 2026-12-17: Unavailable (a retryable engine fault) is logged like a refusal and never changes the right write's answer.
        AddRight(FilingTypeFiling, filing: FilingDay);
        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, "rules.ip_entry.unavailable");
        var context = ContextWith(Raiser());

        await IpCreatingActionRaiser.AfterCreateHookAsync(context, "sprk_ipright", Right, ForTheCaller, NullLogger.Instance);

        _engine.Calls.Should().ContainSingle();
        _events.Should().ContainSingle("the Action stands; only the engine could not take it now");
        _log.Messages.Should().Contain(m => m.Contains("rules.ip_entry.unavailable") && m.Contains(Right.ToString()));
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.HasStarted.Should().BeFalse();
    }

    [Fact]
    public async Task TheCreateHook_RunsForARightOnly()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var context = ContextWith(Raiser());

        await IpCreatingActionRaiser.AfterCreateHookAsync(context, "sprk_todo", Right, ForTheCaller, NullLogger.Instance);
        _engine.Calls.Should().BeEmpty("another table never raises");

        await IpCreatingActionRaiser.AfterCreateHookAsync(context, "sprk_ipright", Right, ForTheCaller, NullLogger.Instance);
        _engine.Calls.Should().ContainSingle().Which.Trigger.Should().Be(IpCreatingTrigger.Created);
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK, "the hook writes nothing to the response");
        context.Response.HasStarted.Should().BeFalse();
    }

    [Fact]
    public async Task AFaultInTheHook_IsCaughtAndLoggedWithACode_AndTheResponseIsUntouched()
    {
        var services = new Mock<IServiceProvider>();
        services.Setup(s => s.GetService(It.IsAny<Type>())).Throws(new InvalidOperationException("container broke"));
        var context = new DefaultHttpContext { RequestServices = services.Object };
        var log = new ListLogger<IpCreatingActionRaiser>();

        var act = () => IpCreatingActionRaiser.AfterCreateHookAsync(context, "sprk_ipright", Right, ForTheCaller, log);

        await act.Should().NotThrowAsync();
        log.Entries.Should().ContainSingle().Which.Message.Should().Contain(IpCreatingActionRaiser.FaultCode).And.Contain(Right.ToString());
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    // =====================================================================================
    // uac-r2 (3a): the create hook raises only for the caller the create authorised
    // =====================================================================================

    private static readonly Guid CallerOid = Guid.Parse("06200000-0000-4000-8000-0000000000e1");
    private static readonly Guid OtherOid = Guid.Parse("06200000-0000-4000-8000-0000000000e2");

    /// <summary>The caller the create authorised, as the create service hands it over: here a path that carried no object id.</summary>
    private static readonly IpCreatedRaiseCaller ForTheCaller = new(null, ActingUser);

    [Theory]
    [InlineData("another_object_id")]
    [InlineData("no_object_id_claim")]
    [InlineData("another_systemuser")]
    [InlineData("no_identity")]
    public async Task TheCreateHook_ForARequestOfAnotherPerson_RaisesNothing_AndLogsCallerMismatch(string shape)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var context = ContextWith(Raiser());
        var (caller, requestOid) = shape switch
        {
            "another_object_id" => (new IpCreatedRaiseCaller(CallerOid, ActingUser), (Guid?)OtherOid),
            "no_object_id_claim" => (new IpCreatedRaiseCaller(CallerOid, ActingUser), null),
            // The create carried no object id: the token's systemuserid (ActingUser) is not the one the create authorised.
            "another_systemuser" => (new IpCreatedRaiseCaller(null, SomeoneElse), null),
            _ => (new IpCreatedRaiseCaller(null, null), null),
        };
        if (requestOid is { } oid)
            context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim("oid", oid.ToString("D"))], "test"));
        var hookLog = new ListLogger<IpCreatingActionRaiser>();

        await IpCreatingActionRaiser.AfterCreateHookAsync(context, "sprk_ipright", Right, caller, hookLog);

        _engine.Calls.Should().BeEmpty();
        _events.Should().BeEmpty("nothing is written for a request that is not the create's caller");
        var warning = hookLog.Entries.Concat(_log.Entries).Should().ContainSingle(e => e.Message.Contains(IpCreatingActionRaiser.CallerMismatchCode)).Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Message.Should().Contain(Right.ToString()).And.NotContain(Token).And.NotContain(OtherOid.ToString()).And.NotContain(CallerOid.ToString());
        IpCreatingActionRaiser.CallerMismatchCode.Should().Be("ip_creating_action.caller_mismatch");
        if (shape != "another_systemuser")
            _steps.Should().BeEmpty("an object-id mismatch is decided before any question to Dataverse");
    }

    [Fact]
    public async Task TheCreateHook_ForTheSamePerson_ByObjectId_Raises()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var context = ContextWith(Raiser());
        context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim("oid", CallerOid.ToString("D"))], "test"));

        await IpCreatingActionRaiser.AfterCreateHookAsync(context, "sprk_ipright", Right, new IpCreatedRaiseCaller(CallerOid, ActingUser), NullLogger.Instance);

        _engine.Calls.Should().ContainSingle().Which.Trigger.Should().Be(IpCreatingTrigger.Created);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCreateHook_WithNoRequest_LogsNoRequest_OnlyForARightCreatedActive(bool active)
    {
        // uac-r2 (3b): a caller's right created in an active stage with no HttpContext is a missed raise, never a silent one.
        AddRight(FilingTypeFiling, filing: FilingDay);
        var hookLog = new ListLogger<IpCreatingActionRaiser>();

        await IpCreatingActionRaiser.AfterCreateHookAsync(null, "sprk_ipright", Right, ForTheCaller with { ActiveAtCreate = active }, hookLog);

        _engine.Calls.Should().BeEmpty();
        _events.Should().BeEmpty();
        if (active)
        {
            var warning = hookLog.Entries.Should().ContainSingle().Subject;
            warning.Level.Should().Be(LogLevel.Warning);
            warning.Message.Should().Contain(IpCreatingActionRaiser.NoRequestCode).And.Contain(Right.ToString());
        }
        else
        {
            hookLog.Entries.Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData(659490001L, true)]
    [InlineData(659490002, true)]
    [InlineData(659490000L, false)]
    [InlineData(659490003L, false)]
    [InlineData(null, false)]
    [InlineData("659490001", false)]
    public void IsActiveLifecycle_IsNeitherPlannedNorClosed_AndAbsentIsNotActive(object? value, bool active) =>
        IpCreatingActionRaiser.IsActiveLifecycle(value).Should().Be(active);

    [Fact]
    public void IsActiveLifecycle_ReadsAnOptionSetValue() =>
        IpCreatingActionRaiser.IsActiveLifecycle(new OptionSetValue(659490002)).Should().BeTrue();

    private static DefaultHttpContext ContextWith(IpCreatingActionRaiser raiser)
    {
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(raiser).BuildServiceProvider() };
        context.Request.Headers.Authorization = "Bearer " + Token;
        return context;
    }

    /// <summary>The stub engine, with the raise recorded among the steps (the order test).</summary>
    private sealed class RecordingGateway(StubRulesEngine engine, List<string> steps) : IIpRulesEngineGateway
    {
        public Task<IpRaiseOutcome> RaiseCreatingActionAsync(
            Guid actionEventId, Guid rightId, Guid? familyId, IpCreatingTrigger trigger, Guid actingUserId, CancellationToken ct)
        {
            steps.Add("raise");
            return engine.RaiseCreatingActionAsync(actionEventId, rightId, familyId, trigger, actingUserId, ct);
        }

        public Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct) =>
            engine.RaiseReinstatementAsync(recordId, rightId, actingUserId, ct);

        public Task<IpRaiseOutcome> RaiseReopenedAsync(Guid rightId, long movedFromVersion, Guid actingUserId, CancellationToken ct) =>
            engine.RaiseReopenedAsync(rightId, movedFromVersion, actingUserId, ct);

        public IpRulesEngineCapabilities Capabilities => engine.Capabilities;

        public Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
            engine.RaisePeriodCompletedAsync(raise, actingUserId, ct);

        public Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
            engine.RaisePeriodNotPayableAsync(raise, actingUserId, ct);

        public Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct) =>
            engine.RaiseClosedByMistakeAsync(raise, actingUserId, ct);

        public Task<IpFactsChangedOutcome> FactsChangedAsync(Guid rightId, Guid changeId, DateTimeOffset passStartedOn, Guid? actingUserId, CancellationToken ct) =>
            engine.FactsChangedAsync(rightId, changeId, passStartedOn, actingUserId, ct);

        public Task<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>> ReadDeletedByPersonAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct) =>
            engine.ReadDeletedByPersonAsync(actionIds, ct);

        public Task<IpLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, CancellationToken ct) =>
            engine.LastPayableDateAsync(rightId, renewalId, period, ct);
    }

    internal sealed class ListLogger<T> : ILogger<T>, ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IEnumerable<string> Messages => Entries.Select(e => e.Message);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
