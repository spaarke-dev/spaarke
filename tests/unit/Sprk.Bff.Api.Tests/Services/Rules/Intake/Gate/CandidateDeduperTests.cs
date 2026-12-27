using FluentAssertions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>spaarke-rules-engine-r1 task 500 (design 9.0 step 4): one event from two channels is one candidate. The key is right + Action type code + office date.</summary>
public sealed class CandidateDeduperTests
{
    private static DocketCandidate Merged(CandidateSignal first, CandidateSignal second)
    {
        var a = Cand.Candidate(first);
        var b = Cand.Candidate(second);
        return CandidateDeduper.Merge(a, b).Candidate;
    }

    [Fact(DisplayName = "500: a feed candidate and an email candidate for the same right, code and date merge into one that cites both sources")]
    public void FeedAndEmail_MergeIntoOneCandidateCitingBoth()
    {
        var feed = Cand.Candidate(Cand.Signal(CandidateChannel.OfficeFeed, "odp-77"));
        var email = Cand.Candidate(Cand.Signal(CandidateChannel.Email, "comm-9", trust: SignalMapTrust.Yellow));

        var merge = CandidateDeduper.Merge(feed, email);

        merge.Changed.Should().BeTrue();
        merge.Candidate.Id.Should().Be(feed.Id, "the first candidate stands");
        merge.Candidate.Sources.Select(s => (s.Channel, s.SignalRef)).Should().Equal(
            (CandidateChannel.OfficeFeed, "odp-77"), (CandidateChannel.Email, "comm-9"));
        merge.Candidate.Band.Should().Be(ConfidenceBand.Yellow);
    }

    [Fact(DisplayName = "500: the key is right + Action type code + office date; any one differing is a different candidate")]
    public void Key_IsRightCodeAndOfficeDate()
    {
        var key = Cand.Candidate().Key;

        key.Should().Be(new CandidateKey(Cand.Right, Cand.Code, Cand.OfficeDate));
        Cand.Candidate(Cand.Signal(right: Cand.OtherRight)).Key.Should().NotBe(key);
        Cand.Candidate(Cand.Signal(code: "US.PAT.OA.FINAL.MAILED")).Key.Should().NotBe(key);
        Cand.Candidate(Cand.Signal(officeDate: Cand.OfficeDate.AddDays(1))).Key.Should().NotBe(key);
        key.ToClaimKey().Should().Be("cand:50000000000040008000000000000001:US.PAT.OA.NONFINAL.MAILED:20261201").And.HaveLength(key.ToClaimKey().Length);
        key.ToClaimKey().Length.Should().BeLessThanOrEqualTo(200);

        var act = () => CandidateDeduper.Merge(Cand.Candidate(), Cand.Candidate(Cand.Signal(right: Cand.OtherRight)));
        act.Should().Throw<ArgumentException>("only candidates with one key merge");
    }

    [Fact(DisplayName = "500: the same source twice (a re-poll) changes nothing")]
    public void SameSourceTwice_IsUnchanged()
    {
        var first = Cand.Candidate(Cand.Signal(signalRef: "odp-1", facts: [Cand.Fact("responsePeriodDays", "90")]));
        var again = Cand.Candidate(Cand.Signal(signalRef: "odp-1", facts: [Cand.Fact("responsePeriodDays", "90")]));

        var merge = CandidateDeduper.Merge(first, again);

        merge.Changed.Should().BeFalse();
        merge.Candidate.Should().BeSameAs(first);
    }

    [Fact(DisplayName = "500: two sources that agree corroborate: a red weak-match copy is lifted by a yellow exact copy")]
    public void Corroboration_LiftsASoftRedToYellow()
    {
        var weak = Cand.Signal(CandidateChannel.Email, "comm-1", trust: SignalMapTrust.Yellow, match: RightMatch.Weak);
        var feed = Cand.Signal(CandidateChannel.OfficeFeed, "odp-1");

        var merged = Merged(weak, feed);

        merged.Band.Should().Be(ConfidenceBand.Yellow);
        merged.BandReasons.Should().BeEmpty();
        merged.RightMatch.Should().Be(RightMatch.Exact);
    }

    [Fact(DisplayName = "500: a failed post-check or a conflict between sources stays red whatever the other source says")]
    public void HardRed_SurvivesAMerge()
    {
        var failed = Cand.Signal(CandidateChannel.Email, "comm-1", failedChecks: ["rules.check.stage"]);
        var feed = Cand.Signal(CandidateChannel.OfficeFeed, "odp-1");

        var merged = Merged(failed, feed);

        merged.Band.Should().Be(ConfidenceBand.Red);
        merged.BandReasons.Should().Equal(GateCodes.PostCheckFailed);
        CandidateDeduper.Merge(merged, Cand.Candidate(Cand.Signal(CandidateChannel.OfficeFeed, "odp-2"))).Candidate.Band
            .Should().Be(ConfidenceBand.Red, "a later agreeing source does not lift a failed check");
    }

