using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034: every parent a row names is one row of the batch or one record of Dataverse, and an answer that is not whole is none.</summary>
public class ReferentialCheckTests
{
    private const string Undecided = "ONBOARDING_PARENTS_UNDECIDED";

    private static string Missing(string table, long row, string id, string column, string parent) =>
        $"{table} 0 {row} {id} referential rejected ONBOARDING_PARENT_MISSING {column}: neither the batch nor Dataverse has this {parent}.";

    private static string NotUnique(string table, long row, string id, string column, string parent) =>
        $"{table} 0 {row} {id} referential rejected ONBOARDING_PARENT_NOT_UNIQUE {column}: more than one {parent} has this key.";

    [Fact]
    public async Task AnOrphan_IsRejected_AndNamesNoValue_AndARowWithoutAParentIsNot()
    {
        var scene = await new ParentScene { RowsPerPart = 9 }
            .With(Matters, Row("matters", "m1"))
            .With(Events,
                Row("events", "e1", ("sprk_regardingmatter", "m1")), Row("events", "e2", ("sprk_regardingmatter", "zebra-9")),
                Row("events", "e3", ("sprk_regardingmatter", null)), Row("events", "e4", ("sprk_regardingmatter", " ")), Row("events", "e5"))
            .CheckAsync();

        scene.Lines.Should().Equal(Missing(Events, 2, "e2", "sprk_regardingmatter", Matters));
        scene.Findings.Sections["referential"].ToJsonString().Should().Be(
            """{"tables":{"sprk_matter":{"rows":1,"rejected":0,"findings":[]},"sprk_event":{"rows":5,"rejected":1,"findings":["""
            + """{"field":"sprk_regardingmatter","code":"ONBOARDING_PARENT_MISSING","count":1}]}},"rejectedParents":{"tables":{}},"loadedWithout":{"tables":{}}}""");
        scene.Logs.Should().NotContain(line => line.Contains("zebra"));
    }

    [Fact]
    public async Task AParentThatIsOnlyInAnotherTable_IsMissing()
    {
        var scene = await new ParentScene()
            .With(People, Row("people", "7"))
            .With(Matters, Row("matters", "m1", ("sprk_assignedlawfirm1", "7"), ("sprk_assignedattorney1", "7")))
            .CheckAsync();

        scene.Lines.Should().Equal(Missing(Matters, 1, "m1", "sprk_assignedlawfirm1", Clients));
    }

    [Fact]
    public async Task AParentThatOnlyDataverseHas_IsFoundByTheWritersKey_InAnyState()
    {
        var scene = new ParentScene();
        scene.Records.Add(Matters, "m1", columns: ("statecode", new OptionSetValue(1)));
        scene.Records.Add(Matters, "m2", system: "another-system");
        await scene.With(Events, Row("events", "e1", ("sprk_regardingmatter", "M1")), Row("events", "e2", ("sprk_regardingmatter", "m2"))).CheckAsync();

        scene.Lines.Should().Equal(Missing(Events, 2, "e2", "sprk_regardingmatter", Matters));
        scene.Records.Queries.Should().ContainSingle().Which.Conditions.Should().Be("sprk_sourcesystem Equal, sprk_sourceid In");
    }

    [Fact]
    public async Task AParentWrittenInAnotherCaseOrWidth_IsTheSame()
    {
        var scene = await new ParentScene()
            .With(Matters, Row("matters", "ab-1"), Row("patents", "CD-2"))
            .With(Events, Row("events", "e1", ("sprk_regardingmatter", "AB-1")), Row("events", "e2", ("sprk_regardingmatter", "ｃｄ-2")))
            .CheckAsync();

        scene.Lines.Should().BeEmpty("the parent is found by table and key, whichever entity made it");
        scene.Records.Queries.Should().BeEmpty();
    }

    [Fact]
    public async Task EachParent_IsAskedOnce_InChunksPerTable()
    {
        var scene = new ParentScene();
        scene.Options.DataverseChunkSize = 2;
        foreach (var id in new[] { "a", "b", "c", "d", "e" })
        {
            scene.Records.Add(Matters, id);
        }

        scene.Records.Add(Events, "x");
        await scene
            .With(Events, [.. "abcdeABab".Select((id, row) => Row("events", $"e{row}", ("sprk_regardingmatter", $"{id}")))])
            .With(Messages, Row("messages", "c1", ("sprk_regardingmatter", "E"), ("sprk_regardingevent", "x")), Row("messages", "c2", ("sprk_regardingmatter", "a")))
            .CheckAsync();

        scene.Lines.Should().BeEmpty();
        scene.Records.Queries.Where(query => query.Table == Matters).Select(query => query.Keys.Length).Order().Should().Equal(1, 2, 2);
        scene.Records.Queries.Where(query => query.Table == Matters).SelectMany(query => query.Keys).Order().Should().Equal("a", "b", "c", "d", "e");
        scene.Records.Queries.Should().ContainSingle(query => query.Table == Events);
        scene.PassesOver(Events).Should().Be(3, "once for the index, once for the records and once for the parents");
    }

