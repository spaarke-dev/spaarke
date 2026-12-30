using FluentAssertions;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;

/// <summary>
/// After its last write a re-stamp derives its source's root again, and runs again when that root gives other values; and a BFF
/// write of a row's own source goes through the row's children. Over the real <see cref="CoreAncestorRestamper"/> and
/// <see cref="StampWorld"/>.
/// </summary>
public class CoreAncestorRestamperRunTests
{
    private const string MatterColumn = "sprk_regardingmatter";
    private const string ProjectColumn = "sprk_regardingproject";
    private const string EventColumn = "sprk_regardingevent";
    private const string CommunicationColumn = "sprk_regardingcommunication";

    private static readonly Guid MatterA = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid MatterB = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
    private static readonly Guid MatterC = Guid.Parse("c0000000-0000-0000-0000-00000000000c");
    private static readonly Guid Source = Guid.Parse("15600000-0000-0000-0000-000000000e01");
    private static readonly Guid Child = Guid.Parse("15600000-0000-0000-0000-000000000101");
    private static readonly Guid SecondChild = Guid.Parse("15600000-0000-0000-0000-000000000201");
    private static readonly Guid GrandChild = Guid.Parse("15600000-0000-0000-0000-000000000301");

    // ---------------------------------------------------------------------------------------------
    // The source's root, derived again after the last write
    // ---------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Runs: a source re-filed there and back; the slower re-stamp writes last, and the row ends on the second root")]
    [InlineData("sprk_todo", false)]
    [InlineData("sprk_communication", false)]
    [InlineData("sprk_decisionrecord", false)]
    [InlineData("sprk_todo", true)]
    [InlineData("sprk_communication", true)]
    [InlineData("sprk_decisionrecord", true)]
    public async Task ThereAndBack_TheRowEndsOnTheSecondRoot(string table, bool cascade)
    {
        // The slower re-stamp planned matter B. Before its write lands, the source is back in matter A and that re-file's own cascade
        // finds the row equal: it writes nothing, so the row keeps its version.
        var world = StaleChild(table);
        AtWrite(world, 1, () =>
        {
            world.OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", MatterA);
            world.Restamper.RestampChildrenOfAsync("sprk_event", Source).GetAwaiter().GetResult().Changed.Should().Be(0);
        });

        var report = await Restamp(world, table, cascade);

        world.Conflicts.Should().BeEmpty();
        world.Lookup(table, Child, MatterColumn).Should().Be(MatterA);
        world.PatchesTo(table, Child).Should().HaveCount(2);
        (report.Examined, report.Complete).Should().Be((1, true));
    }

    [Fact(DisplayName = "Runs: a row written from a root derived on its second plan is checked against that root")]
    public async Task ThereAndBack_AfterASecondPlan_TheRowEndsOnTheSecondRoot()
    {
        var world = StaleChild("sprk_todo");
        AtWrite(world, 1, () => world
            .OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", MatterC)
            .OutOfBand("sprk_todo", Child, MatterColumn, "sprk_matter", MatterB));
        AtWrite(world, 2, () => world.OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", MatterB));

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        world.Conflicts.Should().ContainSingle();
        world.Lookup("sprk_todo", Child, MatterColumn).Should().Be(MatterB);
        report.Complete.Should().BeTrue();
    }

    [Fact(DisplayName = "Runs: each nested cascade checks its own source")]
    public async Task NestedCascade_ChecksItsOwnSource()
    {
        var world = StaleChildWithGrandChild();
        // The to-do's write is the second: the communication is back in matter A by then, and the event is not.
        AtWrite(world, 2, () => world.OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterA));

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        world.Lookup("sprk_todo", GrandChild, MatterColumn).Should().Be(MatterA);
        report.Complete.Should().BeTrue();
    }

