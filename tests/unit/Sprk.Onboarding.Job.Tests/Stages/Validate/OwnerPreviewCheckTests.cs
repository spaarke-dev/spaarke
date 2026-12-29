using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The section <c>owners</c>: what is asked, what is counted and which rows are rejected. All data is synthetic.</summary>
public class OwnerPreviewCheckTests
{
    private static readonly Guid TeamA = Guid.Parse("03400000-0000-4000-8000-0000000000b1");
    private static readonly Guid TeamB = Guid.Parse("03400000-0000-4000-8000-0000000000b2");
    private static readonly Guid Ann = Guid.Parse("03400000-0000-4000-8000-0000000000c1");
    private static readonly Guid Ben = Guid.Parse("03400000-0000-4000-8000-0000000000c2");
    private static readonly Guid Cas = Guid.Parse("03400000-0000-4000-8000-0000000000c3");
    private static readonly Guid Dee = Guid.Parse("03400000-0000-4000-8000-0000000000c4");

    private static Dictionary<string, object?> Matter(string id, Guid? creator = null, string? code = null, string? name = null) =>
        Row("matters", id, ("$creatorid", creator?.ToString("D")), ("$creatorcode", code), ("sprk_mattername", name));

    private static Dictionary<string, object?> Event(string id, params (string Column, object? Value)[] values) => Row("events", id, values);

    private static OwnerAnswerItem Owned(OwnerAnswersQuestion question, Guid team) =>
        new(question.Id, OwnerAnswersContract.OwnedState, team, null, []);

    private static OwnerAnswerItem Fallback(OwnerAnswersQuestion question, string reason) =>
        new(question.Id, OwnerAnswersContract.OwnedByFallbackState, TeamB, null, [], reason);

    private static OwnerAnswerItem Refused(OwnerAnswersQuestion question, string code) =>
        new(question.Id, OwnerAnswersContract.RefusedState, null, code, []);

    private static JsonObject Section(ParentScene scene) => scene.Findings.Sections["owners"];

    private static string Table(ParentScene scene, string table, string member) => Section(scene)["tables"]![table]![member]!.ToJsonString();

    private static string Under(ParentScene scene, string table) => Section(scene)["tables"]![table]!["underBatchParent"]!.ToJsonString();

    private static List<OwnerAnswersQuestion> Asked(AnswersRoutes routes) => [.. routes.OwnerCalls.SelectMany(call => call.Questions)];

    /// <summary>The job's descriptors with one more table, and a lookup to it from <paramref name="under"/>.</summary>
    private static TableDescriptorRegistry WithTable(string table, string under, string by)
    {
        var added = new TableDescriptorFile($"{table}.json", $$"""
            { "table": "{{table}}", "entitySet": "{{table}}s", "primaryKey": "{{table}}id", "alternateKeyName": "{{table}}_sourcekey",
              "columns": ["sprk_name", "statuscode"], "parentLookups": [], "hasSourceChoice": false,
              "triggerPolicy": { "statusColumn": "statuscode", "codeColumns": [], "activeStatusCodes": [1] } }
            """);
        var files = TableDescriptorFile.Embedded().Select(file =>
        {
            if (file.Name != $"{under}.json")
            {
                return file;
            }

            var json = JsonNode.Parse(file.Json)!;
            json["parentLookups"]!.AsArray().Add(new JsonObject
            {
                ["column"] = by,
                ["navigationProperty"] = by,
                ["targetTable"] = table,
                ["targetEntitySet"] = $"{table}s",
            });
            return file with { Json = json.ToJsonString() };
        });
        return new TableDescriptorRegistry([.. files, added], RecordInvariants.Entries);
    }

    private static IEnumerable<string> OwnerLines(ParentScene scene) => scene.Lines.Where(line => line.Contains(" owners ", StringComparison.Ordinal));

