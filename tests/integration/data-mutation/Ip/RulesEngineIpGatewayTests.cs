using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23; owner decision B): <see cref="RulesEngineIpGateway"/>, the ONE caller of the engine's concrete
/// <see cref="IpActionEntry"/>. It maps IP's trigger to the engine's, passes the acting user's id through, and maps the four results
/// (Enqueued, AlreadyEnqueued, Refused with its code, Unavailable) to IP's outcome. An Unavailable raise never changes the right write's
/// answer: the raiser logs it and returns. The entry point is concrete (no interface), so it is faked by overriding its internal virtual
/// <c>RaiseAsync</c> (a Moq proxy of the class; no Dataverse behind it).
/// </summary>
public sealed class RulesEngineIpGatewayTests
{
    private static readonly Guid ActionId = Guid.Parse("06200000-0000-4000-8000-0000000000a9");
    private static readonly Guid RightId = Guid.Parse("06200000-0000-4000-8000-0000000000a1");
    private static readonly Guid FamilyId = Guid.Parse("06200000-0000-4000-8000-0000000000f1");
    private static readonly Guid ActingUser = Guid.Parse("06200000-0000-4000-8000-0000000000d1");
    private static readonly Guid RunId = Guid.Parse("06200000-0000-4000-8000-0000000000e1");

    private static Mock<IpActionEntry> Entry(IpActionEntryResult answer, List<(Guid Action, Guid Right, Guid? Family, IpActionTrigger Trigger, Guid? User)>? calls = null)
    {
        var options = new Mock<IOptions<ServiceBusOptions>>();
        options.Setup(o => o.Value).Returns(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        var jobs = new Mock<JobSubmissionService>(options.Object, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        var runs = new RunRecorder(Mock.Of<IGenericEntityService>(), Mock.Of<IRecordOwnershipResolver>(), TimeProvider.System, NullLogger<RunRecorder>.Instance);
        var entry = new Mock<IpActionEntry>(MockBehavior.Strict, Mock.Of<IGenericEntityService>(), runs, jobs.Object, TimeProvider.System,
            NullLogger<IpActionEntry>.Instance);
        entry.Setup(e => e.RaiseAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<IpActionTrigger>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback((Guid a, Guid r, Guid? f, IpActionTrigger t, Guid? u, CancellationToken _) => calls?.Add((a, r, f, t, u)))
            .ReturnsAsync(answer);
        return entry;
    }

    [Fact]
    public Task Raise_Created_IsRaisedAsCreated_WithEveryIdAndTheActingUserPassedThrough() => AssertTriggerMapped(IpCreatingTrigger.Created, IpActionTrigger.Created);

    [Fact]
    public Task Raise_Confirmed_IsRaisedAsConfirmed_WithEveryIdAndTheActingUserPassedThrough() => AssertTriggerMapped(IpCreatingTrigger.Confirmed, IpActionTrigger.Confirmed);

    private static async Task AssertTriggerMapped(IpCreatingTrigger trigger, IpActionTrigger expected)
    {
        var calls = new List<(Guid, Guid, Guid?, IpActionTrigger, Guid?)>();
        var gateway = new RulesEngineIpGateway(Entry(IpActionEntryResult.Enqueued(RunId), calls).Object);

        await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, trigger, ActingUser, CancellationToken.None);

        calls.Should().ContainSingle().Which.Should().Be((ActionId, RightId, (Guid?)FamilyId, expected, (Guid?)ActingUser));
        calls[0].Item5.Should().NotBeNull("the engine is always given the acting user (null means the sweep)");
    }

    [Fact]
    public async Task Raise_ANullFamily_IsPassedAsNull()
    {
        var calls = new List<(Guid, Guid, Guid?, IpActionTrigger, Guid?)>();
        var gateway = new RulesEngineIpGateway(Entry(IpActionEntryResult.Enqueued(RunId), calls).Object);

        await gateway.RaiseCreatingActionAsync(ActionId, RightId, null, IpCreatingTrigger.Created, ActingUser, CancellationToken.None);

        calls.Single().Item3.Should().BeNull();
    }

    [Fact]
    public void MapTrigger_AnUndefinedTrigger_Throws_NotSilentlyMappedToAnother()
    {
        var act = () => RulesEngineIpGateway.MapTrigger((IpCreatingTrigger)99);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Raise_Enqueued_IsEnqueued()
    {
        var gateway = new RulesEngineIpGateway(Entry(IpActionEntryResult.Enqueued(RunId)).Object);

        var outcome = await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Created, ActingUser, CancellationToken.None);

        outcome.Kind.Should().Be(IpRaiseOutcomeKind.Enqueued);
        outcome.Code.Should().Be(RulesEngineIpGateway.EnqueuedCode);
    }

    [Fact]
    public async Task Raise_AlreadyEnqueued_IsAlreadyEnqueued()
    {
        var gateway = new RulesEngineIpGateway(Entry(IpActionEntryResult.AlreadyEnqueued(RunId)).Object);

        var outcome = await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Confirmed, ActingUser, CancellationToken.None);

        outcome.Kind.Should().Be(IpRaiseOutcomeKind.AlreadyEnqueued);
        outcome.Code.Should().Be(RulesEngineIpGateway.AlreadyEnqueuedCode);
    }

    [Fact]
    public async Task Raise_Refused_IsRefused_WithTheEnginesCode()
    {
        var gateway = new RulesEngineIpGateway(Entry(IpActionEntryResult.Refused(IpActionEntryCodes.CodeMismatch)).Object);

        var outcome = await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Created, ActingUser, CancellationToken.None);

        outcome.Kind.Should().Be(IpRaiseOutcomeKind.Refused);
        outcome.Code.Should().Be(IpActionEntryCodes.CodeMismatch);
    }

