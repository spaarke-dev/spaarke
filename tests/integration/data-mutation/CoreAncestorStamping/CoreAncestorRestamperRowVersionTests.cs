using System.ServiceModel;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;

/// <summary>
/// A stamp is written only on the row version it was planned from. Over the real <see cref="CoreAncestorRestamper"/> and
/// <see cref="StampWorld"/>, whose <see cref="StampWorld.BeforeUpdate"/> gives the row a new version.
/// </summary>
public class CoreAncestorRestamperRowVersionTests
{
    private const string MatterColumn = "sprk_regardingmatter";
    private const string ProjectColumn = "sprk_regardingproject";
    private const string EventColumn = "sprk_regardingevent";

    private static readonly Guid MatterA = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
    private static readonly Guid MatterB = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
    private static readonly Guid ProjectP = Guid.Parse("c0000000-0000-0000-0000-00000000000c");
    private static readonly Guid Source = Guid.Parse("15600000-0000-0000-0000-000000000e01");
    private static readonly Guid OtherSource = Guid.Parse("15600000-0000-0000-0000-000000000e02");
    private static readonly Guid Child = Guid.Parse("15600000-0000-0000-0000-000000000101");
    private static readonly Guid GrandChild = Guid.Parse("15600000-0000-0000-0000-000000000102");
    private static readonly Guid HeldGrandChild = Guid.Parse("15600000-0000-0000-0000-000000000103");

