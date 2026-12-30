using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Connectors;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

// Task 500b: an office event that joins a decided candidate, by the real poller and intake over the real store. Numbers are invented.
public sealed partial class CandidateNoticeTests
{
    private const string Feed = "test-feed";
    private const string EarlierNumber = "99000001";
    private const string Number = "99990001";

    private static readonly OfficeEvent Joining = new("ABC", Cand.OfficeDate);
    private static readonly OfficeEvent Another = new("ABC", Cand.OfficeDate.AddDays(1));

    private readonly ConnectorCursorStore _cursors = new(FeedWorld.NewCache());
    private readonly ListLogger<ConnectorPoller> _pollerLog = new();

    private static WatchedAsset Asset(string number = Number) => new(Cand.Right, number, ContentIpType.Patent, "UTIL", false);

    private static string RefOf(string number, OfficeEvent officeEvent) => $"{Feed}:{Asset(number).FeedKey}:{officeEvent.Key}";

    private DateOnly Today => DateOnly.FromDateTime(_world.Clock.GetUtcNow().UtcDateTime);

    /// <summary>A candidate the person dismissed on the event of the earlier number, two days ago, with its closed entry; and one that waits for the other event.</summary>
    private async Task<DocketCandidate> DecidedAsync(Func<DocketCandidate, DocketCandidate>? change = null, bool entry = true)
    {
        var candidate = Cand.Candidate(Cand.Signal(signalRef: RefOf(EarlierNumber, Joining))) with
        {
            State = CandidateState.Dismissed,
            DispositionedBy = Cand.Person,
            DispositionedAt = _world.Clock.GetUtcNow().AddDays(-2),
            OwnerId = Cand.Reviewer,
        };
        candidate = _world.Seed(change?.Invoke(candidate) ?? candidate);
        if (entry)
            await _world.RegisterAsync(candidate.Id, candidate.RightId, open: false);
        _world.Seed(Cand.Candidate(Cand.Signal(signalRef: "mail-1", channel: CandidateChannel.Email, officeDate: Another.Date)));
        return candidate;
    }

