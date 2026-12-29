using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The one reading of the owner-answers route's response (<see cref="OwnerAnswersContract"/>, data-onboarding task 015 slice 4e-2): an
/// answer that was not given while the batch loads is never written from, and what the response does not say plainly is undecided.
/// </summary>
public class OwnerAnswersContractTests
{
    private static readonly Guid Asked = Guid.Parse("f1000000-0000-0000-0000-00000000000f");
    private static readonly Guid Team = Guid.Parse("f2000000-0000-0000-0000-00000000000f");
    private static readonly Guid Matter = Guid.Parse("f3000000-0000-0000-0000-00000000000f");
    private static readonly OwnerAnswerParent[] Parents = [new("sprk_matter", Matter)];

    private static readonly OwnerAnswerItem Owned = new(Asked, "owned", Team, null, Parents);
    private static readonly OwnerAnswerItem Secure = new(Asked, "secure", null, null, Parents);
    private static readonly OwnerAnswerItem Refused = new(Asked, "refused", null, "code", []);
    private static readonly OwnerAnswerItem Fallback = new(Asked, "owned_by_fallback", Team, null, [], "no_owner_source");

    private static OwnerAnswer Read(string? status, OwnerAnswerUse use, params OwnerAnswerItem?[] answers) =>
        OwnerAnswersContract.Read(new OwnerAnswersResponse(status, answers!), [Asked], use)[Asked];

    [Theory]
    [InlineData(OwnerAnswerUse.Write)]
    [InlineData(OwnerAnswerUse.Preview)]
    public void AnAnswerGivenWhileLoading_IsRead(OwnerAnswerUse use)
    {
        Read("loading", use, Owned).Should().Be(OwnerAnswer.Owned(Team, [("sprk_matter", Matter)]));
        Read("loading", use, Secure).Should().Be(OwnerAnswer.Secure([("sprk_matter", Matter)]));
        Read("loading", use, Refused).Should().Be(OwnerAnswer.Refused("code", []));
        Read("loading", use, Fallback).Should().Be(OwnerAnswer.OwnedByFallback(Team, OwnerFallbackReason.NoOwnerSource));
        Read("loading", use, Fallback with { Reason = "acting_user_refused" })
            .Should().Be(OwnerAnswer.OwnedByFallback(Team, OwnerFallbackReason.ActingUserRefused));
    }

    [Theory]
    [InlineData("staged")]
    [InlineData("Loading")]
    [InlineData("loaded")]
    [InlineData("")]
    [InlineData(null)]
    public void AnAnswerNotGivenWhileLoading_IsNeverWrittenFrom(string? status)
    {
        foreach (var answer in new[] { Owned, Secure, Refused, Fallback })
            Read(status, OwnerAnswerUse.Write, answer).Should().Be(OwnerAnswer.Undecided);
    }

    [Fact]
    public void AStagedAnswer_IsReadForAPreviewOnly()
    {
        Read("staged", OwnerAnswerUse.Preview, Owned).State.Should().Be(OwnerAnswerState.Owned);
        Read("validated", OwnerAnswerUse.Preview, Owned).Should().Be(OwnerAnswer.Undecided);
        default(OwnerAnswerUse).Should().Be(OwnerAnswerUse.Write, "a caller that does not say reads for a write");
    }

    public static TheoryData<string> Unclear() => new()
    {
        "no response", "no answers", "none for the question", "two for the question", "unknown state", "no state", "owned, no team",
        "owned, all-zero team", "owned, with a code", "secure, with a team", "refused, no code", "refused, blank code", "refused, with a team",
        "owned, with a reason", "secure, with a reason", "refused, with a reason", "a state of a later version", "fallback, no team",
        "fallback, all-zero team", "fallback, with a code", "fallback, no reason", "fallback, another reason", "fallback, with a parent",
        "fallback, no list of parents", "no parents", "a parent with no table", "a parent with an all-zero id", "a null parent", "a null answer",
    };

