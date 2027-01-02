using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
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
using Sprk.Bff.Api.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;
using LapseDateRig = Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.EngineLapseDateTests.Rig;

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

    private static RulesEngineIpGateway Gateway(
        IpActionEntry entry, IGenericEntityService? dataverse = null, ILogger<RulesEngineIpGateway>? logger = null, EngineLapseDate? lapseDate = null) =>
        new(entry, dataverse ?? new Mock<IGenericEntityService>(MockBehavior.Strict).Object, logger ?? NullLogger<RulesEngineIpGateway>.Instance,
            lapseDate ?? UnaskedLapseDate());

    /// <summary>The engine's last payable day for a test that does not ask it: its first read would fail.</summary>
    private static EngineLapseDate UnaskedLapseDate() => new(
        new RenewalInputsReader(new Mock<IGenericEntityService>(MockBehavior.Strict).Object, new ServiceCollection().BuildServiceProvider(), TimeProvider.System,
            RenewalGuards.Switch(false), NullLogger<RenewalInputsReader>.Instance),
        NullLogger<EngineLapseDate>.Instance);

    [Fact]
    public Task Raise_Created_IsRaisedAsCreated_WithEveryIdAndTheActingUserPassedThrough() => AssertTriggerMapped(IpCreatingTrigger.Created, IpActionTrigger.Created);

    [Fact]
    public Task Raise_Confirmed_IsRaisedAsConfirmed_WithEveryIdAndTheActingUserPassedThrough() => AssertTriggerMapped(IpCreatingTrigger.Confirmed, IpActionTrigger.Confirmed);

    private static async Task AssertTriggerMapped(IpCreatingTrigger trigger, IpActionTrigger expected)
    {
        var calls = new List<(Guid, Guid, Guid?, IpActionTrigger, Guid?)>();
        var gateway = Gateway(Entry(IpActionEntryResult.Enqueued(RunId), calls).Object);

        await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, trigger, ActingUser, CancellationToken.None);

        calls.Should().ContainSingle().Which.Should().Be((ActionId, RightId, (Guid?)FamilyId, expected, (Guid?)ActingUser));
        calls[0].Item5.Should().NotBeNull("the engine is always given the acting user (null means the sweep)");
    }

    [Fact]
    public async Task Raise_ANullFamily_IsPassedAsNull()
    {
        var calls = new List<(Guid, Guid, Guid?, IpActionTrigger, Guid?)>();
        var gateway = Gateway(Entry(IpActionEntryResult.Enqueued(RunId), calls).Object);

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
        var gateway = Gateway(Entry(IpActionEntryResult.Enqueued(RunId)).Object);

        var outcome = await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Created, ActingUser, CancellationToken.None);

        outcome.Kind.Should().Be(IpRaiseOutcomeKind.Enqueued);
        outcome.Code.Should().Be(RulesEngineIpGateway.EnqueuedCode);
    }

    [Fact]
    public async Task Raise_AlreadyEnqueued_IsAlreadyEnqueued()
    {
        var gateway = Gateway(Entry(IpActionEntryResult.AlreadyEnqueued(RunId)).Object);

        var outcome = await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Confirmed, ActingUser, CancellationToken.None);

        outcome.Kind.Should().Be(IpRaiseOutcomeKind.AlreadyEnqueued);
        outcome.Code.Should().Be(RulesEngineIpGateway.AlreadyEnqueuedCode);
    }

    [Fact]
    public async Task Raise_Refused_IsRefused_WithTheEnginesCode()
    {
        var gateway = Gateway(Entry(IpActionEntryResult.Refused(IpActionEntryCodes.CodeMismatch)).Object);

        var outcome = await gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Created, ActingUser, CancellationToken.None);

        outcome.Kind.Should().Be(IpRaiseOutcomeKind.Refused);
        outcome.Code.Should().Be(IpActionEntryCodes.CodeMismatch);
    }

    [Fact]
    public async Task Raise_Unavailable_IsUnavailable_WithTheEnginesCode()
    {
        var gateway = Gateway(Entry(IpActionEntryResult.Unavailable(IpActionEntryCodes.Unavailable)).Object);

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
        var gateway = Gateway(entry.Object);

        var act = () => gateway.RaiseCreatingActionAsync(ActionId, RightId, FamilyId, IpCreatingTrigger.Created, ActingUser, CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // =====================================================================================
    // Registration: the engine's gateway when its entry point is wired, the no-engine default otherwise (FR-23)
    // =====================================================================================

    private static ServiceProvider Provider(bool engineWired, IGenericEntityService? dataverse = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIpModule();
        if (engineWired)
        {
            // The rules module as the app adds it: the gateway also takes the engine's last payable day from it. The faked entry point is added after it, so it wins.
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddSingleton(TimeProvider.System);
            services.AddRulesModule();
            services.AddScoped(_ => Entry(IpActionEntryResult.Enqueued(RunId)).Object);
            services.AddSingleton(dataverse ?? new DeletionDocket().Dataverse.Object);
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false });
    }

    [Fact]
    public async Task Registration_WithTheEnginesEntryPointWired_ResolvesTheRulesEngineGateway_WhichReadsTheMarks()
    {
        using var provider = Provider(engineWired: true);
        using var scope = provider.CreateScope();

        var gateway = scope.ServiceProvider.GetRequiredService<IIpRulesEngineGateway>();

        gateway.Should().BeOfType<RulesEngineIpGateway>();
        (await gateway.ReadDeletedByPersonAsync([ActionId], CancellationToken.None))[ActionId].Should().Be(IpActionDeletedAnswer.NotDeleted);
    }

    /// <summary>The app's own registrations build the gateway with the engine's answer, with no cycle, and it is asked: a right with no row has no day.</summary>
    [Fact]
    public async Task Registration_TheGatewayAsksTheEngineForALastPayableDay()
    {
        var world = new RenewalWorld();
        using var provider = Provider(engineWired: true, world.Entities.Object);
        using var scope = provider.CreateScope();

        var answer = await scope.ServiceProvider.GetRequiredService<IIpRulesEngineGateway>()
            .LastPayableDateAsync(RenewalWorld.RightId, ActionId, 1, CancellationToken.None);

        answer.Should().BeOfType<IpLapseDateAnswer.NotKnown>().Which.Code.Should().Be(EngineLapseDateAnswer.NotKnown.RowNotUsable.Code);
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
        services.AddSingleton(Mock.Of<IGenericEntityService>());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IIpRulesEngineGateway>().Should().BeSameAs(own);
    }

    /// <summary>A reopen is answered by its own code until the engine takes one, and by the seam's one answer with no engine: neither is a refusal.</summary>
    [Fact]
    public async Task RaiseReopened_IsNotTakenYet_AndNoEngineAnswersNoEngine()
    {
        var entry = Entry(IpActionEntryResult.Enqueued(RunId));

        (await Gateway(entry.Object).RaiseReopenedAsync(Guid.NewGuid(), 7, Guid.NewGuid(), CancellationToken.None))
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

        foreach (var gateway in new IIpRulesEngineGateway[] { Gateway(entry.Object), new NoEngineGateway(NullLogger<NoEngineGateway>.Instance) })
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
        foreach (var gateway in new IIpRulesEngineGateway[] { Gateway(entry.Object), new NoEngineGateway(NullLogger<NoEngineGateway>.Instance) })
            (await gateway.FactsChangedAsync(RightId, Guid.NewGuid(), DateTimeOffset.UnixEpoch, ActingUser, CancellationToken.None)).Should().Be(IpFactsChangedOutcome.Unavailable);

        entry.Invocations.Should().BeEmpty("the creating Action's entry takes none of them");
        default(IpFactsChangedOutcome).Kind.Should().Be(IpFactsChangedOutcomeKind.Unavailable);
        IpFactsChangedOutcome.Accepted.Should().NotBe(default(IpFactsChangedOutcome));
        IpFactsChangedOutcome.Refused("a.code").Should().Match<IpFactsChangedOutcome>(o => o.Kind == IpFactsChangedOutcomeKind.Refused && o.Code == "a.code");
        FluentActions.Invoking(() => IpFactsChangedOutcome.Refused(" ")).Should().Throw<ArgumentException>();
    }

    // =====================================================================================
    // Task 405an: did a person delete these Actions? Read over the engine's own marks
    // =====================================================================================

    private readonly DeletionDocket _docket = new DeletionDocket().ThreePeriods();
    private readonly IpCreatingActionRaiseTests.ListLogger<RulesEngineIpGateway> _log = new();

    private Task<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>> ReadDeleted(IReadOnlyCollection<Guid> actionIds, CancellationToken ct = default) =>
        Gateway(Entry(IpActionEntryResult.Enqueued(RunId)).Object, _docket.Dataverse.Object, _log).ReadDeletedByPersonAsync(actionIds, ct);

    /// <summary>Deletes the first Action of the docket as a person does, with its mark; the two later ones stay.</summary>
    private async Task DeleteTheFirstAsync()
    {
        var read = await _docket.ReadAsync();
        _docket.Apply(read, await _docket.Deletion().PrepareAsync(read, ActionDeletionChoice.ThisAction, DeletionDocket.Person, CancellationToken.None));
        _docket.Dataverse.Invocations.Clear();
    }

    /// <summary>Each answer side by side, a repeated id once. One log line names what could not be told, by id and code, and never the fault's own text.</summary>
    [Fact]
    public async Task ReadDeleted_EachIdHasItsAnswer_AndOneLineNamesWhatCannotBeTold()
    {
        await DeleteTheFirstAsync();
        _docket.Dataverse.Setup(d => d.RetrieveAsync(
                RunRecorder.RunEntity, RunRecorder.DeletedActionMarkIdOf(DeletionDocket.Second), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("the fault's own text"));

        var answers = await ReadDeleted([DeletionDocket.First, DeletionDocket.Second, DeletionDocket.Third, DeletionDocket.First, Guid.Empty, Guid.Empty]);

        answers.Should().Equal(new Dictionary<Guid, IpActionDeletedAnswer>
        {
            [DeletionDocket.First] = IpActionDeletedAnswer.DeletedByPerson,
            [DeletionDocket.Second] = IpActionDeletedAnswer.CannotTell,
            [DeletionDocket.Third] = IpActionDeletedAnswer.NotDeleted,
            [Guid.Empty] = IpActionDeletedAnswer.CannotTell,
        });
        var (level, message) = _log.Entries.Should().ContainSingle().Subject;
        level.Should().Be(LogLevel.Warning);
        message.Should().Contain($"{DeletionDocket.Second:D} {nameof(TimeoutException)}").And.Contain($"{Guid.Empty:D} ")
            .And.NotContain(DeletionDocket.First.ToString("D")).And.NotContain(DeletionDocket.Third.ToString("D")).And.NotContain("own text");
        _docket.Dataverse.Invocations.Select(i => i.Method.Name).Distinct().Should().BeSubsetOf(
            [nameof(IGenericEntityService.GetCurrentIdentityIdAsync), nameof(IGenericEntityService.RetrieveAsync)], "it is a read");
    }

    /// <summary>An Action that is gone with no mark (deleted directly in Dataverse) reads as not deleted, and nothing is logged.</summary>
    [Fact]
    public async Task ReadDeleted_AnActionGoneWithoutAMark_IsNotDeleted()
    {
        _docket.Rows.Remove(DeletionDocket.First);

        (await ReadDeleted([DeletionDocket.First])).Should().Equal(new Dictionary<Guid, IpActionDeletedAnswer> { [DeletionDocket.First] = IpActionDeletedAnswer.NotDeleted });
        _log.Entries.Should().BeEmpty();
    }

    [Fact]
    public void MapDeleted_OnlyTheEnginesPlainAnswersPass_AndAStateThisBuildDoesNotKnow_CannotBeTold()
    {
        RulesEngineIpGateway.MapDeleted(ActionDeletedState.Found).Should().Be(IpActionDeletedAnswer.DeletedByPerson);
        RulesEngineIpGateway.MapDeleted(ActionDeletedState.NotFound).Should().Be(IpActionDeletedAnswer.NotDeleted);
        RulesEngineIpGateway.MapDeleted(ActionDeletedState.CannotTell).Should().Be(IpActionDeletedAnswer.CannotTell);
        RulesEngineIpGateway.MapDeleted((ActionDeletedState)99).Should().Be(IpActionDeletedAnswer.CannotTell);
        default(IpActionDeletedAnswer).Should().Be(IpActionDeletedAnswer.CannotTell, "an answer nobody gave lets nobody act");
    }

    /// <summary>A fault of every read, of the application's identity, or a cancellation that is not the caller's: no id has another answer, and one line is logged.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("identity")]
    [InlineData("cancelled elsewhere")]
    public async Task ReadDeleted_AFault_CannotTellAnyId(string fault)
    {
        await DeleteTheFirstAsync();
        if (fault == "identity")
            _docket.Dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("dataverse"));
        else
            _docket.ReadFault = fault == "read" ? new TimeoutException("dataverse") : new TaskCanceledException("dataverse");

        (await ReadDeleted([DeletionDocket.First, DeletionDocket.Third])).Should().Equal(new Dictionary<Guid, IpActionDeletedAnswer>
        {
            [DeletionDocket.First] = IpActionDeletedAnswer.CannotTell,
            [DeletionDocket.Third] = IpActionDeletedAnswer.CannotTell,
        });
        _log.Entries.Should().ContainSingle();
    }

    [Fact]
    public async Task ReadDeleted_TheCallersCancellation_PassesThrough()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _docket.ReadFault = new OperationCanceledException(cancelled.Token);

        var act = () => ReadDeleted([DeletionDocket.First], cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>No id: no answer and no read. The most ids of one call are read; with one more nothing is read, and none can be told.</summary>
    [Fact]
    public async Task ReadDeleted_ReadsUpToTheMostIdsOfOneCall_AndNothingBeyondIt()
    {
        (await ReadDeleted([])).Should().BeEmpty();
        _docket.Dataverse.Invocations.Should().BeEmpty();

        var most = Enumerable.Range(0, RulesEngineIpGateway.MostActionsPerRead).Select(_ => Guid.NewGuid()).ToList();
        var answers = await ReadDeleted([.. most, .. most]);
        answers.Keys.Should().BeEquivalentTo(most);
        answers.Values.Should().OnlyContain(a => a == IpActionDeletedAnswer.NotDeleted, "a repeated id does not count twice");
        _log.Entries.Should().BeEmpty();

        _docket.Dataverse.Invocations.Clear();
        List<Guid> more = [.. most, Guid.NewGuid()];
        answers = await ReadDeleted(more);
        answers.Keys.Should().BeEquivalentTo(more);
        answers.Values.Should().OnlyContain(a => a == IpActionDeletedAnswer.CannotTell);
        _docket.Dataverse.Invocations.Should().BeEmpty();
        _log.Entries.Should().ContainSingle();
    }

    [Fact]
    public async Task ReadDeleted_WithNoEngine_NothingWasDeleted_AndAnEmptyIdCannotBeTold()
    {
        var gateway = new NoEngineGateway(NullLogger<NoEngineGateway>.Instance);

        (await gateway.ReadDeletedByPersonAsync([ActionId, RightId, ActionId, Guid.Empty], CancellationToken.None)).Should().Equal(new Dictionary<Guid, IpActionDeletedAnswer>
        {
            [ActionId] = IpActionDeletedAnswer.NotDeleted,
            [RightId] = IpActionDeletedAnswer.NotDeleted,
            [Guid.Empty] = IpActionDeletedAnswer.CannotTell,
        });
        (await gateway.ReadDeletedByPersonAsync([], CancellationToken.None)).Should().BeEmpty();
    }

    // ── The last payable day of a renewal period ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>The engine's codes for "no date" (<see cref="EngineLapseDateAnswer.NotKnown"/>), and a code that is in no list.</summary>
    public static TheoryData<string> NoDateCodes => new()
    {
        "rules.lapse_date.no_release", "rules.lapse_date.no_rule", "rules.lapse_date.more_than_one_rule", "rules.lapse_date.outside_calendar",
        "rules.lapse_date.facts_incomplete", "rules.lapse_date.period_not_planned", "rules.lapse_date.period_payable_later", "rules.lapse_date.row_not_usable",
        "some.code.of_a_later_engine",
    };

    /// <summary>Each comes through as it was given, and none of them, known or not, is a date.</summary>
    [Theory]
    [MemberData(nameof(NoDateCodes))]
    public async Task AnAnswerWithoutADate_KeepsItsCode_AndHoldsNoDate(string code)
    {
        IIpRulesEngineGateway gateway = new StubRulesEngine { LastPayable = new IpLapseDateAnswer.NotKnown(code) };

        var answer = await gateway.LastPayableDateAsync(RightId, ActionId, 4, CancellationToken.None);

        answer.Should().BeOfType<IpLapseDateAnswer.NotKnown>().Which.Code.Should().Be(code);
        answer.Should().NotBeAssignableTo<IpLapseDateAnswer.Known>();
        typeof(IpLapseDateAnswer.NotKnown).GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Select(p => p.Name).Should().Equal([nameof(IpLapseDateAnswer.NotKnown.Code)], "there is no date beside the code");
    }

    [Fact]
    public void TheListOfCodes_IsTheEnginesOwn() =>
        NoDateCodes.Select(row => (string)row[0]!).Where(code => code.StartsWith("rules.", StringComparison.Ordinal))
            .Should().BeEquivalentTo(EngineLapseDateAnswer.NotKnown.All.Select(answer => answer.Code));

    [Fact]
    public async Task AFault_IsNoAnswer()
    {
        IIpRulesEngineGateway gateway = new StubRulesEngine { Fault = new TimeoutException("the engine") };

        await gateway.Invoking(g => g.LastPayableDateAsync(RightId, ActionId, 4, CancellationToken.None)).Should().ThrowAsync<TimeoutException>();
    }

    /// <summary>The default without an engine answers so. The code is IP's own, none of the engine's.</summary>
    [Fact]
    public async Task WithoutTheEngine_ThereIsNoDate()
    {
        var gateway = new NoEngineGateway(NullLogger<NoEngineGateway>.Instance);

        (await gateway.LastPayableDateAsync(RightId, ActionId, 4, CancellationToken.None)).Should().BeOfType<IpLapseDateAnswer.NotKnown>()
            .Which.Code.Should().Be("ip_renewal.lapse_date_no_engine");
        IpLapseDateAnswer.NotKnown.NoEngineCode.Should().NotStartWith("rules.");
    }

    // ── The engine's answer through its gateway (rules-engine task 405ah): the real engine over a right and a release in memory ──

    private Task<IpLapseDateAnswer> AskTheEngine(LapseDateRig rig, Guid renewalId, int period = 1, CancellationToken ct = default) =>
        Gateway(Entry(IpActionEntryResult.Enqueued(RunId)).Object, logger: _log, lapseDate: rig.Date())
            .LastPayableDateAsync(RenewalWorld.RightId, renewalId, period, ct);

    [Fact]
    public async Task LastPayableDate_TheEnginesDay_ComesWithItsSixValues_ReadAsABackgroundRun()
    {
        var rig = await LapseDateRig.WithAsync();
        var row = rig.Row(1);
        var own = (EngineLapseDateAnswer.Known)await rig.AskAsync();
        rig.Asked.Clear();

        var answer = await AskTheEngine(rig, row.Id);

        var known = answer.Should().BeOfType<IpLapseDateAnswer.Known>().Subject;
        (known.Date, known.RollStated, known.ReleaseId, known.RuleKey, known.RuleVersion, known.ContentHash)
            .Should().Be((new DateOnly(2027, 8, 16), true, RulesReleaseFiles.ReleaseId, "US-PAT-MAINT-FEE", 1, own.ContentHash));
        var caller = rig.Asked.Should().ContainSingle().Subject.Caller;
        (caller.Kind, caller.User).Should().Be((FactCallerKind.BackgroundSystem, (System.Security.Claims.ClaimsPrincipal?)null));
        _log.Entries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MapLapseDate_ADay_IsMappedOneToOne(bool rollStated)
    {
        var day = new DateOnly(2027, 9, 30);

        var known = RulesEngineIpGateway.MapLapseDate(new EngineLapseDateAnswer.Known(day, rollStated, "release-7", "PAT.ANNUITY", 3, "hash"))
            .Should().BeOfType<IpLapseDateAnswer.Known>().Subject;

        (known.Date, known.RollStated, known.ReleaseId, known.RuleKey, known.RuleVersion, known.ContentHash)
            .Should().Be((day, rollStated, "release-7", "PAT.ANNUITY", 3, "hash"));
    }

    [Fact]
    public void MapLapseDate_EveryCodeOfTheEngine_IsKeptAsItIs() =>
        EngineLapseDateAnswer.NotKnown.All.Select(answer => ((IpLapseDateAnswer.NotKnown)RulesEngineIpGateway.MapLapseDate(answer)).Code)
            .Should().Equal(EngineLapseDateAnswer.NotKnown.All.Select(answer => answer.Code));

    /// <summary>The engine logs the code of an answer without a day; the gateway logs nothing beside it.</summary>
    [Fact]
    public async Task LastPayableDate_NoDayOfTheEngine_KeepsItsCode_AndIsLoggedOnce()
    {
        var rig = await LapseDateRig.WithAsync();
        var row = rig.Row(1);
        rig.Facts.Remove("asset.status.stageCode");

        var answer = await AskTheEngine(rig, row.Id);

        answer.Should().BeOfType<IpLapseDateAnswer.NotKnown>().Which.Code.Should().Be("rules.lapse_date.facts_incomplete");
        _log.Entries.Should().BeEmpty();
        rig.Log.Text.Should().Contain("rules.lapse_date.facts_incomplete").And.NotContain(Environment.NewLine);
    }

    [Fact]
    public async Task LastPayableDate_AFaultOfTheEngine_IsThrownAsItIs_AndNothingIsLogged()
    {
        var rig = await LapseDateRig.WithAsync();
        var row = rig.Row(1);
        var fault = new TimeoutException("the facts");
        rig.Resolves = () => throw fault;

        var ask = () => AskTheEngine(rig, row.Id);

        (await ask.Should().ThrowAsync<TimeoutException>()).Which.Should().BeSameAs(fault);
        _log.Entries.Should().BeEmpty();
        rig.Log.Text.Should().BeEmpty();
    }

    [Fact]
    public async Task LastPayableDate_TheCallersCancellation_ReachesTheReads_AndPassesThrough()
    {
        var rig = await LapseDateRig.WithAsync();
        var row = rig.Row(1);
        using var cancelled = new CancellationTokenSource();
        rig.World.Entities.Invocations.Clear();

        await AskTheEngine(rig, row.Id, ct: cancelled.Token);

        rig.World.Entities.Invocations.Should().NotBeEmpty().And.OnlyContain(i => i.Arguments.OfType<CancellationToken>().Single() == cancelled.Token);

        await cancelled.CancelAsync();
        rig.World.BeforeRead = _ => throw new OperationCanceledException(cancelled.Token);
        var ask = () => AskTheEngine(rig, row.Id, ct: cancelled.Token);

        (await ask.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(cancelled.Token);
        _log.Entries.Should().BeEmpty();
    }

    [Fact]
    public void ADate_IsGivenWithItsRuleAndRelease()
    {
        var known = new IpLapseDateAnswer.Known(new DateOnly(2027, 9, 30), true, "release-7", "PAT.ANNUITY", 3, "hash");

        (known.Date, known.RollStated, known.ReleaseId, known.RuleKey, known.RuleVersion, known.ContentHash)
            .Should().Be((new DateOnly(2027, 9, 30), true, "release-7", "PAT.ANNUITY", 3, "hash"));
    }

    [Theory]
    [InlineData("no date")]
    [InlineData("no release")]
    [InlineData("no rule key")]
    [InlineData("no rule version")]
    [InlineData("no content hash")]
    [InlineData("no code")]
    public void ADateWithoutItsRuleOrRelease_AndNoDateWithoutACode_CannotBeMade(string what)
    {
        var day = new DateOnly(2027, 9, 30);
        Func<IpLapseDateAnswer> make = what switch
        {
            "no date" => () => new IpLapseDateAnswer.Known(default, true, "r", "k", 1, "h"),
            "no release" => () => new IpLapseDateAnswer.Known(day, true, " ", "k", 1, "h"),
            "no rule key" => () => new IpLapseDateAnswer.Known(day, true, "r", null!, 1, "h"),
            "no rule version" => () => new IpLapseDateAnswer.Known(day, true, "r", "k", 0, "h"),
            "no content hash" => () => new IpLapseDateAnswer.Known(day, true, "r", "k", 1, ""),
            _ => () => new IpLapseDateAnswer.NotKnown(" "),
        };

        make.Should().Throw<ArgumentException>();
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

        public Task<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>> ReadDeletedByPersonAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IpLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, CancellationToken ct) => throw new NotSupportedException();
    }
}
