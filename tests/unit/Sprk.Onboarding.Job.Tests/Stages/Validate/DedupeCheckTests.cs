using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034 slice 5: duplicates in the source, rows with a record, and what becomes of the rows that name them. All data is synthetic.</summary>
public class DedupeCheckTests
{
    private const string Mail = "emailaddress1";
    private const string FirmName = "sprk_organizationname";
    private const string Firm = "sprk_assignedlawfirm1";
    private const string Attorney = "sprk_assignedattorney1";

    private static Dictionary<string, object?> Person(string? id, string? mail, string? name = null) => Row("people", id, (Mail, mail), ("lastname", name));

    private static Dictionary<string, object?> Client(string id, string? name) => Row("clients", id, (FirmName, name));

    private static RowFinding Rejected(string table, int part, long row) =>
        new(table, new StagedRowPosition(part, row), "x", RowFindingSeverity.Rejected, "sample-code", "Sample reason.");

    private static string[] Codes(ParentScene scene) => [.. scene.Findings.Sections["dedupe"]["codes"]!.AsArray().Select(code => (string)code!)];

    private static JsonNode List(ParentScene scene, string name) => scene.Findings.Sections["dedupe"][name]!;

    /// <summary>The dropped rows as "row number over all tables:the row that stands for it".</summary>
    private static string[] Dropped(ParentScene scene) => [.. scene.Decided.Survivors.OrderBy(row => row.Key).Select(row => $"{row.Key}:{row.Value.Row}")];

    /// <summary>The code of each finding of the check, as "table source id code".</summary>
    private static string[] Found(ParentScene scene) =>
        [.. scene.Lines.Select(line => line.Split(' ')).Where(cells => cells[4] == "dedupe").Select(cells => $"{cells[0]} {cells[3]} {cells[6]}")];

    // ---- rows of the source ----

