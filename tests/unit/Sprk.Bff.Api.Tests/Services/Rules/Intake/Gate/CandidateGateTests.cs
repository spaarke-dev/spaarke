using FluentAssertions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>
/// spaarke-rules-engine-r1 task 500 (FR-28, FR-33; design 9, 9.0, 9.0a): the gate. In R1 no channel and no AI result is ever green; a
/// feed or email path is at most yellow; an AI-only resolution is yellow at the Action type's high threshold and red below it.
/// </summary>
public sealed class CandidateGateTests
{
    [Fact(DisplayName = "500: the R1 band enum has no Green member (the type enforces it; names, values and the stored Green option are checked by reflection)")]
    public void ConfidenceBand_HasNoGreenMember()
    {
        Enum.GetNames<ConfidenceBand>().Should().BeEquivalentTo(["Yellow", "Red"]);
        Enum.GetNames<ConfidenceBand>().Should().NotContain(n => n.Contains("Green", StringComparison.OrdinalIgnoreCase) || n.Contains("Auto", StringComparison.OrdinalIgnoreCase));
        Enum.GetValues<ConfidenceBand>().Cast<int>().Should().NotContain((int)EngineConfidenceBand.Green, "the stored Green option value must stay unused");
        Enum.IsDefined(typeof(ConfidenceBand), (int)EngineConfidenceBand.Green).Should().BeFalse();
    }

    [Fact(DisplayName = "500: no channel input can name a band, and every band a candidate or gate decision carries is the green-less enum")]
    public void NoInputCanSetABand_AndEveryOutputBandIsTheGreenLessEnum()
    {
        typeof(CandidateSignal).GetProperties().Select(p => p.Name).Should().NotContain(n => n.Contains("Band", StringComparison.Ordinal));
        typeof(GateDecision).GetProperty(nameof(GateDecision.Band))!.PropertyType.Should().Be<ConfidenceBand>();
        typeof(DocketCandidate).GetProperty(nameof(DocketCandidate.Band))!.PropertyType.Should().Be<ConfidenceBand>();
        typeof(CandidateCorrectionRequest).GetProperties().Select(p => p.Name).Should().NotContain(n => n.Contains("Band", StringComparison.Ordinal));

        // Sweep the whole input space the gate sees: nothing it returns is the Green option value.
        foreach (var channel in Enum.GetValues<CandidateChannel>())
            foreach (var method in Enum.GetValues<ResolutionMethod>())
                foreach (var trust in new SignalMapTrust?[] { null, SignalMapTrust.Red, SignalMapTrust.Yellow, SignalMapTrust.Green })
                    foreach (var match in Enum.GetValues<RightMatch>())
                        foreach (var confidence in new double?[] { null, double.NaN, 0d, 0.5, 0.99, 1d, 2d })
                            foreach (var threshold in new double?[] { null, 0d, 0.9, 1d })
                            {
                                var decision = CandidateGate.Decide(Cand.Signal(channel, method: method, trust: trust, match: match, confidence: confidence, threshold: threshold));
                                ((int)decision.Band).Should().NotBe((int)EngineConfidenceBand.Green);
                                decision.Band.Should().BeOneOf(ConfidenceBand.Yellow, ConfidenceBand.Red);
                            }
    }

    [Theory(DisplayName = "500: a feed, email, request or third-party signal the map trusts to green earns yellow (capped), by code, form or title")]
    [InlineData("OfficeFeed", "Code")]
    [InlineData("Email", "Code")]
    [InlineData("Email", "Form")]
    [InlineData("Request", "Title")]
    [InlineData("ThirdPartyData", "Code")]
    public void DeterministicSignalWithGreenTrust_IsYellow(string channelName, string methodName)
    {
        var channel = Enum.Parse<CandidateChannel>(channelName);
        var method = Enum.Parse<ResolutionMethod>(methodName);
        var decision = CandidateGate.Decide(Cand.Signal(channel, method: method, trust: SignalMapTrust.Green));

        decision.Band.Should().Be(ConfidenceBand.Yellow);
        decision.Reasons.Should().BeEmpty();
    }