    private Task<ConnectorPollSummary> PollAsync(ICandidateStore? store = null) =>
        new ConnectorPoller(_cursors, new CandidateIntake(store ?? _world.Store(), NullLogger<CandidateIntake>.Instance), Notifier(), _world.Clock, _pollerLog).RunAsync(
            Feed, [Asset()], _ => Task.FromResult<string?>(null),
            (_, _) => Task.FromResult(new ConnectorFetch(ConnectorFetchState.Ok, [Joining, Another])),
            (_, _) => Task.FromResult(true),
            (asset, officeEvent, source) => new CandidateSignal
            {
                Source = source,
                RightId = asset.RightId,
                Resolution = new CandidateResolution(Cand.Code, ResolutionMethod.Code),
                OfficeDate = officeEvent.Date,
            },
            new ConnectorLimits(100, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60), 183, 3, TimeSpan.FromMinutes(30)), default);

    private async Task<IReadOnlyList<string>?> SeenAsync() => (await _cursors.ReadAsync(Feed, Asset(), default))?.Seen;

    /// <summary>Neither the event nor a number is in a log line or an outbox row.</summary>
    private void NothingNamesTheEvent()
    {
        string[] secrets = [Joining.Key, "20261201", Number, EarlierNumber, Asset().NumberHash, Asset(EarlierNumber).NumberHash];
        var written = _log.Lines.Concat(_pollerLog.Lines).Concat(_world.Outbox.SelectMany(o => o.Attributes.Values.Select(v => $"{v}"))).ToList();
        written.Should().NotContain(line => secrets.Any(s => line.Contains(s, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact(DisplayName = "500b must-fire: an office event that joins a decided candidate is told to who decided it and to the reviewer, once, and then it is seen")]
    public async Task AJoinedEvent_IsTold_ThenSeen()
    {
        await DecidedAsync();

        var run = await PollAsync();

        (run.Merged, run.DecidedForEarlierNumber, run.NobodyTold).Should().Be((2, 1, 0));
        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer);
        OnlyRightAndKind("candidate-event-joined");
        (await SeenAsync()).Should().BeEquivalentTo(Joining.Key, Another.Key);
        NothingNamesTheEvent();

        (await PollAsync()).Success.Should().BeTrue();
        _world.OutboxLookups.Should().Be(4, "a lookup by this class and one by the delivery for each person, in the first run only");
    }

    [Fact(DisplayName = "500b must-fire: while a fault keeps anybody from being told the event stays unseen, the right's other event and its cursor go on, and the next poll, which finds it unchanged, tells")]
    public async Task AFault_LeavesTheEventToTheNextPoll()
    {
        var candidate = await DecidedAsync();
        _world.OutboxFaults.UnionWith([Cand.Person, Cand.Reviewer]);

        await PollAsync();

        _world.Outbox.Should().BeEmpty();
        (await SeenAsync()).Should().Equal(Another.Key);
        _pollerLog.Lines.Should().ContainSingle(l => l.Contains("nobody was told yet", StringComparison.Ordinal)).Which.Should().Contain(candidate.Id.ToString());
        (await _world.Store().FindAsync(candidate.Id, default))!.Sources.Should().HaveCount(2, "it has joined");
        _world.EntryOf(candidate.Id)!.EventNotTold.Should().BeFalse("a fault is no answer");

        var again = await PollAsync();
        (again.Unchanged, again.DecidedForEarlierNumber, again.NobodyTold, again.Success).Should().Be((1, 1, 1, false));

        _world.OutboxFaults.Clear();
        _world.Clock.Advance(TimeSpan.FromDays(3));
        var told = await PollAsync();
        (told.Unchanged, told.DecidedForEarlierNumber, told.NobodyTold, told.Success).Should().Be((1, 0, 0, true));
        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer);
        (await SeenAsync()).Should().BeEquivalentTo(Joining.Key, Another.Key);

        (await PollAsync()).Unchanged.Should().Be(0);
        _world.Outbox.Should().HaveCount(2);
        NothingNamesTheEvent();
    }

    [Fact(DisplayName = "500b must-fire: one person who was told is enough for the event to be seen, whatever is not known of the other")]
    public async Task OneWhoWasTold_IsEnough()
    {
        await DecidedAsync();
        _world.OutboxFaults.Add(Cand.Person);

        await PollAsync();

        _world.Told.Should().Equal(Cand.Reviewer);
        (await SeenAsync()).Should().Contain(Joining.Key);
    }

    [Theory(DisplayName = "502 must-not-fire: a person who may not read the right is not told of a joined event, the other one is")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APersonWhoMayNotReadTheRight_IsNotToldOfAJoinedEvent(bool isTheReviewer)
    {
        var (kept, told) = isTheReviewer ? (Cand.Reviewer, Cand.Person) : (Cand.Person, Cand.Reviewer);
        _access.ReadableUsers.Remove(kept);
        await DecidedAsync();

        (await PollAsync()).NobodyTold.Should().Be(0);

        _world.Told.Should().Equal(told);
        _world.Outbox.SelectMany(o => o.Attributes.Values).Should().NotContain(v => $"{v}".Contains(kept.ToString()));
        (await SeenAsync()).Should().Contain(Joining.Key);
    }

    [Theory(DisplayName = "500b must-fire: when nobody can be told the event is seen only once its register entry says so; without an entry, or while the write fails, it stays unseen")]
    [InlineData("written", true)]
    [InlineData("no entry", false)]
    [InlineData("the write fails", false)]
    public async Task WhenNobodyCanBeTold_TheRegisterSaysSo(string how, bool seen)
    {
        _access.ReadableUsers.Clear();
        var candidate = await DecidedAsync(entry: how != "no entry");
        if (how == "the write fails")
            _world.UnwritableEntries.Add(candidate.Id);

        await PollAsync();

        _world.Outbox.Should().BeEmpty();
        ((await SeenAsync())!.Contains(Joining.Key), (await SeenAsync())!.Contains(Another.Key)).Should().Be((seen, true));
        (_world.EntryOf(candidate.Id)?.EventNotTold == true).Should().Be(seen);

        if (how == "no entry")
            await _world.RegisterAsync(candidate.Id, candidate.RightId, open: false);
        _world.UnwritableEntries.Clear();
        (await PollAsync()).Success.Should().BeTrue();

        (await SeenAsync()).Should().Contain(Joining.Key);
        (await _world.Store().CasesAsync(default)).Cases.Should().Equal(new CandidateCase(candidate.Id, CandidateCaseKind.EventNotTold, null, candidate.RightId));
    }

    [Theory(DisplayName = "500b: an event the candidate already cites is told when it joined on the day of the decision or later, and not when the person had it before them")]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task AnEventFromBeforeTheDecision_IsNotTold(int daysAfter, bool told)
    {
        await DecidedAsync(c => c with
        {
            Sources = [.. c.Sources, new CandidateSource(CandidateChannel.OfficeFeed, RefOf(Number, Joining), Today.AddDays(-2 + daysAfter))],
        });

        var run = await PollAsync();

        (run.Unchanged, run.DecidedForEarlierNumber).Should().Be((1, 0));
        _world.Told.Should().Equal(told ? [Cand.Person, Cand.Reviewer] : []);
        (await SeenAsync()).Should().Contain(Joining.Key);
    }

    [Fact(DisplayName = "500b must-not-fire: a corrected candidate that waits for a person again is not decided: nobody is told, and the event is seen")]
    public async Task ACandidateThatWaitsAgain_IsNotReported()
    {
        await DecidedAsync(c => c with
        {
            State = CandidateState.Pending,
            DispositionedBy = null,
            DispositionedAt = null,
            OfficeDate = c.OfficeDate.AddDays(-1),
            Original = c with { State = CandidateState.Pending, DispositionedBy = null, DispositionedAt = null, OwnerId = null },
        });

        (await PollAsync()).DecidedForEarlierNumber.Should().Be(1);

        _world.Outbox.Should().BeEmpty();
        (await SeenAsync()).Should().Contain(Joining.Key);
    }

    [Theory(DisplayName = "500b must-not-fire: with the setting off no case arises and nobody is told")]
    [InlineData("false", 0)]
    [InlineData("true", 2)]
    public async Task WithTheSettingOff_NobodyIsTold(string on, int notices)
    {
        await DecidedAsync();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("Rules:DocketCandidates:Enabled", on)]).Build());
        Sprk.Bff.Api.Infrastructure.DI.RulesModule.AddRulesModule(services);
        services.AddScoped(_ => _world.Store());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        await PollAsync(scope.ServiceProvider.GetRequiredService<ICandidateStore>());

        _world.Outbox.Should().HaveCount(notices);
    }
}
