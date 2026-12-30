using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Rules.Model;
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
            KnownActionEventIds = [Guid.NewGuid(), Guid.NewGuid()],
        };
        candidate = candidate with
        {
            Original = candidate with { Plan = null, Original = null, State = CandidateState.Pending, KnownActionEventIds = null },
            Correction = new CandidateCorrection(Cand.Person, candidate.DispositionedAt!.Value, "US.PAT.OA.FINAL.MAILED", new DateOnly(2026, 12, 3), [Cand.Fact("a", "1")]),
        };

        var json = CandidatePayload.Serialize(candidate);
        var read = CandidatePayload.TryParse(json);

        read.Should().NotBeNull();
        read!.Should().BeEquivalentTo(candidate, options => options.Excluding(ctx => ctx.Path.EndsWith("Version", StringComparison.Ordinal)));
        json.Should().Contain("\"band\":\"Yellow\"", "enums are written by name");
        json.Should().NotContain("version", "the row version belongs to the store, not the payload");
    }

    [Fact(DisplayName = "500b must-fire: whether a payload fits is one answer for either right match and either of the two reasons the card shows as one, and for a feed candidate with neither")]
    public void Fits_IsTheSameForBothCauses()
    {
        static DocketCandidate Of(RightMatch match, SignalMapTrust trust, int pad)
        {
            var original = Cand.Candidate(Cand.Signal(match: match, trust: trust), Cand.Person);
            return original with { Original = original, Plan = new ProposedPlan(new string('p', pad), "h", "r") };
        }

        // Every length around the limit: the last one that fits is the same for both.
        int LastThatFits(RightMatch match, SignalMapTrust trust) =>
            Enumerable.Range(CandidatePayload.MaxLength - 3_000, 3_000).Last(pad => CandidatePayload.Fits(Of(match, trust, pad)));

        var last = LastThatFits(RightMatch.Weak, SignalMapTrust.Green);
        last.Should().Be(LastThatFits(RightMatch.Exact, SignalMapTrust.Red));
        last.Should().Be(LastThatFits(RightMatch.Exact, SignalMapTrust.Green));
    }

    [Fact(DisplayName = "500b must-fire: the largest payload that is taken in still fits after everything that is written later")]
    public void ThePayloadThatFits_FitsToTheEnd()
    {
        static DocketCandidate Of(int pad) => Cand.Candidate() with { Plan = new ProposedPlan(new string('p', pad), "h", "r") };
        var last = Of(Enumerable.Range(CandidatePayload.MaxLength - 3_000, 3_000).Last(pad => CandidatePayload.Fits(Of(pad))));

        foreach (var state in Enum.GetValues<CandidateState>())
        {
            var decided = last with
            {
                State = state,
                OwnerId = Cand.Reviewer,
                DispositionedBy = Cand.Person,
                DispositionedAt = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero).AddTicks(1_234_567),
                ActionEventId = Guid.NewGuid(),
                FinishTries = 99,
                StopReason = new string('x', DocketCandidate.StopReasonMaxLength),
                Version = int.MaxValue,
            };

            CandidatePayload.Fits(decided).Should().BeTrue(state.ToString());
            CandidatePayload.SerializeStored(decided).Length.Should().BeLessThanOrEqualTo(CandidatePayload.MaxLength);
        }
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

    [Theory(DisplayName = "500b must-fire: a null where the contract has a value makes a payload no candidate, in the candidate, a list of it, or its original; it never throws")]
    [InlineData("resolution")]
    [InlineData("resolution/actionTypeCode")]
    [InlineData("sources")]
    [InlineData("sources/0")]
    [InlineData("sources/0/signalRef")]
    [InlineData("facts")]
    [InlineData("facts/0")]
    [InlineData("facts/0/value")]
    [InlineData("facts/0/span/sourceRef")]
    [InlineData("bandReasons")]
    [InlineData("bandReasons/0")]
    [InlineData("plan/planJson")]
    [InlineData("correction/facts/0")]
    [InlineData("original/resolution")]
    [InlineData("original/sources")]
    public void ANullInAPayload_IsRefused(string path)
    {
        var first = Realistic() with { BandReasons = ["rules.gate.reason"] };
        var candidate = first with
        {
            Original = first with { Plan = null },
            Correction = new CandidateCorrection(Cand.Person, DateTimeOffset.UnixEpoch, null, null, [Cand.Fact("a", "1")]),
        };
        CandidatePayload.TryParseStored(CandidatePayload.SerializeStored(candidate)).Should().NotBeNull();
        var stored = JsonNode.Parse(CandidatePayload.SerializeStored(candidate))!;
        var parts = path.Split('/');
        var parent = parts[..^1].Aggregate(stored["candidate"]!, (node, part) => int.TryParse(part, out var at) ? node[at]! : node[part]!);
        if (int.TryParse(parts[^1], out var index))
            parent.AsArray()[index] = null;
        else
            parent.AsObject().Should().ContainKey(parts[^1]).And.Subject.As<JsonObject>()[parts[^1]] = null;

        CandidatePayload.TryParseStored(stored.ToJsonString()).Should().BeNull();
        CandidatePayload.TryParse(stored["candidate"]!.ToJsonString()).Should().BeNull();
    }

    private static DocketCandidate Further(params Guid[] known) =>
        Realistic() with { State = CandidateState.Confirmed, DispositionedBy = Cand.Person, DispositionedAt = DateTimeOffset.UnixEpoch, KnownActionEventIds = known };

    [Fact(DisplayName = "500b must-fire: the ids of a further confirmation round-trip in their order; a payload without the member is read, and an ordinary one does not write it")]
    public void KnownActions_RoundTrip_AndMayBeAbsent()
    {
        Guid[] known = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var stored = CandidatePayload.SerializeStored(Further(known));

        CandidatePayload.TryParseStored(stored)!.KnownActionEventIds.Should().Equal(known);
        var before = JsonNode.Parse(stored)!;
        before["candidate"]!.AsObject().Remove("knownActionEventIds").Should().BeTrue();
        var read = CandidatePayload.TryParseStored(before.ToJsonString());
        (read!.State, read.KnownActionEventIds).Should().Be((CandidateState.Confirmed, null));
        JsonNode.DeepEquals(JsonNode.Parse(CandidatePayload.SerializeStored(read)), before).Should().BeTrue();
    }

    [Fact(DisplayName = "500b must-fire: the entry, the begun create and the stopped confirmation round-trip; a payload without the members is a first entry with nothing begun")]
    public void TheEntry_RoundTrips_AndMayBeAbsent()
    {
        var begun = new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
        var stopped = new StoppedConfirmation(Cand.Person, begun);
        var stored = CandidatePayload.SerializeStored(Realistic() with { ActionEntry = 3, ActionBegun = begun, StopReason = "action_deleted", StoppedConfirmation = stopped });
        var full = CandidatePayload.TryParseStored(stored)!;
        (full.ActionEntry, full.ActionBegun, full.StoppedConfirmation).Should().Be((3, begun, stopped));

        var before = JsonNode.Parse(stored)!;
        foreach (var member in new[] { "actionEntry", "actionBegun", "stoppedConfirmation" })
            before["candidate"]!.AsObject().Remove(member).Should().BeTrue(member);

        var read = CandidatePayload.TryParseStored(before.ToJsonString())!;
        (read.ActionEntry, read.ActionBegun, read.StoppedConfirmation).Should().Be((1, null, null));
    }

    [Theory(DisplayName = "500b must-fire: ids that no confirmation can have named make a payload no candidate")]
    [InlineData("none")]
    [InlineData("an empty id")]
    [InlineData("a repeated id")]
    [InlineData("a null")]
    [InlineData("a waiting candidate")]
    [InlineData("a dismissed candidate")]
    [InlineData("the original")]
    public void KnownActions_ThatCannotBe_AreRefused(string how)
    {
        var id = Guid.NewGuid();
        CandidatePayload.TryParse(CandidatePayload.Serialize(Further(id))).Should().NotBeNull();
        var candidate = how switch
        {
            "none" => Further(),
            "an empty id" => Further(id, Guid.Empty),
            "a repeated id" => Further(id, id),
            "a waiting candidate" => Further(id) with { State = CandidateState.Pending },
            "a dismissed candidate" => Further(id) with { State = CandidateState.Dismissed },
            "the original" => Further(id) with { Original = Realistic() with { KnownActionEventIds = [id] } },
            _ => Further(id),
        };
        var json = CandidatePayload.Serialize(candidate);
        if (how == "a null")
            json = json.Replace($"\"knownActionEventIds\":[\"{id}\"]", "\"knownActionEventIds\":[null]");

        CandidatePayload.TryParse(json).Should().BeNull();
    }

    [Theory(DisplayName = "500b: a value that may be absent may also be null")]
    [InlineData("plan")]
    [InlineData("original")]
    [InlineData("ownerId")]
    [InlineData("correction")]
    [InlineData("knownActionEventIds")]
    public void ANullThatTheContractAllows_IsRead(string member)
    {
        var stored = JsonNode.Parse(CandidatePayload.SerializeStored(Realistic()))!;
        stored["candidate"]![member] = null;
        CandidatePayload.TryParseStored(stored.ToJsonString()).Should().NotBeNull();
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