    [Fact]
    public async Task Queries_RunTogether_ButNoMoreThanTheOptionAllows()
    {
        var scene = new ParentScene();
        (scene.Options.DataverseChunkSize, scene.Options.DataverseParallelism) = (1, 3);
        using var meeting = scene.Records.Meeting = new Barrier(3);

        await scene.With(Events, [.. "abcdef".Select(id => Row("events", $"e{id}", ("sprk_regardingmatter", $"{id}")))]).CheckAsync();

        (scene.Records.Queries.Count, scene.Records.MostAtOnce).Should().Be((6, 3));
        scene.Rejected.Should().HaveCount(6);
    }

    [Theory]
    [InlineData("fault")]
    [InlineData("no answer")]
    [InlineData("not whole")]
    [InlineData("without the key")]
    public async Task AnAnswerThatIsNotWhole_EndsTheRun(string how)
    {
        var scene = new ParentScene().With(Events, Row("events", "e1", ("sprk_regardingmatter", "zebra-9")));
        scene.Records.Fault = () => how switch
        {
            "fault" => throw new TimeoutException("zebra-9"),
            "no answer" => null,
            "not whole" => new EntityCollection { MoreRecords = true },
            _ => new EntityCollection([new Entity(Matters, Guid.NewGuid())]),
        };

        var check = scene.CheckAsync;

        (await check.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(Undecided);
        scene.Findings.Rejected(Events).Should().BeEmpty();
        scene.Logs.Should().ContainSingle(line => line.StartsWith("Parents not read.")).Which.Should().Contain(Matters).And.NotContain("zebra");
    }

    [Fact]
    public async Task AnAnswerInPages_IsReadToItsEnd()
    {
        var scene = new ParentScene();
        scene.Records.RowsPerPage = 2;
        foreach (var id in new[] { "a", "b", "c", "d", "e" })
        {
            scene.Records.Add(Matters, id);
        }

        await scene.With(Events, [.. "abcde".Select(id => Row("events", $"e{id}", ("sprk_regardingmatter", $"{id}")))]).CheckAsync();

        scene.Lines.Should().BeEmpty();
        scene.Records.Queries.Should().HaveCount(3);
    }

    [Fact]
    public async Task TwoRecordsWithOneKey_AreNoParent()
    {
        var scene = new ParentScene();
        scene.Records.Add(Matters, "m1");
        scene.Records.Add(Matters, "M1");

        await scene.With(Events, Row("events", "e1", ("sprk_regardingmatter", "m1"))).CheckAsync();

        scene.Lines.Should().Equal(NotUnique(Events, 1, "e1", "sprk_regardingmatter", Matters));
    }

    [Fact]
    public async Task AKeyNoRecordCanHave_IsMissing_AndIsNotAskedFor()
    {
        var scene = await new ParentScene()
            .With(Matters, Row("matters", "m/1"))
            .With(Events, Row("events", "e1", ("sprk_regardingmatter", "m/1")))
            .CheckAsync();

        scene.Lines.Should().Contain(Missing(Events, 1, "e1", "sprk_regardingmatter", Matters));
        scene.Records.Queries.Should().BeEmpty();
    }

    [Fact]
    public async Task AParentWhoseTableLoadsLater_AndOneInTheRowsOwnTable_AreFound()
    {
        var scene = await new ParentScene()
            .With(Events, Row("events", "e1", ("sprk_regardingcommunication", "c1")), Row("events", "e2", ("sprk_regardingevent", "e3")), Row("events", "e3"))
            .With(Messages, Row("messages", "c1"))
            .CheckAsync();

        scene.Lines.Should().BeEmpty();
        scene.Records.Queries.Should().BeEmpty();
    }

    // ---- a person ----

    [Fact]
    public async Task APersonsId_IsNotLookedFor_AndAPersonsKeyIs()
    {
        var scene = await new ParentScene()
            .With(People, Row("people", "7"))
            .With(Matters,
                Row("matters", "m1", ("sprk_assignedattorney1", "03400000-0000-4000-8000-0000000000f1"), ("$userkind.sprk_assignedattorney1", "contact")),
                Row("matters", "m2", ("sprk_assignedattorney1", "7"), ("$userkind.sprk_assignedattorney1", "parent")),
                Row("matters", "m3", ("sprk_assignedattorney1", "8"), ("$userkind.sprk_assignedattorney1", "parent")))
            .CheckAsync();

        scene.Rejected.Should().Equal($"{Matters}:3");
        scene.Records.Queries.Should().ContainSingle().Which.Keys.Should().Equal("8");
    }

    [Fact]
    public async Task AReferenceRowsId_IsNotLookedFor()
    {
        var scene = await new ParentScene()
            .With(Matters, Row("matters", "m1", ("sprk_mattertype", "03400000-0000-4000-8000-0000000000f1")))
            .CheckAsync();

        scene.Lines.Should().BeEmpty();
        scene.Records.Queries.Should().BeEmpty();
    }

    // ---- a parent that is matched on another column ----

    private static Dictionary<string, object?> Hearing(string id, string matter) => Row("hearings", id, ("sprk_regardingmatter", matter));

    [Fact]
    public async Task AParentMatchedOnAColumn_IsOneRowOrOneRecord_AndTheRecordOfARowIsThatRow()
    {
        var scene = new ParentScene();
        scene.Records.Add(Matters, "m1", columns: ("sprk_mattername", "Lynx"));
        scene.Records.Add(Matters, null, columns: ("sprk_mattername", "Vole"));
        scene.Records.Add(Matters, "m1", "another-system", ("sprk_mattername", "Newt"));
        await scene
            .With(Matters, Row("matters", "m1", ("sprk_mattername", "lynx ")), Row("matters", "m2", ("sprk_mattername", "Newt")), Row("matters", "m3", ("sprk_mattername", "Ibis")))
            .With(Events, Hearing("h1", "LYNX"), Hearing("h2", "Vole"), Hearing("h3", "Newt"), Hearing("h4", "Ibis"), Hearing("h5", "m1"))
            .CheckAsync();

        scene.Rejected.Should().Equal($"{Events}:3", $"{Events}:5");
        scene.Lines.Should().Equal(
            "sprk_event 1 1 h3 referential rejected ONBOARDING_PARENT_NOT_UNIQUE sprk_regardingmatter: more than one sprk_matter has this key.",
            "sprk_event 2 1 h5 referential rejected ONBOARDING_PARENT_MISSING sprk_regardingmatter: neither the batch nor Dataverse has this sprk_matter.");
        scene.Records.Queries.Should().ContainSingle().Which.Conditions.Should().Be("sprk_mattername In");
    }

    [Fact]
    public async Task AParentMatchedOnAColumnThatTwoRowsShare_IsNotUnique_AndThoseRowsAreNoDefect()
    {
        var scene = await new ParentScene()
            .With(Matters, Row("matters", "m1", ("sprk_mattername", "Lynx")), Row("matters", "m2", ("sprk_mattername", "LYNX")))
            .With(Events, Hearing("h1", "Lynx"))
            .CheckAsync();

        scene.Lines.Should().Equal(NotUnique(Events, 1, "h1", "sprk_regardingmatter", Matters));
    }

    [Fact]
    public async Task ARecordThatItsRowRenames_IsNamedByTheNewValue_AndNotByTheOldOne()
    {
        var scene = new ParentScene();
        scene.Records.Add(Matters, "m1", columns: ("sprk_mattername", "Old"));
        await scene
            .With(Matters, Row("matters", "m1", ("sprk_mattername", "New")))
            .With(Events, Hearing("h1", "Old"), Hearing("h2", "New"))
            .CheckAsync();

        scene.Lines.Should().Equal(Missing(Events, 1, "h1", "sprk_regardingmatter", Matters));
    }

    private static void Reject(ParentScene scene, string table, int row) =>
        scene.Later.Add(new RowFinding(table, new StagedRowPosition(0, row), "x", RowFindingSeverity.Rejected, "sample-code", "Sample reason."));

    private static string Decided(string id) =>
        $"{id} referential rejected ONBOARDING_PARENT_REJECTED sprk_regardingmatter: a row that decides the parent is rejected.";

    /// <summary>The findings of the hearings: source id, check, severity, code and reason.</summary>
    private static IEnumerable<string> HearingLines(ParentScene scene) =>
        scene.Lines.Where(line => line.StartsWith(Events, StringComparison.Ordinal)).Select(line => string.Join(' ', line.Split(' ').Skip(3)));

    [Theory]
    [InlineData(1, "a row that decides the parent is rejected.")]
    [InlineData(2, "the parent is rejected.")]
    [InlineData(3, null)]
    public async Task AValueThatOneRecordLosesAndAnotherRowTakes_NeedsBothRows(int rejected, string? reason)
    {
        var scene = new ParentScene { RowsPerPart = 9 };
        scene.Records.Add(Matters, "m1", columns: ("sprk_mattername", "Lynx"));
        scene.With(Matters,
                Row("matters", "m1", ("sprk_mattername", "Vole")), Row("matters", "m2", ("sprk_mattername", "Lynx")), Row("matters", "m3", ("sprk_mattername", "Newt")))
            .With(Events, Hearing("h1", "Lynx"));
        Reject(scene, Matters, rejected);
        await scene.CheckAsync();

        scene.Rejected.Should().Equal(reason is null ? [$"{Matters}:{rejected}"] : [$"{Matters}:{rejected}", $"{Events}:1"]);
        HearingLines(scene).Should().Equal(reason is null ? [] : [$"h1 referential rejected ONBOARDING_PARENT_REJECTED sprk_regardingmatter: {reason}"]);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task AKeyThatARecordKeepsBecauseRowsRenameTheOthers_NeedsEachOfThoseRows(int rejected, bool childGoes)
    {
        // Three records are "Lynx"; two have a row that renames them, so the third is the one parent.
        var scene = new ParentScene { RowsPerPart = 9 };
        foreach (var id in new[] { "m1", "m2", "kept" })
        {
            scene.Records.Add(Matters, id, columns: ("sprk_mattername", "Lynx"));
        }

        scene.With(Matters,
                Row("matters", "m1", ("sprk_mattername", "Vole")), Row("matters", "m2", ("sprk_mattername", "Newt")), Row("matters", "m3", ("sprk_mattername", "Ibis")))
            .With(Events, Hearing("h1", "Lynx"), Hearing("h2", "Ibis"));
        Reject(scene, Matters, rejected);
        await scene.CheckAsync();

        HearingLines(scene).Should().Equal(
            childGoes ? [Decided("h1")]
            : ["h2 referential rejected ONBOARDING_PARENT_REJECTED sprk_regardingmatter: the parent is rejected."]);
    }

    [Fact]
    public async Task AnAnswerHoldsRows_OnlyWhenARecordLosesTheKey()
    {
        var scene = new ParentScene();
        scene.Records.Add(Matters, "m1", columns: ("sprk_mattername", "Lynx"));
        scene.Records.Add(Matters, "m2", columns: ("sprk_mattername", "Ibis"));
        scene.Records.Add(Matters, null, columns: ("sprk_mattername", "Newt"));
        await scene
            .With(Matters,
                Row("matters", "m1", ("sprk_mattername", "Vole")), Row("matters", "m2", ("sprk_mattername", "ibis ")), Row("matters", "m3", ("sprk_mattername", "Lynx")))
            .With(Events, Hearing("h1", "Lynx"), Hearing("h2", "Ibis"), Hearing("h3", "Newt"))
            .CheckAsync();

        int[]? Deciding(string name) => scene.Answers.Find(new KeyColumn(Matters, "sprk_mattername"), name)!.Value.Deciding;

        scene.Lines.Should().BeEmpty();
        Deciding("Lynx").Should().Equal(0); // the first row of the batch, not the third, which has the key
        Deciding("Ibis").Should().BeNull("its record's row states the same name");
        Deciding("Newt").Should().BeNull("no row loads its record");
    }

    [Fact]
    public async Task ARowThatDecidesAParent_AndFallsWithItsOwnParent_TakesTheChildAlong()
    {
        var scene = new ParentScene { RowsPerPart = 9 };
        scene.Records.Add(Matters, "m1", columns: ("sprk_mattername", "Lynx"));
        scene.With(Clients, Row("clients", "c1"))
            .With(Matters, Row("matters", "m1", ("sprk_mattername", "Vole"), ("sprk_assignedlawfirm1", "c1")), Row("matters", "m2", ("sprk_mattername", "Lynx")))
            .With(Events, Hearing("h1", "Lynx"));
        Reject(scene, Clients, 1);
        await scene.CheckAsync();

        scene.Rejected.Should().Equal($"{Clients}:1", $"{Matters}:1", $"{Events}:1");
        HearingLines(scene).Should().Equal(Decided("h1"));
    }

    [Fact]
    public async Task ARowWithoutAValue_LeavesTheRecordItsOwn_AndAnEqualValueCountsOnce()
    {
        var scene = new ParentScene { RowsPerPart = 9 };
        foreach (var (id, name) in new[] { ("m1", "Lynx"), ("m2", "Vole"), ("m3", "Newt"), ("m5", "Ibis") })
        {
            scene.Records.Add(Matters, id, columns: ("sprk_mattername", name));
        }

        scene.With(Matters,
                Row("matters", "m1", ("sprk_mattername", "  ")), Row("patents", "m2"), Row("matters", "m3", ("sprk_mattername", null)),
                Row("matters", "m4", ("sprk_mattername", "Newt")), Row("matters", "m5", ("sprk_mattername", "ibis ")))
            .With(Events, Hearing("h1", "Lynx"), Hearing("h2", "Vole"), Hearing("h3", "Newt"), Hearing("h4", "Ibis"));
        foreach (var row in new[] { 1, 2, 5 })
        {
            scene.Later.Add(new RowFinding(Matters, new StagedRowPosition(0, row), "x", RowFindingSeverity.Rejected, "sample-code", "Sample reason."));
        }

        await scene.CheckAsync();

        // Each child of a rejected row falls with it, so the row was its parent; "Newt" is kept by m3 and taken by m4.
        scene.Lines.Where(line => line.StartsWith(Events, StringComparison.Ordinal)).Select(line => string.Join(' ', line.Split(' ').Skip(3).Take(4)))
            .Should().Equal(
                "h1 referential rejected ONBOARDING_PARENT_REJECTED",
                "h2 referential rejected ONBOARDING_PARENT_REJECTED",
                "h3 referential rejected ONBOARDING_PARENT_NOT_UNIQUE",
                "h4 referential rejected ONBOARDING_PARENT_REJECTED");
    }

    [Fact]
    public async Task ChunksAnsweredInReverseOrder_GiveTheSameReport()
    {
        async Task<string> ReportAsync(bool isReversed)
        {
            var scene = new ParentScene();
            (scene.Options.DataverseChunkSize, scene.Options.DataverseParallelism) = (1, 2);
            scene.Records.Add(Matters, "b");
            scene.Records.Add(Matters, "B");
            using var thirdAsked = new ManualResetEventSlim();
            var isHeld = false;

            // The third chunk is asked for only when the second is answered and noted, so the first answer is then the later one.
            scene.Records.Holding = keys =>
            {
                if (keys[0] == "c")
                {
                    thirdAsked.Set();
                }
                else if (keys[0] == "a" && isReversed)
                {
                    isHeld = thirdAsked.Wait(TimeSpan.FromSeconds(30));
                }
            };
            await scene.With(Events, [.. "abc".Select(id => Row("events", $"e{id}", ("sprk_regardingmatter", $"{id}")))]).CheckAsync();

            isHeld.Should().Be(isReversed);
            return string.Join('\n', scene.Findings.Sections.Select(section => $"{section.Key} {section.Value.ToJsonString()}").Concat(scene.Lines));
        }

        var inOrder = await ReportAsync(isReversed: false);

        (await ReportAsync(isReversed: true)).Should().Be(inOrder);
        inOrder.Should().Contain("ONBOARDING_PARENT_MISSING").And.Contain("ONBOARDING_PARENT_NOT_UNIQUE");
    }

    // ---- a row with two filings in the second pass ----

    [Fact]
    public async Task AnEventThatFillsBothLookupsOfTheSecondPass_IsListedWithAWarning()
    {
        var scene = await new ParentScene { RowsPerPart = 9 }
            .With(People, Row("people", "7"))
            .With(Clients, Row("clients", "k1", ("sprk_primarycontact1", "7"), ("sprk_billingcontact", "7")))
            .With(Events,
                Row("events", "e1", ("sprk_regardingcommunication", "c1"), ("sprk_regardingevent", "e2")),
                Row("events", "e2", ("sprk_regardingcommunication", "c1")), Row("events", "e3", ("sprk_regardingevent", "e2")))
            .With(Messages, Row("messages", "c1"))
            .CheckAsync();

        scene.Lines.Should().Equal(
            "sprk_event 0 1 e1 referential warned ONBOARDING_FILING_AMBIGUOUS sprk_regardingcommunication, sprk_regardingevent: the row fills each of them, and its filing is ambiguous.");
        scene.Rejected.Should().BeEmpty();
        scene.Findings.Sections["referential"]["tables"]![Events]!.ToJsonString().Should().Be(
            """{"rows":3,"rejected":0,"findings":[{"field":"sprk_regardingcommunication, sprk_regardingevent","code":"ONBOARDING_FILING_AMBIGUOUS","count":1}]}""");
    }
}
