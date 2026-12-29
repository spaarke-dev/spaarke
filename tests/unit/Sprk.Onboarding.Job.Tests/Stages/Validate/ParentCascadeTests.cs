using FluentAssertions;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034: a rejected row takes the rows that name it as their parent with it, whichever check rejected it, and theirs.</summary>
public class ParentCascadeTests
{
    private static RowFinding Finding(string table, int part, long row, RowFindingSeverity severity = RowFindingSeverity.Rejected) =>
        new(table, new StagedRowPosition(part, row), "x", severity, "sample-code", "Sample reason.");

    private static Dictionary<string, object?> Event(string id, string? parent) => Row("events", id, ("sprk_regardingevent", parent));

    [Fact]
    public async Task ARowRejectedByALaterCheck_RejectsItsChildrenAcrossTables_AndTheReasonNamesTheParentsKey()
    {
        var scene = new ParentScene()
            .With(Matters, Row("matters", "m1"), Row("matters", "m2"))
            .With(Events, Row("events", "e1", ("sprk_regardingmatter", "M1")), Row("events", "e2", ("sprk_regardingmatter", "m2")))
            .With(Documents, Row("documents", "d1", ("sprk_relatedevent", "e2")), Row("documents", "d2", ("sprk_relatedevent", "e1"), ("sprk_matter", "m1")));
        scene.Later.Add(Finding(Matters, 0, 1));
        await scene.CheckAsync();

        const string Rejected = "referential rejected ONBOARDING_PARENT_REJECTED";
        scene.Lines.Should().Equal(
            $"sprk_document 0 2 d2 {Rejected} sprk_matter: the parent m1 is rejected.",
            $"sprk_document 0 2 d2 {Rejected} sprk_relatedevent: the parent e1 is rejected.",
            $"sprk_event 0 1 e1 {Rejected} sprk_regardingmatter: the parent M1 is rejected.",
            "sprk_matter 0 1 x later rejected sample-code Sample reason.");
        scene.Findings.Sections["referential"]["rejectedParents"]!.ToJsonString().Should().Be(
            """{"tables":{"sprk_event":{"rows":2,"rejected":1,"findings":[{"field":"sprk_regardingmatter","code":"ONBOARDING_PARENT_REJECTED","count":1}]},"sprk_document":"""
            + """{"rows":2,"rejected":1,"findings":[{"field":"sprk_matter","code":"ONBOARDING_PARENT_REJECTED","count":1},"""
            + """{"field":"sprk_relatedevent","code":"ONBOARDING_PARENT_REJECTED","count":1}]}}}""");
        scene.Findings.Blocking.Should().BeEmpty();
        scene.Logs.Should().NotContain(line => line.Contains("m1", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AChildOfAnOrphan_AndAChildOfOneOfTwoRowsWithOneId_AreRejected()
    {
        var scene = await new ParentScene { RowsPerPart = 9 }
            .With(Matters, Row("matters", "m1"), Row("patents", "M1"))
            .With(Events, Row("events", "e1", ("sprk_regardingmatter", "gone")), Row("events", "e2", ("sprk_regardingmatter", "m1")), Event("e3", "e1"), Event("e4", null))
            .CheckAsync();

        scene.Rejected.Should().Equal($"{Matters}:1", $"{Matters}:2", $"{Events}:1", $"{Events}:2", $"{Events}:3");
    }

    [Fact]
    public async Task ARejectedParentThatDataverseAlsoHas_StillRejectsItsChildren()
    {
        var scene = new ParentScene().With(Matters, Row("matters", "m1")).With(Events, Row("events", "e1", ("sprk_regardingmatter", "m1")));
        scene.Records.Add(Matters, "m1");
        scene.Later.Add(Finding(Matters, 0, 1));
        await scene.CheckAsync();

        scene.Rejected.Should().Equal($"{Matters}:1", $"{Events}:1");
    }

    [Fact]
    public async Task AParentMatchedOnAColumn_RejectsItsChild_AndTheReasonHoldsNoValue()
    {
        var scene = new ParentScene()
            .With(Matters, Row("matters", "m1", ("sprk_mattername", "Lynx")))
            .With(Events, Row("hearings", "h1", ("sprk_regardingmatter", "Lynx")));
        scene.Later.Add(Finding(Matters, 0, 1));
        await scene.CheckAsync();

        scene.Lines[0].Should().Be("sprk_event 0 1 h1 referential rejected ONBOARDING_PARENT_REJECTED sprk_regardingmatter: the parent is rejected.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACycle_Ends_AndFallsOnlyWithARejectedRow(bool isRejected)
    {
        var scene = new ParentScene().With(Events, Event("e1", "e3"), Event("e2", "e1"), Event("e3", "e2"), Event("e4", "e4"));
        scene.Later.Add(Finding(Events, 0, 2, isRejected ? RowFindingSeverity.Rejected : RowFindingSeverity.Warned));
        await scene.CheckAsync();

        scene.Rejected.Should().Equal(isRejected ? [$"{Events}:1", $"{Events}:2", $"{Events}:3"] : []);
    }

    [Fact]
    public async Task ADeepChain_FallsWhole_InTheSamePasses()
    {
        const int Depth = 3000;
        var scene = new ParentScene { RowsPerPart = 1000 }
            .With(Events, [.. Enumerable.Range(1, Depth).Select(row => Event($"e{row}", row < Depth ? $"e{row + 1}" : null)), Event("other", null)]);
        scene.Later.Add(Finding(Events, 2, 1000));
        await scene.CheckAsync();

        scene.Findings.Rejected(Events).Should().HaveCount(Depth);
        scene.PassesOver(Events).Should().Be(5, "the keys, the records, the parents, who names whom, and the findings");
    }

    [Fact]
    public async Task AChildInAnAllOrNothingTable_HoldsTheBatchBack()
    {
        var scene = new ParentScene().With(Matters, Row("matters", "m1")).With(Events, Row("events", "e1", ("sprk_regardingmatter", "m1")));
        scene.AllOrNothing.Add(Events);
        scene.Later.Add(Finding(Matters, 0, 1));
        await scene.CheckAsync();

        scene.Findings.Blocking.Should().Equal("referential");
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    [InlineData(0, 0)]
    [InlineData(-1, 1)]
    public async Task ARejectedRowThatIsNotThere_EndsTheRun(int part, long row)
    {
        var scene = new ParentScene().With(Matters, Row("matters", "m1"), Row("matters", "m2"), Row("matters", "m3")).With(Events, Event("e1", null));
        scene.Later.Add(Finding(Matters, part, row));

        (await scene.Invoking(it => it.CheckAsync()).Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_DECISIONS_INVALID");
    }

    [Fact]
    public async Task TablesWithoutARow_AreNoDefect()
    {
        var scene = await new ParentScene().With(Matters).With(Events, Event("e1", null)).With(Messages).CheckAsync();

        scene.Lines.Should().BeEmpty();
        scene.Findings.Sections["referential"]["tables"]![Messages]!["rows"]!.GetValue<long>().Should().Be(0);
    }
}