    [Theory]
    [MemberData(nameof(Unclear))]
    public void WhatTheResponseDoesNotSayPlainly_IsUndecided(string shape)
    {
        OwnerAnswerItem?[]? answers = shape switch
        {
            "no answers" => null,
            "none for the question" => [Owned with { Id = Matter }],
            "two for the question" => [Owned, Owned],
            "unknown state" => [Owned with { State = "Owned" }],
            "no state" => [Owned with { State = null }],
            "owned, no team" => [Owned with { TeamId = null }],
            "owned, all-zero team" => [Owned with { TeamId = Guid.Empty }],
            "owned, with a code" => [Owned with { Code = "code" }],
            "secure, with a team" => [Secure with { TeamId = Team }],
            "refused, no code" => [Refused with { Code = null }],
            "refused, blank code" => [Refused with { Code = " " }],
            "refused, with a team" => [Refused with { TeamId = Team }],
            "owned, with a reason" => [Owned with { Reason = "no_owner_source" }],
            "secure, with a reason" => [Secure with { Reason = "no_owner_source" }],
            "refused, with a reason" => [Refused with { Reason = "no_owner_source" }],
            "a state of a later version" => [Fallback with { State = "owned_by_another_rule" }],
            "fallback, no team" => [Fallback with { TeamId = null }],
            "fallback, all-zero team" => [Fallback with { TeamId = Guid.Empty }],
            "fallback, with a code" => [Fallback with { Code = "code" }],
            "fallback, no reason" => [Fallback with { Reason = null }],
            "fallback, another reason" => [Fallback with { Reason = "NoOwnerSource" }],
            "fallback, with a parent" => [Fallback with { Parents = Parents }],
            "fallback, no list of parents" => [Fallback with { Parents = null }],
            "no parents" => [Owned with { Parents = null }],
            "a parent with no table" => [Owned with { Parents = [new(" ", Matter)] }],
            "a parent with an all-zero id" => [Owned with { Parents = [new("sprk_matter", Guid.Empty)] }],
            "a null parent" => [Owned with { Parents = [null!] }],
            "a null answer" => [null],
            _ => [Owned],
        };
        var response = shape == "no response" ? null : new OwnerAnswersResponse("loading", answers!);

        foreach (var use in Enum.GetValues<OwnerAnswerUse>())
            OwnerAnswersContract.Read(response, [Asked], use).Should().Equal(new Dictionary<Guid, OwnerAnswer> { [Asked] = OwnerAnswer.Undecided });
    }

    /// <summary>The route could not read something: that says nothing about the row, so it is asked again, never corrected.</summary>
    [Theory]
    [InlineData("loading", OwnerAnswerUse.Write)]
    [InlineData("loading", OwnerAnswerUse.Preview)]
    [InlineData("staged", OwnerAnswerUse.Preview)]
    public void AnAnswerThatSaysSomethingCouldNotBeRead_IsUndecided(string status, OwnerAnswerUse use)
    {
        Read(status, use, Refused with { Code = "onboarding.owner_answers.unavailable" }).Should().Be(OwnerAnswer.Undecided);
        Read(status, use, Refused with { Code = "onboarding.owner_answers.acting_user_refused" }).State.Should().Be(OwnerAnswerState.Refused);
    }

    [Fact]
    public void EveryQuestionAsked_HasAnEntry()
    {
        var read = OwnerAnswersContract.Read(new OwnerAnswersResponse("loading", [Owned]), [Asked, Matter, Asked], OwnerAnswerUse.Write);

        read.Keys.Should().BeEquivalentTo([Asked, Matter]);
        read[Matter].Should().Be(OwnerAnswer.Undecided);
    }

    // ── The batch's fallback team ─────────────────────────────────────────────────────────────────────────────────────

    private static readonly OwnerAnswersFallbackTeam Chosen = new(Team, "Migration team", 3);

    private static OwnerAnswersFallbackTeam? ReadTeam(OwnerAnswersFallbackTeam? team, string? status = "loading", OwnerAnswerUse use = OwnerAnswerUse.Write) =>
        OwnerAnswersContract.ReadFallbackTeam(new OwnerAnswersResponse(status, [], FallbackTeam: team), use);

    [Fact]
    public void TheFallbackTeam_IsRead_AndACountThatIsNotKnownIsNotZero()
    {
        ReadTeam(Chosen).Should().Be(Chosen);
        ReadTeam(Chosen with { EnabledPeople = 0 })!.EnabledPeople.Should().Be(0);
        var unknown = ReadTeam(Chosen with { EnabledPeople = null });
        unknown.Should().NotBeNull();
        unknown!.EnabledPeople.Should().BeNull();
    }

    [Theory]
    [InlineData("staged", OwnerAnswerUse.Preview, true)]
    [InlineData("loading", OwnerAnswerUse.Preview, true)]
    [InlineData("staged", OwnerAnswerUse.Write, false)]
    [InlineData("validated", OwnerAnswerUse.Preview, false)]
    [InlineData(null, OwnerAnswerUse.Write, false)]
    public void TheFallbackTeam_IsReadForTheUseItsBatchStatusAllows(string? status, OwnerAnswerUse use, bool isRead) =>
        (ReadTeam(Chosen, status, use) is not null).Should().Be(isRead);

    [Fact]
    public void AFallbackTeamThatIsMissing_OrNotStatedPlainly_IsNone()
    {
        OwnerAnswersContract.ReadFallbackTeam(null, OwnerAnswerUse.Write).Should().BeNull();
        foreach (var team in new[] { null, Chosen with { Id = Guid.Empty }, Chosen with { Name = " " }, Chosen with { Name = null }, Chosen with { EnabledPeople = -1 } })
            ReadTeam(team).Should().BeNull();
    }

