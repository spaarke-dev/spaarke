using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Rows.Facts;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The section <c>invariants</c>: how the record rules judge the rows before anything is loaded. All data is synthetic.</summary>
public class InvariantCheckTests
{
    internal const string Projects = "sprk_project";
    private const string Secure = SecureSinglePathCheck.SecureCode;

    private static readonly Guid Ann = Guid.Parse("03400000-0000-4000-8000-0000000000f1");

    /// <summary>A batch and the environment around it. Every record is ordinary unless a test says that it is Secure.</summary>
    internal sealed class World : IDisposable
    {
        public World(bool isOpen = true, TableDescriptorRegistry? tables = null)
        {
            Routes.Answer = Answer;
            Scene = tables is null ? new ParentScene { Routes = Routes, Rules = Rules, IsOpen = isOpen }
                : new ParentScene { Routes = Routes, Rules = Rules, IsOpen = isOpen, Tables = tables };
            Scene.MoreEntities.Add(ValidationContexts.Entity("projects", Projects));
            Scene.MoreRelationships.Add(Parent("events", "sprk_regardingproject", "projects"));
            foreach (var table in new[] { Clients, People, Matters, Projects, Events, Messages, Documents })
            {
                Scene.Conferring[table] = [];
            }
        }

        public RuleWorld Rules { get; } = new();

        public AnswersRoutes Routes { get; } = new();

        public ParentScene Scene { get; }

        public HashSet<Guid> SecureRecords { get; } = [];

        /// <summary>What a question gets instead of the ordinary answer.</summary>
        public Func<OwnerAnswersQuestion, OwnerAnswerItem?>? Instead { get; set; }

        public JsonObject Section => Scene.Findings.Sections["invariants"];

        public string[] Codes => [.. Section["codes"]!.AsArray().Select(code => code!.GetValue<string>())];

        public string[] Lines => [.. Scene.Lines.Where(line => line.Contains(" invariants ", StringComparison.Ordinal))];

        /// <summary>The lines of the report about Secure that are not nought.</summary>
        public Dictionary<string, int> SecureLines => Section["secure"]!.AsObject().Select(line => (line.Key, Count: int.Parse(line.Value!.ToJsonString(), CultureInfo.InvariantCulture)))
            .Where(line => line.Count > 0).ToDictionary(line => line.Key, line => line.Count);

        public Guid Has(string table, string sourceId, bool isSecure = false)
        {
            var id = Rules.Record(table, Scene.Records.Add(table, sourceId).Id, ("sprk_issecure", isSecure));
            if (isSecure)
            {
                SecureRecords.Add(id);
            }

            return id;
        }

        public async Task<World> CheckAsync()
        {
            await Scene.CheckAsync();
            return this;
        }

        public int Count(string table, string member) => int.Parse(Section["tables"]![table]![member]!.ToJsonString(), CultureInfo.InvariantCulture);

        public List<OwnerAnswersQuestion> Asked(string table) =>
            [.. Routes.OwnerCalls.SelectMany(call => call.Questions).Where(question => question.Table == table)];

        public void Dispose() => Routes.Dispose();