    [Fact]
    public async Task ARefusedAnswer_RejectsItsRows_WithTheRoutesCode_AndTheirChildrenWithThem()
    {
        using var routes = new AnswersRoutes
        {
            Answer = question => question.ActingUserId == Ann ? Refused(question, "sample.refused") : Owned(question, TeamA),
        };

        var scene = await new ParentScene { Routes = routes }
            .With(Matters, Matter("1", Ann), Matter("2", Ben), Matter("3", Ann))
            .With(Events, Event("11", ("sprk_regardingmatter", "1")))
            .CheckAsync();

        OwnerLines(scene).Should().BeEquivalentTo(
            $"sprk_matter 0 1 1 owners rejected {StageCodes.OwnerRefused} Spaarke gives this row no owner (sample.refused).",
            $"sprk_matter 1 1 3 owners rejected {StageCodes.OwnerRefused} Spaarke gives this row no owner (sample.refused).");
        scene.Rejected.Should().Equal("sprk_matter:1", "sprk_matter:3", "sprk_event:1");
        Table(scene, Matters, "refused").Should().Be("""{"sample.refused":2}""");
        Table(scene, Matters, "teams").Should().Be($$"""{"{{TeamA:D}}":1}""");
        Table(scene, Matters, "rejected").Should().Be("2");
        Table(scene, Matters, "findings").Should().Be($$"""[{"field":"owner","code":"{{StageCodes.OwnerRefused}}","count":2}]""");
        Under(scene, Events).Should().Contain("""
            "refused":{"sample.refused":1}
            """.Trim());
        (Section(scene)["countsRejectedRows"]!.GetValue<bool>(), scene.Blocking.Contains("owners")).Should().Be((true, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUndecidedAnswer_Blocks_WithTheNumberOfRows(bool isAnswered)
    {
        using var routes = new AnswersRoutes
        {
            Answer = question => question.ActingUserId == Ann ? null : Owned(question, TeamA),
        };
        if (!isAnswered)
        {
            routes.Owners = _ => null; // no response at all
        }

        var scene = await new ParentScene { Routes = routes }
            .With(Matters, Matter("1", Ann), Matter("2", Ben))
            .With(Events, Event("11", ("sprk_regardingmatter", "1")), Event("12", ("sprk_regardingmatter", "1")))
            .CheckAsync();

        scene.Blocking.Should().Contain("owners");
        Section(scene)["codes"]!.ToJsonString().Should().Be($$"""["{{StageCodes.OwnerUndecided}}"]""");
        Section(scene)["undecided"]!.ToJsonString().Should().Be(isAnswered ? "3" : "4");
        OwnerLines(scene).Should().BeEmpty("an answer that was not given rejects no row");
    }

    [Fact]
    public async Task EqualQuestionsAreAskedOnce_TheActingUserOnlyWhereNoParentDecides_AndNothingAboutDroppedOrSkippedRows()
    {
        using var routes = new AnswersRoutes { Answer = question => Owned(question, TeamA) };
        var records = ParentScene.WithOneStore();
        var existing = records.Records.Add(Matters, "900");

        var scene = new ParentScene { Records = records.Records, Existing = records.Records, Routes = routes }
            .Rule("matters", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Skip, "sprk_mattername");
        records.Records.Add(Matters, null, columns: ("sprk_mattername", "Zebra-Skipped"));
        await scene
            .With(Matters, Matter("1", Ann), Matter("2", Ann), Matter("3", Ben, name: "Same"), Matter("4", Cas, name: "Same"),
                Matter("5", Dee, name: "Zebra-Skipped"))
            .With(Events, Event("11", ("sprk_regardingmatter", "900"), ("$creatorid", Ben.ToString("D"))))
            .CheckAsync();

        var asked = Asked(routes);
        asked.Select(question => (question.Table, question.ActingUserId)).Should().BeEquivalentTo(
            new (string, Guid?)[] { (Matters, Ann), (Matters, Ben), (Events, null) });
        asked.Single(question => question.Table == Events).Parents.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new OwnerAnswersQuestionParent { Column = "sprk_regardingmatter", Id = existing.Id });
        Table(scene, Matters, "teams").Should().Be($$"""{"{{TeamA:D}}":3}""");
    }

    /// <summary>Events 11 to 13 hang from matters, 12 from the row that stands for a dropped one, and event 14 from a record. Messages
    /// 21 to 23 hang from a matter through an event, 24 from two matters and 25 from a record and from a matter.</summary>
    [Fact]
    public async Task RowsUnderABatchParent_AreCountedByTheOutcomeOfTheTopRow()
    {
        using var routes = new AnswersRoutes
        {
            Answer = question => question.Table == Events ? Owned(question, TeamB)
                : question.ActingUserId == Ann ? Owned(question, TeamA)
                : question.ActingUserId == Ben ? Fallback(question, OwnerAnswersContract.ActingUserRefusedReason)
                : question.ActingUserId == Cas ? new OwnerAnswerItem(question.Id, OwnerAnswersContract.SecureState, null, null, [])
                : Refused(question, "sample.none"),
        };
        var records = new StoredParents();
        records.Add(Matters, "900");

        var scene = await new ParentScene { Records = records, Routes = routes }
            .Rule("matters", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_mattername")
            .With(Matters, Matter("1", Ann), Matter("2", Ben, name: "Same"), Matter("3", Dee, name: "Same"), Matter("4", Cas))
            .With(Events,
                Event("11", ("sprk_regardingmatter", "1")),
                Event("12", ("sprk_regardingmatter", "3")),
                Event("13", ("sprk_regardingmatter", "4")),
                Event("14", ("sprk_regardingmatter", "900")))
            .With(Messages,
                Row("messages", "21", ("sprk_regardingevent", "11")),
                Row("messages", "22", ("sprk_regardingevent", "12")),
                Row("messages", "23", ("sprk_regardingmatter", "1"), ("sprk_regardingevent", "11")),
                Row("messages", "24", ("sprk_regardingmatter", "1"), ("sprk_regardingevent", "12")),
                Row("messages", "25", ("sprk_regardingmatter", "900"), ("sprk_regardingevent", "11")))
            .CheckAsync();

        const string Nothing = ",\"undecided\":0,\"existingRecord\":0,\"parentUnknown\":0,\"decidedAtLoad\":0,\"unreadable\":0}";
        Under(scene, Events).Should().Be(
            "{\"teams\":{\"" + TeamA.ToString("D") + "\":1},\"fallback\":{\"acting_user_refused\":1},\"refused\":{},\"secure\":1" + Nothing);
        Under(scene, Messages).Should().Be(
            "{\"teams\":{\"" + TeamA.ToString("D") + "\":2},\"fallback\":{\"acting_user_refused\":1},\"refused\":{},\"secure\":0" + Nothing);
        (Table(scene, Events, "severalParents"), Table(scene, Messages, "severalParents")).Should().Be(("0", "2"));
        Table(scene, Events, "teams").Should().Be($$"""{"{{TeamB:D}}":1}""");
        Table(scene, Matters, "secure").Should().Be("1");
        Table(scene, Matters, "fallback").Should().Be("""{"acting_user_refused":1}""");
        Table(scene, Matters, "refused").Should().Be("{}", "the dropped matter is not asked about");
    }

    /// <summary>An event's lookup to another event is filled in the second pass. Events 12, 13 and 15 to 17 name nothing else, 14 also
    /// a matter of the batch, and 18 has a value there that is no parent.</summary>
    [Fact]
    public async Task ALookupOfTheSecondPass_IsNoPartOfTheQuestion_AndItsRowsAreCounted()
    {
        using var routes = new AnswersRoutes
        {
            Answer = question => question.ActingUserId is null
                ? Fallback(question, OwnerAnswersContract.NoOwnerSourceReason)
                : Owned(question, TeamA),
        };
        var records = new StoredParents();
        records.Add(Events, "900");

        var scene = await new ParentScene { Records = records, Routes = routes }
            .With(Matters, Matter("1", Ann))
            .With(Events,
                Event("11", ("sprk_regardingmatter", "1")),
                Event("12", ("sprk_regardingevent", "11"), ("$creatorid", Ann.ToString("D"))),
                Event("13", ("sprk_regardingevent", "999"), ("$creatorcode", "creator-blank")),
                Event("14", ("sprk_regardingmatter", "1"), ("sprk_regardingevent", "13")),
                Event("15", ("sprk_regardingevent", "16")),
                Event("16", ("sprk_regardingevent", "15")),
                Event("17", ("sprk_regardingevent", "900"), ("$creatorid", Ben.ToString("D"))),
                Event("18", ("sprk_regardingevent", "11"), ("$userkind.sprk_regardingevent", "contact")))
            .CheckAsync();

        var asked = Asked(routes).Where(question => question.Table == Events).ToList();
        asked.Should().OnlyContain(question => question.Parents.Count == 0);
        asked.Select(question => question.ActingUserId).Should().BeEquivalentTo([(Guid?)Ann, Ben, null]);
        Table(scene, Events, "filedInSecondPass").Should().Be("7");
        Table(scene, Events, "noActingUser").Should().Be("""{"creator-blank":1,"creator-not-mapped":2}""");
        Table(scene, Events, "teams").Should().Be($$"""{"{{TeamA:D}}":2}""");
        Table(scene, Events, "fallback").Should().Be("""{"no_owner_source":3}""");
        (Table(scene, Events, "parentUnknown"), Table(scene, Events, "severalParents"), Table(scene, Events, "unreadable"))
            .Should().Be(("0", "0", "1"));
        Under(scene, Events).Should().Contain($"\"teams\":{{\"{TeamA:D}\":2}}");
        Table(scene, Matters, "filedInSecondPass").Should().Be("0");
        OwnerLines(scene).Should().ContainSingle().Which.Should().Contain("sprk_regardingevent: the owner cannot be told from this value.");
    }

    /// <summary>A budget is no table an owner is asked for. The job loads none yet, so the test adds its descriptor.</summary>
    [Fact]
    public async Task ARowUnderATableThatIsNotAskedAbout_IsDecidedAtLoad()
    {
        using var routes = new AnswersRoutes { Answer = question => Owned(question, TeamA) };
        var scene = new ParentScene { Routes = routes, Tables = WithTable("sprk_budget", under: Events, by: "sprk_regardingbudget") };
        scene.MoreEntities.Add(ValidationContexts.Entity("budgets", "sprk_budget"));
        scene.MoreRelationships.Add(Parent("events", "sprk_regardingbudget", "budgets"));

        await scene
            .With(Matters, Matter("1", Ann))
            .With("sprk_budget", Row("budgets", "5"))
            .With(Events, Event("11", ("sprk_regardingbudget", "5")))
            .CheckAsync();

        Under(scene, Events).Should().Contain("\"teams\":{}").And.Contain("\"decidedAtLoad\":1");
        Section(scene)["tables"]!["sprk_budget"]!.ToJsonString().Should().Be("""{"state":"not asked"}""");
    }

    /// <summary>A contact's invoice decides only whether it is Secure. The job loads no invoice yet, so the test adds its descriptor.</summary>
    [Fact]
    public async Task ABatchParentThatDecidesOnlyWhetherARowIsSecure_LendsItNoTeam()
    {
        using var routes = new AnswersRoutes { Answer = question => Owned(question, TeamA) };
        var scene = new ParentScene { Routes = routes, Tables = WithTable("sprk_invoice", under: People, by: "sprk_invoice") };
        scene.MoreEntities.Add(ValidationContexts.Entity("invoices", "sprk_invoice"));
        scene.MoreRelationships.Add(Parent("people", "sprk_invoice", "invoices"));

        await scene
            .With("sprk_invoice", Row("invoices", "9"))
            .With(People, Row("people", "31", ("sprk_invoice", "9")), Row("people", "32"))
            .CheckAsync();

        (Table(scene, People, "decidedAtLoad"), Table(scene, People, "teams")).Should().Be(("1", $$"""{"{{TeamA:D}}":1}"""));
        Under(scene, People).Should().Contain("\"decidedAtLoad\":0");
        Asked(routes).Should().ContainSingle();
    }

    [Fact]
    public async Task AParentKeyThatTwoRowsHave_IsUnknown()
    {
        using var routes = new AnswersRoutes { Answer = question => Owned(question, TeamA) };

        var scene = await new ParentScene { Routes = routes }
            .With(Matters, Matter("1", Ann), Matter("1", Ben))
            .With(Events, Event("11", ("sprk_regardingmatter", "1")))
            .CheckAsync();

        Table(scene, Events, "parentUnknown").Should().Be("1");
        Asked(routes).Should().OnlyContain(question => question.Table == Matters);
    }

    [Fact]
    public async Task AParentWithARecordInTheBatch_IsAskedWithTheRecordsId_AndARowThatTakesARecordByAKeyIsNotAsked()
    {
        using var routes = new AnswersRoutes { Answer = question => Owned(question, TeamA) };
        var records = ParentScene.WithOneStore();
        var own = records.Records.Add(Matters, "1", columns: ("sprk_importbatch", new EntityReference("sprk_importbatch", MappedRowsFixture.Batch)));
        var other = records.Records.Add(Matters, null, columns: ("sprk_mattername", "Gnu-Name"));

        var scene = await new ParentScene { Records = records.Records, Existing = records.Records, Routes = routes }
            .Rule("matters", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Update, "sprk_mattername")
            .With(Matters, Matter("1", Ann), Matter("2", Ben, name: "Gnu-Name"))
            .With(Events, Event("11", ("sprk_regardingmatter", "1")), Event("12", ("sprk_regardingmatter", "2")))
            .CheckAsync();

        Table(scene, Matters, "existingRecord").Should().Be("1");
        Asked(routes).Where(question => question.Table == Matters).Select(question => question.ActingUserId).Should().Equal([Ann]);
        Asked(routes).Where(question => question.Table == Events).SelectMany(question => question.Parents).Select(parent => parent.Id)
            .Should().BeEquivalentTo([own.Id, other.Id]);
    }

    [Fact]
    public async Task ParentUnknown_AThreadAndCreatorCodes_HaveLinesOfTheirOwn()
    {
        using var routes = new AnswersRoutes
        {
            Answer = question => question.Table == Matters ? Fallback(question, OwnerAnswersContract.NoOwnerSourceReason) : Owned(question, TeamA),
        };

        var scene = await new ParentScene { Routes = routes }
            .With(Matters, Matter("1", code: "creator-departed"), Matter("2", code: "creator-blank"), Matter("3", code: "creator-departed"),
                Matter("4"), Matter("5", Ann))
            .With(Messages, Row("messages", "21", ("sprk_communicationthread", "a-thread")))
            .With(Events, Event("11", ("sprk_regardingmatter", "999")))
            .CheckAsync();

        Table(scene, Matters, "noActingUser").Should().Be("""{"creator-blank":1,"creator-departed":2,"creator-not-mapped":1}""");
        Table(scene, Matters, "fallback").Should().Be("""{"no_owner_source":5}""");
        Table(scene, Messages, "decidedAtLoad").Should().Be("1");
        Table(scene, Events, "parentUnknown").Should().Be("1");
        Asked(routes).Should().NotContain(question => question.Table == Messages || question.Table == Events);
    }

    [Theory]
    [InlineData("sprk_regardingbudget", "a-budget", null, null)]
    [InlineData("sprk_regardingrecordid", "03400000-0000-4000-8000-0000000000d1", null, null)]
    [InlineData("sprk_regardingrecordtype", "03400000-0000-4000-8000-0000000000d2", null, null)]
    [InlineData("sprk_regardingrecordid", "not-an-id", "sprk_regardingrecordtype", "03400000-0000-4000-8000-0000000000d2")]
    public async Task AnOwnershipColumnThatCannotBeRead_RejectsTheRow_AndIsNeverAskedAsNamingNothing(
        string column, string value, string? second, string? secondValue)
    {
        using var routes = new AnswersRoutes { Answer = question => Owned(question, TeamA) };

        var scene = await new ParentScene { Routes = routes }
            .With(Events, Event("11", (column, value), (second ?? "sprk_eventname", secondValue)))
            .CheckAsync();

        var named = column == "sprk_regardingbudget" ? column : "sprk_regardingrecordtype";
        OwnerLines(scene).Should().Equal(
            $"sprk_event 0 1 11 owners rejected {StageCodes.OwnerUndecided} {named}: the owner cannot be told from this value.");
        Table(scene, Events, "unreadable").Should().Be("1");
        routes.OwnerCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task AWholeRegardingPair_IsInTheQuestion_WithTheActingUserBesideIt()
    {
        using var routes = new AnswersRoutes { Answer = question => Owned(question, TeamA) };
        var (type, record) = (Guid.NewGuid(), Guid.NewGuid());

        await new ParentScene { Routes = routes }
            .With(Events, Event("11", ("sprk_regardingrecordtype", type.ToString("D")), ("sprk_regardingrecordid", record.ToString("D")),
                ("$creatorid", Ann.ToString("D"))))
            .CheckAsync();

        var question = Asked(routes).Should().ContainSingle().Subject;
        (question.PairTypeId, question.PairRecordId, question.ActingUserId).Should().Be((type, record, Ann));
    }

    [Fact]
    public async Task AContactIsAskedWithoutACreator_AndATableNoOwnerIsAskedForSaysSo()
    {
        using var routes = new AnswersRoutes { Answer = question => Owned(question, TeamA) };

        var scene = await new ParentScene { Routes = routes }
            .With(Clients, Row("clients", "1"))
            .With(People, Row("people", "7", ("$creatorid", Ann.ToString("D"))), Row("people", "8", ("$creatorcode", "creator-blank")))
            .CheckAsync();

        Asked(routes).Should().ContainSingle().Which.ActingUserId.Should().BeNull();
        Table(scene, People, "noActingUser").Should().Be("{}");
        Section(scene)["tables"]![Clients]!.ToJsonString().Should().Be("""{"state":"not asked"}""");
    }

    [Theory]
    [InlineData(200, false)]
    [InlineData(201, true)]
    [InlineData(450, true)]
    public async Task MoreQuestionsThanTheCallsAllow_StopTheRunBeforeTheFirstCall(int questions, bool isStopped)
    {
        using var routes = new AnswersRoutes { Answer = question => Owned(question, TeamA) };
        var scene = new ParentScene { Routes = routes, RowsPerPart = 1000 }
            .With(Matters, [.. Enumerable.Range(1, questions).Select(number => Matter($"{number}", Guid.NewGuid()))]);
        scene.Options.MaxAnswerCalls = 1;

        var check = () => scene.CheckAsync();

        if (!isStopped)
        {
            await check.Should().NotThrowAsync();
            routes.OwnerCalls.Should().ContainSingle();
            return;
        }

        (await check.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_TOO_MANY_QUESTIONS");
        routes.OwnerCalls.Should().BeEmpty();
        scene.Logs.Should().Contain(line => line.Contains("Questions=more than 200", StringComparison.Ordinal)
            && line.Contains("Calls=more than 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoSourceValueStandsInTheSectionTheReasonsOrTheLogs()
    {
        using var routes = new AnswersRoutes { Answer = question => Refused(question, "sample.refused") };

        var scene = await new ParentScene { Routes = routes }
            .With(Matters, Row("matters", "1", ("$creator", "Yak-User@example.test"), ("$creatorcode", "user-unmapped"), ("sprk_mattername", "Zebra-Title")))
            .With(Events, Event("11", ("sprk_regardingbudget", "Gnu-Budget")), Event("12", ("sprk_regardingmatter", "Walrus-Key")))
            .CheckAsync();

        var told = Section(scene).ToJsonString() + string.Join('\n', scene.Logs)
            + string.Join('\n', OwnerLines(scene).Select(line => line[(line.IndexOf(" rejected ", StringComparison.Ordinal) + 1)..]));
        told.Should().NotContainAny("Yak", "Zebra", "Gnu", "Walrus", "example.test");
    }

    [Theory]
    [InlineData("team")]
    [InlineData("count")]
    [InlineData("status")]
    [InlineData("columns")]
    public async Task AResponseThatDiffersFromTheFirstOfTheRun_EndsIt(string what)
    {
        using var sample = await ValidateSample.MappedAsync();
        var calls = 0;
        sample.Routes.Owners = response => ++calls == 1
            ? response
            : what switch
            {
                "team" => response with { FallbackTeam = response.FallbackTeam! with { Id = TeamA } },
                "count" => response with { FallbackTeam = response.FallbackTeam! with { EnabledPeople = 4 } },
                "status" => response with { BatchStatus = OwnerAnswersContract.LoadingStatus },
                _ => response with { ConferringColumns = response.ConferringColumns!.ToDictionary(table => table.Key, _ => (IReadOnlyList<string>)["sprk_sampleperson"]) },
            };

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_BATCH_CHANGED");

        calls.Should().Be(2);
        sample.Report().Should().BeNull();
    }

    [Fact]
    public async Task ThroughTheJob_TheReportHasTheSection_AndARefusedRowIsListed()
    {
        using var sample = await ValidateSample.MappedAsync();
        sample.Routes.Owners = response => response with
        {
            Answers = [.. response.Answers!.Select(answer => answer with { State = OwnerAnswersContract.RefusedState, TeamId = null, Code = "sample.refused", Reason = null })],
        };

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_VALIDATION_BLOCKED", "the people may not lose a row");

        var report = sample.Report()!.Value.Json;
        report["blockingChecks"]!.AsArray().Select(name => (string)name!).Should().Contain("owners");
        report["sections"]!["owners"]!["tables"]![ValidateSample.Matters]!["refused"]!.ToJsonString().Should().Be("""{"sample.refused":3}""");
        sample.Rows().Where(row => row.Contains("\"owners\"", StringComparison.Ordinal)).Should().HaveCount(5)
            .And.OnlyContain(row => row.Contains(StageCodes.OwnerRefused, StringComparison.Ordinal));
    }
}
