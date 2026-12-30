using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The one reading of the person-answers route's response (<see cref="PersonAnswersContract"/>, data-onboarding task 035): what the
/// response does not say plainly is undecided, so nobody is taken for a person by half an answer.
/// </summary>
public class PersonAnswersContractTests
{
    private static readonly Guid Contact = Guid.Parse("f4000000-0000-0000-0000-00000000000f");
    private static readonly Guid User = Guid.Parse("f5000000-0000-0000-0000-00000000000f");
    private static readonly PersonAnswersEntry ByUpn = new() { Id = Guid.Parse("f6000000-0000-0000-0000-00000000000f"), Upn = "a@example.test" };
    private static readonly PersonAnswersEntry ByKey = new() { Id = Guid.Parse("f7000000-0000-0000-0000-00000000000f"), SourceKey = "P-1" };

    private static readonly string[] CodesWithoutAUser = ["user-not-usable", "user-disabled"];
    private static readonly string[] CodesWithAUser = ["user-without-contact", "user-contact-shared", "user-contact-inactive", "user-contact-differs"];
    private static readonly string[] CodesOfAContact = ["contact-not-found", "contact-linked", "contact-inactive"];

    private static PersonAnswer Read(PersonAnswersEntry asked, params PersonAnswerItem?[] answers) => Read("loading", OwnerAnswerUse.Write, asked, answers);

    private static PersonAnswer Read(string? status, OwnerAnswerUse use, PersonAnswersEntry asked, params PersonAnswerItem?[] answers) =>
        PersonAnswersContract.Read(new PersonAnswersResponse(status, answers!), [asked], use)[asked.Id];

    private static PersonAnswerItem Item(
        PersonAnswersEntry asked, string? state, Guid? contact = null, Guid? user = null, string? code = null) => new(asked.Id, state, contact, user, code);

    [Fact]
    public void APlainAnswer_IsRead()
    {
        Read(ByUpn, Item(ByUpn, "resolved", Contact, User)).Should().Be(new PersonAnswer(PersonAnswerState.Resolved, Contact, User));
        Read(ByKey, Item(ByKey, "resolved", Contact)).Should().Be(new PersonAnswer(PersonAnswerState.Resolved, Contact));
        foreach (var code in CodesWithoutAUser)
            Read(ByUpn, Item(ByUpn, "refused", code: code)).Should().Be(new PersonAnswer(PersonAnswerState.Refused, Code: code));
        foreach (var code in CodesWithAUser)
            Read(ByUpn, Item(ByUpn, "refused", user: User, code: code)).Should().Be(new PersonAnswer(PersonAnswerState.Refused, UserId: User, Code: code));
        foreach (var code in CodesOfAContact)
            Read(ByKey, Item(ByKey, "refused", code: code)).Should().Be(new PersonAnswer(PersonAnswerState.Refused, Code: code));
    }