    [Fact(DisplayName = "500: two sources that disagree on a fact make the candidate red, naming the conflict, and keep both values")]
    public void ConflictingFacts_ForceRed()
    {
        var merged = Merged(
            Cand.Signal(CandidateChannel.OfficeFeed, "odp-1", facts: [Cand.Fact("responsePeriodDays", "90")]),
            Cand.Signal(CandidateChannel.Email, "comm-1", trust: SignalMapTrust.Yellow, facts: [Cand.Fact("responsePeriodDays", "60")]));

        merged.Band.Should().Be(ConfidenceBand.Red);
        merged.BandReasons.Should().Equal(GateCodes.FactsConflict);
        merged.Facts.Select(f => f.Value).Should().Equal("90", "60");
    }

    [Fact(DisplayName = "500: a conflict inside one signal's own facts is red from the start")]
    public void ConflictInsideOneSignal_IsRed()
    {
        var candidate = Cand.Candidate(Cand.Signal(facts: [Cand.Fact("a", "1"), Cand.Fact("a", "2")]));

        candidate.Band.Should().Be(ConfidenceBand.Red);
        candidate.BandReasons.Should().Contain(GateCodes.FactsConflict);
    }

    [Fact(DisplayName = "500: the stronger resolution method wins on merge (code beats AI), the code is the same")]
    public void StrongerMethodWins()
    {
        var ai = Cand.Signal(CandidateChannel.Email, "comm-1", method: ResolutionMethod.Ai, trust: null, confidence: 0.99, threshold: 0.95);
        var feed = Cand.Signal(CandidateChannel.OfficeFeed, "odp-1");

        Merged(ai, feed).Resolution.Method.Should().Be(ResolutionMethod.Code);
        Merged(feed, ai).Resolution.Method.Should().Be(ResolutionMethod.Code);
    }

    [Fact(DisplayName = "500: a confirmed candidate only gains sources: a late copy never reopens it or changes its band")]
    public void TerminalCandidate_OnlyGainsSources()
    {
        var done = Cand.Candidate() with { State = CandidateState.Confirmed, ActionEventId = Guid.NewGuid() };
        var late = Cand.Candidate(Cand.Signal(CandidateChannel.Email, "comm-late", trust: SignalMapTrust.Red, facts: [Cand.Fact("x", "1")]));

        var merge = CandidateDeduper.Merge(done, late);

        merge.Changed.Should().BeTrue();
        merge.Candidate.State.Should().Be(CandidateState.Confirmed);
        merge.Candidate.Band.Should().Be(done.Band);
        merge.Candidate.Facts.Should().BeEmpty();
        merge.Candidate.Sources.Should().HaveCount(2);
    }

    [Theory(DisplayName = "500b must-fire: a signal whose code differs only in case merges, as the store finds it, and the code stays as it was first written")]
    [InlineData(false)]
    [InlineData(true)]
    public void ACodeInAnotherCase_Merges(bool terminal)
    {
        var existing = Cand.Candidate(Cand.Signal(CandidateChannel.Email, "comm-1", method: ResolutionMethod.Title));
        if (terminal)
            existing = existing with { State = CandidateState.Confirmed, ActionEventId = Guid.NewGuid() };

        var merge = CandidateDeduper.Merge(existing, Cand.Candidate(Cand.Signal(code: Cand.Code.ToLowerInvariant())));

        merge.Candidate.Sources.Should().HaveCount(2);
        merge.Candidate.Resolution.ActionTypeCode.Should().Be(Cand.Code);
        merge.Candidate.Resolution.Method.Should().Be(terminal ? ResolutionMethod.Title : ResolutionMethod.Code);
        merge.Candidate.Key.ToClaimKey().Should().Be(existing.Key.ToClaimKey());
    }

    [Fact(DisplayName = "500: a late copy under the ORIGINAL key of a corrected candidate merges into it (sources only)")]
    public void LateCopyOfTheOriginalKey_MergesIntoTheCorrectedCandidate()
    {
        var original = Cand.Candidate();
        var corrected = original with
        {
            Resolution = original.Resolution with { ActionTypeCode = "US.PAT.OA.FINAL.MAILED" },
            Original = original with { Plan = null },
            State = CandidateState.Corrected,
        };

        var merge = CandidateDeduper.Merge(corrected, Cand.Candidate(Cand.Signal(CandidateChannel.Email, "comm-2")));

        merge.Candidate.Resolution.ActionTypeCode.Should().Be("US.PAT.OA.FINAL.MAILED");
        merge.Candidate.Sources.Should().HaveCount(2);
    }
}
