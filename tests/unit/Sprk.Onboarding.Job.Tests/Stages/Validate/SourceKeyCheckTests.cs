using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Stages.Validate;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034: a row without a usable source id, and rows of one table that share an id or a record number, are all rejected.</summary>
public class SourceKeyCheckTests
{
    private const string DuplicateNumber = "invariant.I-11.number_duplicate_in_batch";

    private static Dictionary<string, object?> Event(string id, string? number) => Row("events", id, ("sprk_eventnumber", number));

    [Theory]
    [InlineData(null, "sourceid-invalid")]
    [InlineData(" ", "sourceid-invalid")]
    [InlineData("a ", "sourceid-invalid")]
    [InlineData("a/1", "sourceid-reserved-character")]
    [InlineData("a-1", null)]
    public async Task ARowWithoutAnIdTheLoadTakes_IsRejected(string? id, string? code)
    {
        var scene = await new ParentScene().With(Matters, Row("matters", "m1"), Row("matters", id)).CheckAsync();

        scene.Lines.Should().Equal(code is null ? [] :
            [$"sprk_matter 0 2 {id} sourceKeys rejected {code} sprk_sourceid: the row has no source id that the load takes."]);
    }

    [Fact]
    public async Task RowsThatShareAnId_AcrossEntitiesPartsCaseAndWidth_AreAllRejected_AndInTwoTablesNone()
    {
        var scene = await new ParentScene()
            .With(People, Row("people", "x-1"))
            .With(Matters, Row("matters", "x-1"), Row("matters", "b"), Row("patents", "X-1"), Row("patents", "c"), Row("patents", "ｘ-1"))
            .CheckAsync();

        const string Reason = "sourceKeys rejected duplicate-key sprk_sourceid: another row for this table has the same source id.";
        scene.Lines.Should().Equal($"sprk_matter 0 1 x-1 {Reason}", $"sprk_matter 1 1 X-1 {Reason}", $"sprk_matter 2 1 ｘ-1 {Reason}");
        scene.Findings.Sections["sourceKeys"].ToJsonString().Should().Be(
            """{"rows":6,"tables":{"sprk_matter":{"rows":5,"rejected":3,"findings":[{"field":"sprk_sourceid","code":"duplicate-key","count":3}]}}}""");
    }

    [Fact]
    public async Task EventsThatShareANumber_InAnyCaseWidthOrSpacing_AreAllRejected()
    {
        var scene = await new ParentScene { RowsPerPart = 9 }
            .With(Events, Event("e1", "Ev-7"), Event("e2", "EV-7 "), Event("e3", "ｅｖ-7"), Event("e4", "EV-8"), Event("e5", null), Event("e6", null), Event("e7", " "))
            .CheckAsync();

        const string Reason = $"sourceKeys rejected {DuplicateNumber} sprk_eventnumber: another row for this table has the same number.";
        scene.Lines.Should().Equal($"sprk_event 0 1 e1 {Reason}", $"sprk_event 0 2 e2 {Reason}", $"sprk_event 0 3 e3 {Reason}");
    }

    [Theory]
    [InlineData(Matters, "matters", "sprk_matternumber")]
    [InlineData("sprk_project", "projects", "sprk_projectnumber")]
    public async Task MattersOrProjectsThatShareANumber_InAnyCaseWidthAccentOrSpacing_AreAllRejected(string table, string entity, string column)
    {
        var scene = new ParentScene { RowsPerPart = 9 };
        scene.MoreEntities.Add(ValidationContexts.Entity("projects", "sprk_project"));

        await scene.With(table, Numbered("1", "Ab-7"), Numbered("2", "AB-7 "), Numbered("3", "ａｂ－７"), Numbered("4", "áb-7"), Numbered("5", "AB-8"), Numbered("6", null))
            .CheckAsync();

        var reason = $"sourceKeys rejected {DuplicateNumber} {column}: another row for this table has the same number.";
        scene.Lines.Should().Equal(Enumerable.Range(1, 4).Select(row => $"{table} 0 {row} {row} {reason}"));
        scene.Findings.Sections["sourceKeys"].ToJsonString().Should().Contain($$"""{"field":"{{column}}","code":"{{DuplicateNumber}}","count":4}""");

        Dictionary<string, object?> Numbered(string id, string? number) => Row(entity, id, (column, number));
    }