        private OwnerAnswerItem? Answer(OwnerAnswersQuestion question)
        {
            if (Instead is not null)
            {
                return Instead(question);
            }

            var parents = question.Parents.Select(parent => new OwnerAnswerParent(
                OwnershipLookups.ByTable[question.Table].Single(lookup => lookup.Column == parent.Column).Target, parent.Id)).ToList();
            return parents.Exists(parent => SecureRecords.Contains(parent.Id)) ? new OwnerAnswerItem(question.Id, OwnerAnswersContract.SecureState, null, null, parents)
                : parents.Count == 0 && question.ActingUserId is null && question.Table != People
                    ? new OwnerAnswerItem(question.Id, OwnerAnswersContract.RefusedState, null, "sample.no_owner", [])
                    : new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, AnswersRoutes.OwnTeam, null, parents);
        }
    }

    internal static Dictionary<string, object?> Matter(string id, params (string Column, object? Value)[] values) =>
        Row("matters", id, [("sprk_matternumber", $"L-{id}"), ("sprk_mattername", "Sample"), ("$creatorid", Ann.ToString("D")), .. values]);

    internal static Dictionary<string, object?> Project(string id, params (string Column, object? Value)[] values) =>
        Row("projects", id, [("sprk_projectnumber", $"P-{id}"), ("sprk_projectname", "Sample"), ("$creatorid", Ann.ToString("D")), .. values]);

    internal static Dictionary<string, object?> Event(string id, params (string Column, object? Value)[] values) =>
        Row("events", id, [("sprk_eventnumber", $"E-{id}"), ("sprk_eventname", "Sample"), .. values]);

    internal static Dictionary<string, object?> Message(string id, params (string Column, object? Value)[] values) =>
        Row("messages", id, [("sprk_subject", "Sample"), .. values]);

    internal static Dictionary<string, object?> Document(string id, params (string Column, object? Value)[] values) =>
        Row("documents", id, [("sprk_documentname", "Sample"), .. values]);

    /// <summary>The job's descriptors with one more lookup.</summary>
    private static TableDescriptorRegistry WithLookup(string table, string column, string target, bool isReference = false) => new(
        TableDescriptorFile.Embedded().Select(file =>
        {
            if (file.Name != $"{table}.json")
            {
                return file;
            }

            var json = JsonNode.Parse(file.Json)!;
            json["parentLookups"]!.AsArray().Add(new JsonObject
            {
                ["column"] = column,
                ["navigationProperty"] = column,
                ["targetTable"] = target,
                ["targetEntitySet"] = $"{target}s",
                ["reference"] = isReference,
            });
            return file with { Json = json.ToJsonString() };
        }), RecordInvariants.Entries);

    /// <summary>The job's descriptors with one lookup of the matters that a row can load without.</summary>
    private static TableDescriptorRegistry WithOptional(string column) => new(
        TableDescriptorFile.Embedded().Select(file =>
        {
            if (file.Name != $"{Matters}.json")
            {
                return file;
            }

            var json = JsonNode.Parse(file.Json)!;
            var lookup = json["parentLookups"]!.AsArray().Single(one => (string)one!["column"]! == column)!;
            (lookup["deferred"], lookup["optional"]) = (true, true);
            return file with { Json = json.ToJsonString() };
        }), RecordInvariants.Entries);

    [Fact]
    public async Task AnOptionalLookupWithoutAParent_IsJudgedAsLeftOut_AndAnyOtherRejectsTheRow() // D-ON-30
    {
        using var world = new World(tables: WithOptional("sprk_assignedattorney1"));
        world.Scene.With(Matters,
            Matter("1", ("sprk_assignedattorney1", "gone")),
            Matter("2", ("sprk_assignedattorney1", "gone"), ("sprk_assignedtoexternal", "gone")));

        await world.CheckAsync();

        world.Lines.Should().ContainSingle().Which.Should().StartWith($"{Matters} 0 2 2 invariants rejected ONBOARDING_PARENT_MISSING sprk_assignedtoexternal:");
        (world.Count(Matters, "judged"), world.Codes.Length).Should().Be((1, 0));
        world.Scene.Rejected.Should().Equal($"{Matters}:2");
        world.Scene.Without.Should().Equal($"{Matters}:1:sprk_assignedattorney1:gone");
    }

    [Fact]
    public async Task ACleanRow_OfEachTableWithRules_Passes()
    {
        using var world = new World();
        world.Has(Matters, "900");
        world.Scene
            .With(People, Row("people", "1", ("lastname", "Sample")))
            .With(Matters, Matter("1"))
            .With(Projects, Project("1"))
            .With(Events, Event("1", ("sprk_regardingmatter", "900")), Event("2", ("sprk_regardingmatter", "1")), Event("3", ("$creatorid", Ann.ToString("D"))))
            .With(Messages, Message("1", ("sprk_regardingmatter", "900")), Message("2", ("sprk_regardingmatter", "1")))
            .With(Documents, Document("1", ("sprk_matter", "900")), Document("2", ("sprk_matter", "1")));

        await world.CheckAsync();

        world.Lines.Should().BeEmpty();
        (world.Codes, world.Scene.Blocking.Contains("invariants")).Should().BeEquivalentTo((Array.Empty<string>(), false));
        foreach (var (table, rows) in new[] { (People, 1), (Matters, 1), (Projects, 1), (Events, 3), (Messages, 2), (Documents, 2) })
        {
            world.Section["tables"]![table]!["state"]!.GetValue<string>().Should().Be("judged");
            (world.Count(table, "judged"), world.Count(table, "rejected")).Should().Be((rows, 0), table);
        }
    }

    [Fact]
    public async Task ARowUnderARowOfTheBatch_IsJudgedWithoutItsOwner_AndTheReportNamesTheRulesThatWait()
    {
        using var world = new World();
        world.Scene.With(Matters, Matter("1")).With(Events, Event("1", ("sprk_regardingmatter", "1")), Event("2", ("sprk_regardingmatter", "1"), ("sprk_searchindexname", "Sample")));

        await world.CheckAsync();

        world.Count(Events, "rowsDecidedAtLoad").Should().Be(1, "the rejected row waits for nothing");
        world.Count(Matters, "rowsDecidedAtLoad").Should().Be(0);
        var waiting = world.Section["tables"]![Events]!["decidedAtLoad"]!.AsArray();
        waiting.Select(rule => rule!["order"]!.GetValue<int>()).Should().Equal(260, 275, 280, 290, 300, 310, 320);
        waiting[0]!["state"]!.GetValue<string>().Should().Be("judged without its parent, judged again at the load");
        waiting.Should().OnlyContain(rule => rule!["rows"]!.ToJsonString() == "1");
        world.Lines.Should().ContainSingle().Which.Should().Contain(SearchIndexColumnsCheck.ServerOnlyCode);
        world.Asked(Events).Should().BeEmpty("a parent without a record cannot be asked about");
    }

    [Fact]
    public async Task ARefusedRow_IsRejected_WithTheRulesCode_AndTheJobsOwnWords()
    {
        using var world = new World();
        world.Scene.With(Matters, Matter("1", ("sprk_containerid", "Zebra-Value")), Matter("2", ("sprk_matternumber", null)), Matter("3", ("sprk_matternumber", "MAT-000123")));

        await world.CheckAsync();

        world.Lines.Should().BeEquivalentTo(
            $"sprk_matter 0 1 1 invariants rejected {ServerOwnedColumnRule.BlockedColumnCode} sprk_containerid: a record rule refuses the row.",
            $"sprk_matter 0 2 2 invariants rejected {RecordNumberCheck.NumberRequiredCode} sprk_matternumber: a new record needs its number.",
            $"sprk_matter 1 1 3 invariants rejected {RecordNumberCheck.PlatformNumberShapeCode} sprk_matternumber: the number has the form that Spaarke gives its own.");
        world.Scene.Rejected.Should().Equal("sprk_matter:1", "sprk_matter:2", "sprk_matter:3");
        (world.Count(Matters, "rejected"), world.Codes.Length).Should().Be((3, 0));
    }

    [Fact]
    public async Task ALookupToARowOfTheBatch_CountsAsSupplied_ByItsName()
    {
        using var world = new World(tables: WithLookup(Documents, "sprk_relatedcommunication", Messages));
        world.Scene.MoreRelationships.Add(Parent("documents", "sprk_relatedcommunication", "messages"));
        world.Scene.With(Matters, Matter("1")).With(Messages, Message("1", ("sprk_regardingmatter", "1")))
            .With(Documents, Document("1", ("sprk_matter", "1"), ("sprk_relatedcommunication", "1")));

        await world.CheckAsync();

        world.Lines.Should().ContainSingle().Which.Should().Contain($" rejected {AppOnlyColumnRule.Codes.DocumentLink} sprk_relatedcommunication: ");
    }

    [Fact]
    public async Task ATableThatIsClosed_IsJudgedAndBlocks_AndOneWithoutRulesIsNamedAndBlocks()
    {
        using var world = new World(isOpen: false);
        world.Scene.With(Clients, Row("clients", "1")).With(People, Row("people", "1")).With(Matters, Matter("1"), Matter("2", ("sprk_containerid", "x")))
            .With(Projects, Project("1")).With(Events, Event("1", ("sprk_regardingmatter", "1"))).With(Messages, Message("1", ("sprk_regardingmatter", "1")))
            .With(Documents, Document("1", ("sprk_matter", "1")));

        await world.CheckAsync();

        world.Section["tables"]!.AsObject().ToDictionary(table => table.Key, table => table.Value!["state"]!.GetValue<string>()).Should().BeEquivalentTo(
            new Dictionary<string, string>
            {
                [Clients] = "not registered",
                [People] = "closed",
                [Matters] = "closed",
                [Projects] = "closed",
                [Events] = "closed",
                [Messages] = "closed",
                [Documents] = "closed",
            });
        world.Codes.Should().Equal(StageCodes.TableClosed, StageCodes.TableNotRegistered);
        world.Scene.Blocking.Should().Contain("invariants");
        (world.Count(Matters, "judged"), world.Count(Matters, "rejected"), world.Count(Clients, "judged")).Should().Be((2, 1, 0));
    }

    public static IEnumerable<object[]> EveryAdmission =>
        Enum.GetValues<RecordTableAdmission>().Append((RecordTableAdmission)999).Select(admission => new object[] { admission });

    [Theory]
    [MemberData(nameof(EveryAdmission))]
    public async Task EveryAnswerButAdmitted_BlocksTheTable(RecordTableAdmission admission)
    {
        using var world = new World();
        world.Scene.Admission = admission;

        await world.Scene.With(Matters, Matter("1")).CheckAsync();

        var isAdmitted = admission == RecordTableAdmission.Admitted;
        world.Scene.Blocking.Contains("invariants").Should().Be(!isAdmitted);
        world.Codes.Should().Equal(isAdmitted ? [] : [admission == RecordTableAdmission.Unregistered ? StageCodes.TableNotRegistered : StageCodes.TableClosed]);
    }

    [Fact]
    public async Task ARowThatUpdatesARecord_IsCountedAndBlocks_AndADroppedSkippedOrBadRowIsNotJudged()
    {
        using var world = new World();
        var existing = world.Scene.Existing.Add(Matters, null, columns: ("sprk_mattername", "Held"));
        world.Rules.Record(Matters, existing.Id);
        world.Scene.Existing.Add(Projects, null, columns: ("sprk_projectname", "Skipped"));
        world.Scene.Rule("matters", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Update, "sprk_mattername");
        world.Scene.RejectedBySchema.Add((Matters, 1, 2));
        const string bad = "sprk_containerid";

        await world.Scene.With(Matters,
                Matter("1", ("sprk_mattername", "Held"), (bad, "x")), Matter("2", ("sprk_mattername", "Twice")), Matter("3", ("sprk_mattername", "Twice"), (bad, "x")),
                Matter("4", ("sprk_mattername", "Bad"), (bad, "x")))
            .CheckAsync();

        world.Lines.Should().BeEmpty();
        (world.Count(Matters, "updatesNotJudged"), world.Count(Matters, "judged")).Should().Be((1, 1));
        world.Codes.Should().Equal(StageCodes.UpdateNotJudged);
        world.Scene.Blocking.Should().Contain("invariants");
    }

    // ── Secure ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ASecureRowOfTheBatch_RejectsEveryRowBelowIt_ThroughTwoLevels()
    {
        using var world = new World();
        world.Scene.With(Matters, Matter("1", ("sprk_issecure", true)), Matter("2"))
            .With(Events, Event("1", ("sprk_regardingmatter", "1")), Event("2", ("sprk_regardingmatter", "2")))
            .With(Documents, Document("1", ("sprk_relatedevent", "1")), Document("2", ("sprk_relatedevent", "2")));

        await world.CheckAsync();

        world.SecureLines.Should().BeEquivalentTo(new Dictionary<string, int> { ["own"] = 1, ["parentInBatch"] = 2 });
        world.Lines.Where(line => line.Contains(Secure, StringComparison.Ordinal)).Should().BeEquivalentTo(
            $"sprk_matter 0 1 1 invariants rejected {Secure} sprk_issecure: the row is Secure, or stands under a Secure record; the Secure pass takes it.",
            $"sprk_event 0 1 1 invariants rejected {Secure} sprk_regardingmatter: the row is Secure, or stands under a Secure record; the Secure pass takes it.",
            $"sprk_document 0 1 1 invariants rejected {Secure} sprk_relatedevent: the row is Secure, or stands under a Secure record; the Secure pass takes it.");
        world.Scene.Rejected.Should().Equal("sprk_matter:1", "sprk_event:1", "sprk_document:1");
        (world.Count(Events, "rejected"), world.Count(Events, "rowsDecidedAtLoad")).Should().Be((1, 1));
    }

    [Fact]
    public async Task ASecureRecordOfDataverse_RejectsTheRowsUnderIt_AndThoseOfTheBatchBelowThem()
    {
        using var world = new World();
        world.Has(Matters, "900", isSecure: true);
        world.Scene.With(Matters, Matter("1"))
            .With(Events, Event("1", ("sprk_regardingmatter", "900")))
            .With(Documents, Document("1", ("sprk_relatedevent", "1")), Document("2", ("sprk_matter", "1"), ("sprk_relatedevent", "1")));

        await world.CheckAsync();

        world.SecureLines.Should().BeEquivalentTo(new Dictionary<string, int> { ["record"] = 1, ["aboveInDataverse"] = 2 });
        world.Scene.Rejected.Should().Equal("sprk_event:1", "sprk_document:1", "sprk_document:2");
    }

    [Fact]
    public async Task ASecureRecord_IsReportedAsSecure_AndHandedDown_AlsoWhenAnEarlierRuleRefusesTheRow()
    {
        using var world = new World();
        world.Has(Matters, "900", isSecure: true);
        world.Has(Events, "800", isSecure: true);
        world.Rules.Record(Events, null, ("sprk_eventnumber", "E-1"));
        world.Scene.With(Events, Event("1", ("sprk_regardingmatter", "900"))).With(Messages, Message("1", ("sprk_regardingevent", "800")))
            .With(Documents, Document("1", ("sprk_relatedevent", "1")));

        await world.CheckAsync();

        world.SecureLines.Should().BeEquivalentTo(new Dictionary<string, int> { ["record"] = 2, ["aboveInDataverse"] = 1 });
        world.Lines.Should().HaveCount(3).And.OnlyContain(line => line.Contains($" rejected {Secure} ", StringComparison.Ordinal));
        world.Count(Messages, "parentNeedsWalk").Should().Be(0);
    }

    [Fact]
    public async Task ASecureRow_IsReportedAsSecure_BesideWhatAnotherRuleRefuses()
    {
        using var world = new World();

        await world.Scene.With(Matters, Matter("1", ("sprk_issecure", true), ("sprk_containerid", "sample"))).CheckAsync();

        world.Lines.Should().HaveCount(2);
        world.Lines.Should().ContainSingle(line => line.Contains($" rejected {Secure} sprk_issecure: ", StringComparison.Ordinal));
        world.Lines.Should().ContainSingle(line => line.Contains(" sprk_containerid: ", StringComparison.Ordinal) && !line.Contains(Secure, StringComparison.Ordinal));
        world.Count(Matters, "rejected").Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARuleThatFails_Blocks_AlsoWhenTheRowIsRejectedForSomethingElse(bool isSecureBesides)
    {
        using var world = new World();
        world.Has(Projects, "900", isSecure: isSecureBesides);
        world.Scene.UnderBatchParent = _ => new FailsAll();

        await world.Scene.With(Matters, Matter("1")).With(Events, Event("1", ("sprk_regardingmatter", "1"), ("sprk_regardingproject", "900"))).CheckAsync();

        world.Codes.Should().Equal(RecordInvariantRegistry.FaultCode);
        world.Lines.Should().ContainSingle().Which.Should().Contain($" rejected {(isSecureBesides ? Secure : RecordInvariantRegistry.FaultCode)} ");
        world.Scene.Blocking.Should().Contain("invariants");
    }

    [Fact]
    public async Task ASecureRecordBesideAParentOfTheBatch_RejectsTheRow_AndIsAskedWithoutTheCreator()
    {
        using var world = new World();
        var secure = world.Has(Projects, "900", isSecure: true);
        var ordinary = world.Has(Projects, "901");
        world.Scene.With(Matters, Matter("1")).With(Events,
            Event("1", ("sprk_regardingmatter", "1"), ("sprk_regardingproject", "900"), ("$creatorid", Ann.ToString("D"))),
            Event("2", ("sprk_regardingmatter", "1"), ("sprk_regardingproject", "901")));

        await world.CheckAsync();

        world.SecureLines.Should().BeEquivalentTo(new Dictionary<string, int> { ["recordBesides"] = 1 });
        world.Scene.Rejected.Should().Equal("sprk_event:1");
        world.Asked(Events).Select(question => (question.Parents.Single().Id, question.ActingUserId)).Should().BeEquivalentTo([(secure, (Guid?)null), (ordinary, null)]);
        world.Count(Events, "rowsDecidedAtLoad").Should().Be(1);
    }

    [Fact]
    public async Task ALookupOfTheSecondPass_ToASecureRowOfTheSameTable_RejectsTheRow_WhicheverIsJudgedFirst()
    {
        using var world = new World();
        world.Scene.With(Matters, Matter("1", ("sprk_issecure", true)), Matter("2")).With(Events,
            Event("1", ("sprk_regardingmatter", "2"), ("sprk_regardingevent", "3")), Event("2", ("sprk_regardingmatter", "2")),
            Event("3", ("sprk_regardingmatter", "1")), Event("4", ("sprk_regardingmatter", "2"), ("sprk_regardingevent", "3")),
            Event("5", ("sprk_regardingmatter", "2"), ("sprk_regardingevent", "4")));

        await world.CheckAsync();

        world.SecureLines.Should().BeEquivalentTo(new Dictionary<string, int> { ["own"] = 1, ["parentInBatch"] = 1, ["secondPass"] = 3 });
        world.Scene.Rejected.Should().Equal("sprk_matter:1", "sprk_event:1", "sprk_event:3", "sprk_event:4", "sprk_event:5");
        world.Lines.Should().Contain(line => line.StartsWith("sprk_event 0 1 1 ", StringComparison.Ordinal) && line.Contains("sprk_regardingevent:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALookupOfTheSecondPass_ToASecureRowOfAnotherTable_RejectsTheRow_WhicheverTableIsJudgedFirst(bool isJudgedBefore)
    {
        using var world = new World();
        world.Scene.With(Matters, Matter("1", ("sprk_issecure", true)), Matter("2"));
        if (isJudgedBefore)
        {
            world.Scene.With(Messages, Message("7", ("sprk_regardingmatter", "1")));
        }

        world.Scene.With(Events, Event("1", ("sprk_regardingmatter", "2"), ("sprk_regardingcommunication", "7")), Event("2", ("sprk_regardingmatter", "2")));
        if (!isJudgedBefore)
        {
            world.Scene.With(Messages, Message("7", ("sprk_regardingmatter", "1")));
        }

        await world.CheckAsync();

        world.SecureLines.Should().BeEquivalentTo(new Dictionary<string, int> { ["own"] = 1, ["parentInBatch"] = 1, ["secondPass"] = 1 });
        world.Scene.Rejected.Should().BeEquivalentTo("sprk_matter:1", "sprk_event:1", "sprk_communication:1");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALookupOfTheSecondPass_ToASecureRecordOfDataverse_RejectsTheRow_WithAndWithoutAParentOfTheBatch(bool isUnderBatchParent)
    {
        using var world = new World();
        world.Has(Matters, "900");
        var secure = world.Has(Events, "800", isSecure: true);
        world.Has(Events, "801");
        var matter = isUnderBatchParent ? "1" : "900";
        world.Scene.With(Matters, Matter("1")).With(Events,
            Event("1", ("sprk_regardingmatter", matter), ("sprk_regardingevent", "800")), Event("2", ("sprk_regardingmatter", matter), ("sprk_regardingevent", "801")));

        await world.CheckAsync();

        world.SecureLines.Should().BeEquivalentTo(new Dictionary<string, int> { [isUnderBatchParent ? "recordBesides" : "secondPassRecord"] = 1 });
        world.Scene.Rejected.Should().Equal("sprk_event:1");
        world.Asked(Events).Should().Contain(question => question.Parents.Any(parent => parent.Column == "sprk_regardingevent" && parent.Id == secure));
    }

    // ── Owners ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnOwnerQuestionThatIsRefused_Rejects_AndOneWithoutAnAnswerBlocks()
    {
        using var world = new World();
        var refused = world.Has(Projects, "900");
        var open = world.Has(Projects, "901");
        world.Instead = question => question.Parents.Any(parent => parent.Id == open) ? null
            : question.Parents.Any(parent => parent.Id == refused) ? new OwnerAnswerItem(question.Id, OwnerAnswersContract.RefusedState, null, "sample.refused", [])
            : new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, AnswersRoutes.OwnTeam, null, []);
        world.Scene.With(Matters, Matter("1")).With(Events,
            Event("1", ("sprk_regardingproject", "900")), Event("2", ("sprk_regardingproject", "901")),
            Event("3", ("sprk_regardingmatter", "1"), ("sprk_regardingproject", "900")), Event("4", ("sprk_regardingmatter", "1"), ("sprk_regardingproject", "901")));

        await world.CheckAsync();

        world.Lines.Should().BeEquivalentTo(
            $"sprk_event 0 1 1 invariants rejected {OwnerCheck.RefusedCode} ownerid: Spaarke gives this row no owner (sample.refused).",
            $"sprk_event 1 1 3 invariants rejected {StageCodes.OwnerRefused} owner: Spaarke gives this row no owner (sample.refused).");
        world.Count(Events, "ownerUndecided").Should().Be(2);
        world.Codes.Should().Equal(StageCodes.OwnerUndecided);
        world.Scene.Blocking.Should().Contain("invariants");
    }

    [Fact]
    public async Task AnAnswerThatTheRowMayNotTake_Rejects()
    {
        using var world = new World();
        world.Instead = question => new OwnerAnswerItem(
            question.Id, OwnerAnswersContract.OwnedByFallbackState, AnswersRoutes.OwnTeam, null, [], OwnerAnswersContract.NoOwnerSourceReason);

        await world.Scene.With(People, Row("people", "1", ("lastname", "Sample"))).CheckAsync();

        world.Lines.Should().ContainSingle().Which.Should().Contain($" rejected {OwnerCheck.UndecidedCode} ownerid: ");
        world.Count(People, "ownerUndecided").Should().Be(0);
    }

    [Fact]
    public async Task TheOwnersOfARun_AreAskedOnce_ForBothSections()
    {
        using var world = new World();
        world.Has(Matters, "900");
        world.Scene.With(Matters, Matter("1")).With(Events, Event("1", ("sprk_regardingmatter", "900")), Event("2", ("sprk_regardingmatter", "900")));

        await world.CheckAsync();

        world.Routes.OwnerCalls.Should().ContainSingle();
        world.Routes.OwnerCalls.SelectMany(call => call.Questions).Should().HaveCount(2);
    }

    [Fact]
    public async Task MoreQuestionsThanTheRunMayAsk_EndTheStage_BeforeTheFirstOfThem()
    {
        using var world = new World();
        world.Scene.Options.MaxAnswerCalls = 1;
        foreach (var id in Enumerable.Range(1, 201))
        {
            world.Has(Projects, $"9{id}");
        }

        world.Scene.With(Matters, Matter("1")).With(Events,
            [.. Enumerable.Range(1, 201).Select(id => Event($"{id}", ("sprk_regardingmatter", "1"), ("sprk_regardingproject", $"9{id}")))]);

        (await world.Invoking(w => w.CheckAsync()).Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.TooManyQuestions);
        world.Asked(Events).Should().BeEmpty();
        world.Scene.Logs.Should().Contain(line => line.Contains("Section=invariants", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("below", null)]
    [InlineData("secure", OwnerScopeCheck.OutOfScopeCode)]
    [InlineData("belowSecure", OwnerScopeCheck.OutOfScopeCode)]
    [InlineData("messages", OwnerScopeCheck.OutOfScopeCode)]
    [InlineData("belowMessages", OwnerScopeCheck.OutOfScopeCode)]
    [InlineData("beside", OwnerScopeCheck.OutOfScopeCode)]
    [InlineData("root", OwnerScopeCheck.OutOfScopeCode)]
    [InlineData("reservedBelowOwn", OwnerScopeCheck.OutOfScopeCode)]
    [InlineData("unknown", OwnerScopeCheck.UndecidedCode)]
    public async Task TheTeamThatWouldOwnARow_MustStandInTheJobsUnitOrBelowIt_AndInNoReservedOne(string where, string? code)
    {
        using var world = new World();
        var rules = world.Rules;
        var team = Guid.NewGuid();
        if (where == "reservedBelowOwn")
        {
            rules.UnitNamed(BusinessUnitScopes.OntologyWriter)["parentbusinessunitid"] = new EntityReference(RuleWorld.UnitTable, rules.Own);
        }

        if (where != "unknown")
        {
            rules.Team(team, where switch
            {
                "below" => rules.Below,
                "secure" => rules.Secure,
                "belowSecure" => rules.Unit("Sample part", rules.Secure),
                "messages" => rules.Messages,
                "belowMessages" => rules.Unit("Sample part", rules.Messages),
                "beside" => rules.Beside,
                "reservedBelowOwn" => rules.Ontology,
                _ => rules.Root,
            });
        }

        world.Instead = question => new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, team, null, []);

        await world.Scene.With(Matters, Matter("1")).CheckAsync();

        if (code is null)
        {
            world.Lines.Should().BeEmpty();
        }
        else
        {
            world.Lines.Should().ContainSingle().Which.Should().StartWith($"sprk_matter 0 1 1 invariants rejected {code} ");
            world.Count(Matters, "rejected").Should().Be(1);
        }
    }

    // ── What is read ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANumberThatDataverseHas_RejectsTheRow_InEveryTableWithNumbers_AndNamesNoHolder()
    {
        using var world = new World();
        Guid[] holders =
        [
            world.Rules.Record(Matters, null, ("sprk_matternumber", "l-1"), ("sprk_mattername", "Zebra-Holder")),
            world.Rules.Record(Projects, null, ("sprk_projectnumber", "P-1")), world.Rules.Record(Events, null, ("sprk_eventnumber", "E-1")),
            world.Rules.Record(Events, null, ("sprk_eventnumber", "E-1")),
        ];
        world.Scene.With(Matters, Matter("1"), Matter("2")).With(Projects, Project("1"), Project("2"))
            .With(Events, Event("1", ("sprk_regardingmatter", "2")), Event("2", ("sprk_regardingmatter", "2")));

        await world.CheckAsync();

        world.Lines.Should().BeEquivalentTo(
            $"sprk_matter 0 1 1 invariants rejected {RecordNumberCheck.NumberTakenCode} sprk_matternumber: the number is already used.",
            $"sprk_project 0 1 1 invariants rejected {RecordNumberCheck.NumberTakenCode} sprk_projectnumber: the number is already used.",
            $"sprk_event 0 1 1 invariants rejected {RecordNumberCheck.NumberTakenCode} sprk_eventnumber: the number is already used.");
        var said = world.Section.ToJsonString() + string.Join('\n', world.Scene.Lines.Concat(world.Scene.Logs));
        said.Should().NotContain("Zebra").And.NotContainAny(holders.SelectMany(id => new[] { id.ToString("D"), id.ToString("N") }));
    }

    [Fact]
    public async Task TwoRowsWithOneNumber_AreAskedAboutOnce_AndBothRejected()
    {
        using var world = new World();
        world.Rules.Record(Matters, null, ("sprk_matternumber", "L-1"));

        await world.Scene.With(Matters, Matter("1"), Matter("2", ("sprk_matternumber", "l-1"))).CheckAsync();

        world.Count(Matters, "rejected").Should().Be(2);
    }

    [Fact]
    public async Task AParentThatIsNotFound_RejectsTheRow_AndDoesNotBlock()
    {
        using var world = new World();
        world.Scene.Records.Add(Matters, "900"); // found by its key, and gone when its Access Permission is read

        await world.Scene.With(Events, Event("1", ("sprk_regardingmatter", "404")), Event("2", ("sprk_regardingmatter", "900"))).CheckAsync();

        world.Lines.Should().BeEquivalentTo(
            $"sprk_event 0 1 1 invariants rejected {StageCodes.ParentMissing} sprk_regardingmatter: the column does not name exactly one parent.",
            $"sprk_event 0 2 2 invariants rejected {InheritedAccessPermissionCheck.ParentNotFoundCode} sprk_regardingmatter: a record rule refuses the row.");
        world.Codes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARegardingPairBesideAParentOfTheBatch_IsPartOfTheQuestion()
    {
        using var world = new World(tables: WithLookup(Events, RecordColumnSets.RegardingPairTypeColumn, RuleWorld.RecordTypes, isReference: true));
        var type = world.Rules.Records.Single(record => record.LogicalName == RuleWorld.RecordTypes && (string)record["sprk_recordlogicalname"] == Projects).Id;
        var project = world.Has(Projects, "900");
        world.Scene.With(Matters, Matter("1")).With(Events, Event("1", ("sprk_regardingmatter", "1"),
            (RecordColumnSets.RegardingPairTypeColumn, type.ToString("D")), (RecordColumnSets.RegardingPairIdColumn, project.ToString("D"))));

        await world.CheckAsync();

        world.Asked(Events).Should().ContainSingle().Which.Should().Match<OwnerAnswersQuestion>(
            question => question.PairTypeId == type && question.PairRecordId == project && question.Parents.Count == 0 && question.ActingUserId == null);
    }

    [Fact]
    public async Task ARowUnderAnEventOfDataverse_IsRejected_AndCountedOnItsOwn()
    {
        using var world = new World();
        world.Has(Events, "800");
        world.Scene.With(Matters, Matter("1")).With(Documents, Document("1", ("sprk_relatedevent", "800")), Document("2", ("sprk_matter", "1"), ("sprk_relatedevent", "800")));

        await world.CheckAsync();

        world.Count(Documents, "parentNeedsWalk").Should().Be(2);
        world.Lines.Should().HaveCount(2).And.OnlyContain(line => line.Contains($" rejected {StageCodes.ParentNeedsWalk} sprk_relatedevent: ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("businessunit", false)]
    [InlineData("businessunit", true)]
    [InlineData("team", false)]
    [InlineData("team", true)]
    [InlineData("systemuser", false)]
    [InlineData("sprk_matter", false)]
    [InlineData("sprk_matter", true)]
    [InlineData("sprk_event", false)]
    [InlineData("sprk_event", true)]
    public async Task AReadThatFailsOrIsNotWhole_EndsTheStage_AndNeverReadsAsNothingFound(string table, bool isPartial)
    {
        using var world = new World();
        world.Has(Matters, "900");
        (isPartial ? world.Rules.Partial : world.Rules.Faults).Add(table);
        world.Scene.With(Events, Event("1", ("sprk_regardingmatter", "900")));

        (await world.Invoking(w => w.CheckAsync()).Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.RuleFactsUndecided);
        world.Scene.Logs.Should().NotContain(line => line.Contains("Sample fault", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EachKindOfFact_IsReadOnce_ForTheRowsOfAChunk()
    {
        using var world = new World();
        world.Has(Matters, "900");
        world.Has(Matters, "901");
        world.Scene.With(Events, Event("1", ("sprk_regardingmatter", "900")), Event("2", ("sprk_regardingmatter", "901")), Event("3", ("sprk_regardingmatter", "900")));

        await world.CheckAsync();

        world.Rules.Reads.Where(read => read.EntityName is Events).Should().ContainSingle("the numbers");
        world.Rules.Reads.Where(read => read.EntityName is Matters && read.ColumnSet.Columns.Contains("versionnumber")).Should().ContainSingle("the Access Permission");
        world.Rules.Reads.Where(read => read.EntityName is RuleWorld.TeamTable && read.Criteria.Conditions.Any(condition => condition.AttributeName == "teamid"))
            .Should().ContainSingle();
        world.Rules.Reads.Count(read => read.EntityName is RuleWorld.UnitTable).Should().Be(5, "all units, and each reserved one by its name");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    public async Task TheSizeOfTheChunks_ChangesNothing(int chunk, int parallel)
    {
        using var world = new World();
        world.Has(Matters, "900");
        world.Scene.Options.DataverseChunkSize = chunk;
        world.Scene.Options.DataverseParallelism = parallel;
        world.Scene.With(Matters, Matter("1")).With(Events,
            [.. Enumerable.Range(1, 7).Select(id => Event($"{id}", ("sprk_regardingmatter", id % 2 == 0 ? "1" : "900"), ("sprk_containerid", id > 5 ? "x" : null)))]);

        await world.CheckAsync();

        world.Lines.Select(line => line.Split(' ')[3]).Should().Equal("6", "7");
        (world.Count(Events, "judged"), world.Count(Events, "rowsDecidedAtLoad")).Should().Be((7, 2));
    }

    // ── Units ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Sample secure", StageCodes.SecureRecordUnitUnclear)]
    [InlineData("Sample messages", StageCodes.DirectMessagesUnitUnclear)]
    [InlineData(BusinessUnitScopes.ExternalCollaborators, StageCodes.ExternalCollaboratorsUnitUnclear)]
    [InlineData(BusinessUnitScopes.OntologyWriter, StageCodes.OntologyWriterUnitUnclear)]
    public async Task AReservedUnitThatIsMissingOrThereTwice_EndsTheStage_WithTheCodeThatNamesIt(string name, string code)
    {
        foreach (var isTwice in new[] { false, true })
        {
            using var world = new World();
            if (isTwice)
            {
                world.Rules.Unit(name, world.Rules.Root);
            }
            else
            {
                world.Rules.UnitNamed(name)["name"] = "Another name";
            }

            world.Scene.With(Matters, Matter("1"));

            (await world.Invoking(w => w.CheckAsync()).Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(code, $"twice: {isTwice}");
        }
    }

    [Fact]
    public async Task OneUnitUnderTwoReservedNames_EndsTheStage()
    {
        using var world = new World();
        world.Rules.Units.DirectMessages = world.Rules.Units.SecureRecord;
        world.Scene.With(Matters, Matter("1"));

        (await world.Invoking(w => w.CheckAsync()).Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.DirectMessagesUnitUnclear);
    }

    [Theory]
    [InlineData("root")]
    [InlineData("secure")]
    [InlineData("messages")]
    [InlineData("external")]
    [InlineData("ontology")]
    [InlineData("belowSecure")]
    public async Task TheJobsOwnUnit_IsNotTheRoot_AndNotReservedOrBelowAReservedOne(string where)
    {
        using var world = new World();
        var rules = world.Rules;
        rules.Home = where switch
        {
            "root" => rules.Root,
            "secure" => rules.Secure,
            "messages" => rules.Messages,
            "external" => rules.External,
            "ontology" => rules.Ontology,
            _ => rules.Unit("Sample part", rules.Secure),
        };
        world.Scene.With(Matters, Matter("1"));

        (await world.Invoking(w => w.CheckAsync()).Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.OwnUnitNotAllowed);
    }

    [Fact]
    public async Task AUnitWhoseParentWasNotGiven_LeavesTheOwnerUndecided()
    {
        using var world = new World();
        var team = world.Rules.Team(Guid.NewGuid(), world.Rules.Unit("Sample part", Guid.NewGuid()));
        world.Instead = question => new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, team, null, []);

        await world.Scene.With(Matters, Matter("1")).CheckAsync();

        world.Lines.Should().ContainSingle().Which.Should().Contain($" rejected {OwnerScopeCheck.UndecidedCode} ");
    }

    [Fact]
    public async Task AnAccessPermissionThatTheJobMayNotRead_IsNotTakenAsEmpty()
    {
        using var world = new World();
        world.Has(Matters, "900");
        world.Rules.Records.Single(record => record.LogicalName == Matters).Attributes.Remove("sprk_accesspermission");
        world.Rules.MayReadLevels = false;

        await world.Scene.With(Events, Event("1", ("sprk_regardingmatter", "900"))).CheckAsync();

        world.Lines.Should().ContainSingle().Which.Should().Contain($" rejected {InheritedAccessPermissionCheck.UndecidedCode} ");
    }

    // ── What is said ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NoValueOfARow_IsInTheReport_TheListOfRows_OrTheLog()
    {
        const string planted = "Zebra-Planted";
        using var world = new World();
        world.Has(Matters, "900");
        world.Scene.With(Matters, Matter("1"));
        var descriptor = new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries).Find(Events)!;
        var rows = descriptor.Columns.Concat(["sprk_containerid", "sprk_searchindexname", "sprk_regardingrecordid"])
            .Select((column, at) => Event($"{at + 1}", ("sprk_regardingmatter", at % 2 == 0 ? "1" : "900"), (column, planted))).ToArray();

        await world.Scene.With(Events, rows).CheckAsync();

        world.Lines.Should().NotBeEmpty();
        (world.Section.ToJsonString() + string.Join('\n', world.Scene.Lines.Concat(world.Scene.Logs))).Should().NotContain(planted);
    }

    [Fact]
    public async Task ARowOfTheBatchWithoutARecord_IsNamedInNoQueryReportOrLog()
    {
        using var world = new World();
        world.Scene.With(Matters, Matter("1")).With(Events, Event("1", ("sprk_regardingmatter", "1"))).With(Documents, Document("1", ("sprk_relatedevent", "1")));

        await world.CheckAsync();

        (world.Section.ToJsonString() + string.Join('\n', world.Scene.Lines.Concat(world.Scene.Logs))).Should().NotContain(nameof(BatchParentId));
        world.Rules.Reads.SelectMany(read => read.Criteria.Conditions).SelectMany(condition => condition.Values).Should().NotContain(value => value is BatchParentId);
        world.Rules.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAcceptWithoutAnOwner_EndsTheStage()
    {
        using var world = new World();
        world.Scene.UnderBatchParent = _ => new AcceptsAll();
        world.Scene.With(Matters, Matter("1")).With(Events, Event("1", ("sprk_regardingmatter", "1")));

        (await world.Invoking(w => w.CheckAsync()).Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.RulesDisagree);
    }

    [Fact]
    public async Task AValueThatTheSchemaCheckShouldHaveRefused_RejectsTheRow_AndBlocks()
    {
        using var world = new World();
        world.Scene.With(Matters, Matter("1", ("sprk_mattername", new string('x', 300))), Matter("2"));

        await world.CheckAsync();

        world.Lines.Should().ContainSingle().Which.Should().Be($"sprk_matter 0 1 1 invariants rejected {StageCodes.RowNotBound} sprk_mattername: the column does not take the value.");
        world.Codes.Should().Equal(StageCodes.RowNotBound);
    }

    // ── Through the job ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A batch whose matters have numbers, in an environment with the units, the job's user and nothing else.</summary>
    internal static async Task<ValidateSample> InJobAsync(RuleWorld world, string? cases = null, Func<string, string>? define = null)
    {
        var sample = await ValidateSample.MappedAsync(
            cases: cases ?? "CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE\n1,PAT,Zebra-Title,2026-02-01,10,OPEN\n2,PAT,Walrus-Title,2026-03-01,10,OPEN\n",
            definition: (define ?? (text => text))(ValidateSample.Definition).Replace(
                "        sprk_mattername: { fn: trim, args: [TITLE] }", "        sprk_mattername: { fn: trim, args: [TITLE] }\n        sprk_matternumber: { fn: trim, args: [CASE_ID] }",
                StringComparison.Ordinal));
        sample.StandIns.Clear();
        sample.HasInvariantCheck = true;
        sample.Schema.Column(Matters, new Spaarke.Dataverse.ColumnMetadata("sprk_matternumber", "String", true, false, 100, IsValidForCreate: true));
        string[] rules = [RuleWorld.UnitTable, RuleWorld.TeamTable, RuleWorld.RecordTypes, RuleWorld.Profiles, RuleWorld.MappingRules];
        sample.Schema.Reads = query => rules.Contains(query.EntityName) || query.Criteria.Conditions.Any(condition => condition.AttributeName == query.EntityName + "id") ? world.Answer(query) : sample.Stored.Answer(query);
        world.Team(ValidateSample.Team, world.Own);
        sample.Routes.Answer = question => question.Table == People
            ? new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, AnswersRoutes.OwnTeam, null, [])
            : new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedByFallbackState, ValidateSample.Team, null, [], OwnerAnswersContract.NoOwnerSourceReason);
        sample.Job.Tables.Add(new Entity("systemuser", Guid.Parse("03100000-0000-4000-8000-00000000000e")) { ["businessunitid"] = new EntityReference(RuleWorld.UnitTable, world.Own) });
        sample.Job.Settings["Onboarding:ReservedUnits:SecureRecord"] = world.Units.SecureRecord;
        sample.Job.Settings["Onboarding:ReservedUnits:DirectMessages"] = world.Units.DirectMessages;
        return sample;
    }

    [Fact]
    public async Task ThroughTheJob_TheRowsAreJudged_AndTheClosedTablesBlock()
    {
        using var sample = await InJobAsync(new RuleWorld());
        sample.Stored.Add(Matters, null, columns: ("sprk_matternumber", "2"));

        (await sample.ValidateAsync()).Should().Be(StageCodes.ValidationBlocked);

        var report = sample.Report()!.Value.Json;
        report["blockingChecks"]!.AsArray().Select(name => name!.GetValue<string>()).Should().Equal("invariants");
        var section = report["sections"]!["invariants"]!;
        section["codes"]!["entries"]!.ToJsonString().Should().Be($$"""["{{StageCodes.TableClosed}}","{{StageCodes.TableNotRegistered}}"]""");
        section["tables"]![Matters]!["findings"]!["entries"]!.ToJsonString().Should().Be($$"""[{"code":"{{RecordNumberCheck.NumberTakenCode}}","count":1,"field":"sprk_matternumber"}]""");
        sample.Rows().Should().ContainSingle(row => row.Contains("invariants", StringComparison.Ordinal)).Which.Should().Contain("the number is already used.");
        report["checkedAtVerify"]!.AsArray().Should().HaveCount(4);
        sample.Routes.OwnerCalls.Should().HaveCount(2, "the first response of the run, and one for all owners of both sections");
    }

    [Theory]
    [InlineData("SecureRecord")]
    [InlineData("DirectMessages")]
    public async Task ThroughTheJob_AUnitThatIsNotSet_EndsTheStageWithoutAReport_AndTheLogNamesTheSetting(string setting)
    {
        using var sample = await InJobAsync(new RuleWorld());
        sample.Job.Settings[$"Onboarding:ReservedUnits:{setting}"] = " ";

        (await sample.ValidateAsync()).Should().Be(StageCodes.Failed);

        sample.Report().Should().BeNull();
        sample.Job.Logs.Lines.Should().Contain(line => line.Contains($"Onboarding:ReservedUnits:{setting} is required.", StringComparison.Ordinal));
    }

    [Fact]
    public void WhatOnlyTheLoadedRecordsShow_IsWhatTheContractSays()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "global.json")))
        {
            root = root.Parent;
        }

        var contract = File.ReadAllText(Path.Combine(root!.FullName, "projects/spaarke-data-onboarding-r1/notes/invariant-registry-contract.md"));
        var section = Regex.Match(contract, @"^## 5\b.*?(?=^## 6\b|\z)", RegexOptions.Singleline | RegexOptions.Multiline).Value;
        var rows = Regex.Matches(section, @"^\| (I-\d+)\b", RegexOptions.Multiline).Select(row => row.Groups[1].Value).Order(StringComparer.Ordinal);

        InvariantCheck.CheckedAtVerify.Select(rule => rule.Split(' ')[0]).Should().Equal(rows);
    }
}