    [Fact]
    public async Task RowsWithOneKey_WhenAPersonDecides_AreAllRejected_AndNoReasonHoldsAValue()
    {
        var scene = await new ParentScene().Rule("people", "by_mail", SourceDuplicate.Flag, ExistingDuplicate.Flag, Mail)
            .With(People, Person("1", "Lynx@example.test"), Person("2", "vole@example.test"), Person("3", " lynx@EXAMPLE.test"))
            .CheckAsync();

        scene.Rejected.Should().Equal($"{People}:1", $"{People}:3");
        scene.Lines.Should().Equal(
            "contact 0 1 1 dedupe rejected ONBOARDING_DUPLICATE_ROW Rule by_mail: other rows of the table have the same key.",
            "contact 1 1 3 dedupe rejected ONBOARDING_DUPLICATE_ROW Rule by_mail: other rows of the table have the same key.");
        List(scene, "tables").ToJsonString().Should().Be(
            """{"contact":{"rows":3,"rejected":2,"findings":[{"field":"by_mail","code":"ONBOARDING_DUPLICATE_ROW","count":2}]}}""");
        Codes(scene).Should().BeEmpty("a rejected row blocks by its table");
        scene.Logs.Concat(scene.Findings.Sections.Values.Select(section => section.ToJsonString()))
            .Should().NotContain(line => line.Contains("lynx", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(SourceDuplicate.KeepFirst, 1)]
    [InlineData(SourceDuplicate.KeepFirst, 2)]
    [InlineData(SourceDuplicate.KeepFirst, 9)]
    [InlineData(SourceDuplicate.KeepLast, 1)]
    [InlineData(SourceDuplicate.KeepLast, 2)]
    [InlineData(SourceDuplicate.KeepLast, 9)]
    public async Task ADroppedRow_LeavesOneSurvivor_WhateverThePartSize_AndEveryLookupNamesIt(SourceDuplicate within, int rowsPerPart)
    {
        var scene = await new ParentScene { RowsPerPart = rowsPerPart }.Rule("people", "by_mail", within, ExistingDuplicate.Flag, Mail)
            .With(People, Person("p1", "a@example.test"), Person("p2", "b@example.test"), Person("p3", "A@example.test"), Person("p4", "a@example.test"))
            .With(Clients, Row("clients", "c1", ("sprk_primarycontact1", "p1"), ("sprk_billingcontact", "P3")))
            .With(Matters, Row("matters", "m1", (Attorney, "p4")), Row("matters", "m2", (Attorney, "p2")))
            .CheckAsync();

        var isFirst = within is SourceDuplicate.KeepFirst;
        Dropped(scene).Should().Equal(isFirst ? ["2:0", "3:0"] : ["0:3", "2:3"]);
        scene.Rejected.Should().BeEmpty();
        scene.Repointed.Should().Equal(isFirst
            ? ["sprk_matter:sprk_assignedattorney1:p4:p1", "sprk_organization:sprk_billingcontact:P3:p1"]
            : ["sprk_organization:sprk_billingcontact:P3:p4", "sprk_organization:sprk_primarycontact1:p1:p4"]);
        var standing = isFirst ? (Part: 0, Row: 1) : (Part: 3 / rowsPerPart, Row: (3 % rowsPerPart) + 1);
        scene.Lines.Where(line => line.Contains("DROPPED", StringComparison.Ordinal)).Should().HaveCount(2)
            .And.OnlyContain(line => line.EndsWith($"warned ONBOARDING_DUPLICATE_DROPPED Rule by_mail: row {standing.Row} of part {standing.Part} stands for this one."));
        scene.Lines.Count(line => line.Contains("ONBOARDING_PARENT_REPOINTED", StringComparison.Ordinal)).Should().Be(2);
    }

    [Fact]
    public async Task RowsWithABlankPart_AndRowsWithoutARule_AreNoDuplicates()
    {
        var scene = await new ParentScene().Rule("matters", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Flag, "sprk_mattername", "sprk_matternumber")
            .With(Matters, Row("matters", "1", ("sprk_mattername", "Lynx")), Row("matters", "2", ("sprk_mattername", "Lynx"), ("sprk_matternumber", " ")),
                Row("matters", "3", ("sprk_mattername", "Lynx"), ("sprk_matternumber", "7")), Row("patents", "4", ("sprk_mattername", "Lynx"), ("sprk_matternumber", "7")))
            .CheckAsync();

        scene.Lines.Should().BeEmpty();
        scene.Existing.Queries.Select(query => query.Conditions).Should().Contain("sprk_mattername NotNull, sprk_matternumber NotNull");
    }

    [Fact]
    public async Task SeveralRules_ThatLeadThroughSeveralRowsToOneSurvivor_DropThemAll()
    {
        var scene = await new ParentScene()
            .Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, Mail)
            .Rule("people", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "lastname")
            .With(People, Person("p1", "a@example.test", "Lynx"), Person("p2", "b@example.test", "Lynx"), Person("p3", "b@example.test", "Vole"))
            .With(Matters, Row("matters", "m1", (Attorney, "p3")))
            .CheckAsync();

        Dropped(scene).Should().Equal("1:0", "2:0");
        scene.Repointed.Should().Equal($"{Matters}:{Attorney}:p3:p1");
    }

    [Fact]
    public async Task ARowThatRulesLeadToTwoSurvivors_IsRejected_AndTheSurvivorsStay()
    {
        var scene = await new ParentScene()
            .Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, Mail)
            .Rule("people", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "lastname")
            .With(People, Person("p1", "a@example.test", "Lynx"), Person("p2", "b@example.test", "Vole"), Person("p3", "a@example.test", "Vole"))
            .With(Matters, Row("matters", "m1", (Attorney, "p3")))
            .CheckAsync();

        Found(scene).Should().Equal("contact p3 ONBOARDING_DUPLICATE_UNDECIDED");
        (scene.Repointed, scene.Rejected).Should().BeEquivalentTo((Array.Empty<string>(), new[] { $"{People}:3", $"{Matters}:1" }));
    }

