using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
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

    /// <summary>How many lookups and rows a person confirms, by kind.</summary>
    private static string Kinds(ParentScene scene) => List(scene, "unconfirmedKinds").ToJsonString();

    private static Dictionary<string, object?> Matter(string id, string? name, params (string Column, object? Value)[] values) =>
        Row("matters", id, [("sprk_mattername", name), .. values]);

    /// <summary>A record of the scene's own batch.</summary>
    private static (string, object) ThisBatch => ("sprk_importbatch", new EntityReference("sprk_importbatch", MappedRowsFixture.Batch));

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
        (Codes(scene).Length, List(scene, "movedOther").GetValue<long>()).Should().Be((0, 2), "none of these columns gives access or files the row");
    }

    [Fact]
    public async Task RowsWithABlankPart_AndRowsWithoutARule_AreNoDuplicates()
    {
        var scene = await new ParentScene().Rule("matters", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Flag, "sprk_mattername", "sprk_matternumber")
            .With(Matters, Row("matters", "1", ("sprk_mattername", "Lynx")), Row("matters", "2", ("sprk_mattername", "Lynx"), ("sprk_matternumber", " ")),
                Row("matters", "3", ("sprk_mattername", "Lynx"), ("sprk_matternumber", "7")), Row("patents", "4", ("sprk_mattername", "Lynx"), ("sprk_matternumber", "7")))
            .CheckAsync();

        // Dedupe says nothing about them. Rows 3 and 4 share a matter number, which no two rows may.
        scene.Lines.Should().HaveCount(2)
            .And.OnlyContain(line => line.Contains("sourceKeys rejected invariant.I-11.number_duplicate_in_batch", StringComparison.Ordinal));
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
        Codes(one).Should().Equal(["ONBOARDING_MATCH_UNCONFIRMED"], "only the drop leaves one matter with the name, and the lookup files the event");
    }

    [Fact]
    public async Task ALookupByAColumnThatOnlyDroppedRowsHaveTheValueIn_LeadsToTheRowThatStandsForThem()
    {
        var scene = await new ParentScene().Rule("matters", "by_number", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_matternumber")
            .With(Matters, Matter("m1", "Lynx", ("sprk_matternumber", "7")), Matter("m2", "Vole", ("sprk_matternumber", "7")), Matter("m3", "vole", ("sprk_matternumber", "7")))
            .With(Events, Row("hearings", "h1", ("sprk_regardingmatter", " Vole")), Row("hearings", "h2", ("sprk_regardingmatter", "Lynx")))
            .CheckAsync();

        scene.Rejected.Should().BeEmpty();
        scene.Repointed.Should().Equal($"{Events}:sprk_regardingmatter: Vole:m1:sprk_sourceid");
        scene.Answers.Find(new KeyColumn(Matters, "sprk_mattername"), "Vole").Should().BeEquivalentTo(new FoundParents(1, 0, null, 1));
        Kinds(scene).Should().Be("""{"differs":0,"moved":1,"record":0}""");
    }

    [Fact]
    public async Task ALookupByAColumn_WithSeveralRowsThatStandForTheDroppedOnes_IsNotUnique_AndOneThatAStandingRowOrARecordHas_IsConfirmed()
    {
        ParentScene Scene(string? standing) => new ParentScene()
            .Rule("matters", "by_number", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_matternumber")
            .With(Matters, Matter("m1", "Lynx", ("sprk_matternumber", "7")), Matter("m2", "Vole", ("sprk_matternumber", "7")),
                Matter("m3", "Gnu", ("sprk_matternumber", "8")), Matter("m4", standing is null ? "Vole" : "Ibis", ("sprk_matternumber", "8")), Matter("m5", standing))
            .With(Events, Row("hearings", "h1", ("sprk_regardingmatter", "Vole")));

        var several = await Scene(null).CheckAsync();
        var row = await Scene("Vole").CheckAsync();
        var record = Scene("Newt");
        record.Records.Add(Matters, null, columns: [("sprk_mattername", "Vole")]);
        await record.CheckAsync();

        several.Lines.Should().ContainSingle(line => line.Contains("referential", StringComparison.Ordinal)).Which.Should().Contain("ONBOARDING_PARENT_NOT_UNIQUE");
        Kinds(several).Should().Be("""{"differs":0,"moved":1,"record":0}""");
        List(several, "toConfirm")["entries"]!.AsArray().Select(pair => $"{pair!["part"]}/{pair["row"]}").Should().Equal("0/2", "1/2");
        row.Repointed.Concat(record.Repointed).Concat(row.Rejected).Concat(record.Rejected).Should().BeEmpty();
        row.Answers.Find(new KeyColumn(Matters, "sprk_mattername"), "Vole")!.Value.Row.Should().Be(4);
        foreach (var scene in new[] { row, record })
        {
            Codes(scene).Should().Equal("ONBOARDING_MATCH_UNCONFIRMED");
            Kinds(scene).Should().Be("""{"differs":0,"moved":1,"record":0}""");
        }
    }

    /// <summary>Client 1 stands for client 2, whose name the lookup of a patent holds. The name can also be on a third client or on a record.</summary>
    [Theory]
    [InlineData(true, "none", 1, 1, 0)]
    [InlineData(true, "row", 1, 1, 0)]
    [InlineData(true, "record", 1, 1, 0)]
    [InlineData(true, "two rows", 1, 1, 0)]
    [InlineData(false, "none", 0, 0, 1)]
    [InlineData(false, "row", 0, 0, 1)]
    [InlineData(false, "record", 0, 0, 1)]
    [InlineData(false, "two rows", 0, 0, 0)]
    public async Task ALookupByAColumnThatADroppedRowHasTheValueIn_IsConfirmedWhenGuarded_WhateverElseHasTheValue(
        bool isGuarded, string other, int codes, int moved, int movedOther)
    {
        var scene = new ParentScene().Rule("clients", "by_number", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_organization_number")
            .With(Clients, [
                Row("clients", "c1", (FirmName, "Lynx"), ("sprk_organization_number", "7")),
                Row("clients", "c2", (FirmName, "Vole"), ("sprk_organization_number", "7")),
                .. Enumerable.Range(3, other == "two rows" ? 2 : other == "row" ? 1 : 0).Select(id => Row("clients", $"c{id}", (FirmName, "Vole"))),
            ])
            .With(Matters, Row("patents", "m1", (Firm, "Vole")));
        if (other == "record")
        {
            scene.Records.Add(Clients, null, columns: [(FirmName, "Vole")]);
        }

        if (isGuarded)
        {
            scene.Conferring[Matters] = [Firm];
        }

        await scene.CheckAsync();

        Codes(scene).Should().Equal(codes == 0 ? [] : ["ONBOARDING_MATCH_UNCONFIRMED"]);
        Kinds(scene).Should().Be($$"""{"differs":0,"moved":{{moved}},"record":0}""");
        List(scene, "movedOther").GetValue<long>().Should().Be(movedOther);
        List(scene, "toConfirm")["entries"]!.AsArray().Select(pair => $"{pair!["row"]}>{pair["standingRow"]}")
            .Should().Equal(isGuarded ? ["2>1"] : []);
        scene.Rejected.Should().Equal(other == "two rows" ? [$"{Matters}:1"] : []);
    }

    [Fact]
    public async Task ALookupByAColumnThatNoDroppedRowHasTheValueIn_IsNotConfirmed()
    {
        var scene = new ParentScene().Rule("clients", "by_number", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_organization_number")
            .With(Clients, Row("clients", "c1", (FirmName, "Lynx"), ("sprk_organization_number", "7")),
                Row("clients", "c2", (FirmName, "Vole"), ("sprk_organization_number", "7")), Row("clients", "c3", (FirmName, "Newt")))
            .With(Matters, Row("patents", "m1", (Firm, "Newt")));
        scene.Conferring[Matters] = [Firm];
        await scene.CheckAsync();

        (Codes(scene).Length, List(scene, "movedOther").GetValue<long>(), scene.Rejected.Count()).Should().Be((0, 0, 0));
    }

    /// <summary>Hearing 1 names an event by a name that it has itself, and that a row it stands for has: directly, or through a second drop.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowWhoseLookupByAColumnEndsOnItself_AndOnARowItStandsFor_IsRejected_WithItsChildren(bool isChain)
    {
        static Dictionary<string, object?> Hearing(string id, string name, string? code, string? mark, string? parent) =>
            Row("hearings", id, ("sprk_eventname", name), ("sprk_code", code), ("sprk_mark", mark), ("sprk_regardingevent", parent));
        var scene = new ParentScene { RowsPerPart = 9 }
            .Rule("hearings", "by_code", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_code")
            .Rule("hearings", "by_mark", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_mark")
            .With(Events,
            [
                Hearing("h1", "Lynx", "7", null, "Lynx"),
                Hearing("h2", isChain ? "Vole" : "Lynx", "7", "9", null),
                .. isChain ? new[] { Hearing("h3", "Lynx", null, "9", null) } : [],
                Hearing("h4", "Gnu", null, null, "Lynx"),
            ])
            .With(Documents, Row("documents", "d1", ("sprk_relatedevent", "h1")));
        await scene.CheckAsync();

        Dropped(scene).Should().Equal(isChain ? ["1:0", "2:0"] : ["1:0"]);
        scene.Rejected.Should().Equal([.. Enumerable.Range(1, isChain ? 4 : 3).Select(row => $"{Events}:{row}"), $"{Documents}:1"], "a dropped row falls too");
        scene.Repointed.Should().BeEmpty();
        scene.Lines.Where(line => line.Contains("ITSELF", StringComparison.Ordinal)).Should().Equal(
            "sprk_event 0 1 h1 referential rejected ONBOARDING_PARENT_IS_ITSELF sprk_regardingevent: the parent is a duplicate, and this row stands for it.");
        var unconfirmed = scene.Lines.Where(line => line.Contains("UNCONFIRMED", StringComparison.Ordinal)).ToList();
        unconfirmed.Where(line => line.Contains("only a dedupe key", StringComparison.Ordinal)).Should().ContainSingle(
            "a lookup that is rejected anyway needs no confirmation").Which.Should().Contain(" h4 ");
        Differing(scene).Should().Equal(
            [.. Enumerable.Range(2, isChain ? 2 : 1).Select(row => $"{Events} {row} sprk_regardingevent")], "a dropped row names no parent, and the other does");
    }

    [Fact]
    public async Task ARowWhoseLookupByAColumnEndsOnItself_WithoutADroppedRowOfItsOwn_Stays()
    {
        var alone = await new ParentScene().Rule("hearings", "by_code", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_code")
            .With(Events, Row("hearings", "h1", ("sprk_eventname", "Lynx"), ("sprk_regardingevent", "Lynx")))
            .CheckAsync();
        var another = await new ParentScene().Rule("hearings", "by_code", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_code")
            .With(Events, Row("hearings", "h1", ("sprk_eventname", "Lynx"), ("sprk_regardingevent", "Lynx")),
                Row("hearings", "h2", ("sprk_eventname", "Vole"), ("sprk_code", "7")), Row("hearings", "h3", ("sprk_eventname", "Lynx"), ("sprk_code", "7")))
            .CheckAsync();

        alone.Rejected.Should().BeEmpty();
        alone.Lines.Should().BeEmpty();
        another.Rejected.Should().BeEmpty("the row does not stand for the dropped one");
        another.Lines.Should().Contain(line => line.Contains(" h1 dedupe warned ONBOARDING_MATCH_UNCONFIRMED", StringComparison.Ordinal))
            .And.NotContain(line => line.Contains("ITSELF", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALookupByAColumn_FallsWithTheRowThatStandsForTheDroppedOne()
    {
        var scene = new ParentScene().Rule("matters", "by_number", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_matternumber")
            .With(Matters, Matter("m1", "Lynx", ("sprk_matternumber", "7")), Matter("m2", "Vole", ("sprk_matternumber", "7")))
            .With(Events, Row("hearings", "h1", ("sprk_regardingmatter", "Vole")))
            .With(Documents, Row("documents", "d1", ("sprk_relatedevent", "h1")));
        scene.Later.Add(Rejected(Matters, 0, 1));
        await scene.CheckAsync();

        scene.Rejected.Should().Equal($"{Matters}:1", $"{Matters}:2", $"{Events}:1", $"{Documents}:1");
        scene.Repointed.Should().BeEmpty();
        scene.Lines.Should().Contain("sprk_event 0 1 h1 referential rejected ONBOARDING_PARENT_REJECTED sprk_regardingmatter: the parent is rejected.");
    }

    [Theory]
    [InlineData(SourceDuplicate.KeepFirst)]
    [InlineData(SourceDuplicate.KeepLast)]
    public async Task ARowThatStandsForTheParentItNames_IsRejected_WithItsChildren_AndOneThatNamesItselfIsNot(SourceDuplicate within)
    {
        static Dictionary<string, object?> Event(string id, string name, string? parent) => Row("events", id, ("sprk_eventname", name), ("sprk_regardingevent", parent));
        var isFirst = within is SourceDuplicate.KeepFirst;
        var scene = await new ParentScene { RowsPerPart = 9 }.Rule("events", "by_name", within, ExistingDuplicate.Flag, "sprk_eventname")
            .With(Events, Event("e1", "Lynx", "e2"), Event("e2", "Lynx", "e1"), Event("e3", "Vole", isFirst ? "e2" : "e1"), Event("e4", "Gnu", "e4"))
            .CheckAsync();

        scene.Rejected.Should().Equal($"{Events}:1", $"{Events}:2", $"{Events}:3");
        scene.Repointed.Should().BeEmpty();
        scene.Lines.Where(line => line.Contains("ITSELF", StringComparison.Ordinal)).Should().Equal(
            $"sprk_event 0 {(isFirst ? "1 e1" : "2 e2")} referential rejected ONBOARDING_PARENT_IS_ITSELF "
            + "sprk_regardingevent: the parent is a duplicate, and this row stands for it.");
        scene.Findings.Sections["referential"]["rejectedParents"]!["tables"]![Events]!["findings"]!.AsArray()
            .Select(finding => $"{finding!["code"]} {finding["count"]}").Should().Contain("ONBOARDING_PARENT_IS_ITSELF 1");
        Kinds(scene).Should().Be("""{"differs":1,"moved":1,"record":0}""",
            "a lookup that is rejected anyway needs no confirmation; the two rows of the pair name each other, and only the drop makes that one parent");
    }

    // ---- the guarded lookups of a dropped row and of the one that stands for it ----

    /// <summary>The columns in which a pair differs, as "table source row column".</summary>
    private static string[] Differing(ParentScene scene) => [.. List(scene, "unconfirmed")["entries"]!.AsArray()
        .Where(entry => (string)entry!["kind"]! == "differs").Select(entry => $"{entry!["table"]} {entry["row"]} {entry["column"]}")];

    private static ParentScene MattersByName(ParentScene scene, SourceDuplicate within = SourceDuplicate.KeepFirst) =>
        scene.Rule("matters", "by_name", within, ExistingDuplicate.Flag, "sprk_mattername")
            .Rule("patents", "by_name", within, ExistingDuplicate.Flag, "sprk_mattername");

    [Theory]
    [InlineData("m1", "m2", true)]
    [InlineData("m1", null, true)]
    [InlineData(null, "m1", true)]
    [InlineData("m9", "m8", true)]
    [InlineData("m9", "m1", true)]
    [InlineData("m1", "M1", false)]
    [InlineData("m9", "M9", false)]
    [InlineData(null, null, false)]
    public async Task APairThatDiffersInALookupThatFilesTheRow_IsConfirmed(string? standing, string? dropped, bool isDifferent)
    {
        var scene = await new ParentScene { RowsPerPart = 9 }.Rule("documents", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_documentname")
            .With(Matters, Matter("m1", "Lynx"), Matter("m2", "Vole"))
            .With(Documents, Row("documents", "d1", ("sprk_documentname", "Gnu"), ("sprk_matter", standing)),
                Row("documents", "d2", ("sprk_documentname", "Gnu"), ("sprk_matter", dropped)))
            .CheckAsync();

        Differing(scene).Should().Equal(isDifferent ? [$"{Documents} 2 sprk_matter"] : []);
        Codes(scene).Should().Equal(isDifferent ? ["ONBOARDING_MATCH_UNCONFIRMED"] : []);
        List(scene, "toConfirm")["entries"]!.AsArray().Select(pair => $"{pair!["row"]}>{pair["standingRow"]} {pair["differsIn"]!.ToJsonString()}")
            .Should().Equal(isDifferent ? ["""2>1 ["sprk_matter"]"""] : []);
        scene.Lines.Where(line => line.Contains("UNCONFIRMED", StringComparison.Ordinal)).Should().Equal(isDifferent
            ? [$"{Documents} 0 2 d2 dedupe warned ONBOARDING_MATCH_UNCONFIRMED sprk_matter: this row and the one that stands for it differ."]
            : []);
    }

    /// <summary>Matter 3 names another firm and another person than matters 1 and 2.</summary>
    [Theory]
    [InlineData(SourceDuplicate.KeepFirst, "3")]
    [InlineData(SourceDuplicate.KeepLast, "1 2")]
    public async Task EachDroppedRow_IsComparedInTheAssignedPersonAndFirm_WithTheRowThatStandsForIt(SourceDuplicate within, string differing)
    {
        var scene = MattersByName(new ParentScene { RowsPerPart = 1 }, within)
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Vole"))
            .With(People, Person("p1", null), Person("p2", null))
            .With(Matters, Matter("m1", "Gnu", (Firm, "c1"), (Attorney, "p1")), Matter("m2", "Gnu", (Firm, "c1"), (Attorney, "p1")),
                Matter("m3", "Gnu", (Firm, "c2"), (Attorney, "p2")));
        scene.Conferring[Matters] = [Firm.ToUpperInvariant(), Attorney];
        await scene.CheckAsync();

        List(scene, "toConfirm")["entries"]!.AsArray().Select(pair => $"{pair!["part"]} {pair["differsIn"]!.ToJsonString()}")
            .Should().Equal(differing.Split(' ').Select(row => $"""{int.Parse(row) - 1} ["{Attorney}","{Firm}"]"""));
        Kinds(scene).Should().Be($$"""{"differs":{{2 * differing.Split(' ').Length}},"moved":0,"record":0}""");
    }

    [Fact]
    public async Task AtTheEndOfAChainOfDrops_ARowIsComparedWithTheOneThatFinallyStands()
    {
        var scene = MattersByName(new ParentScene { RowsPerPart = 9 })
            .Rule("matters", "by_number", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_matternumber")
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Vole"))
            .With(Matters, Matter("m1", "Gnu", ("sprk_matternumber", "1"), (Firm, "c1")), Matter("m2", "Gnu", ("sprk_matternumber", "2"), (Firm, "c2")),
                Matter("m3", "Ibis", ("sprk_matternumber", "2"), (Firm, "c2")));
        scene.Conferring[Matters] = [Firm];
        await scene.CheckAsync();

        Dropped(scene).Should().Equal("3:2", "4:2");
        Differing(scene).Should().Equal($"{Matters} 2 {Firm}", $"{Matters} 3 {Firm}");
    }

    [Theory]
    [InlineData(SourceDuplicate.KeepFirst)]
    [InlineData(SourceDuplicate.KeepLast)]
    public async Task ALookupThatOneSidesEntityDoesNotFill_IsBlankThere(SourceDuplicate within)
    {
        var scene = MattersByName(new ParentScene { RowsPerPart = 9 }, within)
            .With(People, Person("p1", null))
            .With(Matters, Matter("m1", "Gnu", (Attorney, "p1")), Row("patents", "m2", ("sprk_mattername", "Gnu")));
        scene.Conferring[Matters] = [Attorney];
        await scene.CheckAsync();

        Differing(scene).Should().Equal($"{Matters} {(within is SourceDuplicate.KeepFirst ? 2 : 1)} {Attorney}");
    }

    /// <summary>One matter names the firm by its source id, the other by its name. No dedupe key is needed for either.</summary>
    [Theory]
    [InlineData("row")]
    [InlineData("record")]
    [InlineData("record of the row")]
    [InlineData("row with a record tied by a key")]
    public async Task TheSameParentUnderTwoKeys_IsNoDifference(string where)
    {
        var scene = MattersByName(ParentScene.WithOneStore());
        scene.RowsPerPart = 9;
        if (where == "record")
        {
            scene.Records.Add(Clients, "c1", columns: [(FirmName, "Lynx")]);
        }
        else
        {
            scene.With(Clients, Row("clients", "c1", (FirmName, where == "record of the row" ? null : "Lynx"), ("sprk_organization_number", "7")));
        }

        if (where == "record of the row")
        {
            scene.Records.Add(Clients, "c1", columns: [ThisBatch, (FirmName, "Lynx")]);
        }
        else if (where == "row with a record tied by a key")
        {
            scene.Rule("clients", "by_number", SourceDuplicate.Flag, ExistingDuplicate.Update, "sprk_organization_number");
            scene.Records.Add(Clients, null, columns: [("sprk_organization_number", "7")]);
        }

        scene.With(Matters, Matter("m1", "Gnu", (Firm, "c1")), Row("patents", "m2", ("sprk_mattername", "Gnu"), (Firm, "Lynx")));
        scene.Conferring[Matters] = [Firm];
        await scene.CheckAsync();

        (Differing(scene).Length, scene.Rejected.Count()).Should().Be((0, 0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APairThatEndsOnOneRow_OnlyBecauseADedupeKeyMovesOneSide_IsConfirmed(bool isMoved)
    {
        var scene = MattersByName(new ParentScene { RowsPerPart = 9 })
            .Rule("clients", "by_number", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, "sprk_organization_number")
            .With(Clients, Row("clients", "c1", ("sprk_organization_number", "7")), Row("clients", "c2", ("sprk_organization_number", "7")))
            .With(Matters, Matter("m1", "Gnu", (Firm, "c1")), Matter("m2", "Gnu", (Firm, isMoved ? "c2" : "c1")));
        scene.Conferring[Matters] = [Firm];
        await scene.CheckAsync();

        Differing(scene).Should().Equal(isMoved ? [$"{Matters} 2 {Firm}"] : []);
        Codes(scene).Should().Equal(isMoved ? ["ONBOARDING_MATCH_UNCONFIRMED"] : []);
    }

    /// <summary>The firm's row finds its record by its number. One matter names the firm by its source id, the other by the record's name.</summary>
    [Theory]
    [InlineData(ExistingDuplicate.Skip, false, true)]
    [InlineData(ExistingDuplicate.Skip, true, true)]
    [InlineData(ExistingDuplicate.Update, false, true)]
    [InlineData(ExistingDuplicate.Update, true, false)]
    public async Task APairThatEndsOnOneRow_OnlyBecauseADedupeKeyTiesItToTheRecordOfTheName_IsConfirmed(
        ExistingDuplicate against, bool hasName, bool isDifferent)
    {
        var scene = MattersByName(ParentScene.WithOneStore())
            .Rule("clients", "by_number", SourceDuplicate.Flag, against, "sprk_organization_number")
            .With(Clients, Row("clients", "c1", (FirmName, hasName ? "Lynx" : null), ("sprk_organization_number", "7")))
            .With(Matters, Matter("m1", "Gnu", (Firm, "c1")), Row("patents", "m2", ("sprk_mattername", "Gnu"), (Firm, "Lynx")));
        scene.Records.Add(Clients, null, columns: [("sprk_organization_number", "7"), (FirmName, "Lynx")]);
        scene.Conferring[Matters] = [Firm];
        await scene.CheckAsync();

        Differing(scene).Should().Equal(isDifferent ? [$"{Matters} 2 {Firm}"] : []);
        scene.Rejected.Should().BeEmpty();
    }

    /// <summary>The firm's row finds by its number a record with another source id. Each matter names the firm by one of the two source ids.</summary>
    [Theory]
    [InlineData(ExistingDuplicate.Skip, true)]
    [InlineData(ExistingDuplicate.Skip, false)]
    [InlineData(ExistingDuplicate.Update, true)]
    [InlineData(ExistingDuplicate.Update, false)]
    public async Task APairThatNamesTwoSourceIds_WhichOnlyADedupeKeyTies_IsConfirmed(ExistingDuplicate against, bool isRowFirst)
    {
        var scene = MattersByName(ParentScene.WithOneStore())
            .Rule("clients", "by_number", SourceDuplicate.Flag, against, "sprk_organization_number")
            .With(Clients, Row("clients", "c1", ("sprk_organization_number", "7")))
            .With(Matters, Matter("m1", "Gnu", (Firm, isRowFirst ? "c1" : "c0")), Matter("m2", "Gnu", (Firm, isRowFirst ? "c0" : "c1")));
        scene.Records.Add(Clients, "c0", columns: [("sprk_organization_number", "7")]);
        scene.Conferring[Matters] = [Firm];
        await scene.CheckAsync();

        Differing(scene).Should().Equal($"{Matters} 2 {Firm}");
    }

    /// <summary>One matter states the person as a contact's id, the other as the person's row, which has a record.</summary>
    [Theory]
    [InlineData("key", true, true)]
    [InlineData("key", false, true)]
    [InlineData("source id", true, false)]
    [InlineData("source id", false, false)]
    [InlineData("another contact", true, true)]
    public async Task APersonAsAContactsIdAndAsARow_IsTheSameOnlyWithoutADedupeKey(string tiedBy, bool isIdFirst, bool isDifferent)
    {
        var scene = MattersByName(new ParentScene { RowsPerPart = 9 })
            .Rule("people", "by_mail", SourceDuplicate.Flag, ExistingDuplicate.Skip, Mail)
            .With(People, Person("p1", "a@example.test"));
        var record = tiedBy == "key"
            ? scene.Existing.Add(People, null, columns: [(Mail, "a@example.test")])
            : scene.Existing.Add(People, "p1", columns: [ThisBatch]);
        var id = (tiedBy == "another contact" ? Guid.NewGuid() : record.Id).ToString("D");
        (string, object?)[] byId = [(Attorney, id), (MappedRowMembers.UserKind(Attorney), MappedRowMembers.ContactKind)];
        (string, object?)[] byRow = [(Attorney, "p1")];
        scene.With(Matters, Matter("m1", "Gnu", isIdFirst ? byId : byRow), Matter("m2", "Gnu", isIdFirst ? byRow : byId));
        scene.Conferring[Matters] = [Attorney];
        await scene.CheckAsync();

        Differing(scene).Should().Equal(isDifferent ? [$"{Matters} 2 {Attorney}"] : []);
    }

    [Theory]
    [InlineData("Lynx", "Vole", true)]
    [InlineData("Lynx", null, true)]
    [InlineData(null, "Vole", true)]
    [InlineData("Lynx", "Lynx ", false)]
    [InlineData(null, " ", false)]
    public async Task AGuardedColumnThatNamesNoParent_IsComparedByItsValue(string? standing, string? dropped, bool isDifferent)
    {
        var scene = MattersByName(new ParentScene { RowsPerPart = 9 })
            .With(Matters, Matter("m1", "Gnu", ("sprk_sampleperson", standing)), Matter("m2", "Gnu", ("sprk_sampleperson", dropped)));
        scene.Conferring[Matters] = ["sprk_sampleperson"];
        await scene.CheckAsync();

        Differing(scene).Should().Equal(isDifferent ? [$"{Matters} 2 sprk_sampleperson"] : []);
        scene.Findings.Sections["dedupe"].ToJsonString().Should().NotContain("Lynx").And.NotContain("Vole");
    }

    [Fact]
    public async Task APairThatDiffersOnlyInALookupThatIsNotGuarded_IsNotConfirmed()
    {
        var scene = MattersByName(new ParentScene { RowsPerPart = 9 })
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Vole"))
            .With(People, Person("p1", null), Person("p2", null))
            .With(Matters, Matter("m1", "Gnu", (Firm, "c1"), (Attorney, "p1")), Matter("m2", "Gnu", (Firm, "c2")));
        scene.Conferring[Matters] = ["sprk_sampleperson"];
        await scene.CheckAsync();

        Dropped(scene).Should().Equal("5:4");
        (Codes(scene).Length, List(scene, "toConfirm")["total"]!.GetValue<long>()).Should().Be((0, 0));
    }

    [Fact]
    public async Task ADroppedRowWhoseSurvivorIsRefused_IsNotCompared()
    {
        var scene = MattersByName(new ParentScene { RowsPerPart = 9 })
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Vole"))
            .With(Matters, Matter("m1", "Gnu", (Firm, "c1")), Matter("m2", "Gnu", (Firm, "c2")));
        scene.Existing.Add(Matters, "m1");
        scene.Existing.Add(Matters, "M1");
        scene.Conferring[Matters] = [Firm];
        await scene.CheckAsync();

        (Dropped(scene).Single(), Differing(scene).Length).Should().Be(("3:2", 0));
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

    // ---- the records of dropped rows ----

    [Theory]
    [InlineData(SourceDuplicate.KeepFirst, true)]
    [InlineData(SourceDuplicate.KeepFirst, false)]
    [InlineData(SourceDuplicate.KeepLast, true)]
    [InlineData(SourceDuplicate.KeepLast, false)]
    public async Task ADroppedRowWithARecordByItsSourceId_IsListedWithIt_AndHoldsTheBatchBack(SourceDuplicate within, bool isOfThisBatch)
    {
        var dropped = within is SourceDuplicate.KeepFirst ? 2 : 1;
        var scene = new ParentScene().Rule("clients", "by_name", within, ExistingDuplicate.Flag, FirmName).With(Clients, Client("c1", "Lynx"), Client("c2", "Lynx"));
        var record = scene.Existing.Add(Clients, $"c{dropped}", columns: isOfThisBatch ? [ThisBatch] : []);
        await scene.CheckAsync();

        const string Owned = "onboarding.row_owned_by_other_batch";
        Codes(scene).Should().Equal(isOfThisBatch ? ["ONBOARDING_DROPPED_ROW_HAS_RECORD"] : ["ONBOARDING_DROPPED_ROW_HAS_RECORD", Owned]);
        List(scene, "droppedWithRecord").ToJsonString().Should().Be(
            $$"""{"total":1,"entries":[{"table":"sprk_organization","part":0,"row":{{dropped}},"recordId":"{{record.Id:D}}","kind":"{{(isOfThisBatch ? "sourceKey" : "anotherBatch")}}"}]}""");
        Found(scene).Should().Equal(((string[])["ONBOARDING_DROPPED_ROW_HAS_RECORD", "ONBOARDING_DUPLICATE_DROPPED", .. isOfThisBatch ? Array.Empty<string>() : [Owned]])
            .Select(code => $"{Clients} c{dropped} {code}"));
        (scene.Rejected.Count(), List(scene, "anotherBatch")["total"]!.GetValue<long>()).Should().Be((0, isOfThisBatch ? 0 : 1));
    }

    [Fact]
    public async Task ARowThatStandsForOthers_WithARecordByItsOwnSourceId_HoldsNothingBack()
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, FirmName)
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Lynx"));
        scene.Existing.Add(Clients, "c1", columns: [ThisBatch, (FirmName, "Lynx")]);
        await scene.CheckAsync();

        (Codes(scene).Length, List(scene, "droppedWithRecord")["total"]!.GetValue<long>()).Should().Be((0, 0));
        (Found(scene).Single(), scene.Decided.Records.Keys.Single()).Should().Be(($"{Clients} c2 ONBOARDING_DUPLICATE_DROPPED", 0));
    }

    /// <summary>Person 1 stands for person 2, who has another surname; a record is found by mail or by surname.</summary>
    [Theory]
    [InlineData("Vole", "ONBOARDING_DUPLICATE_UNDECIDED")]
    [InlineData("Lynx Vole", "ONBOARDING_RECORD_NOT_UNIQUE")]
    [InlineData("Vole Vole", "ONBOARDING_RECORD_NOT_UNIQUE")]
    [InlineData("Lynx", null)]
    [InlineData("Gnu", null)]
    public async Task WhatADroppedRowIsTiedToByItsKeys_CountsForTheRowThatStandsForIt(string records, string? code)
    {
        var scene = new ParentScene()
            .Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Skip, Mail)
            .Rule("people", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Skip, "lastname")
            .With(People, Person("p1", "a@example.test", "Lynx"), Person("p2", "a@example.test", "Vole"))
            .With(Matters, Row("matters", "m1", ("sprk_assignedattorney1", "p2")));
        scene.Conferring[Matters] = [Attorney];
        foreach (var name in records.Split(' '))
        {
            scene.Existing.Add(People, null, columns: [("lastname", name)]);
        }

        await scene.CheckAsync();

        if (code is null)
        {
            scene.Rejected.Should().BeEmpty();
            scene.Decided.Records.Count.Should().Be(records == "Lynx" ? 1 : 0);
        }
        else
        {
            Found(scene).Should().Contain($"contact p1 {code}");
            scene.Rejected.Should().Equal([$"{People}:1", $"{People}:2", $"{Matters}:1"], "whoever names them falls with them");
            scene.Repointed.Should().BeEmpty();
            Codes(scene).Should().BeEmpty("nobody confirms a pair of rejected rows");
        }
    }

    [Fact]
    public async Task ADroppedRowWithTwoRecordsByItsSourceId_LeavesNobodyToStandForIt()
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.KeepFirst, ExistingDuplicate.Skip, FirmName)
            .With(Clients, Client("c1", "Lynx"), Client("c2", "Lynx"), Client("c3", "Vole"));
        scene.Existing.Add(Clients, "c2");
        scene.Existing.Add(Clients, "C2");
        await scene.CheckAsync();

        Found(scene).Should().Equal($"{Clients} c1 ONBOARDING_RECORD_NOT_UNIQUE", $"{Clients} c2 ONBOARDING_RECORD_NOT_UNIQUE");
    }

    [Fact]
    public async Task TheRecordOfADroppedRow_IsNoMatchForARowOutsideTheGroup()
    {
        var scene = new ParentScene()
            .Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Flag, Mail)
            .Rule("people", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, "lastname")
            .With(People, Person("p1", "a@example.test", "Lynx"), Person("p2", "a@example.test", "Vole"), Person("p3", "b@example.test", "Gnu"));
        scene.Existing.Add(People, "p2", columns: [ThisBatch, ("lastname", "Gnu")]);
        await scene.CheckAsync();

        Found(scene).Should().Contain("contact p3 ONBOARDING_RECORD_NOT_UNIQUE").And.Contain("contact p2 ONBOARDING_DROPPED_ROW_HAS_RECORD");
    }

    // ---- inactive records ----

    [Theory]
    [InlineData(ExistingDuplicate.Flag, "ONBOARDING_RECORD_EXISTS Rule by_name: a record with the same key exists; it is inactive.")]
    [InlineData(ExistingDuplicate.Skip, "ONBOARDING_RECORD_INACTIVE Rule by_name: the record with the same key is inactive, and a person decides about the row.")]
    [InlineData(ExistingDuplicate.Update, "ONBOARDING_RECORD_INACTIVE Rule by_name: the record with the same key is inactive, and a person decides about the row.")]
    public async Task AnInactiveRecordWithTheKeyOfARow_IsStatedAsInactive_AndThePersonDecides(ExistingDuplicate against, string finding)
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, against, FirmName).With(Clients, Client("c1", "Lynx"));
        var record = scene.Existing.Add(Clients, null, columns: [(FirmName, "Lynx"), ("statecode", new OptionSetValue(1))]);
        await scene.CheckAsync();

        scene.Lines.Should().Equal($"sprk_organization 0 1 c1 dedupe rejected {finding}");
        List(scene, "matched").ToJsonString().Should().Be(
            $$"""{"total":1,"entries":[{"table":"sprk_organization","part":0,"row":1,"recordId":"{{record.Id:D}}","rule":"by_name","action":"refused","state":"inactive"}]}""");
        (scene.Decided.Records.Count, scene.Decided.Gone[0]).Should().Be((0, false));
    }

    [Fact]
    public async Task AnActiveRecord_UnderFlag_IsStatedAsActive()
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Flag, FirmName).With(Clients, Client("c1", "Lynx"));
        scene.Existing.Add(Clients, null, columns: [(FirmName, "Lynx")]);
        await scene.CheckAsync();

        scene.Lines.Should().ContainSingle().Which.Should().EndWith("a record with the same key exists; it is active.");
    }

    [Fact]
    public async Task MoreMatchesThanTheReportLists_AreAllCounted()
    {
        var scene = new ParentScene { RowsPerPart = 500 }.Rule("clients", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, FirmName)
            .With(Clients, [.. Enumerable.Range(1, 230).Select(row => Client($"c{row}", $"Lynx {row}"))]);
        for (var row = 1; row <= 230; row++)
        {
            scene.Existing.Add(Clients, null, columns: [(FirmName, $"Lynx {row}")]);
        }

        await scene.CheckAsync();

        (List(scene, "matched")["total"]!.GetValue<long>(), List(scene, "matched")["entries"]!.AsArray().Count).Should().Be((230, 200));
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
            : $$"""{"total":1,"entries":[{"table":"sprk_organization","part":0,"row":1,"recordId":"{{record.Id:D}}","rule":"by_name","action":"{{against.ToString().ToLowerInvariant()}}","state":"active"}]}""");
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

    [Theory]
    [InlineData("+02:00")]
    [InlineData("-05:00")]
    public async Task ADate_IsComparedAsItsColumnStoresIt(string offset)
    {
        var scene = new ParentScene().Rule("matters", "by_opened", SourceDuplicate.Flag, ExistingDuplicate.Skip, "sprk_mattername", "sprk_openeddate");
        scene.Schema.Column(Matters, new ColumnMetadata("sprk_openeddate", "DateTime", true, false, null, DateTimeBehavior: "TimeZoneIndependent"));
        scene.With(Matters,
            Row("matters", "1", ("sprk_mattername", "Lynx"), ("sprk_openeddate", $"2026-02-01T00:00:00{offset}")),
            Row("matters", "2", ("sprk_mattername", "Lynx"), ("sprk_openeddate", $"2026-02-02T00:00:00{offset}")));
        scene.Existing.Add(Matters, null, columns: [("sprk_mattername", "Lynx"), ("sprk_openeddate", new DateTime(2026, 2, 1))]);
        await scene.CheckAsync();

        Found(scene).Should().Equal("sprk_matter 1 ONBOARDING_RECORD_SKIPPED");
    }

    [Fact]
    public async Task TwoRowsWithOneWrittenTime_AreDuplicates_WhateverTheirOffsets()
    {
        var scene = new ParentScene().Rule("matters", "by_opened", SourceDuplicate.KeepFirst, ExistingDuplicate.Skip, "sprk_mattername", "sprk_openeddate");
        scene.Schema.Column(Matters, new ColumnMetadata("sprk_openeddate", "DateTime", true, false, null, DateTimeBehavior: "TimeZoneIndependent"));
        await scene.With(Matters,
            Row("matters", "1", ("sprk_mattername", "Lynx"), ("sprk_openeddate", "2026-02-01T09:00:00+02:00")),
            Row("matters", "2", ("sprk_mattername", "Lynx"), ("sprk_openeddate", "2026-02-01T09:00:00-05:00")),
            Row("matters", "3", ("sprk_mattername", "Lynx"), ("sprk_openeddate", "2026-02-01T07:00:00+00:00"))).CheckAsync();

        Dropped(scene).Should().Equal("1:0");
    }

    [Theory]
    [InlineData("Lookup", false, null)]
    [InlineData("DateTime", false, null)]
    [InlineData("DateTime", false, "Another")]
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
    [InlineData("key", "no state")]
    public async Task AnAnswerThatIsMissingOrNotWhole_EndsTheRun_WithoutAValueInTheLog(string question, string answer)
    {
        var scene = new ParentScene().Rule("clients", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, FirmName).With(Clients, Client("c1", "Lynx"));
        scene.Existing.Holding = keys => scene.Existing.Fault = (keys.Length > 0) != (question == "source key") ? null : answer switch
        {
            "fault" => () => throw new TimeoutException("Lynx"),
            "part" => () => new EntityCollection { MoreRecords = true },
            "none" => () => null,
            "no state" => () => new EntityCollection([new Entity(Clients, Guid.NewGuid()) { [FirmName] = "Lynx", ["versionnumber"] = 7L }]),
            _ => () => new EntityCollection([new Entity(Clients, Guid.NewGuid()) { [FirmName] = "Lynx", ["statecode"] = new OptionSetValue(0) }]),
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
            """{"total":3,"entries":[{"table":"sprk_matter","part":0,"row":1,"column":"sprk_assignedlawfirm1","kind":"record"},"""
            + """{"table":"sprk_matter","part":1,"row":1,"column":"sprk_assignedlawfirm1","kind":"moved"},{"table":"sprk_matter","part":1,"row":1,"column":"sprk_assignedlawfirm1","kind":"record"}]}""");
        List(scene, "toConfirm").ToJsonString().Should().Be(
            $$"""{"total":2,"entries":[{"table":"sprk_organization","part":0,"row":1,"recordId":"{{record.Id:D}}","rule":"by_name","action":"{{against.ToString().ToLowerInvariant()}}","state":"active"},"""
            + """{"table":"sprk_organization","part":0,"row":2,"standingPart":0,"standingRow":1,"rule":"by_name","action":"drop","differsIn":[]}]}""",
            "the lookup of the third matter takes both steps");
        scene.Rejected.Should().BeEmpty();
    }

    [Theory]
    [InlineData(SourceDuplicate.KeepFirst, "p3", "p1", "m2", "m1")]
    [InlineData(SourceDuplicate.KeepLast, "p1", "p3", "m1", "m2")]
    public async Task ALookupThatADropMoves_InAColumnThatGivesAccessOrFilesTheRow_HoldsTheBatchBack_InAnyCase(
        SourceDuplicate within, string person, string standingPerson, string matter, string standingMatter)
    {
        var scene = new ParentScene { RowsPerPart = 9 }
            .Rule("people", "by_mail", within, ExistingDuplicate.Flag, Mail).Rule("matters", "by_name", within, ExistingDuplicate.Flag, "sprk_mattername")
            .With(People, Person("p1", "a@example.test"), Person("p2", "b@example.test"), Person("p3", "a@example.test"))
            .With(Matters, Matter("m1", "Lynx"), Matter("m2", "Lynx"), Matter("m3", "Vole", (Attorney, person)), Matter("m4", "Gnu", (Attorney, standingPerson)))
            .With(Events, Row("events", "e1", ("sprk_regardingmatter", matter)), Row("events", "e2", ("sprk_regardingmatter", standingMatter)));
        scene.Conferring[Matters] = ["SPRK_AssignedAttorney1"];
        await scene.CheckAsync();

        Codes(scene).Should().Equal("ONBOARDING_MATCH_UNCONFIRMED");
        (Kinds(scene), List(scene, "movedOther").GetValue<long>()).Should().Be(("""{"differs":0,"moved":2,"record":0}""", 0));
        scene.Lines.Where(line => line.Contains("UNCONFIRMED", StringComparison.Ordinal)).Should().Equal(
            "sprk_event 0 1 e1 dedupe warned ONBOARDING_MATCH_UNCONFIRMED sprk_regardingmatter: only a dedupe key moves it to the row that stands for its parent.",
            "sprk_matter 0 3 m3 dedupe warned ONBOARDING_MATCH_UNCONFIRMED sprk_assignedattorney1: only a dedupe key moves it to the row that stands for its parent.");
        scene.Rejected.Should().BeEmpty();
        scene.Repointed.Should().HaveCount(2);
        List(scene, "toConfirm")["total"]!.GetValue<long>().Should().Be(2);
    }

    [Theory]
    [InlineData(true, """{"differs":0,"moved":1,"record":0}""")]
    [InlineData(false, """{"differs":0,"moved":1,"record":1}""")]
    public async Task ADropWhoseSurvivorHasARecord_IsTwoSteps_UnlessTheSourceIdTiesTheRecord(bool isBySourceId, string kinds)
    {
        var scene = new ParentScene().Rule("people", "by_mail", SourceDuplicate.KeepFirst, ExistingDuplicate.Skip, Mail)
            .With(People, Person("p1", "a@example.test"), Person("p2", "a@example.test")).With(Matters, Row("matters", "m1", (Attorney, "p2")));
        scene.Conferring[Matters] = [Attorney];
        scene.Existing.Add(People, isBySourceId ? "p1" : null, columns: [ThisBatch, (Mail, "a@example.test")]);
        await scene.CheckAsync();

        Codes(scene).Should().Equal("ONBOARDING_MATCH_UNCONFIRMED");
        Kinds(scene).Should().Be(kinds);
        List(scene, "toConfirm")["entries"]!.AsArray().Select(pair => (string)pair!["action"]!).Should().Equal(isBySourceId ? ["drop"] : ["drop", "skip"]);
        Found(scene).Count(line => line == $"{Matters} m1 ONBOARDING_MATCH_UNCONFIRMED").Should().Be(isBySourceId ? 1 : 2);
    }

    [Theory]
    [InlineData(SourceDuplicate.KeepFirst, "m2")]
    [InlineData(SourceDuplicate.KeepLast, "m1")]
    public async Task ADroppedRowThatDiffersFromTheOneThatStandsForIt_InAColumnAboutAccess_HoldsTheBatchBack_AndNeitherValueIsTold(SourceDuplicate within, string dropped)
    {
        async Task<ParentScene> SceneAsync(object? permission, object? secure) => await new ParentScene { RowsPerPart = 9 }
            .Rule("matters", "by_name", within, ExistingDuplicate.Flag, "sprk_mattername")
            .With(Matters, Matter("m1", "Lynx", ("sprk_accesspermission", 100003171L), ("sprk_issecure", true)),
                Matter("m2", "Lynx", ("sprk_accesspermission", permission), ("sprk_issecure", secure)))
            .CheckAsync();

        var both = await SceneAsync(100003172L, null);
        var one = await SceneAsync(100003171L, false);
        var none = await SceneAsync(100003171L, true);

        Codes(both).Should().Equal("ONBOARDING_MATCH_UNCONFIRMED");
        Kinds(both).Should().Be("""{"differs":2,"moved":0,"record":0}""");
        both.Lines.Where(line => line.Contains("UNCONFIRMED", StringComparison.Ordinal)).Should().BeEquivalentTo(
            $"sprk_matter 0 {dropped[1..]} {dropped} dedupe warned ONBOARDING_MATCH_UNCONFIRMED sprk_accesspermission: this row and the one that stands for it differ.",
            $"sprk_matter 0 {dropped[1..]} {dropped} dedupe warned ONBOARDING_MATCH_UNCONFIRMED sprk_issecure: this row and the one that stands for it differ.");
        List(both, "toConfirm")["entries"]!.AsArray().Should().ContainSingle().Which!["differsIn"]!.ToJsonString().Should().Be("""["sprk_accesspermission","sprk_issecure"]""");
        both.Lines.Append(both.Findings.Sections["dedupe"].ToJsonString()).Should().NotContain(text => text.Contains("10000317", StringComparison.Ordinal));
        both.Repointed.Concat(both.Rejected).Should().BeEmpty();
        Kinds(one).Should().Be("""{"differs":1,"moved":0,"record":0}""");
        (Codes(none).Length, Kinds(none)).Should().Be((0, """{"differs":0,"moved":0,"record":0}"""));
    }

    [Fact]
    public void GuardedLookups_AreThoseTheRouteNames_AndThoseOfTheSharedLists_InAnyCase()
    {
        var context = ValidationContexts.Of(MappedRowsFixture.Batch, MappedRowsFixture.MapRun) with
        {
            ConferringColumns = new Dictionary<string, IReadOnlyCollection<string>> { [Events] = ["Sprk_AssignedAttorney1"] },
        };

        var guarded = DedupeCheck.GuardedLookups(context, Events);

        new[] { "sprk_assignedattorney1", "SPRK_REGARDINGMATTER", "sprk_regardingservicerequest" }.Should().OnlyContain(column => guarded.Contains(column));
        guarded.Contains("sprk_regardingcontact").Should().BeFalse();
        foreach (var table in RecordFilingLookups.ByTable.Keys.Concat(OwnershipLookups.ByTable.Keys))
        {
            (RecordFilingLookups.ByTable.GetValueOrDefault(table) ?? []).Concat(OwnershipLookups.ByTable.GetValueOrDefault(table) ?? []).Select(lookup => lookup.Column)
                .Should().BeSubsetOf(DedupeCheck.GuardedLookups(context, table));
        }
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
