using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The section <c>people</c>: who is asked about, what is counted and what rejects or blocks. All data is synthetic.</summary>
public class PeopleCheckTests
{
    private const string Attorney = "sprk_assignedattorney1";
    private const string External = "sprk_assignedtoexternal";
    private const string Firm = "sprk_assignedlawfirm2";
    private const string Upn = "yak@example.test";

    private static readonly Guid Yak = Guid.Parse("03400000-0000-4000-8000-0000000000e1");
    private static readonly Guid Stranger = Guid.Parse("03400000-0000-4000-8000-0000000000e2");

    private static ParentScene Scene(AnswersRoutes routes, params string[] conferring)
    {
        var scene = new ParentScene { Routes = routes };
        scene.Conferring[Matters] = conferring.Length == 0 ? [Attorney, External, Firm] : conferring;
        scene.Conferring[People] = [];
        return scene;
    }

    private static UsersMap Users(string? placeholder = null, params (string Name, MappedUser Entry)[] entries) =>
        new(entries.ToDictionary(entry => entry.Name, entry => entry.Entry), new DepartedPolicy(placeholder), new Dictionary<string, string>());

    private static Dictionary<string, object?> Matter(string id, params (string Column, object? Value)[] values) => Row("matters", id, values);

    /// <summary>A matter whose column holds the contact that <c>user_ref</c> gave for a source user, as its id.</summary>
    private static Dictionary<string, object?> ByUser(string id, string user, Guid contact) =>
        Matter(id, (Attorney, contact.ToString("D")), ($"$user.{Attorney}", user), ($"$userkind.{Attorney}", "contact"));

    private static JsonObject Section(ParentScene scene) => scene.Findings.Sections["people"];

    private static JsonNode Column(ParentScene scene, string column, string table = Matters) => Section(scene)["tables"]![table]!["columns"]![column]!;

    private static string Count(ParentScene scene, string column, string member) => Column(scene, column)[member]!.ToJsonString();

    private static string Codes(ParentScene scene) => Section(scene)["codes"]!.ToJsonString();

    private static IEnumerable<string> PeopleLines(ParentScene scene) => scene.Lines.Where(line => line.Contains(" people ", StringComparison.Ordinal));

    private static string?[] AskedKeys(AnswersRoutes routes) => [.. routes.People.Calls.SelectMany(call => call.Request.Entries).Where(entry => entry.Match is null).Select(entry => entry.Upn ?? entry.SourceKey)];