    [Theory(DisplayName = "Runs: an unchanged root is one run, whatever else changed on the source")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameRoot_IsOneRun(bool cascade)
    {
        var world = StaleChild("sprk_todo");
        AtWrite(world, 1, () => world.Set("sprk_event", Source, "sprk_name", "another name"));

        var report = await Restamp(world, "sprk_todo", cascade);

        world.PatchesTo("sprk_todo", Child).Should().ContainSingle();
        ReadsOfTheSource(world).Should().Be(2, "once for the plan and once after the write");
        Listings(world, "sprk_todo").Should().Be(cascade ? 1 : 0);
        (report.Changed, report.Complete).Should().Be((1, true));
    }

    [Theory(DisplayName = "Runs: a run that wrote nothing does not read the source again")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NothingWritten_TheSourceIsReadOnce(bool cascade)
    {
        var world = StaleChild("sprk_todo").OutOfBand("sprk_todo", Child, MatterColumn, "sprk_matter", MatterB);

        var report = await Restamp(world, "sprk_todo", cascade);

        ReadsOfTheSource(world).Should().Be(1);
        (report.Examined, report.Changed, report.Complete).Should().Be((1, 0, true));
    }

    [Theory(DisplayName = "Runs: a root that cannot be derived again after the write is a failure")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RootNotDerivedAgain_IsAFailure(bool cascade)
    {
        const string text = "text of the fault";
        var world = StaleChild("sprk_todo");
        world.AfterUpdate = (_, _, _) => world.FailRead("sprk_event", Source, new TimeoutException(text));

        var report = await Restamp(world, "sprk_todo", cascade);

        report.Changed.Should().Be(1);
        report.Complete.Should().BeFalse();
        NamesTheSource(report, cascade).Reason.Should().NotContain(text);
    }

    [Theory(DisplayName = "Runs: a root that is another one after each of three runs is a failure that names the source")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherRootEachTime_IsAFailureAfterThreeRuns(bool cascade)
    {
        var world = StaleChild("sprk_todo");
        world.AfterUpdate = (_, _, _) => world.OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", Guid.NewGuid());

        var report = await Restamp(world, "sprk_todo", cascade);

        world.PatchesTo("sprk_todo", Child).Should().HaveCount(3);
        report.Complete.Should().BeFalse();
        NamesTheSource(report, cascade);
    }

    [Fact(DisplayName = "Runs: a repeat lists the rows again from the first page")]
    public async Task Repeat_StartsAtTheFirstPage()
    {
        var world = StaleChild("sprk_todo").Row("sprk_todo", SecondChild,
            [(EventColumn, "sprk_event", Source), (MatterColumn, "sprk_matter", MatterA)], pairId: Source.ToString());
        AtWrite(world, 2, () => world.OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", MatterC));

        var report = await world.RestamperWith(childPageSize: 1, childrenPerSourceBound: 10).RestampChildrenOfAsync("sprk_event", Source);

        world.Lookup("sprk_todo", Child, MatterColumn).Should().Be(MatterC, "it is on the first page");
        world.Lookup("sprk_todo", SecondChild, MatterColumn).Should().Be(MatterC);
        (report.Examined, report.Complete).Should().Be((2, true));
    }

    [Theory(DisplayName = "Runs: a repeat clears an orphan only when the caller asked for that")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Repeat_ClearOrphans_StaysAsTheCallerGaveIt(bool clearOrphans)
    {
        var world = StaleChild("sprk_todo");
        var done = false;
        world.AfterUpdate = (_, _, _) =>
        {
            if (done) return;
            done = true;
            // The source moved; the row's lookup to it is cleared, and its copy equals the source's root.
            world.OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", MatterC)
                .OutOfBand("sprk_todo", Child, EventColumn, "sprk_event", null)
                .OutOfBand("sprk_todo", Child, MatterColumn, "sprk_matter", MatterC);
        };

        var report = await world.Restamper.RestampChildAsync("sprk_todo", Child, clearOrphans: clearOrphans);

        world.Lookup("sprk_todo", Child, MatterColumn).Should().Be(clearOrphans ? null : MatterC);
        (report.Examined, report.Changed, report.Complete).Should().Be((1, clearOrphans ? 2 : 1, true));
    }

    [Theory(DisplayName = "Runs: the held tables stay held in a repeat")]
    [InlineData("sprk_communication", "sprk_event")]
    [InlineData("sprk_todo", "sprk_communication")]
    public async Task Repeat_HoldTables_StayInForce(string writtenLast, string movedSource)
    {
        // The row's own repeat (its event moves at its write), and the repeat of the cascade below it (it moves at the to-do's write).
        var world = StaleChildWithGrandChild().Row("sprk_decisionrecord", SecondChild,
            [(CommunicationColumn, "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString());
        AtWrite(world, writtenLast == "sprk_communication" ? 1 : 2, () => world.OutOfBand(
            movedSource, movedSource == "sprk_event" ? Source : Child, MatterColumn, "sprk_matter", MatterC));

        await world.Restamper.RestampChildAsync("sprk_communication", Child, holdTables: new HashSet<string> { "sprk_decisionrecord" });

        world.Lookup("sprk_todo", GrandChild, MatterColumn).Should().Be(MatterC);
        world.Lookup("sprk_decisionrecord", SecondChild, MatterColumn).Should().Be(MatterA);
    }

    [Theory(DisplayName = "Runs: a repeat goes below an equal row when an earlier run wrote it, and not when it was equal in every run")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Repeat_EqualRow_IsGoneBelowOnlyWhenThisCascadeWroteIt(bool writtenByTheFirstRun)
    {
        // The second communication is written last, when the first one's own cascade is over. By then the event is back in matter A,
        // and another writer has put the first communication there too.
        var decision = GrandChild;
        var world = StaleChild("sprk_communication")
            .Row("sprk_communication", SecondChild,
                [(EventColumn, "sprk_event", Source), (MatterColumn, "sprk_matter", MatterA)], pairId: Source.ToString())
            .Row("sprk_decisionrecord", decision,
                [(CommunicationColumn, "sprk_communication", Child), (MatterColumn, "sprk_matter", writtenByTheFirstRun ? MatterA : MatterC)],
                pairId: Child.ToString());
        if (!writtenByTheFirstRun) world.OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterB);
        Guid? decisionBefore = null;
        AtWrite(world, writtenByTheFirstRun ? 3 : 1, () =>
        {
            decisionBefore = world.Lookup("sprk_decisionrecord", decision, MatterColumn);
            world.OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", MatterA)
                .OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterA);
        });

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        decisionBefore.Should().Be(writtenByTheFirstRun ? MatterB : MatterC);
        world.PatchesTo("sprk_communication", SecondChild).Should().HaveCount(2, "the cascade ran twice");
        world.PatchesTo("sprk_communication", Child).Should().HaveCount(writtenByTheFirstRun ? 1 : 0);
        world.Lookup("sprk_communication", Child, MatterColumn).Should().Be(MatterA);
        world.Lookup("sprk_decisionrecord", decision, MatterColumn).Should().Be(writtenByTheFirstRun ? MatterA : MatterC);
        report.Complete.Should().BeTrue();
    }

    [Fact(DisplayName = "Runs: a repeat goes below an equal row when an earlier run found it equal after a version conflict")]
    public async Task Repeat_RowEqualAfterAConflict_IsGoneBelowAgain()
    {
        var decision = GrandChild;
        var world = StaleChild("sprk_communication")
            .Row("sprk_communication", SecondChild,
                [(EventColumn, "sprk_event", Source), (MatterColumn, "sprk_matter", MatterA)], pairId: Source.ToString())
            .Row("sprk_decisionrecord", decision,
                [(CommunicationColumn, "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString());
        AtWrite(world, 1, () => world.OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterB));
        Guid? decisionBefore = null;
        AtWrite(world, 3, () =>
        {
            decisionBefore = world.Lookup("sprk_decisionrecord", decision, MatterColumn);
            world.OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", MatterA)
                .OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterA);
        });

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        world.Conflicts.Should().ContainSingle().Which.Id.Should().Be(Child);
        world.PatchesTo("sprk_communication", Child).Should().BeEmpty("the cascade found it equal in both runs");
        decisionBefore.Should().Be(MatterB);
        world.Lookup("sprk_decisionrecord", decision, MatterColumn).Should().Be(MatterA);
        report.Complete.Should().BeTrue();
    }

    [Theory(DisplayName = "Runs: a repeat goes below an equal row one level deeper, whether or not the row above it is equal too")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Repeat_EqualRowOneLevelDeeper_IsGoneBelowAgain(bool rowAboveIsEqualToo)
    {
        // Event > communication > event > Decision Record. The second communication is written last, when the first one's own cascade
        // is over; by then another writer has put the lower event back in matter A.
        var lowerEvent = Guid.Parse("15600000-0000-0000-0000-000000000401");
        var decision = GrandChild;
        var world = StaleChild("sprk_communication")
            .Row("sprk_communication", SecondChild,
                [(EventColumn, "sprk_event", Source), (MatterColumn, "sprk_matter", MatterA)], pairId: Source.ToString())
            .Row("sprk_event", lowerEvent,
                [(CommunicationColumn, "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString())
            .Row("sprk_decisionrecord", decision,
                [(EventColumn, "sprk_event", lowerEvent), (MatterColumn, "sprk_matter", MatterA)], pairId: lowerEvent.ToString());
        Guid? decisionBefore = null;
        AtWrite(world, 4, () =>
        {
            decisionBefore = world.Lookup("sprk_decisionrecord", decision, MatterColumn);
            world.OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", MatterA)
                .OutOfBand("sprk_event", lowerEvent, MatterColumn, "sprk_matter", MatterA);
            if (rowAboveIsEqualToo) world.OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterA);
        });

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        world.PatchesTo("sprk_communication", Child).Should().HaveCount(rowAboveIsEqualToo ? 1 : 2);
        world.PatchesTo("sprk_event", lowerEvent).Should().ContainSingle("it is equal in the second run");
        decisionBefore.Should().Be(MatterB);
        world.Lookup("sprk_communication", Child, MatterColumn).Should().Be(MatterA);
        world.Lookup("sprk_decisionrecord", decision, MatterColumn).Should().Be(MatterA);
        report.Complete.Should().BeTrue();
    }

    [Fact(DisplayName = "Runs: nothing is filed under the source only when no run listed a row")]
    public async Task NothingListed_OnlyWhenNoRunListedARow()
    {
        var world = StaleChild("sprk_todo");
        world.AfterUpdate = (_, _, _) => world
            .OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", MatterC)
            .OutOfBand("sprk_todo", Child, EventColumn, "sprk_event", null);

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        Listings(world, "sprk_todo").Should().Be(2);
        report.Complete.Should().BeTrue();
        report.FoundNothingUnder("sprk_event", Source).Should().BeFalse();
        (await world.Restamper.RestampChildrenOfAsync("sprk_event", Source)).FoundNothingUnder("sprk_event", Source).Should().BeTrue();
    }

    // ---------------------------------------------------------------------------------------------
    // A BFF write of the row's own source
    // ---------------------------------------------------------------------------------------------

    [Theory(DisplayName = "After a write of the row's own source, its children are gone through, whether or not its own stamp changed, and once")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task OwnSourceWritten_GoesThroughTheChildrenOnce(bool ownStampChanges, bool rootColumnToo)
    {
        var world = StaleChildWithGrandChild();
        if (!ownStampChanges) world.OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterB);

        var report = await world.Restamper.AfterWriteAsync(
            "sprk_communication", Child, rootColumnToo ? [EventColumn, MatterColumn] : [EventColumn]);

        world.Lookup("sprk_todo", GrandChild, MatterColumn).Should().Be(MatterB);
        Listings(world, "sprk_todo").Should().Be(1);
        (report.Examined, report.Changed, report.Complete).Should().Be((2, ownStampChanges ? 2 : 1, true));
    }

    [Theory(DisplayName = "After a write of the row's own source, its children are not gone through when its own stamp failed")]
    [InlineData("write")]
    [InlineData("source")]
    [InlineData("columns")]
    public async Task OwnStampFailed_TheChildrenAreNotGoneThrough(string what)
    {
        var world = StaleChildWithGrandChild();
        _ = what switch
        {
            "write" => world.FailWrite("sprk_communication", Child),
            "source" => world.FailRead("sprk_event", Source),
            _ => world,
        };
        if (what == "columns") world.ProbeFault = new TimeoutException();

        var report = await world.Restamper.AfterWriteAsync("sprk_communication", Child, [EventColumn, MatterColumn]);

        report.Failures.Should().ContainSingle().Which.Id.Should().Be(Child);
        Listings(world, "sprk_todo").Should().Be(0);
        world.Lookup("sprk_todo", GrandChild, MatterColumn).Should().Be(MatterA);
    }

    [Fact(DisplayName = "A row written and one found equal are gone through below to the same depth")]
    public async Task DepthLimit_CountsTheLevelsWritten()
    {
        // Events in a chain, each filed under the one before; all but the first hold matter A.
        var chain = Enumerable.Range(0, CoreAncestorRestamper.MaxCascadeDepth + 3)
            .Select(i => Guid.Parse($"15600000-0000-0000-0000-0000000004{i:00}")).ToArray();
        var world = new StampWorld().Row("sprk_event", chain[0], [(MatterColumn, "sprk_matter", MatterB)]);
        for (var i = 1; i < chain.Length; i++)
        {
            world.Row("sprk_event", chain[i],
                [(EventColumn, "sprk_event", chain[i - 1]), (MatterColumn, "sprk_matter", i == 1 ? MatterB : MatterA)], pairId: chain[i - 1].ToString());
        }

        var report = await world.Restamper.AfterWriteAsync("sprk_event", chain[1], [EventColumn]);

        report.Truncated.Should().BeTrue();
        chain.Skip(2).Select(e => world.Lookup("sprk_event", e, MatterColumn) == MatterB)
            .Should().Equal(Enumerable.Range(1, chain.Length - 2).Select(level => level <= CoreAncestorRestamper.MaxCascadeDepth));
    }

    // ---------------------------------------------------------------------------------------------
    // What the logs say
    // ---------------------------------------------------------------------------------------------

    [Fact(DisplayName = "An unfinished re-stamp is logged with the condition of its repair, and without the fault's text")]
    public async Task UnfinishedRestamp_LogSaysWhatIsTrue()
    {
        const string text = "text of the fault";
        var world = StaleChild("sprk_todo").FailWrite("sprk_todo", Child, new InvalidOperationException(text));
        var log = new StampLog<CoreAncestorRestamper>();

        await new CoreAncestorRestamper(world.Service, world.Resolver, log).AfterWriteAsync("sprk_event", Source, [MatterColumn]);

        log.Lines.Should().ContainSingle().Which.Should().Contain("unless the table is held back there")
            .And.Contain(nameof(InvalidOperationException)).And.NotContain(text);
    }

    [Fact(DisplayName = "The completion step logs an unfinished re-stamp with the condition of its repair")]
    public async Task CompletionStep_LogSaysWhatIsTrue()
    {
        var world = StaleChild("sprk_todo").FailWrite("sprk_todo", Child);
        var log = new StampLog<CoreAncestorRestamperRunTests>();

        await RefileCompletionStep.AfterWriteAsync("sprk_event", Source, [MatterColumn], new OwnedChildWrite.RefileOutcome(),
            () => Task.FromResult(false), world.Restamper, children: null!, log);

        log.Lines.Should().ContainSingle().Which.Should().Contain("repairs it, unless the table is held back there");
    }

    // ---------------------------------------------------------------------------------------------
    // Harness
    // ---------------------------------------------------------------------------------------------

    /// <summary>A row of <paramref name="table"/> under an event in matter B that still holds matter A.</summary>
    private static StampWorld StaleChild(string table) => new StampWorld()
        .Row("sprk_event", Source, [(MatterColumn, "sprk_matter", MatterB)])
        .Row(table, Child, [(EventColumn, "sprk_event", Source), (MatterColumn, "sprk_matter", MatterA)], pairId: Source.ToString());

    /// <summary>A communication as <see cref="StaleChild"/>, and a to-do under it that holds matter A.</summary>
    private static StampWorld StaleChildWithGrandChild() => StaleChild("sprk_communication").Row("sprk_todo", GrandChild,
        [(CommunicationColumn, "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString());

    private static Task<RestampReport> Restamp(StampWorld world, string table, bool cascade) =>
        cascade ? world.Restamper.RestampChildrenOfAsync("sprk_event", Source) : world.Restamper.RestampChildAsync(table, Child);

    /// <summary>Run <paramref name="change"/> when write number <paramref name="number"/> arrives.</summary>
    private static void AtWrite(StampWorld world, int number, Action change)
    {
        var writes = 0;
        world.BeforeUpdate += (_, _) =>
        {
            if (++writes == number) change();
        };
    }

    private static RestampFailure NamesTheSource(RestampReport report, bool cascade)
    {
        var failure = report.Failures.Should().ContainSingle().Subject;
        (failure.Entity, failure.Id).Should().Be(cascade ? ("sprk_event", Source) : ("sprk_todo", Child));
        if (!cascade) failure.Reason.Should().Contain($"sprk_event {Source}");
        return failure;
    }

    private static int ReadsOfTheSource(StampWorld world) => Mock.Get(world.Service).Invocations.Count(i =>
        i.Method.Name == nameof(IGenericEntityService.RetrieveAsync) && i.Arguments[0] is "sprk_event" && i.Arguments[1] is Guid id && id == Source);

    private static int Listings(StampWorld world, string table) => Mock.Get(world.Service).Invocations.Count(i =>
        i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync) && i.Arguments[0] is QueryExpression q && q.EntityName == table);
}