    [Fact(DisplayName = "500: yellow trust is yellow; red trust and no trust are red (fail closed)")]
    public void DeterministicSignal_TrustDecidesYellowOrRed()
    {
        CandidateGate.Decide(Cand.Signal(trust: SignalMapTrust.Yellow)).Band.Should().Be(ConfidenceBand.Yellow);

        foreach (SignalMapTrust? trust in new SignalMapTrust?[] { SignalMapTrust.Red, null })
        {
            var decision = CandidateGate.Decide(Cand.Signal(trust: trust));
            decision.Band.Should().Be(ConfidenceBand.Red);
            decision.Reasons.Should().Equal(GateCodes.SignalTrustRed);
        }
    }

    [Fact(DisplayName = "500: an AI-only resolution is yellow at or above the high threshold and red below it")]
    public void Ai_IsYellowAtTheHighThreshold_AndRedBelow()
    {
        CandidateGate.Decide(Cand.Signal(method: ResolutionMethod.Ai, trust: null, confidence: 0.99, threshold: 0.99)).Band
            .Should().Be(ConfidenceBand.Yellow, "at the threshold counts");
        CandidateGate.Decide(Cand.Signal(method: ResolutionMethod.Ai, trust: null, confidence: 1.0, threshold: 0.95)).Band
            .Should().Be(ConfidenceBand.Yellow);

        var below = CandidateGate.Decide(Cand.Signal(method: ResolutionMethod.Ai, trust: null, confidence: 0.98, threshold: 0.99));
        below.Band.Should().Be(ConfidenceBand.Red);
        below.Reasons.Should().Equal(GateCodes.AiBelowThreshold);
    }

    [Fact(DisplayName = "500: AI trust is not the signal map's: a green trust on an AI result changes nothing")]
    public void Ai_IgnoresTheSignalMapTrust()
    {
        CandidateGate.Decide(Cand.Signal(method: ResolutionMethod.Ai, trust: SignalMapTrust.Green, confidence: 0.5, threshold: 0.9)).Band
            .Should().Be(ConfidenceBand.Red);
    }

    [Theory(DisplayName = "500: an AI result without a usable confidence or threshold is red, never yellow")]
    [InlineData(null, 0.9)]
    [InlineData(0.95, null)]
    [InlineData(double.NaN, 0.9)]
    [InlineData(0.95, double.NaN)]
    [InlineData(1.5, 0.9)]
    [InlineData(-0.1, 0.9)]
    [InlineData(0.95, 1.5)]
    public void Ai_WithUnusableNumbers_IsRed(double? confidence, double? threshold)
    {
        var decision = CandidateGate.Decide(Cand.Signal(method: ResolutionMethod.Ai, trust: null, confidence: confidence, threshold: threshold));

        decision.Band.Should().Be(ConfidenceBand.Red);
        decision.Reasons.Should().Contain(GateCodes.AiConfidenceUnusable);
    }

    [Fact(DisplayName = "500: a weak right match and a failed post-check each force red, and the reasons accumulate")]
    public void WeakMatchAndFailedChecks_ForceRed()
    {
        CandidateGate.Decide(Cand.Signal(match: RightMatch.Weak)).Reasons.Should().Equal(GateCodes.RightMatchWeak);

        var decision = CandidateGate.Decide(Cand.Signal(match: RightMatch.Weak, failedChecks: ["rules.check.stage"]));

        decision.Band.Should().Be(ConfidenceBand.Red);
        decision.Reasons.Should().Equal(GateCodes.RightMatchWeak, GateCodes.PostCheckFailed);
        CandidateGate.Decide(Cand.Signal(method: ResolutionMethod.Ai, trust: null, confidence: 1, threshold: 0.5, failedChecks: ["x"])).Band
            .Should().Be(ConfidenceBand.Red, "a post-check forces red even for an AI result at its threshold");
    }

    [Fact(DisplayName = "500: every gate code fits sprk_processingjob.sprk_errorcode (50 characters) and is unique")]
    public void GateCodes_FitAndAreUnique()
    {
        GateCodes.All.Should().OnlyContain(c => c.Length <= 50);
        GateCodes.All.Should().OnlyHaveUniqueItems();
    }
}
