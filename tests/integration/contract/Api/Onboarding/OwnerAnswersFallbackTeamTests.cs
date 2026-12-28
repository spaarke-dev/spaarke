using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;
using World = Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding.OwnerAnswersWorld;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;

/// <summary>
/// The rows the batch's fallback team owns (data-onboarding task 035): each condition, both reasons, and what the owner-answers route says
/// of the team. Which team may be one is <see cref="FallbackTeamCheckTests"/>.
/// </summary>
public sealed class OwnerAnswersFallbackTeamTests
{
    private const string Event = "sprk_event";
    private const string Communication = "sprk_communication";
    private const string Document = "sprk_document";
    private const string Project = "sprk_project";
    private const string MatterTable = "sprk_matter";
    private const string Contact = "contact";
    private const string FaultCode = "onboarding.owner_answers.unavailable";
    private const string ActingUserCode = "onboarding.owner_answers.acting_user_refused";

    private readonly World _world = new() { AskedWithTeam = World.FallbackTeam };

    private static OwnerQuestion Ask(
        string table, OwnerQuestionParent? parent = null, Guid? pairType = null, Guid? pairRecord = null, Guid? actingUser = null) =>
        new(table, parent is { } named ? [named] : [], pairType, pairRecord, actingUser);

    private static readonly OwnerQuestionParent CanonicalDocument = new("sprk_canonicaldocument", Document, World.CanonicalDocument);

    private static readonly string[] TakingTables = [MatterTable, Project, Event, Document];

    public static TheoryData<string> TablesThatTakeATeam() => new(TakingTables);

