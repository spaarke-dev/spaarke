using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>spaarke-rules-engine-r1 task 500 (FR-28): every channel enters one door; the gate grades, the deduper merges, the store keeps one candidate per key.</summary>
public sealed class CandidateIntakeTests
{
    private readonly InMemoryCandidateStore _store = new();

    private CandidateIntake Intake() => new(_store, NullLogger<CandidateIntake>.Instance);

    [Fact(DisplayName = "500: a feed signal and an email signal for one event end as ONE stored candidate citing both sources")]
    public async Task FeedThenEmail_IsOneCandidateWithTwoSources()
    {
        var intake = Intake();

        var first = await intake.SubmitAsync(Cand.Signal(CandidateChannel.OfficeFeed, "odp-1"), CancellationToken.None);
        var second = await intake.SubmitAsync(Cand.Signal(CandidateChannel.Email, "comm-1", trust: SignalMapTrust.Yellow), CancellationToken.None);

        first.State.Should().Be(IntakeState.Created);
        second.State.Should().Be(IntakeState.Merged);
        _store.All.Should().ContainSingle();
        _store.All[0].Id.Should().Be(first.Candidate!.Id);
        _store.All[0].Sources.Select(s => s.Channel).Should().Equal(CandidateChannel.OfficeFeed, CandidateChannel.Email);
        _store.All[0].Band.Should().Be(ConfidenceBand.Yellow);
    }

