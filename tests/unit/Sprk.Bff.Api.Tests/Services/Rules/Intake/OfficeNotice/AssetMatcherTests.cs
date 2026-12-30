using FluentAssertions;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice.OfficeNoticeTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

/// <summary>spaarke-rules-engine-r1 task 505 (FR-31; design 9.1 step 2): the asset match order, its stopping rule and its fail-closed defaults.</summary>
public sealed class AssetMatcherTests
{
    private static readonly Guid RightA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid RightB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly OfficeNumberRef Number = new("US", "18/402,684", OfficeNumberKind.Application);
    private static readonly OfficeNumberRef OtherNumber = new("US", "18/402,685", OfficeNumberKind.Application);
    private static readonly Sprk.Bff.Api.Services.Communication.Models.NormalizedMessage Message = Mail("s", "b");

    private static RungMatch Right(Guid id, double confidence = 0.95, string table = "sprk_ipright") => new()
    {
        RegardingFieldName = "sprk_regardingipright",
        Target = new Microsoft.Xrm.Sdk.EntityReference(table, id),
        Confidence = confidence,
        Provenance = "test",
    };

    private static FakeRung Rung(RungKind kind, params RungMatch[] matches) => new(kind, () => matches);

    [Fact(DisplayName = "FR-31: the printed office number is step 1: one right is an exact match and no later step is asked")]
    public async Task TheOfficeNumberIsFirstAndStops()
    {
        var rung = Rung(RungKind.ExplicitReference, Right(RightB));
        var suggester = new FakeSuggester(RightB);
        var numbers = new FakeNumberMatcher((_, _, _) => Matched(RightA));
        var matcher = Assets(numbers, [(AssetMatchMethod.ExternalIdentifier, rung)], suggester);

        var result = await matcher.MatchAsync(Message, [Number], "US", "comm-1", default);

        result.State.Should().Be(AssetMatchState.Matched);
        result.RightId.Should().Be(RightA);
        result.Match.Should().Be(RightMatch.Exact);
        result.Method.Should().Be(AssetMatchMethod.OfficeNumber);
        numbers.Calls.Should().ContainSingle().Which.Should().Be(("US", "18/402,684", OfficeNumberKind.Application));
        rung.Calls.Should().Be(0);
        suggester.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "FR-31: an ambiguous office number is ambiguous, and no weaker step is allowed to pick between the candidates")]
    public async Task AnAmbiguousNumberStops()
    {
        var rung = Rung(RungKind.ExplicitReference, Right(RightA));
        var matcher = Assets(new FakeNumberMatcher((_, _, _) => Ambiguous(RightA, RightB)), [(AssetMatchMethod.ExternalIdentifier, rung)]);

        var result = await matcher.MatchAsync(Message, [Number], "US", "comm-1", default);

        result.State.Should().Be(AssetMatchState.Ambiguous);
        result.RightId.Should().BeNull();
        result.RightIds.Should().BeEquivalentTo([RightA, RightB]);
        result.Code.Should().Be(AssetMatcher.AmbiguousCode);
        rung.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "FR-31: two numbers of one notice that match two different rights are ambiguous, the same right twice is one match")]
    public async Task TwoNumbersTwoRightsAreAmbiguous()
    {
        var different = Assets(new FakeNumberMatcher((_, n, _) => Matched(n == "18/402,684" ? RightA : RightB)));
        var same = Assets(new FakeNumberMatcher((_, _, _) => Matched(RightA)));

        (await different.MatchAsync(Message, [Number, OtherNumber], "US", "c", default)).State.Should().Be(AssetMatchState.Ambiguous);
        var one = await same.MatchAsync(Message, [Number, OtherNumber], "US", "c", default);
        one.State.Should().Be(AssetMatchState.Matched);
        one.RightId.Should().Be(RightA);
    }

    [Fact(DisplayName = "FR-31 (fail closed): the default matcher finds nothing, so a notice with only numbers has no right")]
    public async Task TheDefaultMatcherFailsClosed()
    {
        var result = await Assets().MatchAsync(Message, [Number], "US", "comm-1", default);

        result.State.Should().Be(AssetMatchState.None);
        result.RightId.Should().BeNull();
        result.Code.Should().Be(AssetMatcher.NoMatchCode);
    }

    [Fact(DisplayName = "FR-31 (fail closed): a matcher that faults is a step that found nothing")]
    public async Task AFaultingMatcherFindsNothing()
    {
        var matcher = Assets(new FakeNumberMatcher((_, _, _) => throw new InvalidOperationException("boom")));

        (await matcher.MatchAsync(Message, [Number], "US", "c", default)).State.Should().Be(AssetMatchState.None);
    }

    [Fact(DisplayName = "FR-31: steps 2 to 4 run in order, count only sprk_ipright targets, and stop at the first step that finds one")]
    public async Task RungsAreOrderedAndFilteredToRights()
    {
        var identifier = Rung(RungKind.ExplicitReference, Right(RightA, table: "sprk_matter"));
        var thread = Rung(RungKind.ThreadContinuity, Right(RightB));
        var participant = Rung(RungKind.ParticipantCorrelation, Right(RightA));
        var matcher = Assets(rungs: [(AssetMatchMethod.ExternalIdentifier, identifier), (AssetMatchMethod.ThreadContinuity, thread), (AssetMatchMethod.ParticipantCorrelation, participant)]);

        var result = await matcher.MatchAsync(Message, [], "US", "c", default);

        result.RightId.Should().Be(RightB, "a matter target is context, not a right");
        result.Method.Should().Be(AssetMatchMethod.ThreadContinuity);
        identifier.Calls.Should().Be(1);
        participant.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "FR-31: an explicit-reference right at 0.85 or more is exact, below it weak, and participant correlation is always weak")]
    public async Task RungMatchesAreGradedExactOrWeak()
    {
        var strong = Assets(rungs: [(AssetMatchMethod.ExternalIdentifier, Rung(RungKind.ExplicitReference, Right(RightA, 0.85)))]);
        var below = Assets(rungs: [(AssetMatchMethod.ExternalIdentifier, Rung(RungKind.ExplicitReference, Right(RightA, 0.84)))]);
        var participant = Assets(rungs: [(AssetMatchMethod.ParticipantCorrelation, Rung(RungKind.ParticipantCorrelation, Right(RightA, 0.99)))]);

        (await strong.MatchAsync(Message, [], "US", "c", default)).Match.Should().Be(RightMatch.Exact);
        (await below.MatchAsync(Message, [], "US", "c", default)).Match.Should().Be(RightMatch.Weak);
        (await participant.MatchAsync(Message, [], "US", "c", default)).Match.Should().Be(RightMatch.Weak);
    }

    [Fact(DisplayName = "FR-31: two rights at one rung are ambiguous and weak, never resolved by picking one")]
    public async Task TwoRightsAtOneRungAreAmbiguous()
    {
        var matcher = Assets(rungs: [(AssetMatchMethod.ExternalIdentifier, Rung(RungKind.ExplicitReference, Right(RightA), Right(RightB)))]);

        var result = await matcher.MatchAsync(Message, [], "US", "c", default);

        result.State.Should().Be(AssetMatchState.Ambiguous);
        result.RightIds.Should().BeEquivalentTo([RightA, RightB]);
    }

    [Fact(DisplayName = "FR-31 (fail closed): a rung that faults is skipped and the next step is asked")]
    public async Task AFaultingRungIsSkipped()
    {
        var faulting = new FakeRung(RungKind.ExplicitReference, () => throw new InvalidOperationException("boom"));
        var thread = Rung(RungKind.ThreadContinuity, Right(RightB));
        var matcher = Assets(rungs: [(AssetMatchMethod.ExternalIdentifier, faulting), (AssetMatchMethod.ThreadContinuity, thread)]);

        (await matcher.MatchAsync(Message, [], "US", "c", default)).RightId.Should().Be(RightB);
    }

    [Fact(DisplayName = "FR-31: the AI step is last, a suggestion only: always a weak match, and an empty suggestion is no right")]
    public async Task TheAiStepIsLastAndAlwaysWeak()
    {
        var suggested = Assets(suggester: new FakeSuggester(RightA));
        var none = Assets(suggester: new FakeSuggester());

        var result = await suggested.MatchAsync(Message, [], "US", "c", default);

        result.State.Should().Be(AssetMatchState.Matched);
        result.Match.Should().Be(RightMatch.Weak, "the AI never earns an exact match");
        result.Method.Should().Be(AssetMatchMethod.AiSuggestion);
        (await none.MatchAsync(Message, [], "US", "c", default)).State.Should().Be(AssetMatchState.None);
        (await Assets().MatchAsync(Message, [], "US", "c", default)).State.Should().Be(AssetMatchState.None, "the Null-Object suggester suggests nothing");
    }

    [Fact(DisplayName = "FR-31: the AI step is not asked when an earlier step found a right")]
    public async Task TheAiStepIsNotAskedAfterAMatch()
    {
        var suggester = new FakeSuggester(RightB);
        var matcher = Assets(new FakeNumberMatcher((_, _, _) => Matched(RightA)), suggester: suggester);

        await matcher.MatchAsync(Message, [Number], "US", "c", default);

        suggester.Calls.Should().Be(0);
    }
}