    [Theory]
    [InlineData("read-failed")]
    [InlineData("read-unproven")]
    [InlineData("configuration")]
    [InlineData("record-incomplete")]
    public void AnUndecidedAnswer_KeepsItsCause(string cause)
    {
        var item = Item(ByUpn, "undecided") with { Cause = cause };

        Read(ByUpn, item).Should().Be(new PersonAnswer(PersonAnswerState.Undecided, Cause: cause));
        Read("loaded", OwnerAnswerUse.Write, ByUpn, item).Should().Be(PersonAnswer.Undecided, "the answer does not count, and its cause neither");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Read-Failed")]
    [InlineData("another-cause")]
    public void AnUndecidedAnswerWithoutAKnownCause_IsUndecided(string? cause) =>
        Read(ByUpn, Item(ByUpn, "undecided") with { Cause = cause }).Should().Be(PersonAnswer.Undecided);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void WhetherExternalAccessWasRemoved_IsReadFromAResolvedAnswer(bool? removed)
    {
        var item = Item(ByUpn, "resolved", Contact, User) with { ExternalAccessRemoved = removed };

        Read(ByUpn, item).Should().Be(new PersonAnswer(PersonAnswerState.Resolved, Contact, User, ExternalAccessRemoved: removed));
        JsonSerializer.Deserialize<PersonAnswerItem>(JsonSerializer.Serialize(item)).Should().Be(item);
    }

    [Theory]
    [InlineData("loading", OwnerAnswerUse.Write, true)]
    [InlineData("loading", OwnerAnswerUse.Preview, true)]
    [InlineData("staged", OwnerAnswerUse.Preview, true)]
    [InlineData("staged", OwnerAnswerUse.Write, false)]
    [InlineData("Loading", OwnerAnswerUse.Write, false)]
    [InlineData("loaded", OwnerAnswerUse.Preview, false)]
    [InlineData(null, OwnerAnswerUse.Preview, false)]
    public void TheBatchStatus_DecidesWhetherAnAnswerCounts(string? status, OwnerAnswerUse use, bool counts)
    {
        var expected = counts ? PersonAnswerState.Resolved : PersonAnswerState.Undecided;

        Read(status, use, ByKey, Item(ByKey, "resolved", Contact)).State.Should().Be(expected);
        Read(status, use, ByKey, Item(ByKey, "refused", code: "contact-not-found")).State
            .Should().Be(counts ? PersonAnswerState.Refused : PersonAnswerState.Undecided);
    }

    [Fact]
    public void NoAnswer_TwoAnswers_AndAnotherEntrysAnswer_AreUndecided()
    {
        var good = Item(ByKey, "resolved", Contact);

        PersonAnswersContract.Read(null, [ByKey], OwnerAnswerUse.Write)[ByKey.Id].Should().Be(PersonAnswer.Undecided);
        PersonAnswersContract.Read(new PersonAnswersResponse("loading", null), [ByKey], OwnerAnswerUse.Write)[ByKey.Id].Should().Be(PersonAnswer.Undecided);
        Read(ByKey).Should().Be(PersonAnswer.Undecided);
        Read(ByKey, [null]).Should().Be(PersonAnswer.Undecided);
        Read(ByKey, good, good).Should().Be(PersonAnswer.Undecided);
        Read(ByKey, Item(ByUpn, "resolved", Contact)).Should().Be(PersonAnswer.Undecided);
        PersonAnswersContract.Read(new PersonAnswersResponse("loading", [good, Item(ByUpn, "resolved", Contact, User)]), [ByKey], OwnerAnswerUse.Write)
            .Keys.Should().Equal(ByKey.Id);
    }

    private static readonly PersonAnswersEntry ByMatch = new()
    {
        Id = Guid.Parse("f8000000-0000-0000-0000-00000000000f"),
        Match = new MatchQuestion
        {
            MapRunId = Contact,
            MappingVersion = 1,
            MappingHash = new string('a', 64),
            Kinds = [MatchPairs.KindRecord],
            Table = "contact",
            PairId = User,
            RecordId = Contact,
            Hash = new string('b', 64),
        },
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhetherAMatchIsConfirmed_IsReadFromAPlainAnswer(bool confirmed)
    {
        var item = Item(ByMatch, "resolved") with { MatchConfirmed = confirmed };

        Read(ByMatch, item).Should().Be(new PersonAnswer(PersonAnswerState.Resolved, IsMatchConfirmed: confirmed));
        JsonSerializer.Deserialize<PersonAnswerItem>(JsonSerializer.Serialize(item)).Should().Be(item);
        Read(ByMatch, Item(ByMatch, "undecided") with { Cause = "read-failed" })
            .Should().Be(new PersonAnswer(PersonAnswerState.Undecided, Cause: "read-failed"));
        Read("loaded", OwnerAnswerUse.Write, ByMatch, item).Should().Be(PersonAnswer.Undecided);
    }

    [Fact]
    public void AnythingElse_ConfirmsNoMatch()
    {
        PersonAnswerItem[] answers =
        [
            Item(ByMatch, "resolved"), Item(ByMatch, "undecided") with { MatchConfirmed = true }, Item(ByMatch, "refused") with { MatchConfirmed = true },
            Item(ByMatch, null) with { MatchConfirmed = true }, Item(ByMatch, "resolved", Contact) with { MatchConfirmed = true },
            Item(ByMatch, "resolved", user: User) with { MatchConfirmed = true }, Item(ByMatch, "resolved", code: "user-disabled") with { MatchConfirmed = true },
            Item(ByMatch, "resolved") with { MatchConfirmed = true, Cause = "read-failed" },
            Item(ByMatch, "resolved") with { MatchConfirmed = true, ExternalAccessRemoved = false },
        ];

        answers.Should().OnlyContain(answer => Read(ByMatch, answer) == PersonAnswer.Undecided);
        Read(ByUpn, Item(ByUpn, "resolved", Contact, User) with { MatchConfirmed = true }).Should().Be(PersonAnswer.Undecided, "it answers another question");
    }

    [Fact]
    public void AnEntryAboutAMatch_IsWhole_AndAsksNothingElse()
    {
        PersonAnswersContract.InvalidMember(ByMatch).Should().BeNull();
        PersonAnswersContract.InvalidMember(ByMatch with { Id = Guid.Empty }).Should().Be("id");
        MatchQuestion good = ByMatch.Match!;
        PersonAnswersEntry[] wrong =
        [
            ByMatch with { Upn = "a@example.test" }, ByMatch with { SourceKey = "P-1" }, ByMatch with { Match = good with { MapRunId = Guid.Empty } },
            ByMatch with { Match = good with { PairId = Guid.Empty } }, ByMatch with { Match = good with { MappingVersion = -1 } },
            ByMatch with { Match = good with { MappingHash = new string('A', 64) } }, ByMatch with { Match = good with { Hash = "b" } },
            ByMatch with { Match = good with { Table = "" } }, ByMatch with { Match = good with { Table = "contact'" } },
            ByMatch with { Match = good with { Kinds = [] } }, ByMatch with { Match = good with { Kinds = [MatchPairs.KindMoved] } },
            ByMatch with { Match = good with { RecordId = null } }, ByMatch with { Match = good with { RecordId = Guid.Empty } },
        ];
        wrong.Should().OnlyContain(entry => PersonAnswersContract.InvalidMember(entry) == "match");
    }

    [Fact]
    public void TwoQuestions_AreTheSame_OnlyWhenEveryPartIs()
    {
        var good = ByMatch.Match!;
        good.IsSameAs(good with { Kinds = [MatchPairs.KindRecord] }).Should().BeTrue();
        MatchQuestion?[] others =
        [
            null, good with { MapRunId = User }, good with { MappingVersion = 2 }, good with { MappingHash = new string('c', 64) },
            good with { Kinds = [MatchPairs.KindMoved] }, good with { Table = "account" }, good with { PairId = Contact }, good with { RecordId = User },
            good with { Hash = new string('c', 64) },
        ];
        others.Should().OnlyContain(other => !good.IsSameAs(other));
    }

    [Fact]
    public void AnAnswerThatIsNotPlain_IsUndecided()
    {
        PersonAnswerItem[] ofAUser =
        [
            Item(ByUpn, null, Contact, User), Item(ByUpn, "Resolved", Contact, User), Item(ByUpn, "undecided"), Item(ByUpn, "undecided", Contact, User),
            Item(ByUpn, "resolved", Contact), Item(ByUpn, "resolved", null, User), Item(ByUpn, "resolved", Contact, User, "user-disabled"),
            Item(ByUpn, "resolved", Guid.Empty, User), Item(ByUpn, "resolved", Contact, Guid.Empty),
            Item(ByUpn, "resolved", Contact, User) with { Cause = "read-failed" },
            Item(ByUpn, "refused", code: "user-disabled") with { Cause = "read-failed" },
            Item(ByUpn, "refused", code: "user-disabled") with { ExternalAccessRemoved = false },
            Item(ByUpn, "refused"), Item(ByUpn, "refused", code: "another-code"), Item(ByUpn, "refused", user: User, code: "another-code"),
            .. CodesWithoutAUser.Select(code => Item(ByUpn, "refused", user: User, code: code)),
            .. CodesWithAUser.Select(code => Item(ByUpn, "refused", code: code)),
            .. CodesWithAUser.Select(code => Item(ByUpn, "refused", Contact, User, code)),
            .. CodesWithAUser.Select(code => Item(ByUpn, "refused", user: Guid.Empty, code: code)),
            .. CodesOfAContact.Select(code => Item(ByUpn, "refused", code: code)),
        ];
        PersonAnswerItem[] ofAContact =
        [
            Item(ByKey, "resolved"), Item(ByKey, "resolved", Contact, User), Item(ByKey, "resolved", Guid.Empty), Item(ByKey, "refused"),
            Item(ByKey, "undecided", code: "contact-not-found"),
            .. CodesOfAContact.Select(code => Item(ByKey, "refused", Contact, code: code)),
            .. CodesOfAContact.Select(code => Item(ByKey, "refused", user: User, code: code)),
            .. CodesWithoutAUser.Select(code => Item(ByKey, "refused", code: code)),
            .. CodesWithAUser.Select(code => Item(ByKey, "refused", user: User, code: code)),
        ];

        ofAUser.Should().OnlyContain(answer => Read(ByUpn, answer) == PersonAnswer.Undecided);
        ofAContact.Should().OnlyContain(answer => Read(ByKey, answer) == PersonAnswer.Undecided);
    }

    [Fact]
    public void AnEntry_IsWrittenWithTheMemberItHas_AndPrintsNoName()
    {
        JsonSerializer.Serialize(new PersonAnswersRequest { Entries = [ByUpn, ByKey] }).Should().Be(
            $$"""{"entries":[{"id":"{{ByUpn.Id}}","upn":"a@example.test"},{"id":"{{ByKey.Id}}","sourceKey":"P-1"}]}""");
        $"{ByUpn} {ByKey}".Should().NotContain("example").And.NotContain("P-1");
    }
}