    [Fact]
    public void AnAnswerByTheFallbackTeam_AndTheTeam_AreReadBackFromTheirOwnJson()
    {
        foreach (var (people, json) in new (int?, string)[] { (0, ",\"enabledPeople\":0}}"), (null, "}}") })
        {
            var response = new OwnerAnswersResponse("loading", [Fallback], FallbackTeam: Chosen with { EnabledPeople = people });

            var written = JsonSerializer.Serialize(response);

            written.Should().Be(
                $$"""{"batchStatus":"loading","answers":[{"id":"{{Asked}}","state":"owned_by_fallback","teamId":"{{Team}}","parents":[],"reason":"no_owner_source"}],"fallbackTeam":{"id":"{{Team}}","name":"Migration team"{{json}}""");
            var read = JsonSerializer.Deserialize<OwnerAnswersResponse>(written);
            OwnerAnswersContract.Read(read, [Asked], OwnerAnswerUse.Write)[Asked].FallbackReason.Should().Be(OwnerFallbackReason.NoOwnerSource);
            OwnerAnswersContract.ReadFallbackTeam(read, OwnerAnswerUse.Write).Should().Be(response.FallbackTeam);
        }

        Chosen.ToString().Should().NotContain("Migration team");
    }

    // ── The access-conferring columns ─────────────────────────────────────────────────────────────────────────────────

    private static OwnerAnswersResponse Listing(string? status, params (string Table, string?[]? Columns)[] lists) =>
        new(status, [], lists.ToDictionary(l => l.Table, l => (IReadOnlyList<string>)l.Columns!));

    [Fact]
    public void AListOfConferringColumns_IsReadPerTable_InAnyCase_AndAnEmptyOneIsAnAnswer()
    {
        var response = Listing("loading", ("sprk_event", ["sprk_assignedto", " sprk_Extra "]), ("sprk_document", []));

        var columns = OwnerAnswersContract.ReadConferringColumns(response, "SPRK_Event", OwnerAnswerUse.Write);

        columns.Should().BeEquivalentTo(["sprk_assignedto", "sprk_Extra"]);
        columns!.Contains("SPRK_EXTRA").Should().BeTrue();
        OwnerAnswersContract.ReadConferringColumns(response, "sprk_document", OwnerAnswerUse.Write).Should().NotBeNull().And.BeEmpty();
    }

    [Theory]
    [InlineData("loading", OwnerAnswerUse.Write, true)]
    [InlineData("loading", OwnerAnswerUse.Preview, true)]
    [InlineData("staged", OwnerAnswerUse.Preview, true)]
    [InlineData("staged", OwnerAnswerUse.Write, false)]
    [InlineData("validated", OwnerAnswerUse.Preview, false)]
    [InlineData("Loading", OwnerAnswerUse.Write, false)]
    [InlineData(null, OwnerAnswerUse.Write, false)]
    public void AListOfConferringColumns_IsReadForTheUseItsBatchStatusAllows(string? status, OwnerAnswerUse use, bool isRead) =>
        (OwnerAnswersContract.ReadConferringColumns(Listing(status, ("sprk_event", ["sprk_assignedto"])), "sprk_event", use) is not null)
            .Should().Be(isRead);

    [Fact]
    public void AListThatIsMissing_OrDoesNotSayPlainly_IsNotKnown()
    {
        OwnerAnswersResponse?[] unclear =
        [
            null, new OwnerAnswersResponse("loading", []), Listing("loading"), Listing("loading", ("sprk_document", [])),
            Listing("loading", ("sprk_event", null)), Listing("loading", ("sprk_event", [])) with { BatchStatus = "staged" },
            Listing("loading", ("sprk_event", ["sprk_assignedto", " "])), Listing("loading", ("sprk_event", [null])),
            Listing("loading", ("sprk_event", []), ("SPRK_EVENT", ["sprk_assignedto"])),
        ];

        foreach (var response in unclear)
            OwnerAnswersContract.ReadConferringColumns(response, "sprk_event", OwnerAnswerUse.Write).Should().BeNull();
    }

    [Fact]
    public void AListOfConferringColumns_IsReadBackFromItsOwnJson()
    {
        var json = JsonSerializer.Serialize(Listing("loading", ("sprk_event", ["sprk_assignedto"])));

        json.Should().Be("""{"batchStatus":"loading","answers":[],"conferringColumns":{"sprk_event":["sprk_assignedto"]}}""");
        OwnerAnswersContract.ReadConferringColumns(JsonSerializer.Deserialize<OwnerAnswersResponse>(json), "sprk_event", OwnerAnswerUse.Write)
            .Should().Equal("sprk_assignedto");
    }

    [Fact]
    public void TheResponse_IsReadBackFromItsOwnJson_AndNamesATeamOnlyWhenOwned()
    {
        var other = Guid.Parse("f4000000-0000-0000-0000-00000000000f");
        var json = JsonSerializer.Serialize(new OwnerAnswersResponse("loading", [Owned, Secure with { Id = other }]));

        json.Should().Be(
            $$"""{"batchStatus":"loading","answers":[{"id":"{{Asked}}","state":"owned","teamId":"{{Team}}","parents":[{"table":"sprk_matter","id":"{{Matter}}"}]},{"id":"{{other}}","state":"secure","parents":[{"table":"sprk_matter","id":"{{Matter}}"}]}]}""");
        var read = OwnerAnswersContract.Read(JsonSerializer.Deserialize<OwnerAnswersResponse>(json), [Asked, other], OwnerAnswerUse.Write);
        read[Asked].TeamId.Should().Be(Team);
        read[other].State.Should().Be(OwnerAnswerState.Secure);
    }
}