    private static AnswersRoutes Routes() => new() { Answer = question => new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, Guid.NewGuid(), null, []) };

    [Fact]
    public async Task ALinkedAndAnInactiveContact_RejectTheirRows_AndTheFirstSaysWhatToDo()
    {
        using var routes = Routes();
        routes.People.Refused("L", PersonAnswersContract.ContactLinked);
        routes.People.Refused("I", PersonAnswersContract.ContactInactive);
        var scene = Scene(routes);
        scene.Records.Add(People, "L");
        scene.Records.Add(People, "I");

        await scene.With(Matters, Matter("1", (Attorney, "L")), Matter("2", (External, "I"))).CheckAsync();

        PeopleLines(scene).Should().Equal(
            $"sprk_matter 0 1 1 people rejected {StageCodes.PersonRefused} {Attorney}: The entry names the contact of an enabled user. (contact-linked) Name the user in the users map.",
            $"sprk_matter 0 2 2 people rejected {StageCodes.PersonRefused} {External}: The entry names a contact that is not active. (contact-inactive)");
        Count(scene, Attorney, "refused").Should().Be("""{"contact-linked":1}""");
        Count(scene, External, "refused").Should().Be("""{"contact-inactive":1}""");
        scene.Rejected.Should().Equal("sprk_matter:1", "sprk_matter:2");
        (Codes(scene), scene.Blocking.Contains("people")).Should().Be(("[]", false));
    }

    [Theory]
    [InlineData("read-failed", "read-failed")]
    [InlineData(null, "cause-unknown")]
    public async Task AnUndecidedAnswer_Blocks_WithItsCause(string? cause, string told)
    {
        using var routes = Routes();
        routes.People.Undecided("U", cause);
        var scene = Scene(routes);
        scene.Records.Add(People, "U");

        await scene.With(Matters, Matter("1", (Attorney, "U"))).CheckAsync();

        Codes(scene).Should().Be($$"""["{{StageCodes.PersonUndecided}}"]""");
        Section(scene)["causes"]!.ToJsonString().Should().Be($$"""{"{{told}}":1}""");
        Count(scene, Attorney, "undecided").Should().Be("1");
        scene.Blocking.Should().Contain("people");
    }

    [Fact]
    public async Task AContactThatOnlyReferentialFound_IsUndecided_AndOneThatNobodyFoundIsNot()
    {
        using var routes = Routes();
        var scene = Scene(routes);
        scene.Records.Add(People, "900");

        await scene.With(Matters, Matter("1", (Attorney, "900")), Matter("2", (Attorney, "901"))).CheckAsync();

        Count(scene, Attorney, "undecided").Should().Be("1");
        Count(scene, Attorney, "parentUnknown").Should().Be("1");
        Section(scene)["causes"]!.ToJsonString().Should().Be("""{"record-incomplete":1}""");
        PeopleLines(scene).Should().BeEmpty("referential rejects the row whose contact nobody has");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMatchOnRuleOnAnAccessGivingColumn_Blocks_WhateverRowsFillIt(bool isFilled)
    {
        using var routes = Routes();
        const string Matched = "sprk_assignedlawfirm1";

        var scene = await Scene(routes, Matched)
            .With(Clients, Row("clients", "1", ("sprk_organizationname", "Gnu Firm")))
            .With(Matters, Row("patents", "1", (isFilled ? Matched : "sprk_mattername", "Gnu Firm")))
            .CheckAsync();

        Codes(scene).Should().Be($$"""["{{StageCodes.AccessColumnMatched}}"]""");
        Count(scene, Matched, "matched").Should().Be(isFilled ? "1" : "0");
        scene.Blocking.Should().Contain("people");
    }

    [Fact]
    public async Task AValueThatNoDescriptorMakesALookup_RejectsItsRow_AndBlocks()
    {
        using var routes = Routes();

        var scene = await Scene(routes, "sprk_mattername").With(Matters, Matter("1", ("sprk_mattername", "Zebra-Title"))).CheckAsync();

        Codes(scene).Should().Be($$"""["{{StageCodes.AccessColumnUnreadable}}"]""");
        PeopleLines(scene).Should().Equal(
            $"sprk_matter 0 1 1 people rejected {StageCodes.AccessColumnUnreadable} sprk_mattername: this value names no record of a lookup.");
        scene.Blocking.Should().Contain("people");
    }

    /// <summary>The map stage staged the contact of the user "Yak" and, under a placeholder, its contact for a person who left.</summary>
    [Theory]
    [InlineData("same", "")]
    [InlineData("another", StageCodes.PersonChanged)]
    [InlineData("not in the map", StageCodes.PersonChanged)]
    public async Task AUsersMapAnswerThatNamesAnotherPersonThanTheStagedOne_Blocks(string how, string code)
    {
        using var routes = Routes();
        routes.People.Resolved(Upn, how == "another" ? Stranger : Yak, Guid.NewGuid());
        var scene = Scene(routes);
        scene.Users = Users(null, ("Yak", new MappedUser(MappedUserKind.SystemUser, Upn)));

        await scene.With(Matters, ByUser("1", how == "not in the map" ? "Gnu" : "YAK", Yak)).CheckAsync();

        Codes(scene).Should().Be(code.Length == 0 ? "[]" : $$"""["{{code}}"]""");
        Count(scene, Attorney, "users").Should().Be("1");
        Count(scene, Attorney, "changed").Should().Be(code.Length == 0 ? "0" : "1");
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, StageCodes.PersonChanged)]
    public async Task ADepartedPersonUnderAPlaceholder_IsAskedAsTheMapStageAsked(bool isLinked, string code)
    {
        const string Placeholder = "gone@example.test";
        using var routes = Routes();
        routes.People.Resolved(Placeholder, Yak, Guid.NewGuid());
        if (isLinked)
        {
            routes.People.Refused("old-7", PersonAnswersContract.ContactLinked);
        }

        var scene = Scene(routes);
        scene.Users = Users(Placeholder, ("Newt", new MappedUser(MappedUserKind.Departed, "old-7")));

        await scene.With(Matters, ByUser("1", "Newt", Yak)).CheckAsync();

        AskedKeys(routes).Should().BeEquivalentTo(Placeholder, "old-7");
        Codes(scene).Should().Be(code.Length == 0 ? "[]" : $$"""["{{code}}"]""");
    }

    [Fact]
    public async Task EachContactIsCountedByWhoNamesIt_AndByWhatTheAnswerSays()
    {
        using var routes = Routes();
        routes.People.Resolved(Upn, Yak, Guid.NewGuid(), removed: true);
        routes.People.Resolved("900", Stranger, removed: false);
        routes.People.Resolved("901", Stranger);
        var scene = Scene(routes);
        scene.Users = Users(null, ("Yak", new MappedUser(MappedUserKind.SystemUser, Upn)));
        scene.Records.Add(People, "900");
        scene.Records.Add(People, "901");
        scene.Records.Add(Clients, "55");

        await scene
            .With(Clients, Row("clients", "55", ("sprk_organizationname", "Firm")))
            .With(People, Row("people", "31"))
            .With(Matters,
                ByUser("1", "Yak", Yak),
                Matter("2", (Attorney, "900"), ($"$userkind.{Attorney}", "parent")),
                Matter("3", (Attorney, "901")),
                Matter("4", (Attorney, "31")),
                Matter("5", (External, "31"), (Firm, "55")))
            .CheckAsync();

        Column(scene, Attorney).ToJsonString().Should().Be(
            """{"rows":4,"users":1,"otherContacts":3,"otherTables":0,"createdByBatch":1,"tiedByKey":0,"externalAccessRemoved":1,"externalAccessNotKnown":1,"parentUnknown":0,"refused":{},"changed":0,"undecided":0,"matched":0,"unreadable":0}""");
        (Count(scene, Firm, "otherTables"), Count(scene, External, "createdByBatch")).Should().Be(("1", "1"));
        (Codes(scene), PeopleLines(scene).Any(), Section(scene)["countsRejectedRows"]!.GetValue<bool>()).Should().Be(("[]", false, true));
    }

    [Fact]
    public async Task AContactThatOnlyADedupeKeyTiesToARecord_HoldsTheBatch_AlsoWhenThePairIsConfirmed()
    {
        using var routes = Routes();
        var records = ParentScene.WithOneStore();
        records.Routes = routes;
        records.Pairs.People.Confirmed = _ => true;
        records.Conferring[Matters] = [Attorney];
        records.Records.Add(People, null, columns: ("emailaddress1", "gnu@example.test"));

        await records.Rule("people", "by_mail", SourceDuplicate.Flag, ExistingDuplicate.Update, "emailaddress1")
            .With(People, Row("people", "31", ("emailaddress1", "gnu@example.test")))
            .With(Matters, Matter("1", (Attorney, "31")))
            .CheckAsync();

        (Count(records, Attorney, "tiedByKey"), Count(records, Attorney, "createdByBatch"), Count(records, Attorney, "undecided")).Should().Be(("1", "0", "1"));
        Codes(records).Should().Be("""["ONBOARDING_PERSON_UNDECIDED"]""", "nothing says whether the matched contact is linked, inactive or without access");
        Section(records)["causes"]!.ToJsonString().Should().Be("""{"tied-by-key":1}""");
    }

    [Fact]
    public async Task ADroppedContactIsAskedByTheSurvivorsSourceId_AndAColumnThatGivesNoAccessIsNotAskedAbout()
    {
        using var routes = Routes();
        var scene = Scene(routes, Attorney);
        scene.Conferring[People] = [];

        await scene.Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "emailaddress1")
            .With(People,
                Row("people", "31", ("emailaddress1", "a@example.test")),
                Row("people", "32", ("emailaddress1", "a@example.test")))
            .With(Matters, Matter("1", (Attorney, "32")), Matter("2", (External, "900")))
            .CheckAsync();

        AskedKeys(routes).Should().Equal("31");
        Section(scene)["tables"]![Matters]!["columns"]!.AsObject().Select(column => column.Key).Should().Equal(Attorney);
    }

    [Fact]
    public async Task ADroppedRowIsNotAskedAbout()
    {
        using var routes = Routes();

        var scene = await Scene(routes, Attorney).Rule("matters", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_mattername")
            .With(Matters, Matter("1", ("sprk_mattername", "Same")), Matter("2", ("sprk_mattername", "Same"), (Attorney, "900")))
            .CheckAsync();

        routes.People.Calls.Should().BeEmpty();
        Section(scene)["tables"]![Matters]!["columns"]!.ToJsonString().Should().Be("{}");
    }

    [Fact]
    public async Task ATableWhoseColumnsTheRouteDidNotGiveReadsNotKnown()
    {
        using var routes = Routes();
        var scene = new ParentScene { Routes = routes };
        scene.Conferring[People] = [];

        await scene.With(Matters, Matter("1", (Attorney, "900"))).CheckAsync();

        Section(scene)["tables"]![Matters]!.ToJsonString().Should().Be("\"not known\"");
        routes.People.Calls.Should().BeEmpty();
        scene.Blocking.Should().NotContain("people");
    }

    [Theory]
    [InlineData(200, false)]
    [InlineData(201, true)]
    public async Task MoreQuestionsThanTheCallsAllow_StopTheRunBeforeTheFirstCall(int questions, bool isStopped)
    {
        using var routes = Routes();
        var scene = Scene(routes);
        scene.Options.MaxAnswerCalls = 1;
        scene.RowsPerPart = 1000;
        scene.With(Matters, [.. Enumerable.Range(1, questions).Select(number => Matter($"{number}", (Attorney, $"k{number}")))]);

        var check = () => scene.CheckAsync();

        if (!isStopped)
        {
            await check.Should().NotThrowAsync();
            routes.People.Calls.Should().ContainSingle();
            return;
        }

        (await check.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_TOO_MANY_QUESTIONS");
        routes.People.Calls.Should().BeEmpty();
        scene.Logs.Should().Contain(line => line.Contains("Section=people", StringComparison.Ordinal)
            && line.Contains("Questions=more than 200", StringComparison.Ordinal) && line.Contains("Calls=more than 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AUsersMapEntryThatTheRouteRefusesNow_RejectsItsRows()
    {
        using var routes = Routes();
        routes.People.Refused(Upn, PersonAnswersContract.UserDisabled);
        var scene = Scene(routes);
        scene.Users = Users(null, ("Yak", new MappedUser(MappedUserKind.SystemUser, Upn)));

        await scene.With(Matters, ByUser("1", "Yak", Yak)).CheckAsync();

        PeopleLines(scene).Should().Equal(
            $"sprk_matter 0 1 1 people rejected {StageCodes.PersonRefused} {Attorney}: {UserCodes.Reason(PersonAnswersContract.UserDisabled)} (user-disabled)");
        Count(scene, Attorney, "refused").Should().Be("""{"user-disabled":1}""");
        Count(scene, Attorney, "users").Should().Be("1");
    }

    [Fact]
    public async Task AnUndecidedUsersMapEntry_Blocks_WithItsCause()
    {
        using var routes = Routes();
        routes.People.Undecided(Upn, "read-failed");
        var scene = Scene(routes);
        scene.Users = Users(null, ("Yak", new MappedUser(MappedUserKind.SystemUser, Upn)));

        await scene.With(Matters, ByUser("1", "Yak", Yak)).CheckAsync();

        Codes(scene).Should().Be($$"""["{{StageCodes.PersonUndecided}}"]""");
        Section(scene)["causes"]!.ToJsonString().Should().Be("""{"read-failed":1}""");
        (Count(scene, Attorney, "undecided"), Count(scene, Attorney, "changed")).Should().Be(("1", "0"));
        scene.Blocking.Should().Contain("people");
    }

    [Fact]
    public async Task AContactKeyThatTwoRowsHave_IsUnknown_AndNotAsked()
    {
        using var routes = Routes();

        var scene = await Scene(routes, Attorney)
            .With(People, Row("people", "31"), Row("people", "31"))
            .With(Matters, Matter("1", (Attorney, "31")))
            .CheckAsync();

        (Count(scene, Attorney, "parentUnknown"), Count(scene, Attorney, "otherContacts")).Should().Be(("1", "1"));
        routes.People.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AColumnThatTheRouteNamesInAnotherCase_IsJudged()
    {
        using var routes = Routes();
        routes.People.Refused("L", PersonAnswersContract.ContactLinked);
        var scene = Scene(routes, "SPRK_AssignedAttorney1");
        scene.Records.Add(People, "L");

        await scene.With(Matters, Matter("1", (Attorney, "L"))).CheckAsync();

        Count(scene, Attorney, "refused").Should().Be("""{"contact-linked":1}""");
    }

    [Fact]
    public async Task NoKeyUserNameOrEmailStandsInTheSectionTheReasonsOrTheLogs()
    {
        using var routes = Routes();
        routes.People.Refused("Walrus-Key", PersonAnswersContract.ContactLinked);
        routes.People.Undecided("yak@example.test", "read-failed");
        var scene = Scene(routes);
        scene.Users = Users(null, ("Yak-User", new MappedUser(MappedUserKind.SystemUser, Upn)));

        await scene.With(Matters, ByUser("1", "Yak-User", Yak), Matter("2", (Attorney, "Walrus-Key")), Matter("3", (External, "Lynx-Key")))
            .CheckAsync();

        var told = Section(scene).ToJsonString() + string.Join('\n', scene.Logs)
            + string.Join('\n', PeopleLines(scene).Select(line => line[(line.IndexOf(" rejected ", StringComparison.Ordinal) + 1)..]));
        told.Should().NotContainAny("Yak", "Walrus", "Lynx", "example.test");
    }

    /// <summary>The job maps the files itself: a user field and a parent key in two columns that give access.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThroughTheJob_AUsersContactAndAParentKeyAreAskedAbout_AndTheReportHasTheSection(bool isChanged)
    {
        var definition = ValidateSample.Definition.ReplaceLineEndings("\n")
            .Replace("sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT] }\n",
                "sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT] }\n      sprk_assignedattorney1: { parent: people, fn: parent_key, args: [PERSON] }\n",
                StringComparison.Ordinal)
            .Replace("sprk_mattername: { fn: trim, args: [TITLE] }\n",
                "sprk_mattername: { fn: trim, args: [TITLE] }\n        sprk_assignedattorney2: { fn: user_ref, args: [LAWYER] }\n", StringComparison.Ordinal);
        const string Cases = "CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE,PERSON,LAWYER\n1,PAT,Zebra-Title,2026-02-01,10,OPEN,22,Yak-User\n";
        using var sample = await ValidateSample.ExtractedAsync(cases: Cases, definition: definition);
        sample.Schema.Column(ValidateSample.Matters, new ColumnMetadata("sprk_assignedattorney1", "Lookup", true, false, null, Targets: [ValidateSample.People], IsValidForCreate: true));
        sample.Schema.Column(ValidateSample.Matters, new ColumnMetadata("sprk_assignedattorney2", "Lookup", true, false, null, Targets: [ValidateSample.People], IsValidForCreate: true));
        sample.Routes.Owners = response => response with
        {
            ConferringColumns = response.ConferringColumns!.ToDictionary(
                table => table.Key, _ => (IReadOnlyList<string>)["sprk_assignedattorney1", "sprk_assignedattorney2"]),
        };
        sample.Routes.People.Resolved("yak@example.test", Yak, Guid.NewGuid());
        sample.Routes.People.Refused("22", PersonAnswersContract.ContactLinked);
        (await sample.MapAsync()).Should().BeNull();
        if (isChanged)
        {
            sample.Routes.People.Resolved("yak@example.test", Stranger, Guid.NewGuid());
        }

        (await sample.ValidateAsync()).Should().Be(isChanged ? "ONBOARDING_VALIDATION_BLOCKED" : null);

        var section = sample.Report()!.Value.Json["sections"]!["people"]!;
        section["codes"]!["entries"]!.ToJsonString().Should().Be(isChanged ? $$"""["{{StageCodes.PersonChanged}}"]""" : "[]");
        var columns = section["tables"]![ValidateSample.Matters]!["columns"]!;
        (columns["sprk_assignedattorney1"]!["refused"]!.ToJsonString(), columns["sprk_assignedattorney2"]!["users"]!.ToJsonString())
            .Should().Be(("""{"contact-linked":1}""", "1"));
        sample.Rows().Should().ContainSingle(row => row.Contains(StageCodes.PersonRefused, StringComparison.Ordinal))
            .Which.Should().NotContain("example.test").And.NotContain("Yak-User");
    }
}