    [Fact(DisplayName = "500b must-fire: the log names a candidate from an office feed one way, whatever is stored; must-not-fire: one from mail with its band")]
    public async Task TheLog_NamesAFeedCandidateOneWay()
    {
        static async Task<List<string>> LinesAsync(CandidateChannel channel, RightMatch match, SignalMapTrust trust)
        {
            var log = new ListLogger<CandidateIntake>();
            var store = new InMemoryCandidateStore();
            var intake = new CandidateIntake(store, log);
            await intake.SubmitAsync(Cand.Signal(channel, "a", match: match, trust: trust), CancellationToken.None);
            await intake.SubmitAsync(Cand.Signal(channel, "b", match: match, trust: trust), CancellationToken.None);
            return log.Lines.Select(line => line.Replace(store.All.Single().Id.ToString(), "{id}", StringComparison.Ordinal)).ToList();
        }

        var weak = await LinesAsync(CandidateChannel.OfficeFeed, RightMatch.Weak, SignalMapTrust.Green);

        weak.Should().HaveCount(2).And.OnlyContain(line => line.Contains("{id}", StringComparison.Ordinal));
        (await LinesAsync(CandidateChannel.OfficeFeed, RightMatch.Exact, SignalMapTrust.Red)).Should().Equal(weak);
        (await LinesAsync(CandidateChannel.OfficeFeed, RightMatch.Exact, SignalMapTrust.Green)).Should().Equal(weak);
        (await LinesAsync(CandidateChannel.Email, RightMatch.Exact, SignalMapTrust.Green)).Should().OnlyContain(line => line.Contains("band Yellow", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "500: re-polling the same source writes nothing")]
    public async Task SameSourceAgain_WritesNothing()
    {
        var intake = Intake();
        await intake.SubmitAsync(Cand.Signal(signalRef: "odp-1"), CancellationToken.None);

        var again = await intake.SubmitAsync(Cand.Signal(signalRef: "odp-1"), CancellationToken.None);

        again.State.Should().Be(IntakeState.Unchanged);
        _store.Creates.Should().Be(1);
        _store.Replaces.Should().Be(0);
    }

    [Fact(DisplayName = "500: two channels racing to create one key: one creates, the other reads the holder and merges (no second candidate)")]
    public async Task RaceOnTheKey_EndsInOneCandidate()
    {
        var raced = false;
        _store.BeforeCreate = store =>
        {
            if (raced)
                return;
            raced = true;
            store.Put(Cand.Candidate(Cand.Signal(CandidateChannel.Email, "comm-winner", trust: SignalMapTrust.Yellow)) with { Version = 1 });
        };

        var result = await Intake().SubmitAsync(Cand.Signal(CandidateChannel.OfficeFeed, "odp-1"), CancellationToken.None);

        result.State.Should().Be(IntakeState.Merged);
        _store.All.Should().ContainSingle().Which.Sources.Should().HaveCount(2);
    }

    [Fact(DisplayName = "500: a stale replace re-reads and merges again instead of overwriting")]
    public async Task StaleReplace_ReReadsAndMerges()
    {
        var intake = Intake();
        var created = await intake.SubmitAsync(Cand.Signal(CandidateChannel.OfficeFeed, "odp-1"), CancellationToken.None);
        var bumped = false;
        _store.BeforeReplace = store =>
        {
            if (bumped)
                return;
            bumped = true;
            store.Mutate(created.Candidate!.Id, c => c with { Facts = [Cand.Fact("late", "1")] });
        };

        var result = await intake.SubmitAsync(Cand.Signal(CandidateChannel.Email, "comm-1", trust: SignalMapTrust.Yellow), CancellationToken.None);

        result.State.Should().Be(IntakeState.Merged);
        _store.All.Should().ContainSingle();
        _store.All[0].Facts.Should().ContainSingle(f => f.Name == "late", "the concurrent change is kept");
        _store.All[0].Sources.Should().HaveCount(2);
    }

    [Fact(DisplayName = "500: an AI-only signal below its threshold is stored red, one at the threshold yellow; neither is ever green")]
    public async Task AiSignals_AreGatedOnTheThreshold()
    {
        var intake = Intake();

        var low = await intake.SubmitAsync(Cand.Signal(method: ResolutionMethod.Ai, trust: null, confidence: 0.80, threshold: 0.99, code: "US.PAT.NOA.MAILED", signalRef: "c1"), CancellationToken.None);
        var high = await intake.SubmitAsync(Cand.Signal(method: ResolutionMethod.Ai, trust: null, confidence: 0.995, threshold: 0.99, code: "US.PAT.OA.FINAL.MAILED", signalRef: "c2"), CancellationToken.None);

        low.Candidate!.Band.Should().Be(ConfidenceBand.Red);
        high.Candidate!.Band.Should().Be(ConfidenceBand.Yellow);
    }

    [Fact(DisplayName = "500: an invalid signal is refused with a code and stores nothing")]
    public async Task InvalidSignal_IsRefused()
    {
        var intake = Intake();
        CandidateSignal[] bad =
        [
            Cand.Signal(right: Guid.Empty),
            Cand.Signal(code: "not a code!"),
            Cand.Signal(code: ""),
            Cand.Signal(signalRef: " "),
            Cand.Signal(facts: [new ExtractedFact("", "v")]),
            Cand.Signal(facts: [new ExtractedFact("a", "v", new GroundingSpan("doc", -1, 3))]),
        ];

        foreach (var signal in bad)
        {
            var result = await intake.SubmitAsync(signal, CancellationToken.None);
            result.State.Should().Be(IntakeState.Refused);
            result.Code.Should().Be(GateCodes.CandidateInvalid);
        }

        _store.Creates.Should().Be(0);
    }

    [Fact(DisplayName = "500: a payload that would not fit is refused whole (nothing stored, nothing truncated)")]
    public async Task OversizePayload_IsRefused()
    {
        var facts = new[] { new ExtractedFact("a", new string('y', CandidatePayload.MaxLength + 1)) };

        var result = await Intake().SubmitAsync(Cand.Signal(facts: facts), CancellationToken.None);

        result.State.Should().Be(IntakeState.Refused);
        result.Code.Should().Be(GateCodes.PayloadTooLarge);
        _store.Creates.Should().Be(0);
    }

    [Fact(DisplayName = "500: with the default (Null Object) store the intake answers unavailable and writes nothing")]
    public async Task UnavailableStore_FailsClosed()
    {
        var intake = new CandidateIntake(new UnavailableCandidateStore(), NullLogger<CandidateIntake>.Instance);

        var result = await intake.SubmitAsync(Cand.Signal(), CancellationToken.None);

        result.State.Should().Be(IntakeState.Unavailable);
        result.Code.Should().Be(GateCodes.Unavailable);
    }
}