    // ---------------------------------------------------------------------------------------------
    // One conflict
    // ---------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Row version: one row, on a new version, is planned again from its source")]
    [InlineData("sprk_todo")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_decisionrecord")]
    public async Task OneRow_IsPlannedAgainFromItsSource(string table)
    {
        var world = StaleChild(table);
        Once(world, table, () => FileUnder(world, table, Child, OtherSource));

        var report = await world.Restamper.RestampChildAsync(table, Child);

        world.Lookup(table, Child, ProjectColumn).Should().Be(ProjectP, "the row's source is the other event");
        world.Lookup(table, Child, MatterColumn).Should().BeNull("the other event names no matter");
        world.Conflicts.Should().ContainSingle();
        world.PatchesTo(table, Child).Should().ContainSingle();
        (report.Examined, report.Changed, report.Skipped, report.Complete).Should().Be((1, 1, 0, true));
    }

    [Theory(DisplayName = "Row version: a cascade's row that is not under the source on its new version is skipped")]
    [InlineData("sprk_todo", false)]
    [InlineData("sprk_communication", false)]
    [InlineData("sprk_decisionrecord", false)]
    [InlineData("sprk_todo", true)]
    [InlineData("sprk_communication", true)]
    [InlineData("sprk_decisionrecord", true)]
    public async Task CascadeRow_NotUnderTheSource_IsSkipped(string table, bool directlyUnderACore)
    {
        var world = StaleChild(table);
        Once(world, table, () =>
        {
            if (directlyUnderACore)
                world.OutOfBand(table, Child, EventColumn, "sprk_event", null).SetPair(table, Child, MatterA.ToString());
            else
                FileUnder(world, table, Child, OtherSource);
        });

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        world.PatchesTo(table, Child).Should().BeEmpty();
        world.Lookup(table, Child, MatterColumn).Should().Be(MatterA);
        (report.Examined, report.Changed, report.Skipped, report.Complete).Should().Be((1, 0, 1, true));
    }

    [Theory(DisplayName = "Row version: a cascade's row, on a new version, is planned again from the source's root, derived again")]
    [InlineData("sprk_todo")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_decisionrecord")]
    public async Task CascadeRow_TakesTheRootDerivedAgain(string table)
    {
        var world = StaleChild(table);
        Once(world, table, () =>
        {
            world.OutOfBand("sprk_event", Source, MatterColumn, "sprk_matter", null)
                .OutOfBand("sprk_event", Source, ProjectColumn, "sprk_project", ProjectP);
            Touch(world, table, Child);
        });

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        world.Lookup(table, Child, ProjectColumn).Should().Be(ProjectP);
        world.Lookup(table, Child, MatterColumn).Should().BeNull();
        world.PatchesTo(table, Child).Should().ContainSingle();
        (report.Examined, report.Changed, report.Skipped, report.Complete).Should().Be((1, 1, 0, true));
    }

    // ---------------------------------------------------------------------------------------------
    // Three tries in all
    // ---------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Row version: three conflicts are a failure, and what is filed under the row is not gone through")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreeConflicts_AreAFailure(bool cascade)
    {
        var world = StaleChild("sprk_communication").Row("sprk_todo", GrandChild,
            [("sprk_regardingcommunication", "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString());
        world.BeforeUpdate = (_, id) => Touch(world, "sprk_communication", id);

        var report = await Restamp(world, "sprk_communication", cascade);

        world.Conflicts.Should().HaveCount(3);
        world.Patches.Should().BeEmpty();
        world.Lookup("sprk_communication", Child, MatterColumn).Should().Be(MatterA);
        (report.Examined, report.Changed, report.Complete).Should().Be((1, 0, false));
        report.Failures.Should().ContainSingle().Which.Should().Match<RestampFailure>(f => f.Entity == "sprk_communication" && f.Id == Child);
    }

    [Theory(DisplayName = "Row version: two conflicts, then written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoConflicts_ThenWritten(bool cascade)
    {
        var world = StaleChild("sprk_todo");
        var writes = 0;
        world.BeforeUpdate = (_, id) =>
        {
            if (++writes < 3) Touch(world, "sprk_todo", id);
        };

        var report = await Restamp(world, "sprk_todo", cascade);

        world.Conflicts.Should().HaveCount(2);
        world.Lookup("sprk_todo", Child, MatterColumn).Should().Be(MatterB);
        (report.Examined, report.Changed, report.Complete).Should().Be((1, 1, true));
    }

    // ---------------------------------------------------------------------------------------------
    // No version; a fault that is no conflict
    // ---------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Row version: a row read without its version is not written, and is a failure")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoVersion_NothingWritten_AndReported(bool cascade)
    {
        var world = StaleChild("sprk_todo").WithoutRowVersion("sprk_todo", Child);

        var report = await Restamp(world, "sprk_todo", cascade);

        world.Patches.Should().BeEmpty();
        world.Conflicts.Should().BeEmpty();
        report.Failures.Should().ContainSingle().Which.Id.Should().Be(Child);
        report.Changed.Should().Be(0);
    }

    [Theory(DisplayName = "Row version: a write that fails for another reason is reported at once and not tried again")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherFault_IsReportedAtOnce(bool cascade)
    {
        const string text = "text of the fault";
        var world = StaleChild("sprk_todo").FailWrite("sprk_todo", Child, new InvalidOperationException(text));

        var report = await Restamp(world, "sprk_todo", cascade);

        Mock.Get(world.Service).Verify(s => s.UpdateIfRowVersionMatchesAsync(
            "sprk_todo", Child, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Once);
        world.PatchesTo("sprk_todo", Child).Should().ContainSingle();
        var failure = report.Failures.Should().ContainSingle().Subject;
        failure.Id.Should().Be(Child);
        failure.Reason.Should().Contain(nameof(InvalidOperationException)).And.NotContain(text);
        report.Changed.Should().Be(0);
    }

    // ---------------------------------------------------------------------------------------------
    // The second plan
    // ---------------------------------------------------------------------------------------------

    [Theory(DisplayName = "Row version: a second plan with nothing left to write counts the row examined, not changed, and goes through its children")]
    [InlineData("outside the BFF", false)]
    [InlineData("outside the BFF", true)]
    [InlineData("the reconciliation job", false)]
    [InlineData("the reconciliation job", true)]
    [InlineData("this operation's own write, answered with a conflict", false)]
    [InlineData("this operation's own write, answered with a conflict", true)]
    public async Task NothingLeftToWrite_IsExamined_AndGoesThroughItsChildren(string writer, bool cascade)
    {
        var world = StaleChildWithGrandChild("sprk_decisionrecord");
        switch (writer)
        {
            case "outside the BFF":
                Once(world, "sprk_communication", () => world.OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterB));
                break;

            case "the reconciliation job":
                // The job's repair of the communication, which holds the Decision Record.
                Once(world, "sprk_communication", () => world.Restamper.RestampChildAsync(
                    "sprk_communication", Child, holdTables: new HashSet<string> { "sprk_decisionrecord" }).GetAwaiter().GetResult());
                break;

            default:
                world.AfterUpdate = (_, id, _) =>
                {
                    if (id == Child) throw new System.Data.DBConcurrencyException();
                };
                break;
        }

        var report = await Restamp(world, "sprk_communication", cascade);

        world.Lookup("sprk_communication", Child, MatterColumn).Should().Be(MatterB);
        world.Lookup("sprk_decisionrecord", GrandChild, MatterColumn).Should().Be(MatterB, "it is filed under a row that was found equal after a conflict");
        report.ChangedRecords.Should().Equal(("sprk_decisionrecord", GrandChild));
        (report.Examined, report.Changed, report.Skipped, report.Complete).Should().Be((2, 1, 0, true));
    }

    [Fact(DisplayName = "Row version: the held tables stay held below a row whose second plan has nothing left to write")]
    public async Task NothingLeftToWrite_HoldTables_StayInForce()
    {
        var world = StaleChildWithGrandChild("sprk_decisionrecord").Row("sprk_todo", HeldGrandChild,
            [("sprk_regardingcommunication", "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString());
        Once(world, "sprk_communication", () => world.OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterB));

        await world.Restamper.RestampChildAsync("sprk_communication", Child, holdTables: new HashSet<string> { "sprk_decisionrecord" });

        world.Lookup("sprk_todo", HeldGrandChild, MatterColumn).Should().Be(MatterB);
        world.Lookup("sprk_decisionrecord", GrandChild, MatterColumn).Should().Be(MatterA);
    }

    [Theory(DisplayName = "Row version: a second plan that finds no copy of this source, no row, or a failure does not go through the children")]
    [InlineData("directly under a core", false)]
    [InlineData("directly under a core", true)]
    [InlineData("gone", false)]
    [InlineData("gone", true)]
    [InlineData("row unreadable", false)]
    [InlineData("row unreadable", true)]
    [InlineData("source unreadable", false)]
    [InlineData("source unreadable", true)]
    [InlineData("cleared source unreadable", false)]
    public async Task SecondPlan_WithNoAnswer_DoesNotGoThroughTheChildren(string what, bool cascade)
    {
        var world = StaleChildWithGrandChild("sprk_todo");
        Once(world, "sprk_communication", () =>
        {
            Touch(world, "sprk_communication", Child);
            switch (what)
            {
                case "directly under a core":
                    world.OutOfBand("sprk_communication", Child, EventColumn, "sprk_event", null)
                        .OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterB)
                        .SetPair("sprk_communication", Child, MatterB.ToString());
                    break;
                case "gone":
                    world.FailRead("sprk_communication", Child, new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = -2147220969 }, new FaultReason("gone")));
                    break;
                case "row unreadable":
                    world.FailRead("sprk_communication", Child);
                    break;
                case "source unreadable":
                    world.FailRead("sprk_event", Source);
                    break;
                default:
                    world.OutOfBand("sprk_communication", Child, EventColumn, "sprk_event", null).FailRead("sprk_event", Source);
                    break;
            }
        });

        var report = await Restamp(world, "sprk_communication", cascade);

        world.Patches.Should().BeEmpty();
        Mock.Get(world.Service).Invocations.Should().NotContain(
            i => i.Arguments[0] is QueryExpression && ((QueryExpression)i.Arguments[0]).Criteria.Conditions[0].Values[0].Equals(Child),
            "nothing filed under the communication is listed");
        world.Lookup("sprk_todo", GrandChild, MatterColumn).Should().Be(MatterA);
        report.Failures.Should().HaveCount(what is "directly under a core" or "gone" ? 0 : 1);
    }

    [Fact(DisplayName = "Row version: a first plan with nothing to write leaves the children alone, unless the caller asks for them")]
    public async Task FirstPlanWithNothingToWrite_LeavesTheChildrenAlone()
    {
        var world = StaleChildWithGrandChild("sprk_todo").OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterB);

        var report = await world.Restamper.RestampChildAsync("sprk_communication", Child);

        world.Patches.Should().BeEmpty();
        (report.Examined, report.Changed, report.Complete).Should().Be((1, 0, true));
    }

    [Fact(DisplayName = "Row version: after a write of the row's own root, a second plan with nothing left to write still goes through its children")]
    public async Task AfterWrite_NothingLeftToWrite_GoesThroughItsChildren()
    {
        var world = StaleChild("sprk_communication").Row("sprk_todo", GrandChild,
            [("sprk_regardingcommunication", "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString());
        Once(world, "sprk_communication", () => world.OutOfBand("sprk_communication", Child, MatterColumn, "sprk_matter", MatterB));

        var report = await world.Restamper.AfterWriteAsync("sprk_communication", Child, [MatterColumn]);

        world.PatchesTo("sprk_communication", Child).Should().BeEmpty();
        world.Lookup("sprk_todo", GrandChild, MatterColumn).Should().Be(MatterB);
        (report.Examined, report.Changed, report.Complete).Should().Be((2, 1, true));
    }

    [Theory(DisplayName = "Row version: a second plan clears an orphan only when the caller asked for that")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClearOrphans_StaysAsTheCallerGaveIt(bool clearOrphans)
    {
        var world = StaleChild("sprk_todo");
        // The new version has no source lookup; its pair names the event, and its copy equals the event's root.
        Once(world, "sprk_todo", () => world.OutOfBand("sprk_todo", Child, EventColumn, "sprk_event", null)
            .OutOfBand("sprk_todo", Child, MatterColumn, "sprk_matter", MatterB));

        var report = await world.Restamper.RestampChildAsync("sprk_todo", Child, clearOrphans: clearOrphans);

        world.Lookup("sprk_todo", Child, MatterColumn).Should().Be(clearOrphans ? null : MatterB);
        world.PatchesTo("sprk_todo", Child).Should().HaveCount(clearOrphans ? 1 : 0);
        (report.Examined, report.Changed, report.Skipped).Should().Be(clearOrphans ? (1, 1, 0) : (1, 0, 1));
    }

    [Fact(DisplayName = "Row version: a cascade never clears an orphan, on a second plan either")]
    public async Task Cascade_NeverClearsAnOrphan()
    {
        var world = StaleChild("sprk_todo");
        Once(world, "sprk_todo", () => world.OutOfBand("sprk_todo", Child, EventColumn, "sprk_event", null)
            .OutOfBand("sprk_todo", Child, MatterColumn, "sprk_matter", MatterB));

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        world.Patches.Should().BeEmpty();
        world.Lookup("sprk_todo", Child, MatterColumn).Should().Be(MatterB);
        report.Skipped.Should().Be(1);
    }

    [Fact(DisplayName = "Row version: the held tables stay held below a row written on its second plan")]
    public async Task HoldTables_StayInForce()
    {
        var world = StaleChild("sprk_communication")
            .Row("sprk_todo", GrandChild,
                [("sprk_regardingcommunication", "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString())
            .Row("sprk_decisionrecord", HeldGrandChild,
                [("sprk_regardingcommunication", "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString());
        Once(world, "sprk_communication", () => FileUnder(world, "sprk_communication", Child, OtherSource));

        await world.Restamper.RestampChildAsync("sprk_communication", Child, holdTables: new HashSet<string> { "sprk_decisionrecord" });

        world.Lookup("sprk_todo", GrandChild, ProjectColumn).Should().Be(ProjectP, "the row was written on its second plan");
        world.PatchesTo("sprk_decisionrecord", HeldGrandChild).Should().BeEmpty();
        world.Lookup("sprk_decisionrecord", HeldGrandChild, MatterColumn).Should().Be(MatterA);
    }

    [Theory(DisplayName = "Row version: at a second plan a row that is gone is skipped; one that cannot be read, or whose source cannot be, is a failure")]
    [InlineData("gone")]
    [InlineData("row unreadable")]
    [InlineData("source unreadable")]
    public async Task CascadeRow_SecondReadFails(string what)
    {
        const string text = "text of the fault";
        var world = StaleChild("sprk_todo");
        Once(world, "sprk_todo", () =>
        {
            Touch(world, "sprk_todo", Child);
            _ = what switch
            {
                "gone" => world.FailRead("sprk_todo", Child, new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969 }, new FaultReason(text))),
                "row unreadable" => world.FailRead("sprk_todo", Child, new TimeoutException(text)),
                _ => world.FailRead("sprk_event", Source, new TimeoutException(text)),
            };
        });

        var report = await world.Restamper.RestampChildrenOfAsync("sprk_event", Source);

        world.Patches.Should().BeEmpty();
        report.Changed.Should().Be(0);
        if (what == "gone")
        {
            (report.Skipped, report.Complete).Should().Be((1, true));
        }
        else
        {
            var failure = report.Failures.Should().ContainSingle().Subject;
            failure.Id.Should().Be(Child);
            failure.Reason.Should().NotContain(text);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Harness
    // ---------------------------------------------------------------------------------------------

    /// <summary>A row of <paramref name="table"/> under an event in matter B that still holds matter A; the other event is in project P.</summary>
    private static StampWorld StaleChild(string table) => new StampWorld()
        .Row("sprk_event", Source, [(MatterColumn, "sprk_matter", MatterB)])
        .Row("sprk_event", OtherSource, [(ProjectColumn, "sprk_project", ProjectP)])
        .Row(table, Child, [(EventColumn, "sprk_event", Source), (MatterColumn, "sprk_matter", MatterA)], pairId: Source.ToString());

    /// <summary>A communication as <see cref="StaleChild"/>, and a row of <paramref name="table"/> filed under it that holds matter A.</summary>
    private static StampWorld StaleChildWithGrandChild(string table) => StaleChild("sprk_communication").Row(table, GrandChild,
        [("sprk_regardingcommunication", "sprk_communication", Child), (MatterColumn, "sprk_matter", MatterA)], pairId: Child.ToString());

    private static Task<RestampReport> Restamp(StampWorld world, string table, bool cascade) =>
        cascade ? world.Restamper.RestampChildrenOfAsync("sprk_event", Source) : world.Restamper.RestampChildAsync(table, Child);

    /// <summary>Run <paramref name="change"/> when the first write of the child arrives.</summary>
    private static void Once(StampWorld world, string table, Action change)
    {
        var done = false;
        world.BeforeUpdate = (entity, id) =>
        {
            if (done || entity != table || id != Child) return;
            done = true;
            change();
        };
    }

    private static void FileUnder(StampWorld world, string table, Guid row, Guid source) =>
        world.OutOfBand(table, row, EventColumn, "sprk_event", source).SetPair(table, row, source.ToString());

    /// <summary>A write of a column the stamp does not depend on.</summary>
    private static void Touch(StampWorld world, string table, Guid row) => world.Set(table, row, "sprk_name", Guid.NewGuid().ToString());
}
