using Spaarke.Rules.Evaluation.Cycles;
using Xunit;

namespace Spaarke.Rules.Tests.Evaluation.Cycles;

/// <summary>Task 405ap S2 part 1: which level ends the walk over the standing instruction's levels, over the whole table.</summary>
public class InstructionWalkTests
{
    private static readonly long?[] FromPeriods = [null, 1, 2, 10, 0, -1];

    // The rows on which the walk goes on. Every other row ends it.
    private static readonly (string Source, long? FromPeriod)[] GoesOn =
    [
        ("RIGHT", null), ("RIGHT", 1), ("RIGHT", 2), ("RIGHT", 10),
        ("PARENT", null), ("PARENT", 1),
        ("FAMILY", null), ("FAMILY", 1),
    ];

    [Fact(DisplayName = "405ap S2-1: of the three levels, each with six from-periods, the walk goes on at exactly eight rows")]
    public void TheThreeLevels_GoOnAtExactlyTheEightRows()
    {
        var goesOn = new[] { "RIGHT", "PARENT", "FAMILY" }
            .SelectMany(source => FromPeriods.Select(from => (Source: source, FromPeriod: from)))
            .Where(row => !InstructionWalk.EndsAt(row.Source, row.FromPeriod));

        Assert.Equal(GoesOn, goesOn);
    }

    [Theory(DisplayName = "405ap S2-1: a source that is not one of the three levels ends the walk with every from-period")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("DEFAULT")]
    [InlineData("right")]
    [InlineData("parent")]
    [InlineData("PARENT ")]
    [InlineData("GRANDPARENT")]
    public void AnUnknownSource_EndsTheWalk(string? source) =>
        Assert.All(FromPeriods, from => Assert.True(InstructionWalk.EndsAt(source, from)));

    [Fact(DisplayName = "405ap S2: a parent or family level that starts after period 1 is named as the end; no other row is, and each named row ends the walk")]
    public void RelatedLevelThatEnds_NamesExactlyTheFourRows()
    {
        var rows = new[] { "RIGHT", "PARENT", "FAMILY", null, "", "DEFAULT", "right", "parent", "PARENT ", "GRANDPARENT" }
            .SelectMany(source => FromPeriods.Select(from => (Source: source, FromPeriod: from)))
            .Select(row => (row.Source, row.FromPeriod, Level: InstructionWalk.RelatedLevelThatEnds(row.Source, row.FromPeriod)))
            .Where(row => row.Level is not null)
            .ToList();

        Assert.Equal(
            [("PARENT", 2, "PARENT"), ("PARENT", 10, "PARENT"), ("FAMILY", 2, "FAMILY"), ("FAMILY", 10, "FAMILY")],
            rows);
        Assert.All(rows, row => Assert.True(InstructionWalk.EndsAt(row.Source, row.FromPeriod)));
    }
}
