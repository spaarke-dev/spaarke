using FluentAssertions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Intake.DualPath;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.DualPath;

/// <summary>spaarke-rules-engine-r1 task 510 (FR-34): two independent paths for one Action agree (yellow, marked) or do not (red, both values), and nothing is ever green.</summary>
public sealed class DualPathVerifierTests
{
    private readonly DualPathVerifier _verifier = new();

    // ── Agreement ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "510: an agreeing feed and email give one yellow candidate marked 'dual-path agreed', citing both sources")]
    public void FeedAndEmail_Agree_GiveOneYellowMarkedCandidate()
    {
        var feed = Dp.Feed();
        var email = Dp.Email();

        var verdict = _verifier.Verify(feed, email);

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.Marker.Should().Be("dual-path agreed");
        verdict.Differences.Should().BeEmpty();
        verdict.EscalationNote.Should().BeNull();
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Yellow);
        verdict.Candidate.BandReasons.Should().BeEmpty();
        verdict.Candidate.Sources.Select(s => s.Channel).Should().BeEquivalentTo([CandidateChannel.OfficeFeed, CandidateChannel.Email]);
        verdict.Candidate.State.Should().Be(CandidateState.Pending);
        verdict.AuthoritativeSide.Channel.Should().Be(CandidateChannel.OfficeFeed);
        verdict.OtherSide.Channel.Should().Be(CandidateChannel.Email);
    }

    [Fact(DisplayName = "510: agreement is the deduper's merge, so a path that failed a post-check keeps the candidate red (agreement cannot lift it)")]
    public void Agreement_CannotLift_AFailedPostCheck()
    {
        var feed = Dp.Feed();
        var email = Dp.Email(failedChecks: ["stated-period-mismatch"]);

        var verdict = _verifier.Verify(feed, email);

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
        verdict.Candidate.BandReasons.Should().Contain(GateCodes.PostCheckFailed);
    }

    [Fact(DisplayName = "510: an email and its document (two readings from the same channel) that agree are one yellow candidate")]
    public void EmailAndDocument_Agree()
    {
        var verdict = _verifier.Verify(Dp.Email(signalRef: "mail-1"), Dp.Email(signalRef: "mail-1/attachment-2"));

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.Candidate.Sources.Should().HaveCount(2);
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Yellow);
    }

    [Fact(DisplayName = "510: the AI interpreter agreeing with the deterministic map keeps the deterministic resolution and is marked agreed")]
    public void Ai_Agreeing_WithTheMap_IsMarked()
    {
        var verdict = _verifier.Verify(Dp.Ai(), Dp.Email());

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.Marker.Should().Be(DualPathCodes.AgreedMarker);
        verdict.Candidate.Resolution.Method.Should().Be(ResolutionMethod.Title);
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Yellow);
    }

    [Fact(DisplayName = "510: a fact only one path extracted is not a disagreement")]
    public void AFact_OnlyOnePathHas_IsNotCompared()
    {
        var verdict = _verifier.Verify(Dp.Feed(), Dp.Email(facts: [Dp.Fact("responsePeriodDays", "90")]));

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.Candidate.Facts.Should().ContainSingle(f => f.Name == "responsePeriodDays");
    }

    // ── Disagreement ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "510: a 1-day office date difference is red with both dates shown, and the feed's date stands")]
    public void OneDayDateDifference_IsRed_WithBothValues()
    {
        var feed = Dp.Feed(Dp.Dec1);
        var email = Dp.Email(Dp.Dec2);

        var verdict = _verifier.Verify(feed, email);

        verdict.Outcome.Should().Be(DualPathOutcome.DateDiffers);
        verdict.Marker.Should().BeNull();
        verdict.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference("officeDate", "2026-12-01", "2026-12-02"));
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
        verdict.Candidate.BandReasons.Should().Contain([DualPathCodes.DateDiffers, GateCodes.FactsConflict]);
        verdict.Candidate.OfficeDate.Should().Be(Dp.Dec1);
        verdict.Candidate.Sources.Select(s => s.Channel).Should().BeEquivalentTo([CandidateChannel.OfficeFeed, CandidateChannel.Email]);
        // Both values travel on the candidate itself, as facts of one name.
        verdict.Candidate.Facts.Where(f => f.Name == "dualPath.officeDate").Select(f => f.Value).Should().BeEquivalentTo(["2026-12-01", "2026-12-02"]);
        CandidateDeduper.HasConflict(verdict.Candidate.Facts).Should().BeTrue();
    }

    [Fact(DisplayName = "510: paths that disagree about the right are red with both rights and an escalation note, and nothing else is compared")]
    public void RightDifference_IsRed_WithAnEscalationNote()
    {
        var feed = Dp.Feed(Dp.Dec1, right: Cand.Right);
        var email = Dp.Email(Dp.Dec2, code: "US.PAT.OA.FINAL.MAILED", right: Cand.OtherRight);

        var verdict = _verifier.Verify(feed, email);

        verdict.Outcome.Should().Be(DualPathOutcome.RightDiffers);
        verdict.EscalationNote.Should().Be(DualPathCodes.RightDiffersNote).And.NotBeNullOrWhiteSpace();
        verdict.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference("rightId", Cand.Right.ToString("D"), Cand.OtherRight.ToString("D")));
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
        verdict.Candidate.BandReasons.Should().Contain(DualPathCodes.RightDiffers);
        verdict.Candidate.RightId.Should().Be(Cand.Right, "the authoritative path's right stands; a person decides");
    }

    [Fact(DisplayName = "510: an escalation note appears for a right difference only")]
    public void TheEscalationNote_IsForTheRight_Only()
    {
        _verifier.Verify(Dp.Feed(Dp.Dec1), Dp.Email(Dp.Dec2)).EscalationNote.Should().BeNull();
        _verifier.Verify(Dp.Feed(), Dp.Email(code: "US.PAT.OA.FINAL.MAILED")).EscalationNote.Should().BeNull();
    }

    [Fact(DisplayName = "510: the AI interpreter reading another Action type than the deterministic map is red with both codes, and the map's code stands")]
    public void Ai_Disagreeing_WithTheMap_IsRed_AndTheMapStands()
    {
        var map = Dp.Email(code: "US.PAT.OA.NONFINAL.MAILED");
        var ai = Dp.Ai(code: "US.PAT.OA.FINAL.MAILED");

        var verdict = _verifier.Verify(ai, map);

        verdict.Outcome.Should().Be(DualPathOutcome.ActionDiffers);
        verdict.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference("actionTypeCode", "US.PAT.OA.NONFINAL.MAILED", "US.PAT.OA.FINAL.MAILED"));
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
        verdict.Candidate.Resolution.ActionTypeCode.Should().Be("US.PAT.OA.NONFINAL.MAILED", "the AI never overrides a deterministic reading");
        verdict.AuthoritativeSide.Method.Should().Be(ResolutionMethod.Title);
        verdict.OtherSide.Method.Should().Be(ResolutionMethod.Ai);
    }

    [Fact(DisplayName = "510: a fact both paths extracted with different values is red with both values")]
    public void ASharedFact_WithDifferentValues_IsRed()
    {
        var verdict = _verifier.Verify(
            Dp.Feed(facts: [Dp.Fact("responsePeriodDays", "90")]),
            Dp.Email(facts: [Dp.Fact("responsePeriodDays", "60")]));

        verdict.Outcome.Should().Be(DualPathOutcome.FactsDiffer);
        verdict.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference("fact:responsePeriodDays", "90", "60"));
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
        verdict.Candidate.BandReasons.Should().Contain([DualPathCodes.FactsDiffer, GateCodes.FactsConflict]);
        verdict.Candidate.Facts.Where(f => f.Name == "responsePeriodDays").Should().HaveCount(2);
    }

    [Fact(DisplayName = "510: '90' against '90 ' is a disagreement (exact comparison, as the deduper's), never Agreed with a red candidate")]
    public void ADifferenceInWhitespace_IsADisagreement_NotAgreedWithRed()
    {
        var feed = Dp.Feed(facts: [Dp.Fact("responsePeriodDays", "90")]);
        var email = Dp.Email(facts: [Dp.Fact("responsePeriodDays", "90 ")]);

        // The deduper itself calls these two values a conflict, so the verifier must not call them agreement.
        CandidateDeduper.Merge(feed, email).Candidate.BandReasons.Should().Contain(GateCodes.FactsConflict);

        var verdict = _verifier.Verify(feed, email);

        verdict.Outcome.Should().Be(DualPathOutcome.FactsDiffer);
        verdict.Marker.Should().BeNull();
        verdict.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference("fact:responsePeriodDays", "90", "90 "));
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact(DisplayName = "510: a fact name that differs only in whitespace is not the same fact (exact, as the deduper's)")]
    public void AFactName_DifferingInWhitespace_IsAnotherFact()
    {
        var verdict = _verifier.Verify(
            Dp.Feed(facts: [Dp.Fact("responsePeriodDays", "90")]),
            Dp.Email(facts: [Dp.Fact("responsePeriodDays ", "60")]));

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Yellow, "the deduper groups by exact name, so it sees no conflict either");
    }

    [Fact(DisplayName = "510: every difference is listed and the outcome is the first that applies (a date and a fact differing is a date difference)")]
    public void SeveralDifferences_AreAllListed_UnderTheFirstOutcome()
    {
        var verdict = _verifier.Verify(
            Dp.Feed(Dp.Dec1, facts: [Dp.Fact("responsePeriodDays", "90")]),
            Dp.Email(Dp.Dec2, facts: [Dp.Fact("responsePeriodDays", "60")]));

        verdict.Outcome.Should().Be(DualPathOutcome.DateDiffers);
        verdict.Differences.Select(d => d.Field).Should().BeEquivalentTo(["officeDate", "fact:responsePeriodDays"]);
        verdict.Candidate.BandReasons.Should().Contain([DualPathCodes.DateDiffers, DualPathCodes.FactsDiffer]);
    }

    [Fact(DisplayName = "510: the verdict does not depend on which candidate is passed first")]
    public void TheArgumentOrder_DoesNotMatter()
    {
        var feed = Dp.Feed(Dp.Dec1, id: Guid.Parse("51000000-0000-4000-8000-000000000001"));
        var email = Dp.Email(Dp.Dec2, id: Guid.Parse("51000000-0000-4000-8000-000000000002"));

        var forward = _verifier.Verify(feed, email);
        var backward = _verifier.Verify(email, feed);

        backward.Outcome.Should().Be(forward.Outcome);
        backward.Differences.Should().Equal(forward.Differences);
        backward.AuthoritativeSide.Should().Be(forward.AuthoritativeSide);
        backward.Candidate.Should().BeEquivalentTo(forward.Candidate);
    }

    [Fact(DisplayName = "510: two paths of equal authority are ordered by candidate id, so the order never depends on the arguments")]
    public void EqualAuthority_IsOrderedById()
    {
        var a = Dp.Email(Dp.Dec1, id: Guid.Parse("51000000-0000-4000-8000-000000000001"), signalRef: "m-a");
        var b = Dp.Email(Dp.Dec2, id: Guid.Parse("51000000-0000-4000-8000-000000000002"), signalRef: "m-b");

        var forward = _verifier.Verify(a, b);
        var backward = _verifier.Verify(b, a);

        forward.Candidate.Id.Should().Be(a.Id);
        backward.Candidate.Id.Should().Be(a.Id);
        backward.Candidate.Should().BeEquivalentTo(forward.Candidate);
    }

    // ── Red stays red ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "510: a red dual-path candidate is not lifted to yellow when a third agreeing signal merges into it (the conflict is a fact, and a fact conflict survives a merge)")]
    public void ARedCandidate_StaysRed_WhenAThirdSignalMergesIn()
    {
        var red = _verifier.Verify(Dp.Feed(Dp.Dec1), Dp.Email(Dp.Dec2)).Candidate;
        var third = Cand.Candidate(Cand.Signal(CandidateChannel.OfficeFeed, "feed-2", officeDate: Dp.Dec1));

        var merged = CandidateDeduper.Merge(red, third).Candidate;

        merged.Band.Should().Be(ConfidenceBand.Red);
        merged.BandReasons.Should().Contain(GateCodes.FactsConflict);
    }

    [Fact(DisplayName = "510: two red dual-path candidates are compared on what the sources extracted, not on the verifier's own conflict facts")]
    public void TheVerifiersOwnFacts_AreNotCompared()
    {
        var first = _verifier.Verify(Dp.Feed(Dp.Dec1, signalRef: "feed-1"), Dp.Email(Dp.Dec2, signalRef: "mail-1")).Candidate;
        var second = _verifier.Verify(Dp.Feed(Dp.Dec1, signalRef: "feed-2"), Dp.Email(Dp.Date3, signalRef: "mail-2")).Candidate;

        var verdict = _verifier.Verify(first, second);

        verdict.Differences.Should().NotContain(d => d.Field.Contains("dualPath."));
        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red, "both carry the surviving fact conflict");
    }

    // ── A candidate a person already handled ───────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "510: a handled (confirmed, corrected, dismissed) feed candidate is left as it is, and the conflicting pending email copy is the red candidate")]
    [InlineData(100000001)] // Confirmed (CandidateState is internal, so the stored option value is the parameter)
    [InlineData(100000002)] // Corrected
    [InlineData(100000004)] // Dismissed
    public void AHandledAuthoritativeCandidate_IsUntouched_AndThePendingCopyIsRed(int stored)
    {
        var handled = Dp.Feed(Dp.Dec1) with { State = (CandidateState)stored, ActionEventId = Guid.NewGuid() };
        var snapshot = handled with { };
        var late = Dp.Email(Dp.Dec2);

        foreach (var verdict in new[] { _verifier.Verify(late, handled), _verifier.Verify(handled, late) })
        {
            verdict.Outcome.Should().Be(DualPathOutcome.DateDiffers);
            verdict.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference("officeDate", "2026-12-01", "2026-12-02"));
            verdict.Candidate.Id.Should().Be(late.Id, "the red candidate is the pending reading");
            verdict.Candidate.State.Should().Be(CandidateState.Pending);
            verdict.Candidate.ActionEventId.Should().BeNull();
            verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
            verdict.Candidate.BandReasons.Should().Contain([DualPathCodes.DateDiffers, GateCodes.FactsConflict]);
            verdict.Candidate.Sources.Select(s => s.Channel).Should().BeEquivalentTo([CandidateChannel.Email, CandidateChannel.OfficeFeed], "it cites the handled reading's source too");
            verdict.Candidate.Facts.Where(f => f.Name == "dualPath.officeDate").Select(f => f.Value).Should().BeEquivalentTo(["2026-12-01", "2026-12-02"]);
            verdict.Candidate.OfficeDate.Should().Be(Dp.Dec2, "the pending reading's own key; the handled candidate keeps its own");
            handled.Should().Be(snapshot, "a handled candidate is never rewritten");
        }
    }

    [Theory(DisplayName = "510: a handled email candidate against a conflicting pending feed candidate: the feed one is the red candidate, the handled one is untouched")]
    [InlineData(100000001)]
    [InlineData(100000002)]
    [InlineData(100000004)]
    public void AHandledOtherCandidate_IsUntouched_AndThePendingAuthoritativeOneIsRed(int stored)
    {
        var handled = Dp.Email(Dp.Dec2) with { State = (CandidateState)stored, ActionEventId = Guid.NewGuid() };
        var snapshot = handled with { };
        var pending = Dp.Feed(Dp.Dec1, facts: [Dp.Fact("responsePeriodDays", "90")]);

        var verdict = _verifier.Verify(pending, handled);

        verdict.Outcome.Should().Be(DualPathOutcome.DateDiffers);
        verdict.Candidate.Id.Should().Be(pending.Id);
        verdict.Candidate.State.Should().Be(CandidateState.Pending);
        verdict.Candidate.Band.Should().Be(ConfidenceBand.Red);
        verdict.Candidate.Sources.Should().HaveCount(2);
        verdict.Candidate.Facts.Should().Contain(f => f.Name == "responsePeriodDays");
        CandidateDeduper.HasConflict(verdict.Candidate.Facts).Should().BeTrue();
        handled.Should().Be(snapshot);
    }

    [Fact(DisplayName = "510: when both candidates were already handled, the authoritative one is returned unchanged and the differences are on the verdict (known limit K)")]
    public void WhenBothAreHandled_TheAuthoritativeOneIsReturnedUnchanged_WithTheDifferences()
    {
        var feed = Dp.Feed(Dp.Dec1) with { State = CandidateState.Confirmed, ActionEventId = Guid.NewGuid() };
        var email = Dp.Email(Dp.Dec2) with { State = CandidateState.Dismissed };

        var verdict = _verifier.Verify(email, feed);

        verdict.Outcome.Should().Be(DualPathOutcome.DateDiffers);
        verdict.Differences.Should().ContainSingle().Which.Should().Be(new DualPathDifference("officeDate", "2026-12-01", "2026-12-02"));
        verdict.Candidate.Should().Be(feed);
        verdict.Marker.Should().BeNull();
    }

    [Fact(DisplayName = "510: an agreeing copy of a handled candidate only adds its source")]
    public void ATerminalCandidate_OnlyGainsTheSource_OnAgreement()
    {
        var handled = Dp.Feed(Dp.Dec1) with { State = CandidateState.Confirmed, ActionEventId = Guid.NewGuid() };

        var verdict = _verifier.Verify(handled, Dp.Email());

        verdict.Outcome.Should().Be(DualPathOutcome.Agreed);
        verdict.Candidate.State.Should().Be(CandidateState.Confirmed);
        verdict.Candidate.ActionEventId.Should().Be(handled.ActionEventId);
        verdict.Candidate.Sources.Should().HaveCount(2);
    }

    // ── Inputs ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "510: a candidate cannot be verified against itself")]
    public void TheSameCandidate_IsRefused()
    {
        var feed = Dp.Feed();

        var act = () => _verifier.Verify(feed, feed with { Version = 2 });

        act.Should().Throw<ArgumentException>();
    }

    [Fact(DisplayName = "510: a candidate with no source is refused")]
    public void ACandidate_WithNoSource_IsRefused()
    {
        var act = () => _verifier.Verify(Dp.Feed(), Dp.Email() with { Sources = [] });

        act.Should().Throw<ArgumentException>();
    }

    // ── Never green ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "510: no path yields green (swept over every combination of channel, method, band, date, right, code and fact)")]
    public void NoPath_YieldsGreen()
    {
        var channels = Enum.GetValues<CandidateChannel>();
        var methods = Enum.GetValues<ResolutionMethod>();
        var dates = new[] { Dp.Dec1, Dp.Dec2 };
        var rights = new[] { Cand.Right, Cand.OtherRight };
        var codes = new[] { Cand.Code, "US.PAT.OA.FINAL.MAILED" };
        var trusts = new SignalMapTrust?[] { SignalMapTrust.Green, SignalMapTrust.Yellow, SignalMapTrust.Red, null };
        var periods = new[] { "90", "60" };
        var checkedPairs = 0;

        var handledStates = new[] { CandidateState.Confirmed, CandidateState.Corrected, CandidateState.Dismissed };
        var firsts = new List<DocketCandidate>();
        foreach (var channel in channels)
            foreach (var method in methods)
                foreach (var trust in trusts)
                    foreach (var date in dates)
                        foreach (var right in rights)
                            foreach (var code in codes)
                                foreach (var period in periods)
                                {
                                    var signal = Cand.Signal(channel, $"s-{firsts.Count}", method, trust, right, code, date,
                                        confidence: method == ResolutionMethod.Ai ? 0.95 : null, threshold: method == ResolutionMethod.Ai ? 0.9 : null,
                                        facts: [Dp.Fact("responsePeriodDays", period)]);
                                    firsts.Add(Cand.Candidate(signal));
                                }

        // Every candidate against 25 others spread across the whole set (a stride, so every channel, method, date, right and code meets the others).
        for (var i = 0; i < firsts.Count; i++)
            for (var k = 1; k <= 25; k++)
            {
                var a = firsts[i];
                var b = firsts[(i + (k * 37)) % firsts.Count];

                // Spread the handled states over the pairs: neither handled, the first, the second, or both.
                var aHandled = (i + k) % 4 is 1 or 3;
                var bHandled = (i + k) % 4 is 2 or 3;
                if (aHandled)
                    a = a with { State = handledStates[(i + k) % handledStates.Length], ActionEventId = Guid.NewGuid() };
                if (bHandled)
                    b = b with { State = handledStates[(i + 2 * k) % handledStates.Length], ActionEventId = Guid.NewGuid() };

                var verdict = _verifier.Verify(a, b);
                checkedPairs++;

                verdict.Candidate.Band.Should().BeOneOf(ConfidenceBand.Yellow, ConfidenceBand.Red);
                ((int)verdict.Candidate.Band).Should().NotBe(100000000, "the stored Green option value is never used");
                if (verdict.Outcome == DualPathOutcome.Agreed)
                {
                    verdict.Marker.Should().Be(DualPathCodes.AgreedMarker);
                }
                else if (aHandled && bHandled)
                {
                    // Known limit K: both were handled; the authoritative one stands unchanged and the differences are on the verdict.
                    verdict.Candidate.IsTerminal.Should().BeTrue();
                    verdict.Candidate.Should().Match<DocketCandidate>(c => c == a || c == b);
                    verdict.Differences.Should().NotBeEmpty();
                }
                else
                {
                    // Any disagreement, with one reading handled or none: a red candidate exists, and it is a pending one (a handled one is never rewritten).
                    verdict.Candidate.Band.Should().Be(ConfidenceBand.Red, "any disagreement is red");
                    verdict.Candidate.IsTerminal.Should().BeFalse("the red candidate is never a handled one");
                    verdict.Candidate.BandReasons.Should().Contain(GateCodes.FactsConflict);
                    CandidateDeduper.HasConflict(verdict.Candidate.Facts).Should().BeTrue();
                }
            }

        checkedPairs.Should().BeGreaterThan(10_000);
        Enum.GetNames<ConfidenceBand>().Should().NotContain("Green");
    }

    [Fact(DisplayName = "510: every reason code fits the 50-character error-code column")]
    public void TheCodes_Fit()
    {
        DualPathCodes.All.Should().OnlyContain(c => c.Length <= 50);
        DualPathCodes.RightDiffersNote.Should().NotContainAny(Cand.Right.ToString("D"), Cand.Code);
    }
}