    [Fact]
    public async Task Raise_Unavailable_IsUnavailable_WithTheEnginesCode()
    {
        var gateway = new RulesEngineIpGateway(Entry(IpActionEntryResult.Unavailable(IpActionEntryCodes.Unavailable)).Object);

        var outcome = await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Created, ActingUser, CancellationToken.None);

        outcome.Kind.Should().Be(IpRaiseOutcomeKind.Unavailable);
        outcome.Code.Should().Be(IpActionEntryCodes.Unavailable);
    }

    [Fact]
    public void MapResult_ACodeThatIsMissing_GetsAStableFallback_NeverNullOrEmpty()
    {
        RulesEngineIpGateway.MapResult(new IpActionEntryResult(IpActionEntryState.Refused, null)).Should()
            .Be(new IpRaiseOutcome(IpRaiseOutcomeKind.Refused, RulesEngineIpGateway.RefusedCode));
        RulesEngineIpGateway.MapResult(new IpActionEntryResult(IpActionEntryState.Unavailable, " ")).Should()
            .Be(new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, IpActionEntryCodes.Unavailable));
        RulesEngineIpGateway.MapResult(new IpActionEntryResult((IpActionEntryState)99)).Kind.Should().Be(IpRaiseOutcomeKind.Refused);
    }

    [Fact]
    public async Task Raise_ACancellation_PassesThrough()
    {
        var entry = Entry(IpActionEntryResult.Enqueued(RunId));
        entry.Setup(e => e.RaiseAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<IpActionTrigger>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        var gateway = new RulesEngineIpGateway(entry.Object);

        var act = () => gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Created, ActingUser, CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // =====================================================================================
    // Registration: the engine's gateway when its entry point is wired, the no-engine default otherwise (FR-23)
    // =====================================================================================

    private static ServiceProvider Provider(bool engineWired)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIpModule();
        if (engineWired)
            services.AddScoped(_ => Entry(IpActionEntryResult.Enqueued(RunId)).Object);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false });
    }

    [Fact]
    public void Registration_WithTheEnginesEntryPointWired_ResolvesTheRulesEngineGateway()
    {
        using var provider = Provider(engineWired: true);
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IIpRulesEngineGateway>().Should().BeOfType<RulesEngineIpGateway>();
    }

    [Fact]
    public async Task Registration_WithNoEngine_KeepsTheNoEngineDefault_AndRecordsStillWork()
    {
        using var provider = Provider(engineWired: false);
        using var scope = provider.CreateScope();

        var gateway = scope.ServiceProvider.GetRequiredService<IIpRulesEngineGateway>();

        gateway.Should().BeOfType<NoEngineGateway>();
        (await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Created, ActingUser, CancellationToken.None))
            .Should().Be(IpRaiseOutcome.NoEngine);
    }

    [Fact]
    public void Registration_AHostThatRegistersItsOwnGatewayFirst_KeepsIt()
    {
        var own = new RecordingGateway();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IIpRulesEngineGateway>(own);
        services.AddIpModule();
        services.AddScoped(_ => Entry(IpActionEntryResult.Enqueued(RunId)).Object);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IIpRulesEngineGateway>().Should().BeSameAs(own);
    }

    /// <summary>A reopen is answered by its own code until the engine takes one, and by the seam's one answer with no engine: neither is a refusal.</summary>
    [Fact]
    public async Task RaiseReopened_IsNotTakenYet_AndNoEngineAnswersNoEngine()
    {
        var entry = Entry(IpActionEntryResult.Enqueued(RunId));

        (await new RulesEngineIpGateway(entry.Object).RaiseReopenedAsync(Guid.NewGuid(), 7, Guid.NewGuid(), CancellationToken.None))
            .Should().Be(new IpRaiseOutcome(IpRaiseOutcomeKind.NoEngine, RulesEngineIpGateway.ReopenNotTakenCode));
        (await new NoEngineGateway(NullLogger<NoEngineGateway>.Instance).RaiseReopenedAsync(Guid.NewGuid(), 7, Guid.NewGuid(), CancellationToken.None))
            .Should().Be(IpRaiseOutcome.NoEngine);
        entry.Invocations.Should().BeEmpty("the creating Action's entry takes no reopen");
    }

    /// <summary>A person's close, a statement of a mistake and its true outcome: each has its own code until the engine takes it, and no capability says that it
    /// does.</summary>
    [Fact]
    public async Task ThePeriodRaises_AreNotTakenYet_AndNoCapabilitySaysTheyAre()
    {
        var entry = Entry(IpActionEntryResult.Enqueued(RunId));
        var closed = new IpPeriodClosedRaise("1", Guid.NewGuid(), RightId, null, 4, "NOT_PAYABLE", new DateOnly(2026, 6, 1), Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        var mistake = new IpClosedByMistakeRaise(
            "1", Guid.NewGuid(), RightId, null, 4, Guid.NewGuid(), null, null, new DateOnly(2026, 6, 1), new DateOnly(2026, 12, 1), DateTimeOffset.UnixEpoch);

        foreach (var gateway in new IIpRulesEngineGateway[] { new RulesEngineIpGateway(entry.Object), new NoEngineGateway(NullLogger<NoEngineGateway>.Instance) })
        {
            IpRaiseOutcome NotTaken(string code) => gateway is NoEngineGateway ? IpRaiseOutcome.NoEngine : new IpRaiseOutcome(IpRaiseOutcomeKind.NoEngine, code);
            gateway.Capabilities.Should().Be(new IpRulesEngineCapabilities(false, false, TakesReinstatement: false));
            (await gateway.RaisePeriodCompletedAsync(closed, ActingUser, CancellationToken.None))
                .Should().Be(NotTaken(RulesEngineIpGateway.PeriodCompletedNotTakenCode));
            (await gateway.RaisePeriodNotPayableAsync(closed, ActingUser, CancellationToken.None))
                .Should().Be(NotTaken(RulesEngineIpGateway.PeriodNotPayableNotTakenCode));
            (await gateway.RaiseClosedByMistakeAsync(mistake, ActingUser, CancellationToken.None))
                .Should().Be(NotTaken(RulesEngineIpGateway.ClosedByMistakeNotTakenCode));
        }

        entry.Invocations.Should().BeEmpty("the creating Action's entry takes none of them");
    }

    [Fact]
    public async Task AChangedFact_IsUnavailable_FromBothGateways_AndAnAnswerNobodyMadeIsNoAcceptance()
    {
        var entry = Entry(IpActionEntryResult.Enqueued(RunId));
        foreach (var gateway in new IIpRulesEngineGateway[] { new RulesEngineIpGateway(entry.Object), new NoEngineGateway(NullLogger<NoEngineGateway>.Instance) })
            (await gateway.FactsChangedAsync(RightId, Guid.NewGuid(), DateTimeOffset.UnixEpoch, ActingUser, CancellationToken.None)).Should().Be(IpFactsChangedOutcome.Unavailable);

        entry.Invocations.Should().BeEmpty("the creating Action's entry takes none of them");
        default(IpFactsChangedOutcome).Kind.Should().Be(IpFactsChangedOutcomeKind.Unavailable);
        IpFactsChangedOutcome.Accepted.Should().NotBe(default(IpFactsChangedOutcome));
        IpFactsChangedOutcome.Refused("a.code").Should().Match<IpFactsChangedOutcome>(o => o.Kind == IpFactsChangedOutcomeKind.Refused && o.Code == "a.code");
        FluentActions.Invoking(() => IpFactsChangedOutcome.Refused(" ")).Should().Throw<ArgumentException>();
    }

    private sealed class RecordingGateway : IIpRulesEngineGateway
    {
        public Task<IpRaiseOutcome> RaiseCreatingActionAsync(
            Guid actionEventId, Guid rightId, Guid? familyId, IpCreatingTrigger trigger, Guid actingUserId, CancellationToken ct) =>
            Task.FromResult(IpRaiseOutcome.NoEngine);

        public Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct) =>
            Task.FromResult(IpRaiseOutcome.NoEngine);

        public Task<IpRaiseOutcome> RaiseReopenedAsync(Guid rightId, long movedFromVersion, Guid actingUserId, CancellationToken ct) =>
            Task.FromResult(IpRaiseOutcome.NoEngine);

        public IpRulesEngineCapabilities Capabilities => default;

        public Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
            Task.FromResult(IpRaiseOutcome.NoEngine);

        public Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) =>
            Task.FromResult(IpRaiseOutcome.NoEngine);

        public Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct) =>
            Task.FromResult(IpRaiseOutcome.NoEngine);

        public Task<IpFactsChangedOutcome> FactsChangedAsync(Guid rightId, Guid changeId, DateTimeOffset passStartedOn, Guid? actingUserId, CancellationToken ct) =>
            Task.FromResult(IpFactsChangedOutcome.Unavailable);
    }
}