    /// <summary>The refusal of the resolver that says: no parent and no acting user.</summary>
    private static RecordOwnerResolution Marked =>
        RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "test") with { NoParentAndNoActingUser = true };

    private static void ShouldBeRefused(OwnerAnswerItem answer, string code, string because = "")
    {
        answer.Code.Should().Be(code, because);
        answer.State.Should().Be(OwnerAnswersContract.RefusedState, because);
        answer.TeamId.Should().BeNull();
        answer.Reason.Should().BeNull();
    }

    // ── Both reasons ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(TablesThatTakeATeam))]
    public async Task ARowThatNamesNothing_WithNoActingUser_IsTheTeams(string table)
    {
        var answer = await _world.AnswerAsync(Ask(table));

        answer.State.Should().Be("owned_by_fallback", answer.Code);
        answer.TeamId.Should().Be(World.FallbackTeam);
        answer.Reason.Should().Be("no_owner_source");
        answer.Code.Should().BeNull();
        answer.Parents.Should().BeEmpty();
        (await _world.AskAsync(Ask(table))).Should().Be(OwnerAnswer.OwnedByFallback(World.FallbackTeam, OwnerFallbackReason.NoOwnerSource));
    }

    [Theory]
    [MemberData(nameof(TablesThatTakeATeam))]
    public async Task ARowThatNamesNothing_WhoseActingUserMayNotOwnIt_IsTheTeams(string table)
    {
        foreach (var user in new[] { World.DisabledPerson, World.Application, World.Outsider, Guid.NewGuid() })
        {
            var answer = await _world.AnswerAsync(Ask(table, actingUser: user));

            answer.State.Should().Be("owned_by_fallback", answer.Code);
            answer.TeamId.Should().Be(World.FallbackTeam);
            answer.Reason.Should().Be("acting_user_refused");
            answer.Code.Should().BeNull();
            answer.Parents.Should().BeEmpty();
        }

        (await _world.AskAsync(Ask(table, actingUser: World.DisabledPerson)))
            .Should().Be(OwnerAnswer.OwnedByFallback(World.FallbackTeam, OwnerFallbackReason.ActingUserRefused));
    }

    // ── Each condition alone missing ──────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(TablesThatTakeATeam))]
    public async Task WithoutATeam_TheRefusalStands(string table)
    {
        _world.AskedWithTeam = null;

        ShouldBeRefused(await _world.AnswerAsync(Ask(table)), RecordOwnerRefusal.NoOwnerSource);
        ShouldBeRefused(await _world.AnswerAsync(Ask(table, actingUser: World.DisabledPerson)), ActingUserCode);
    }

    [Theory]
    [MemberData(nameof(TablesThatTakeATeam))]
    public async Task AnActingUserWhoMayOwnTheRow_IsAskedFirst(string table)
    {
        var answer = await _world.AnswerAsync(Ask(table, actingUser: World.Person));

        answer.State.Should().Be(OwnerAnswersContract.OwnedState, answer.Code);
        answer.TeamId.Should().Be(Directory.CustomerChildTeam);
        answer.Reason.Should().BeNull();
    }

    /// <summary>Neither record gives an owner, and each is named: the row is for a person to correct.</summary>
    [Fact]
    public async Task ARowThatNamesARecord_IsNeverTheTeams()
    {
        _world.ResolverAnswer = Marked;

        foreach (var (question, code) in new[]
                 {
                     (Ask(Document, CanonicalDocument), RecordOwnerRefusal.NoOwnerSource),
                     (Ask(Document, CanonicalDocument, actingUser: World.DisabledPerson), ActingUserCode),
                     (Ask(Event, pairType: World.ContactType, pairRecord: World.Contact), RecordOwnerRefusal.NoOwnerSource),
                     (Ask(Event, pairType: World.ContactType, pairRecord: World.Contact, actingUser: World.DisabledPerson), ActingUserCode),
                 })
        {
            ShouldBeRefused(await _world.AnswerAsync(question), code, $"{question}");
        }
    }

    /// <summary>The resolver gives such a document the answer of one that names nothing, mark included. The question names the message, so the
    /// team is not even checked.</summary>
    [Fact]
    public async Task ADocumentUnderAnUnfiledCommunication_IsNeverTheTeams_AndTheTeamIsNotChecked()
    {
        var message = Guid.Parse("03540000-0000-4000-8000-0000000000c1");
        _world.Directory.WithRecord(Communication, message, Directory.ChildBu);
        var directory = new DirectMessageOwnerTeamDouble().WithDirectTeam(Guid.NewGuid());
        _world.DirectTeam = directory.Lookup();
        var column = OwnershipLookups.ByTable[Document].Single(l => l.Target == Communication).Column;

        ShouldBeRefused(await _world.AnswerAsync(Ask(Document, new OwnerQuestionParent(column, Communication, message))), RecordOwnerRefusal.NoOwnerSource);
        directory.Reads.Should().Be(0);
        _world.Directory.QueriedEntities.Should().Contain(Communication).And.NotContain("team");
    }

    /// <summary>The same code without the resolver's mark is another refusal.</summary>
    [Theory]
    [MemberData(nameof(TablesThatTakeATeam))]
    public async Task ARefusalWithoutTheResolversMark_IsNeverTheTeams(string table)
    {
        _world.ResolverAnswer = Marked with { NoParentAndNoActingUser = false };
        ShouldBeRefused(await _world.AnswerAsync(Ask(table)), RecordOwnerRefusal.NoOwnerSource);
        ShouldBeRefused(await _world.AnswerAsync(Ask(table, actingUser: World.DisabledPerson)), ActingUserCode);

        _world.ResolverAnswer = Marked;
        (await _world.AnswerAsync(Ask(table))).State.Should().Be("owned_by_fallback", "the same answer with the mark");
    }

    /// <summary>A table with a rule of its own for a row filed under nothing keeps that rule, whoever the acting user is.</summary>
    [Fact]
    public async Task ACommunication_TakesNoTeam_ForEitherReason()
    {
        ShouldBeRefused(await _world.AnswerAsync(Ask(Communication)), RecordCreationRefusal.OwnershipExceptionCode);
        ShouldBeRefused(await _world.AnswerAsync(Ask(Communication, actingUser: World.DisabledPerson)), ActingUserCode);
    }

    [Fact]
    public async Task AContact_TakesNoTeam()
    {
        (await _world.AnswerAsync(Ask(Contact))).State.Should().Be(OwnerAnswersContract.OwnedState, "the customer's own team owns it");

        _world.ResolverAnswer = Marked;
        ShouldBeRefused(await _world.AnswerAsync(Ask(Contact)), RecordOwnerRefusal.NoOwnerSource);
        ShouldBeRefused(await _world.AnswerAsync(Ask(Contact, actingUser: World.DisabledPerson)), ActingUserCode);
    }

    /// <summary>What the route answers for a table is what the load accepts for it.</summary>
    [Fact]
    public void WhichTablesTakeATeam_IsWhatTheLoadJudges()
    {
        foreach (var table in OwnershipLookups.ByTable.Keys)
        {
            OwnerAnswersService.TakesFallbackTeam(table, RecordTableRules.Find(table)!)
                .Should().Be(new OwnerJudgment(table).TakesFallbackTeam, table)
                .And.Be(TakingTables.Contains(table), table);
        }
    }

    [Theory]
    [MemberData(nameof(TablesThatTakeATeam))]
    public async Task AnActingUserWhoCouldNotBeRead_IsAFault_AndNeverTheTeams(string table)
    {
        _world.Directory.BeforeAnswer = query =>
        {
            if (query.EntityName == "systemuser")
                throw new TimeoutException();
        };

        ShouldBeRefused(await _world.AnswerAsync(Ask(table, actingUser: World.Person)), FaultCode);
        (await _world.AnswerAsync(Ask(table))).State.Should().Be("owned_by_fallback", "nobody is named here, so nobody is read");
    }

    /// <summary>A user who is there but whose state was not returned is not one who may not act; a user who is not there is.</summary>
    [Theory]
    [MemberData(nameof(TablesThatTakeATeam))]
    public async Task AnActingUserWhoseStateWasNotReturned_IsAFault_AndNeverTheTeams(string table)
    {
        _world.Directory.WithUserState(World.Person, disabled: null);

        ShouldBeRefused(await _world.AnswerAsync(Ask(table, actingUser: World.Person)), FaultCode);
        (await _world.AnswerAsync(Ask(table, actingUser: Guid.NewGuid()))).Reason.Should().Be("acting_user_refused", "nobody has this id");
    }

    /// <summary>A resolver that answers without an owner and without a refusal: the create's own refusal, which carries no mark.</summary>
    [Theory]
    [MemberData(nameof(TablesThatTakeATeam))]
    public async Task ARowThatWouldKeepItsCreator_IsNeverTheTeams(string table)
    {
        _world.ResolverAnswer = new RecordOwnerResolution(RecordOwnerOutcome.Unchanged, null, null, "keeps its creator");

        ShouldBeRefused(await _world.AnswerAsync(Ask(table)), "onboarding.owner_answers.keeps_creator");
        ShouldBeRefused(await _world.AnswerAsync(Ask(table, actingUser: World.DisabledPerson)), "onboarding.owner_answers.keeps_creator");
    }

    // ── The check of the team ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ATeamThatIsNotAllowed_LeavesTheRefusalAsItIs()
    {
        _world.AskedWithTeam = Directory.ChildTeam;

        ShouldBeRefused(await _world.AnswerAsync(Ask(MatterTable)), RecordOwnerRefusal.NoOwnerSource);
        ShouldBeRefused(await _world.AnswerAsync(Ask(MatterTable, actingUser: World.DisabledPerson)), ActingUserCode);
    }

    [Fact]
    public async Task ACheckThatCouldNotFinish_IsAFault_ThatIsNotKept()
    {
        var directory = new DirectMessageOwnerTeamDouble { Faults = true }.WithDirectTeam(Guid.NewGuid());
        _world.DirectTeam = directory.Lookup();
        var answers = _world.Answers();
        var question = Ask(MatterTable);

        ShouldBeRefused((await answers.AnswerAsync([new(Guid.NewGuid(), question)], World.FallbackTeam, CancellationToken.None)).Single(), FaultCode);
        directory.Faults = false;
        directory.Team(Directory.SecureNamedTeam, "Secure Record Owners", DirectMessageOwnerTeamDouble.RootUnitId);
        var again = (await answers.AnswerAsync([new(Guid.NewGuid(), question)], World.FallbackTeam, CancellationToken.None)).Single();

        again.State.Should().Be("owned_by_fallback", again.Code);
    }

    [Fact]
    public async Task TheTeamIsChecked_OnlyWhenAQuestionNeedsIt_AndOnce()
    {
        var directory = new DirectMessageOwnerTeamDouble().WithDirectTeam(Guid.NewGuid());
        _world.DirectTeam = directory.Lookup();
        static AskedOwnerQuestion Asked(OwnerQuestion question) => new(Guid.NewGuid(), question);

        await _world.Answers().AnswerAsync(
            [
                Asked(Ask(MatterTable, actingUser: World.Person)), Asked(Ask(Contact)), Asked(Ask(Communication)),
                Asked(Ask(Document, CanonicalDocument)), Asked(Ask(Event, pairType: World.MatterType, pairRecord: World.SecureMatter)),
            ], World.FallbackTeam, CancellationToken.None);
        directory.Reads.Should().Be(0);

        await _world.Answers().AnswerAsync([Asked(Ask(MatterTable))], World.FallbackTeam, CancellationToken.None);
        var one = directory.Reads;
        one.Should().BePositive();
        await _world.Answers().AnswerAsync(
            [Asked(Ask(MatterTable)), Asked(Ask(Event)), Asked(Ask(Project, actingUser: World.Application))], World.FallbackTeam, CancellationToken.None);
        directory.Reads.Should().Be(2 * one, "one check per call");
    }

    // ── The route: which team, what it says of it, and what it logs ───────────────────────────────────────────────

    private static readonly Guid First = Guid.Parse("03540000-0000-4000-8000-000000000001");
    private static readonly Guid Second = Guid.Parse("03540000-0000-4000-8000-000000000002");

    private static readonly object TwoUnowned = new
    {
        questions = new object[]
        {
            new { id = First, table = MatterTable, parents = Array.Empty<object>() },
            new { id = Second, table = Event, parents = Array.Empty<object>(), actingUserId = World.DisabledPerson },
        },
    };

    private async Task<(OwnerAnswersResponse Read, string Text)> RouteAsync(object? body = null)
    {
        await using var host = await _world.StartAsync();
        var response = await host.AskAsync(body ?? TwoUnowned);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return ((await response.Content.ReadFromJsonAsync<OwnerAnswersResponse>())!, text);
    }

    private void Stage(Guid? chosen, Guid? approved = null)
    {
        _world.BatchRow = World.BatchIn(ImportBatchStatus.Staged, null);
        _world.HoldTeam(chosen, approved);
    }

    [Fact]
    public async Task WhileStaged_TheChosenTeamOwnsTheRows_AndIsShownWithItsPeople()
    {
        Stage(World.FallbackTeam);

        var (read, text) = await RouteAsync();

        string Item(Guid id, string reason) =>
            $$"""{"id":"{{id}}","state":"owned_by_fallback","teamId":"{{World.FallbackTeam}}","parents":[],"reason":"{{reason}}"}""";
        text.Should().StartWith($$"""{"batchStatus":"staged","answers":[{{Item(First, "no_owner_source")}},{{Item(Second, "acting_user_refused")}}],""")
            .And.EndWith($$$""","fallbackTeam":{"id":"{{{World.FallbackTeam}}}","name":"{{{World.FallbackTeamName}}}","enabledPeople":2}}""");
        OwnerAnswersContract.ReadFallbackTeam(read, OwnerAnswerUse.Preview)
            .Should().Be(new OwnerAnswersFallbackTeam(World.FallbackTeam, World.FallbackTeamName, 2));
        var answers = OwnerAnswersContract.Read(read, [First, Second], OwnerAnswerUse.Preview);
        answers[First].Should().Be(OwnerAnswer.OwnedByFallback(World.FallbackTeam, OwnerFallbackReason.NoOwnerSource));
        answers[Second].Should().Be(OwnerAnswer.OwnedByFallback(World.FallbackTeam, OwnerFallbackReason.ActingUserRefused));
    }

    /// <summary>A Staged batch goes by its choice alone.</summary>
    [Fact]
    public async Task WhileStaged_AnApprovedTeamThatIsNotChosen_OwnsNothing()
    {
        Stage(chosen: null, approved: World.FallbackTeam);

        var (read, text) = await RouteAsync();

        read.Answers!.Select(a => a.Code).Should().Equal(RecordOwnerRefusal.NoOwnerSource, ActingUserCode);
        text.Should().NotContain("fallbackTeam");
    }

    [Fact]
    public async Task WhileLoading_TheApprovedTeamOwnsTheRows_AndIsNotShown()
    {
        _world.HoldTeam(World.FallbackTeam, World.FallbackTeam);

        var (read, text) = await RouteAsync();

        text.Should().NotContain("fallbackTeam").And.NotContain(World.FallbackTeamName);
        var answers = OwnerAnswersContract.Read(read, [First, Second], OwnerAnswerUse.Write);
        answers[First].Should().Be(OwnerAnswer.OwnedByFallback(World.FallbackTeam, OwnerFallbackReason.NoOwnerSource));
        answers[Second].Should().Be(OwnerAnswer.OwnedByFallback(World.FallbackTeam, OwnerFallbackReason.ActingUserRefused));
    }

    [Fact]
    public async Task TheTeamIsShown_AlsoWhenNoQuestionNeedsIt()
    {
        Stage(World.FallbackTeam);

        (await RouteAsync(OwnerAnswersHost.ValidBody)).Read.FallbackTeam!.Id.Should().Be(World.FallbackTeam);
    }

    [Theory]
    [InlineData("no team")]
    [InlineData("a team that is not allowed")]
    [InlineData("a check that could not finish")]
    public async Task TheTeamIsLeftOut_WhenThereIsNoneThatPasses(string why)
    {
        Stage(why switch { "no team" => null, "a team that is not allowed" => Directory.ChildTeam, _ => World.FallbackTeam });
        var unfinished = why == "a check that could not finish";
        if (unfinished)
            _world.DirectTeam = new DirectMessageOwnerTeamDouble { Faults = true }.Lookup();

        var (read, text) = await RouteAsync();

        text.Should().NotContain("fallbackTeam");
        read.Answers!.Select(a => a.Code).Should().Equal(
            unfinished ? [FaultCode, FaultCode] : [RecordOwnerRefusal.NoOwnerSource, ActingUserCode]);
    }

    [Fact]
    public async Task PeopleThatCouldNotBeCounted_AreLeftOut_WhichIsNotZero()
    {
        Stage(World.FallbackTeam);
        _world.Directory.WithUserState(World.Outsider, disabled: null);

        var (read, text) = await RouteAsync();

        text.Should().NotContain("enabledPeople");
        OwnerAnswersContract.ReadFallbackTeam(read, OwnerAnswerUse.Preview)!.EnabledPeople.Should().BeNull();
    }

    [Fact]
    public async Task TheLog_CountsTheAnswersPerReason_AndNamesNoTeamAndNoPerson()
    {
        Stage(World.FallbackTeam);

        await RouteAsync(new
        {
            questions = new object[]
            {
                new { id = First, table = MatterTable, parents = Array.Empty<object>() },
                new { id = Second, table = Event, parents = Array.Empty<object>() },
                new { id = Guid.Parse("03540000-0000-4000-8000-000000000003"), table = Event, parents = Array.Empty<object>(), actingUserId = World.DisabledPerson },
            },
        });

        _world.Log.Entries.Should().ContainSingle(e => e.Message.Contains("0 owned, 0 secure, 0 refused", StringComparison.Ordinal))
            .Which.Message.Should().Contain("2 without an owner source").And.Contain("1 with an acting user who may not own them");
        _world.Log.Written.Concat(_world.AnswersLog.Written).Should().NotContain(line =>
            line.Contains(World.FallbackTeamName, StringComparison.OrdinalIgnoreCase)
            || line.Contains(World.DisabledPerson.ToString(), StringComparison.OrdinalIgnoreCase));
    }
}