    [Fact]
    public async Task ANumberThatOneRowOfEachTableHas_IsNoDuplicate()
    {
        var scene = new ParentScene();
        scene.MoreEntities.Add(ValidationContexts.Entity("projects", "sprk_project"));

        await scene.With(Matters, Row("matters", "1", ("sprk_matternumber", "7")))
            .With("sprk_project", Row("projects", "1", ("sprk_projectnumber", "7")))
            .With(Events, Event("1", "7"))
            .CheckAsync();

        scene.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task ARowThatIsSkippedAsADuplicate_DoesNotCountForTheNumber()
    {
        var scene = new ParentScene()
            .Rule("events", "by_name", SourceDuplicate.Flag, ExistingDuplicate.Skip, "sprk_eventname")
            .With(Events, Row("events", "e1", ("sprk_eventnumber", "EV-7"), ("sprk_eventname", "Lynx")),
                Row("events", "e2", ("sprk_eventnumber", "EV-7"), ("sprk_eventname", "Vole")));
        scene.Existing.Add(Events, null, columns: [("sprk_eventname", "Lynx")]);

        await scene.CheckAsync();

        scene.Decided.Gone.Cast<bool>().Should().Equal(true, false);
        scene.Rejected.Should().BeEmpty();
    }

    [Fact]
    public async Task ACleanBatch_IsReadForItsKeysAndItsRecords_AndOnceMoreOnlyWhereARowNamesAParent()
    {
        var scene = await new ParentScene()
            .With(People, Row("people", "1"), Row("people", "2"), Row("people", "3"))
            .With(Matters, Row("matters", "1", ("sprk_assignedattorney1", "2")))
            .CheckAsync();

        scene.Lines.Should().BeEmpty();
        (scene.PassesOver(People), scene.PassesOver(Matters)).Should().Be((2, 3));
    }

    [Theory]
    [InlineData(SourceDuplicate.KeepFirst)]
    [InlineData(SourceDuplicate.KeepLast)]
    public async Task ARowThatIsDroppedAsADuplicate_DoesNotCountForTheNumber_ButTheOthersDo(SourceDuplicate within)
    {
        ParentScene Scene(params Dictionary<string, object?>[] more) => new ParentScene { RowsPerPart = 9 }
            .Rule("events", "by_name", within, ExistingDuplicate.Flag, "sprk_eventname")
            .With(Events, [Named("e1", "Lynx"), Named("e2", "Lynx"), .. more]);

        var two = await Scene().CheckAsync();
        var three = await Scene(Named("e3", "Vole")).CheckAsync();

        two.Rejected.Should().BeEmpty();
        three.Lines.Where(line => line.Contains(DuplicateNumber, StringComparison.Ordinal)).Select(line => line.Split(' ')[3])
            .Should().Equal(within is SourceDuplicate.KeepFirst ? "e1" : "e2", "e3");

        static Dictionary<string, object?> Named(string id, string name) => Row("events", id, ("sprk_eventnumber", "EV-7"), ("sprk_eventname", name));
    }

    // ---- two keys with one hash ----

    [Fact]
    public async Task KeysThatOnlyShareAHash_AreNotTakenForOne()
    {
        var scene = await new ParentScene { HashOf = (_, _) => default }
            .With(People, Row("people", "7"), Row("people", "8"))
            .With(Matters, Row("matters", "7", ("sprk_assignedattorney1", "8")), Row("matters", "9", ("sprk_assignedattorney1", "9")))
            .With(Events, Event("7", "EV-7"), Event("8", "EV-8"))
            .CheckAsync();

        scene.Lines.Should().Equal(
            "sprk_matter 0 2 9 referential rejected ONBOARDING_PARENT_MISSING sprk_assignedattorney1: neither the batch nor Dataverse has this contact.");
    }

    [Fact]
    public async Task AmongKeysThatShareAHash_TheSameKeyIsStillFound()
    {
        var scene = await new ParentScene { HashOf = (_, _) => default }
            .With(Matters, Row("matters", "a"), Row("matters", "b"), Row("patents", "A"))
            .With(Events, Event("a", "EV-7"), Event("b", "ev-7"), Event("c", "a"))
            .CheckAsync();

        scene.Rejected.Should().Equal($"{Matters}:1", $"{Matters}:3", $"{Events}:1", $"{Events}:2");
    }

    [Theory]
    [InlineData("a", "A", true)]
    [InlineData("é", "e", true)]
    [InlineData("a-1", "a1", false)]
    [InlineData("a", "b", false)]
    public void TheHash_IsEqualWhereTheLoadsComparisonIs(string one, string other, bool same)
    {
        var column = KeyColumn.SourceIdOf(Matters);

        column.Comparer.Equals(one, other).Should().Be(same);
        (column.HashOf(one) == column.HashOf(other)).Should().Be(same);
        column.HashOf(one).Should().NotBe(KeyColumn.SourceIdOf(People).HashOf(one));
    }

    [Fact]
    public void TheRecordNumber_IsKnownForEveryTableThatHasOne()
    {
        foreach (var table in RecordColumnSets.R1RecordNumberPrefixes.Keys)
        {
            KeyColumn.NumberOf(table)!.Column.Should().Be(RecordColumnSets.R1TableColumnPolicies[table].AutonumberColumn);
        }

        KeyColumn.NumberOf(People).Should().BeNull();
    }
}
