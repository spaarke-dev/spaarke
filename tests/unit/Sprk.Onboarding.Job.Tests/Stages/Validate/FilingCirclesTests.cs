using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.InvariantCheckTests;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ParentScene;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Rows of the batch that are filed under each other: how they are found, and what becomes of them. All data is synthetic.</summary>
public class FilingCirclesTests
{
    private const string Circle = StageCodes.FilingCircle;

    private static int[]? Of(int rows, params (int Parent, int Row)[] links) => FilingCircles.Of(rows, [.. links.Select(link => (link.Parent, link.Row, false))]);

    [Fact]
    public void WithoutACircle_ThereIsNone()
    {
        Of(3).Should().BeNull();
        Of(5, (0, 1), (0, 2), (1, 3), (2, 3), (3, 4)).Should().BeNull("two ways to one row are no circle");
    }

    [Fact]
    public void ARowUnderItself_AndRowsUnderEachOther_AreOnACircle_AndTheRowsAboveBesideAndBelowAreNot()
    {
        // 0 is above, 1-2-3 is a circle, 4 and 5 are below, 6 is under itself, 7 is under 6, 8 stands alone.
        var circles = Of(9, (0, 1), (1, 2), (2, 3), (3, 1), (3, 4), (4, 5), (6, 6), (6, 7))!;

        circles.Select(circle => circle > 0).Should().Equal(false, true, true, true, false, false, true, false, false);
        circles[1..4].Distinct().Should().ContainSingle();
        circles[6].Should().NotBe(circles[1]);
    }

    /// <summary>A row between two circles is on neither, although both ends of it lead to one.</summary>
    [Fact]
    public void ARowBetweenTwoCircles_IsOnNeither()
    {
        var circles = Of(5, (0, 1), (1, 0), (1, 2), (2, 3), (3, 4), (4, 3))!;

        circles.Select(circle => circle > 0).Should().Equal(true, true, false, true, true);
        circles[0].Should().NotBe(circles[3]);
    }

    [Fact]
    public void TwoCirclesThatShareARow_AreOne()
    {
        var circles = Of(4, (0, 1), (1, 0), (1, 2), (2, 1), (2, 3))!;

        circles[..3].Distinct().Should().ContainSingle().Which.Should().BePositive();
        circles[3].Should().Be(0);
    }

    /// <summary>As the definition says it, on many small graphs: a row is on a circle when it reaches itself, and shares it with the rows that it
    /// reaches and that reach it.</summary>
    [Fact]
    public void ManySmallGraphs_GiveWhatTheDefinitionGives()
    {
        var random = new Random(34);
        for (var graph = 0; graph < 400; graph++)
        {
            var rows = random.Next(1, 8);
            (int, int)[] links = [.. Enumerable.Range(0, random.Next(0, 12)).Select(_ => (random.Next(rows), random.Next(rows)))];
            var reaches = new bool[rows, rows];
            foreach (var (parent, row) in links)
            {
                reaches[parent, row] = true;
            }

            for (var by = 0; by < rows; by++)
            {
                for (var from = 0; from < rows; from++)
                {
                    for (var to = 0; to < rows; to++)
                    {
                        reaches[from, to] |= reaches[from, by] && reaches[by, to];
                    }
                }
            }

            var found = Of(rows, links) ?? new int[rows];
            for (var a = 0; a < rows; a++)
            {
                (found[a] > 0).Should().Be(reaches[a, a], $"row {a} of {string.Join(' ', links)}");
                for (var b = 0; b < rows; b++)
                {
                    (found[a] > 0 && found[a] == found[b]).Should().Be(reaches[a, b] && reaches[b, a] && reaches[a, a], $"rows {a} and {b} of {string.Join(' ', links)}");
                }
            }
        }
    }

    /// <summary>A million rows, each under the one before: no recursion, and no work that grows faster than the rows.</summary>
    [Fact]
    public void ALongChain_IsFollowedToItsEnd()
    {
        const int rows = 1_000_000;
        List<(int, int, bool)> links = [.. Enumerable.Range(1, rows - 1).Select(row => (row - 1, row, false))];

        FilingCircles.Of(rows, links).Should().BeNull();
        links.Add((rows - 1, 0, true));

        FilingCircles.Of(rows, links)!.Should().OnlyContain(circle => circle == 1);
    }

    // ── In the check of the record rules ──────────────────────────────────────────────────────────────────────────────

    private static string[] CircleLines(World world) => [.. world.Lines.Where(line => line.Contains(Circle, StringComparison.Ordinal))];