    [Fact]
    public async Task RulesThatLeadInACircle_OrDisagree_RejectTheRows()
    {
        var circle = await new ParentScene()
            .Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, Mail)
            .Rule("people", "by_name", SourceDuplicate.KeepLast, ExistingDuplicate.Flag, "lastname")
            .With(People, Person("p1", "a@example.test", "Lynx"), Person("p2", "a@example.test", "Lynx"))
            .CheckAsync();
        var disagree = await new ParentScene()
            .Rule("matters", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_mattername")
            .Rule("patents", "by_name", SourceDuplicate.KeepLast, ExistingDuplicate.Flag, "sprk_mattername")
            .With(Matters, Row("matters", "1", ("sprk_mattername", "Lynx")), Row("patents", "2", ("sprk_mattername", "Lynx")))
            .CheckAsync();

        Found(circle).Should().Equal("contact p1 ONBOARDING_DUPLICATE_UNDECIDED", "contact p2 ONBOARDING_DUPLICATE_UNDECIDED");
        Found(disagree).Should().Equal("sprk_matter 1 ONBOARDING_DUPLICATE_UNDECIDED", "sprk_matter 2 ONBOARDING_DUPLICATE_UNDECIDED");
    }

    [Theory]
    [InlineData("2>1 3>2 4>3", "2:1 3:1 4:1")]
    [InlineData("3>1 3>2 4>3 5>1", "3:- 4:- 5:1")]
    [InlineData("1>2 2>1 2>3", "1:3 2:3")]
    [InlineData("1>2 2>1 4>1 4>5", "1:- 2:- 4:-")]
    [InlineData("4>1 4>2 3>4 3>1", "3:- 4:-")]
    public void SurvivorsOf_GivesTheOneRowThatIsLeft_InAnyOrderOfTheDrops(string drops, string expected)
    {
        List<(int, int)> pairs = [.. drops.Split(' ').Select(drop => drop.Split('>')).Select(drop => (int.Parse(drop[0]), int.Parse(drop[1])))];

        foreach (var order in new[] { pairs, [.. Enumerable.Reverse(pairs)] })
        {
            string.Join(' ', DedupeDecisions.SurvivorsOf(order).OrderBy(row => row.Key).Select(row => $"{row.Key}:{row.Value?.ToString() ?? "-"}")).Should().Be(expected);
        }
    }

    [Fact]
    public async Task RowsWithoutASourceIdOfTheirOwn_TakeNoPart()
    {
        var scene = await new ParentScene { RowsPerPart = 9 }.Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, Mail)
            .With(People, Person(null, "a@example.test"), Person("2", "a@example.test"), Person("2", "a@example.test"), Person("4", "a@example.test"))
            .CheckAsync();

