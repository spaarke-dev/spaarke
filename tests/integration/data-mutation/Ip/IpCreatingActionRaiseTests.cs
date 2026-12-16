using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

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

    private IpCreatingActionWriter Writer() => new(_entities.Object, _resolver, _writerLog);

    private void AddRight(Guid filingType, DateOnly? filing = null, DateOnly? npe = null, string? sourceSystem = null)
    {
        var row = new Entity("sprk_ipright", Right)
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family),
            ["sprk_filingtypeid"] = new EntityReference("sprk_ipfilingtype_ref", filingType),
            ["sprk_targetfilingdate"] = FilingDay.AddDays(30).ToDateTime(TimeOnly.MinValue),
        };
        if (filing is { } f)
            row["sprk_filingdate"] = f.ToDateTime(TimeOnly.MinValue);
        if (npe is { } n)
            row["sprk_nationalphaseentrydate"] = n.ToDateTime(TimeOnly.MinValue);
        if (sourceSystem is not null)
            row["sprk_sourcesystem"] = sourceSystem;
        _rights[Right] = row;
    }

    private EntityCollection Query(QueryExpression q)
    {
        var id = (Guid)q.Criteria.Conditions.Single().Values.Single();
        return q.EntityName switch
        {
            "sprk_ipright" => _rights.TryGetValue(id, out var r) ? r : null,
            "sprk_ipfilingtype_ref" => FilingType(id),
            "sprk_event" => _events.TryGetValue(id, out var e) ? e : null,
            _ => throw new InvalidOperationException($"Unexpected read of {q.EntityName}"),
        } is { } row ? new EntityCollection([row]) : new EntityCollection();
    }

    private static Entity? FilingType(Guid id)
    {
        var code = id == FilingTypeFiling ? IpCreatingActionRaiser.FilingCode
            : id == FilingTypeNpe ? IpCreatingActionRaiser.NationalPhaseEntryCode
            : id == FilingTypeUp ? null
            : "missing";
        if (code == "missing")
            return null;
        var row = new Entity("sprk_ipfilingtype_ref", id);
        if (code is not null)
            row["sprk_creatingactioncode"] = code;
        return row;
    }

    /// <summary>The row as Dataverse stores an app-only create: the written columns plus <c>createdby</c> (the BFF identity), no on-behalf-of.</summary>
    private static Entity Stored(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var (k, v) in row.Attributes)
            copy[k] = v;
        copy["createdby"] = new EntityReference("systemuser", Me);
        return copy;
    }

    private Entity TheAction => _events.Values.Should().ContainSingle().Subject;

    // =====================================================================================
    // Raised exactly once
    // =====================================================================================

    [Fact]
    public async Task ASingleCreate_WithAFilingDate_RaisesItsCreatingActionExactlyOnce_WithTheActingUser()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        var actionId = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created);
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

        await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        TheAction.GetAttributeValue<string>("sprk_eventtypecode").Should().Be("ASSET.NATIONAL_PHASE_ENTRY.RECORDED");
        TheAction.GetAttributeValue<DateTime>("sprk_basedate").Should().Be(new DateTime(2026, 3, 14));
    }

    [Fact]
    public async Task APlannedCreate_WithOnlyATargetDate_RaisesNothing_AndAsksNoAccess()
    {
        AddRight(FilingTypeFiling);

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NoBaseDateCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
        _steps.Should().BeEmpty("nothing to raise: no access question, no write");
    }

    [Fact]
    public async Task AnUpdate_ThatSetsTheDate_RaisesConfirmedOnce()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        var result = await Raiser().AfterUpdateAsync(Right, new IpBaseDatesBefore(null, null), Token, CancellationToken.None);

        result.Code.Should().Be(StubRulesEngine.EnqueuedCode);
        TheAction.Id.Should().Be(IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Confirmed));
        _engine.Calls.Should().ContainSingle().Which.Trigger.Should().Be(IpCreatingTrigger.Confirmed);
    }

    [Fact]
    public async Task AnUpdate_OfADateThatWasAlreadySet_RaisesNothing()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        var result = await Raiser().AfterUpdateAsync(Right, new IpBaseDatesBefore(FilingDay.AddDays(-1), null), Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NotFirstSetCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ADuplicateDelivery_RaisesNoSecondAction_AndNoSecondEngineCall()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);
        var again = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        again.Code.Should().Be(IpCreatingActionWriter.AlreadyRaisedCode);
        again.ActionId.Should().Be(IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created));
        _events.Should().ContainSingle();
        _engine.Calls.Should().ContainSingle();
        _steps.Count(s => s == "write").Should().Be(1, "the second delivery finds the writer's Action before any create");
    }

    [Fact]
    public async Task ASecondUpdate_RaisesNoSecondAction_AndNoSecondEngineCall()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var before = new IpBaseDatesBefore(null, null);

        await Raiser().AfterUpdateAsync(Right, before, Token, CancellationToken.None);
        var again = await Raiser().AfterUpdateAsync(Right, before, Token, CancellationToken.None);

        again.Code.Should().Be(IpCreatingActionWriter.AlreadyRaisedCode);
        _events.Should().ContainSingle();
        _engine.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task AConcurrentRaise_ThatWinsTheCreate_IsJudgedAsAlreadyRaised()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var id = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created);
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

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionWriter.AlreadyRaisedCode);
        _engine.Calls.Should().BeEmpty("the delivery that created it raises it; this one does not");
    }

    // =====================================================================================
    // A row at the id that the writer did not create
    // =====================================================================================

    [Theory]
    [InlineData("another_creator")]
    [InlineData("on_behalf_of_a_user")]
    [InlineData("another_right")]
    [InlineData("another_code")]
    public async Task AForeignRowAtTheActionsId_IsLeftUntouched_NeverCounted_NeverRaised(string shape)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var id = IpCreatingActionWriter.ActionIdOf(Right, IpCreatingTrigger.Created);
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

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionWriter.IdTakenCode);
        result.ActionId.Should().Be(id);
        _events.Should().ContainSingle().Which.Value.Should().BeSameAs(foreign, "left untouched");
        _steps.Should().NotContain("write");
        _engine.Calls.Should().BeEmpty();
        _writerLog.Messages.Should().Contain(m => m.Contains(IpCreatingActionWriter.IdTakenCode, StringComparison.Ordinal)
                                                  && m.Contains(Right.ToString(), StringComparison.Ordinal));
    }

    // =====================================================================================
    // The as-user check: first, fail closed, one answer
    // =====================================================================================

    [Fact]
    public async Task TheOrder_IsTheAsUserCheck_ThenTheAction_ThenTheEngine()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        _steps.Should().Equal("check", "write", "raise");
    }

    [Theory]
    [InlineData(AccessRights.None)]
    [InlineData(AccessRights.Read | AccessRights.Write)]
    public async Task ADeniedAsUserCheck_WritesNoAction_AndCallsNoEngine(AccessRights rights)
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        _callerRights = rights;

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NotAuthorizedCode);
        _steps.Should().Equal("check");
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
        _log.Messages.Should().OnlyContain(m => !m.Contains("caller-token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnUnknownRight_AndADeniedOne_LookTheSame()
    {
        var unknown = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);
        AddRight(FilingTypeFiling, filing: FilingDay);
        _callerRights = AccessRights.None;
        var denied = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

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

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NotAuthorizedCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
    }

    // =====================================================================================
    // No engine, a failing engine, an empty code, a migrated row
    // =====================================================================================

    [Fact]
    public async Task WithNoEngine_TheActionIsWritten_NoTaskAppears_AndNothingIsLoggedAsAWarningOrError()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var gatewayLog = new ListLogger<NoEngineGateway>();
        var noEngine = new NoEngineGateway(gatewayLog);

        var result = await Raiser(noEngine).AfterCreateAsync(Right, Token, CancellationToken.None);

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

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.RaiseFailedCode);
        _events.Should().ContainSingle("the Action was written before the engine was asked");
        _engine.Calls.Should().ContainSingle();
        var line = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
        line.Should().Contain(IpCreatingActionRaiser.RaiseFailedCode).And.Contain(Right.ToString()).And.NotContain("secret detail");
    }

    [Fact]
    public async Task AFilingTypeWithNoCode_RaisesNoAction()
    {
        AddRight(FilingTypeUp, filing: FilingDay);

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.NoCodeCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
        _log.Messages.Should().Contain(m => m.Contains(IpCreatingActionRaiser.NoCodeCode, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AMigratedRight_RaisesNoAction()
    {
        AddRight(FilingTypeFiling, filing: FilingDay, sourceSystem: "Helios");

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.MigratedCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
    }

    // =====================================================================================
    // The Action's body and owner
    // =====================================================================================

    [Fact]
    public async Task TheAction_CarriesExactlyItsFixedBody_AndTheResolversOwner_AndNoneOfTheNeverWrittenColumns()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);

        await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        var written = TheAction.Attributes.Keys.Where(k => k != "createdby").Order(StringComparer.Ordinal).ToArray();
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

        await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        TheAction.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", secureTeam));
        _resolver.Requests.Should().ContainSingle().Which.ChildEntityLogicalName.Should().Be("sprk_event");
    }

    [Fact]
    public async Task ARefusedOwner_WritesNothing_AndRaisesNothing()
    {
        _resolver.TeamId = null;
        AddRight(FilingTypeFiling, filing: FilingDay);

        var result = await Raiser().AfterCreateAsync(Right, Token, CancellationToken.None);

        result.Code.Should().Be(IpCreatingActionRaiser.FaultCode);
        _events.Should().BeEmpty();
        _engine.Calls.Should().BeEmpty();
    }

    // =====================================================================================
    // The hooks: sprk_ipright only, never throw, never touch the response
    // =====================================================================================

    [Fact]
    public async Task TheCreateHook_RunsForARightOnly()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var context = ContextWith(Raiser());

        await IpCreatingActionRaiser.AfterCreateHookAsync(context, "sprk_todo", Right, NullLogger.Instance);
        _engine.Calls.Should().BeEmpty("another table never raises");

        await IpCreatingActionRaiser.AfterCreateHookAsync(context, "sprk_ipright", Right, NullLogger.Instance);
        _engine.Calls.Should().ContainSingle().Which.Trigger.Should().Be(IpCreatingTrigger.Created);
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK, "the hook writes nothing to the response");
        context.Response.HasStarted.Should().BeFalse();
    }

    [Fact]
    public async Task TheUpdateHook_RunsOnlyWhenTheBodyNamedABaseDate_WithThePreWriteDates()
    {
        AddRight(FilingTypeFiling, filing: FilingDay);
        var context = ContextWith(Raiser());
        using var before = System.Text.Json.JsonDocument.Parse("""{"sprk_iprightid":"x","sprk_filingdate":null}""");

        await IpCreatingActionRaiser.AfterUpdateHookAsync(context, "sprk_ipright", Right, ["sprk_name"], before.RootElement, NullLogger.Instance);
        _engine.Calls.Should().BeEmpty("a body that names no base date raises nothing");

        await IpCreatingActionRaiser.AfterUpdateHookAsync(context, "sprk_ipright", Right, ["sprk_filingdate"], before.RootElement, NullLogger.Instance);
        _engine.Calls.Should().ContainSingle().Which.Trigger.Should().Be(IpCreatingTrigger.Confirmed);
    }

    [Fact]
    public async Task AFaultInTheHook_IsCaughtAndLoggedWithACode_AndTheResponseIsUntouched()
    {
        var services = new Mock<IServiceProvider>();
        services.Setup(s => s.GetService(It.IsAny<Type>())).Throws(new InvalidOperationException("container broke"));
        var context = new DefaultHttpContext { RequestServices = services.Object };
        var log = new ListLogger<IpCreatingActionRaiser>();

        var act = () => IpCreatingActionRaiser.AfterCreateHookAsync(context, "sprk_ipright", Right, log);

        await act.Should().NotThrowAsync();
        log.Entries.Should().ContainSingle().Which.Message.Should().Contain(IpCreatingActionRaiser.FaultCode).And.Contain(Right.ToString());
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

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