    [Fact]
    public async Task AnEventUnderItself_IsRejectedAndListed()
    {
        using var world = new World();
        world.Has(Matters, "900");
        world.Scene.With(Events, Event("1", ("sprk_regardingmatter", "900"), ("sprk_regardingevent", "1")), Event("2", ("sprk_regardingmatter", "900")));

        await world.CheckAsync();

        CircleLines(world).Should().Equal($"sprk_event 0 1 1 invariants rejected {Circle} sprk_regardingevent: the lookups of the batch file this row under itself.");
        world.Scene.Rejected.Should().Equal("sprk_event:1");
        world.Count(Events, "rejected").Should().Be(1);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task EventsUnderEachOther_AreAllRejected_AndARowBelowFollowsWithoutBeingOnTheCircle(int size)
    {
        using var world = new World();
        world.Has(Matters, "900");
        world.Scene.With(Events,
        [
            .. Enumerable.Range(1, size).Select(id => Event($"{id}", ("sprk_regardingmatter", "900"), ("sprk_regardingevent", $"{(id % size) + 1}"))),
            Event("8", ("sprk_regardingmatter", "900"), ("sprk_regardingevent", "1")), Event("9", ("sprk_regardingmatter", "900")),
        ]);

        await world.CheckAsync();

        CircleLines(world).Should().HaveCount(size).And.OnlyContain(line => line.Contains(" sprk_regardingevent: ", StringComparison.Ordinal));
        world.Scene.Rejected.Should().Equal(Enumerable.Range(1, size + 1).Select(row => $"sprk_event:{row}"));
        world.Scene.Lines.Where(line => line.StartsWith($"sprk_event {size / 2} {(size % 2) + 1} 8 ", StringComparison.Ordinal))
            .Should().ContainSingle().Which.Should().Contain(StageCodes.ParentRejected);
    }

    /// <summary>The source has to correct the lookup named here, so it is the one that closes the circle, not another one to a row of the batch.</summary>
    [Fact]
    public async Task TheColumnNamed_IsTheOneThatLeadsIntoTheSameCircle()
    {
        using var world = new World();
        world.Scene.With(Matters, Matter("1"))
            .With(Events,
                Event("1", ("sprk_regardingmatter", "1"), ("sprk_regardingevent", "2")), Event("2", ("sprk_regardingmatter", "1"), ("sprk_regardingevent", "1")),
                Event("3", ("sprk_regardingcommunication", "3"), ("sprk_regardingevent", "1")),
                Event("4", ("sprk_regardingcommunication", "3"), ("sprk_regardingevent", "5")), Event("5", ("sprk_regardingevent", "4")))
            .With(Messages, Message("3", ("sprk_regardingevent", "3")));

        await world.CheckAsync();

        CircleLines(world).Select(line => line.Split(' ') is var parts ? $"{parts[0]} {parts[3]} {parts[^11]}" : null).Should().BeEquivalentTo(
            "sprk_event 1 sprk_regardingevent:", "sprk_event 2 sprk_regardingevent:", "sprk_event 3 sprk_regardingcommunication:",
            "sprk_event 4 sprk_regardingevent:", "sprk_event 5 sprk_regardingevent:", "sprk_communication 3 sprk_regardingevent:");
    }

    /// <summary>An event names the message in the second pass, and the message names the event: over two tables, one of the lookups deferred.</summary>
    [Fact]
    public async Task ACircleOverTwoTables_ThroughALookupOfTheSecondPass_IsFound()
    {
        using var world = new World();
        world.Has(Matters, "900");
        world.Scene
            .With(Events, Event("1", ("sprk_regardingcommunication", "2")), Event("2", ("sprk_regardingmatter", "900")))
            .With(Messages, Message("1", ("sprk_regardingmatter", "900")), Message("2", ("sprk_regardingevent", "1")))
            .With(Documents, Document("1", ("sprk_relatedevent", "1")), Document("2", ("sprk_relatedevent", "2")));

        await world.CheckAsync();

        CircleLines(world).Should().Equal(
            $"sprk_communication 0 2 2 invariants rejected {Circle} sprk_regardingevent: the lookups of the batch file this row under itself.",
            $"sprk_event 0 1 1 invariants rejected {Circle} sprk_regardingcommunication: the lookups of the batch file this row under itself.");
        world.Scene.Rejected.Should().BeEquivalentTo("sprk_event:1", "sprk_communication:2", "sprk_document:1");
    }

    [Fact]
    public async Task RowsThatNameOneParent_AndAChainOverBothTables_AreNoCircle()
    {
        using var world = new World();
        world.Scene.With(Matters, Matter("1"))
            .With(Events, Event("1", ("sprk_regardingmatter", "1")), Event("2", ("sprk_regardingmatter", "1"), ("sprk_regardingevent", "1")),
                Event("3", ("sprk_regardingmatter", "1"), ("sprk_regardingevent", "1")), Event("4", ("sprk_regardingmatter", "1"), ("sprk_regardingcommunication", "1")))
            .With(Messages, Message("1", ("sprk_regardingevent", "3")));

        await world.CheckAsync();

        world.Lines.Should().BeEmpty();
        world.Scene.Rejected.Should().BeEmpty();
    }

    /// <summary>A firm names its contact, and the contact its firm; neither is filed under the other.</summary>
    [Fact]
    public async Task PeopleAndFirms_AreNoPartOfACircle()
    {
        using var world = new World();
        world.Scene.MoreRelationships.Add(Parent("people", "sprk_organization", "clients"));
        world.Scene.MoreRelationships.Add(Parent("events", "sprk_regardingcontact", "people"));
        world.Scene.With(Clients, Row("clients", "1", ("sprk_primarycontact1", "1"))).With(People, Row("people", "1", ("lastname", "Sample"), ("sprk_organization", "1")))
            .With(Events, Event("1", ("sprk_regardingcontact", "1"), ("$creatorid", Guid.NewGuid().ToString("D"))));

        await world.CheckAsync();

        CircleLines(world).Should().BeEmpty();
    }

    /// <summary>The source has to put both right, so both are said; the row counts once as rejected and once under Secure.</summary>
    [Fact]
    public async Task ASecureRowOnACircle_KeepsItsSecureLine_AndIsNamedForTheCircleToo()
    {
        using var world = new World();
        world.Has(Matters, "900", isSecure: true);
        world.Scene.With(Events, Event("1", ("sprk_regardingmatter", "900"), ("sprk_regardingevent", "2")), Event("2", ("sprk_regardingevent", "1")));

        await world.CheckAsync();

        CircleLines(world).Should().HaveCount(2);
        world.Lines.Count(line => line.Contains(SecureSinglePathCheck.SecureCode, StringComparison.Ordinal)).Should().Be(2);
        world.SecureLines.Values.Sum().Should().Be(2);
        world.Count(Events, "rejected").Should().Be(2);
    }
}