        (Dropped(scene).Length, Found(scene).Length).Should().Be((0, 0));
        scene.Rejected.Should().Equal($"{People}:1", $"{People}:2", $"{People}:3");
    }

    [Fact]
    public async Task KeysThatOnlyShareAHash_AreNoDuplicates_AndNoRecordIsTakenForARow()
    {
        var scene = new ParentScene { HashOf = (column, key) => column.IsSourceId ? column.HashOf(key) : new KeyHash(1, 1) }
            .Rule("people", "by_mail", SourceDuplicate.Flag, ExistingDuplicate.Flag, Mail)
            .With(People, Person("1", "a@example.test"), Person("2", "b@example.test"), Person("3", "b@example.test"));
        scene.Existing.Add(People, null, "other", (Mail, "c@example.test"));
        await scene.CheckAsync();

        scene.Rejected.Should().Equal($"{People}:2", $"{People}:3");
    }

    // ---- the rows that name them ----

    [Fact]
    public async Task ChildrenOverSeveralTables_AndRowsThatNameEachOther_NameTheSurvivor()
    {
        static Dictionary<string, object?> Event(string id, string number, string parent) => Row("events", id, ("sprk_eventname", number), ("sprk_regardingevent", parent));
        var scene = await new ParentScene().Rule("events", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_eventname")
            .With(Events, Event("e1", "Lynx", "e3"), Event("e2", "Lynx", "e1"), Event("e3", "Vole", "e2"))
            .With(Documents, Row("documents", "d1", ("sprk_relatedevent", "e2")), Row("documents", "d2", ("sprk_relatedevent", "e3")))
            .CheckAsync();

        Dropped(scene).Should().Equal("1:0");
        scene.Repointed.Should().Equal("sprk_document:sprk_relatedevent:e2:e1", "sprk_event:sprk_regardingevent:e2:e1");
        scene.Rejected.Should().BeEmpty();
    }

    [Fact]
    public async Task ARejectedSurvivor_TakesItsChildrenAndTheRowsItStandsForAlong()
    {
        var scene = new ParentScene().Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, Mail)
            .With(People, Person("p1", "a@example.test"), Person("p2", "a@example.test"), Person("p3", "b@example.test"))
            .With(Matters, Row("matters", "m1", (Attorney, "p2")), Row("matters", "m2", (Attorney, "p3")))
            .With(Events, Row("events", "e1", ("sprk_regardingmatter", "m1")));
        scene.Later.Add(Rejected(People, 0, 1));
        await scene.CheckAsync();

        scene.Rejected.Should().Equal($"{People}:1", $"{People}:2", $"{Matters}:1", $"{Events}:1");
        scene.Repointed.Should().BeEmpty();
        scene.Lines.Should().Contain("contact 0 2 p2 dedupe rejected ONBOARDING_DUPLICATE_REJECTED Rule by_mail: the row that stands for this one is rejected.")
            .And.NotContain(line => line.Contains("REPOINTED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARejectedRowThatIsAlsoDropped_LeavesItsChildrenToTheSurvivor_AndARejectedChildGetsNoOtherParent()
    {
        var scene = new ParentScene().Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, Mail)
            .With(People, Person("p1", "a@example.test"), Person("p2", "a@example.test"))
            .With(Matters, Row("matters", "m1", (Attorney, "p2")), Row("matters", "m2", (Attorney, "p2")));
        scene.Later.AddRange([Rejected(People, 0, 2), Rejected(Matters, 0, 2)]);
        await scene.CheckAsync();

        scene.Rejected.Should().Equal($"{People}:2", $"{Matters}:2");
        scene.Repointed.Should().Equal($"{Matters}:{Attorney}:p2:p1");
        scene.Lines.Should().ContainSingle(line => line.Contains("REPOINTED", StringComparison.Ordinal)).Which.Should().Contain(" m1 ");
    }

    [Fact]
    public async Task ALookupByAnotherColumn_FollowsTheValue_AndADroppedRowsValueDoesNotCount()
    {
        ParentScene Scene() => new ParentScene()
            .With(Matters, Row("matters", "m1", ("sprk_mattername", "Lynx")), Row("matters", "m2", ("sprk_mattername", "Lynx")))
            .With(Events, Row("hearings", "h1", ("sprk_regardingmatter", "Lynx")));

        var two = await Scene().CheckAsync();
        var one = await Scene().Rule("matters", "by_name", SourceDuplicate.KeepLast, ExistingDuplicate.Flag, "sprk_mattername").CheckAsync();

        two.Lines.Should().ContainSingle().Which.Should().Contain("ONBOARDING_PARENT_NOT_UNIQUE");
        one.Rejected.Should().BeEmpty();
        one.Repointed.Should().BeEmpty("the lookup keeps the value it names");
        one.Answers.Find(new KeyColumn(Matters, "sprk_mattername"), "Lynx")!.Value.Row.Should().Be(1);
    }

    // ---- records of Dataverse ----

    [Fact]
    public async Task ARowWhoseSourceKeyThisBatchWrote_IsAnUpdate_AndNoDuplicateOfItsOwnRecord()
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Flag, FirmName)
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Vole"));
        var record = scene.Existing.Add(Clients, "C1", columns: [(FirmName, "Lynx"), ("sprk_importbatch", new EntityReference("sprk_importbatch", MappedRowsFixture.Batch))]);
        await scene.CheckAsync();

        scene.Lines.Should().BeEmpty();
        scene.Decided.Records.Should().ContainSingle().Which.Should().Be(
            KeyValuePair.Create(0, new ExistingRecord(record.Id, "1000", RecordTie.SourceKey, null)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARowWhoseRecordAnotherLoadWrote_IsListedApart_AndHoldsTheBatchBack(bool hasBatch)
    {
        var scene = new ParentScene().With(Clients, Client("c1", "Lynx"), Client("c2", "Vole"));
        var record = scene.Existing.Add(Clients, "c2", columns: hasBatch ? [("sprk_importbatch", new EntityReference("sprk_importbatch", Guid.NewGuid()))] : []);
        await scene.CheckAsync();

        Codes(scene).Should().Equal("onboarding.row_owned_by_other_batch");
        List(scene, "anotherBatch").ToJsonString().Should().Be(
            $$"""{"total":1,"entries":[{"table":"sprk_organization","part":0,"row":2,"recordId":"{{record.Id:D}}"}]}""");
        scene.Lines.Should().Equal(
            "sprk_organization 0 2 c2 dedupe warned onboarding.row_owned_by_other_batch sprk_sourceid: another load wrote the record with this source id, and the load refuses the row.");
        List(scene, "matched")["total"]!.GetValue<long>().Should().Be(0);
    }

    [Fact]
    public async Task ARecordOfAnotherSourceSystemWithTheSameId_IsNotTheRowsRecord()
    {
        var scene = new ParentScene().With(Clients, Client("c1", "Lynx"));
        scene.Existing.Add(Clients, "c1", "other-system");
        await scene.CheckAsync();

        (scene.Lines.Length, scene.Decided.Records.Count).Should().Be((0, 0));
    }

    [Theory]
    [InlineData(ExistingDuplicate.Flag, "ONBOARDING_RECORD_EXISTS", "")]
    [InlineData(ExistingDuplicate.Skip, "ONBOARDING_RECORD_SKIPPED", "")]
    [InlineData(ExistingDuplicate.Update, "ONBOARDING_RECORD_MATCHED", "ONBOARDING_RECORD_MATCHED")]
    public async Task ARecordWithTheKeyOfOneRow_FollowsTheRule_InAnotherSpellingToo(ExistingDuplicate against, string code, string blocks)
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, against, FirmName)
            .With(Clients, Client("c1", "Lynx & Vole, Inc."), Client("c2", "Gnu"));
        var record = scene.Existing.Add(Clients, null, columns: [(FirmName, "LYNX VOLE INC")]);
        scene.Existing.Add(Clients, null, columns: [(FirmName, "Ibis")]);
        await scene.CheckAsync();

        Found(scene).Should().Equal($"{Clients} c1 {code}");
        string.Join(' ', Codes(scene)).Should().Be(blocks);
        scene.Rejected.Should().Equal(against is ExistingDuplicate.Flag ? [$"{Clients}:1"] : []);
        scene.Decided.Gone[0].Should().Be(against is ExistingDuplicate.Skip);
        List(scene, "matched").ToJsonString().Should().Be(against is ExistingDuplicate.Flag ? """{"total":0,"entries":[]}"""
            : $$"""{"total":1,"entries":[{"table":"sprk_organization","part":0,"row":1,"recordId":"{{record.Id:D}}","rule":"by_name","action":"{{against.ToString().ToLowerInvariant()}}"}]}""");
    }

    [Theory]
    [InlineData(ExistingDuplicate.Skip)]
    [InlineData(ExistingDuplicate.Update)]
    public async Task TwoRecordsForARow_OrTwoRowsForARecord_NeverMatch(ExistingDuplicate against)
    {
        var records = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, against, FirmName).With(Clients, Client("c1", "Lynx"));
        records.Existing.Add(Clients, null, columns: [(FirmName, "Lynx")]);
        records.Existing.Add(Clients, null, columns: [(FirmName, "LYNX")]);
        await records.CheckAsync();

        // The rows have no key in common; the record has one with each.
        var rows = new ParentScene()
            .Rule("people", "by_mail", SourceDuplicate.Flag, against, Mail).Rule("people", "by_name", SourceDuplicate.Flag, against, "lastname")
            .With(People, Person("p1", "a@example.test", "Lynx"), Person("p2", "b@example.test", "Vole"));
        rows.Existing.Add(People, null, columns: [(Mail, "a@example.test"), ("lastname", "Vole")]);
        await rows.CheckAsync();

        Found(records).Should().Equal($"{Clients} c1 ONBOARDING_RECORD_NOT_UNIQUE");
        Found(rows).Should().Equal("contact p1 ONBOARDING_RECORD_NOT_UNIQUE", "contact p2 ONBOARDING_RECORD_NOT_UNIQUE");
        records.Decided.Records.Concat(rows.Decided.Records).Should().BeEmpty();
    }

    [Fact]
    public async Task ARecordThatIsAnotherRowsByItsSourceKey_IsNoMatch()
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, FirmName)
            .With(Clients, Client("c1", "Vole"), Client("c2", "Lynx"));
        scene.Existing.Add(Clients, "c1", columns: [(FirmName, "Lynx"), ("sprk_importbatch", new EntityReference("sprk_importbatch", MappedRowsFixture.Batch))]);
        await scene.CheckAsync();

        Found(scene).Should().Equal($"{Clients} c2 ONBOARDING_RECORD_NOT_UNIQUE");
    }

    [Fact]
    public async Task TwoRecordsWithTheSourceKeyOfARow_RejectIt()
    {
        var scene = new ParentScene().With(Clients, Client("c1", "Lynx"));
        scene.Existing.Add(Clients, "c1");
        scene.Existing.Add(Clients, "C1");
        await scene.CheckAsync();

        Found(scene).Should().Equal($"{Clients} c1 ONBOARDING_RECORD_NOT_UNIQUE");
    }

    [Fact]
    public async Task TheSurvivorOfADrop_TakesTheRecord_AndTheDroppedRowDoesNot()
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Skip, FirmName)
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Lynx"));
        scene.Existing.Add(Clients, null, columns: [(FirmName, "Lynx")]);
        await scene.CheckAsync();

        Found(scene).Should().Equal($"{Clients} c1 ONBOARDING_RECORD_SKIPPED", $"{Clients} c2 ONBOARDING_DUPLICATE_DROPPED");
        (scene.Decided.Records.Keys.Single(), Dropped(scene).Single()).Should().Be((0, "1:0"));
    }

    [Fact]
    public async Task ADate_IsComparedAsItsColumnStoresIt()
    {
        var scene = new ParentScene().Rule("matters", "by_opened", SourceDuplicate.Flag, ExistingDuplicate.Skip, "sprk_mattername", "sprk_openeddate");
        scene.Schema.Column(Matters, new ColumnMetadata("sprk_openeddate", "DateTime", true, false, null, DateTimeBehavior: "DateOnly"));
        scene.With(Matters,
            Row("matters", "1", ("sprk_mattername", "Lynx"), ("sprk_openeddate", "2026-02-01T00:00:00+02:00")),
            Row("matters", "2", ("sprk_mattername", "Lynx"), ("sprk_openeddate", "2026-02-02T00:00:00+02:00")));
        scene.Existing.Add(Matters, null, columns: [("sprk_mattername", "Lynx"), ("sprk_openeddate", new DateTime(2026, 2, 1))]);
        await scene.CheckAsync();

        Found(scene).Should().Equal("sprk_matter 1 ONBOARDING_RECORD_SKIPPED");
    }

    [Theory]
    [InlineData("Lookup", false, null)]
    [InlineData("DateTime", false, null)]
    [InlineData("String", true, null)]
    [InlineData("String", null, null)]
    [InlineData(null, false, null)]
    public async Task ARuleOverAColumnThatCannotBeCompared_IsNotApplied_AndHoldsTheBatchBack(string? type, bool? isSecured, string? behavior)
    {
        var scene = new ParentScene().Rule("people", "by_both", SourceDuplicate.KeepFirst, ExistingDuplicate.Skip, "lastname", Mail);
        scene.Schema.Column(People, new ColumnMetadata(Mail, type, true, isSecured, null, DateTimeBehavior: behavior));
        await scene.With(People, Person("1", "a@example.test", "Lynx"), Person("2", "a@example.test", "Lynx")).CheckAsync();

        (Dropped(scene).Length, Found(scene).Length).Should().Be((0, 0));
        Codes(scene).Should().Equal("ONBOARDING_DEDUPE_COLUMN_UNSUPPORTED");
        List(scene, "unsupported").ToJsonString().Should().Be("""[{"table":"contact","rule":"by_both","column":"emailaddress1"}]""");
    }

    // ---- the questions ----

    [Fact]
    public async Task EachRow_IsAskedForOnce_InChunks_AndTheRecordsOfARuleAreReadInPages()
    {
        var scene = new ParentScene { RowsPerPart = 9 }.Rule("clients", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, FirmName)
            .With(Clients, [.. Enumerable.Range(1, 5).Select(row => Client($"c{row}", $"Lynx {row}"))]);
        scene.Options.DataverseChunkSize = 2;
        scene.Existing.RowsPerPage = 2;
        for (var record = 1; record <= 5; record++)
        {
            scene.Existing.Add(Clients, null, columns: [(FirmName, $"lynx {record + 3}")]);
        }

        await scene.CheckAsync();

        scene.Existing.Queries.Where(query => query.Keys.Length > 0).SelectMany(query => query.Keys).Order().Should().Equal("c1", "c2", "c3", "c4", "c5");
        scene.Existing.Queries.Where(query => query.Keys.Length > 0).Select(query => query.Keys.Length).Order().Should().Equal(1, 2, 2);
        scene.Existing.Queries.Count(query => query.Conditions == $"{FirmName} NotNull").Should().Be(3);
        Found(scene).Should().Equal($"{Clients} c4 ONBOARDING_RECORD_SKIPPED", $"{Clients} c5 ONBOARDING_RECORD_SKIPPED");
        scene.PassesOver(Clients).Should().BeLessThanOrEqualTo(6);
    }

    [Theory]
    [InlineData("source key", "fault")]
    [InlineData("source key", "part")]
    [InlineData("source key", "none")]
    [InlineData("key", "fault")]
    [InlineData("key", "part")]
    [InlineData("key", "no version")]
    public async Task AnAnswerThatIsMissingOrNotWhole_EndsTheRun_WithoutAValueInTheLog(string question, string answer)
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, FirmName).With(Clients, Client("c1", "Lynx"));
        scene.Existing.Holding = keys => scene.Existing.Fault = (keys.Length > 0) != (question == "source key") ? null : answer switch
        {
            "fault" => () => throw new TimeoutException("Lynx"),
            "part" => () => new EntityCollection { MoreRecords = true },
            "none" => () => null,
            _ => () => new EntityCollection([new Entity(Clients, Guid.NewGuid()) { [FirmName] = "Lynx" }]),
        };

        var thrown = (await scene.Invoking(it => it.CheckAsync()).Should().ThrowAsync<StageRefusedException>()).Which;

        thrown.Code.Should().Be("ONBOARDING_RECORDS_UNDECIDED");
        thrown.ToString().Should().NotContain("Lynx");
        scene.Logs.Should().NotContain(line => line.Contains("Lynx", StringComparison.OrdinalIgnoreCase));
    }

    // ---- a match gives nobody access ----

    [Theory]
    [InlineData(ExistingDuplicate.Skip)]
    [InlineData(ExistingDuplicate.Update)]
    public async Task ARowThatNamesARecordTiedByAKey_InALookupThatGivesAccess_HoldsTheBatchBack(ExistingDuplicate against)
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.KeepFirst, against, FirmName)
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Lynx"), Client("c3", "Vole"))
            .With(Matters, Row("matters", "m1", (Firm, "c1")), Row("matters", "m2", (Firm, "c3")), Row("matters", "m3", (Firm, "c2")));
        scene.Conferring[Matters] = [Firm];
        var record = scene.Existing.Add(Clients, null, columns: [(FirmName, "Lynx")]);
        await scene.CheckAsync();

        Codes(scene).Should().Contain("ONBOARDING_MATCH_UNCONFIRMED");
        List(scene, "unconfirmed").ToJsonString().Should().Be(
            """{"total":2,"entries":[{"table":"sprk_matter","part":0,"row":1,"column":"sprk_assignedlawfirm1"},{"table":"sprk_matter","part":1,"row":1,"column":"sprk_assignedlawfirm1"}]}""");
        var pair = List(scene, "toConfirm");
        (pair["total"]!.GetValue<long>(), Guid.Parse((string)pair["entries"]![0]!["recordId"]!), pair["entries"]![0]!["row"]!.GetValue<long>()).Should().Be((1, record.Id, 1));
        scene.Rejected.Should().BeEmpty();
    }

    [Fact]
    public async Task ALookupThatGivesNoAccess_AndARecordFoundByItsSourceKey_NeedNoConfirmation()
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, FirmName)
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Vole"))
            .With(Matters, Row("matters", "m1", (Firm, "c1")), Row("patents", "m2", (Attorney, null)));
        scene.Conferring[Matters] = [Attorney];
        scene.Existing.Add(Clients, null, columns: [(FirmName, "Lynx")]);
        await scene.CheckAsync();

        var own = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, FirmName)
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Gnu")).With(Matters, Row("matters", "m1", (Firm, "c1")));
        own.Conferring[Matters] = [Firm];
        own.Existing.Add(Clients, "c1", columns: [("sprk_importbatch", new EntityReference("sprk_importbatch", MappedRowsFixture.Batch))]);
        own.Existing.Add(Clients, null, columns: [(FirmName, "Gnu")]);
        await own.CheckAsync();

        (Codes(scene).Length, Codes(own).Length).Should().Be((0, 0));
    }

    [Fact]
    public async Task ARowFiledUnderARecordTiedByAKey_HoldsTheBatchBack_AlsoWhenItNamesItByAnotherColumn()
    {
        var scene = WithOneStore().Rule("matters", "by_number", SourceDuplicate.Flag, ExistingDuplicate.Skip, "sprk_matternumber")
            .With(Matters, Row("matters", "m1", ("sprk_matternumber", "7"), ("sprk_mattername", "Vole")))
            .With(Events, Row("events", "e1", ("sprk_regardingmatter", "m1")), Row("hearings", "h1", ("sprk_regardingmatter", "Lynx")),
                Row("hearings", "h2", ("sprk_regardingmatter", "Vole")));
        scene.Records.Add(Matters, null, columns: [("sprk_matternumber", "7"), ("sprk_mattername", "Lynx")]);
        await scene.CheckAsync();

        List(scene, "unconfirmed")["entries"]!.AsArray().Select(entry => ((int)entry!["part"]!, (long)entry["row"]!)).Should().Equal((0, 1L), (0, 2L));
        scene.Rejected.Should().Equal([$"{Events}:3"], "a skipped row's value is not written, and the record has its own");
    }

    [Fact]
    public async Task AChildOfASkippedRow_StaysAsItIs()
    {
        var scene = new ParentScene().Rule("people", "by_mail", SourceDuplicate.Flag, ExistingDuplicate.Skip, Mail)
            .With(People, Person("p1", "a@example.test")).With(Matters, Row("matters", "m1", (Attorney, "p1")));
        scene.Existing.Add(People, null, columns: [(Mail, "a@example.test")]);
        await scene.CheckAsync();

        (scene.Rejected.Count(), scene.Repointed.Length, Codes(scene).Length).Should().Be((0, 0, 0));
        ((string)List(scene, "notes")["skipped"]!).Should().Contain("decision list");
    }

    [Fact]
    public async Task ARowThatIsToUpdateARecordByItsKey_IsOneParentWithIt()
    {
        var scene = WithOneStore().Rule("matters", "by_number", SourceDuplicate.Flag, ExistingDuplicate.Update, "sprk_matternumber")
            .With(Matters, Row("matters", "m1", ("sprk_matternumber", "7"), ("sprk_mattername", "Lynx")))
            .With(Events, Row("hearings", "h1", ("sprk_regardingmatter", "Lynx")));
        scene.Records.Add(Matters, null, columns: [("sprk_matternumber", "7"), ("sprk_mattername", "Lynx")]);
        await scene.CheckAsync();

        scene.Rejected.Should().BeEmpty("the row and its record are one matter");
    }
}
