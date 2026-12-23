using System.Text;
using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>
/// spaarke-rules-engine-r1 task 500: the JSON payload of a candidate row. These tests are also the measurement behind the task's escalation
/// trigger ("the payload exceeds the sprk_event column limits"): a realistic candidate does not fit sprk_description (2000).
/// </summary>
public sealed class CandidatePayloadTests
{
    private static DocketCandidate Realistic()
    {
        var facts = Enumerable.Range(0, 12)
            .Select(i => Cand.Fact($"fact{i}", new string('x', 160), i * 200))
            .ToList();
        var plan = new ProposedPlan(new string('p', 4_000), "sha256:" + new string('a', 64), "release-2026-12-08");
        var signal = Cand.Signal(facts: facts, plan: plan);
        return Cand.Candidate(signal) with { OwnerId = Cand.Reviewer };
    }

    [Fact(DisplayName = "500: the payload round-trips every field of the contract")]
    public void Payload_RoundTrips()
    {
        var candidate = Realistic() with
        {
            State = CandidateState.Corrected,
            ActionEventId = Guid.NewGuid(),
            DispositionedBy = Cand.Person,
            DispositionedAt = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero),
            SourceDocumentId = Guid.NewGuid(),
        };
        candidate = candidate with
        {
            Original = candidate with { Plan = null, Original = null },
            Correction = new CandidateCorrection(Cand.Person, candidate.DispositionedAt!.Value, "US.PAT.OA.FINAL.MAILED", new DateOnly(2026, 12, 3), [Cand.Fact("a", "1")]),
        };

        var json = CandidatePayload.Serialize(candidate);
        var read = CandidatePayload.TryParse(json);

        read.Should().NotBeNull();
        read!.Should().BeEquivalentTo(candidate, options => options.Excluding(ctx => ctx.Path.EndsWith("Version", StringComparison.Ordinal)));
        json.Should().Contain("\"band\":\"Yellow\"", "enums are written by name");
        json.Should().NotContain("version", "the row version belongs to the store, not the payload");
    }

    [Fact(DisplayName = "500: a payload that is not a candidate reads as null (fail closed), never throws")]
    public void NotACandidate_ReadsAsNull()
    {
        CandidatePayload.TryParse(null).Should().BeNull();
        CandidatePayload.TryParse("").Should().BeNull();
        CandidatePayload.TryParse("not json").Should().BeNull();
        CandidatePayload.TryParse("{\"id\":\"x\"}").Should().BeNull();
    }

    [Fact(DisplayName = "500: a realistic candidate (12 grounded facts, a 4 KB plan) does not fit the 2000-character description column, and fits the payload limit")]
    public void RealisticCandidate_ExceedsTheDescriptionColumn_AndFitsTheLimit()
    {
        var length = CandidatePayload.Serialize(Realistic()).Length;

        length.Should().BeInRange(5_000, 12_000, "a realistic candidate is several KB: far over sprk_description (2000), escalated in the task notes");
        length.Should().BeLessThan(CandidatePayload.MaxLength);
        CandidatePayload.Fits(Realistic()).Should().BeTrue();
    }

    [Fact(DisplayName = "500: a candidate over the limit does not fit (the intake refuses it, never truncates)")]
    public void OversizeCandidate_DoesNotFit()
    {
        var huge = Cand.Candidate(Cand.Signal(facts: [new ExtractedFact("a", new StringBuilder().Append('y', CandidatePayload.MaxLength + 1).ToString())]));

        CandidatePayload.Fits(huge).Should().BeFalse();
    }

    [Theory(DisplayName = "500 review F1-3: a stored number or an undefined name never reads back as a band, state, channel or method (Green is not reachable by parsing)")]
    [InlineData("band", "100000000")]
    [InlineData("band", "\"100000000\"")]
    [InlineData("band", "\"Green\"")]
    [InlineData("band", "0")]
    [InlineData("state", "100000003")]
    [InlineData("state", "\"AutoCreated\"")]
    public void StoredNumbersAndUndefinedNames_AreRefused(string property, string value)
    {
        var json = CandidatePayload.Serialize(Cand.Candidate());
        var original = System.Text.RegularExpressions.Regex.Match(json, $"\"{property}\":(\"[^\"]*\"|\\d+)").Value;
        original.Should().NotBeEmpty("the serialized candidate carries the member");

        var tampered = json.Replace(original, $"\"{property}\":{value}");

        CandidatePayload.TryParse(tampered).Should().BeNull();
    }

    [Fact(DisplayName = "500 review F1-3: an undefined enum value inside the stored original is refused too")]
    public void UndefinedEnumInTheOriginal_IsRefused()
    {
        var corrected = Cand.Candidate() with { Original = Cand.Candidate() };
        var json = CandidatePayload.Serialize(corrected);
        var index = json.IndexOf("\"original\":", StringComparison.Ordinal);
        var bandAt = json.IndexOf("\"band\":", index, StringComparison.Ordinal);
        var tampered = json[..bandAt] + "\"band\":100000000," + json[(json.IndexOf(',', bandAt) + 1)..];

        CandidatePayload.TryParse(tampered).Should().BeNull();
    }
}
