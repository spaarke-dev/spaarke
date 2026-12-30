using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 035 (FR-13, FR-20): which party rows of a right are inherited copies and which are its own, and what a
/// change to the family's rows does to them (its fields: IpFamilyValuesTests). Domain-logic tests (ADR-038): the core takes
/// no caller and no reader, so nothing is mocked and nothing does I/O. The stated contract and its negatives only.
/// </summary>
public class IpFieldOwnershipTests
{
    // =====================================================================================
    // A user's edit marks local
    // =====================================================================================

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_asfiledname")]
    [InlineData("sprk_ipownership", "sprk_recordedatofficedate")]
    public void LocalMarksFor_AnEditOfAPartyRowsValue_ClearsTheInheritedFlag(string table, string column)
    {
        var marks = IpFieldOwnership.LocalMarksFor(table, [column]);

        marks[IpFieldOwnership.InheritedFromFamilyColumn].Should().Be(false);
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_name")]
    [InlineData("sprk_iprightlink", "sprk_anything")]
    [InlineData("sprk_ipfamily", "sprk_title")]
    // A right's list is the application's own write, never part of a person's.
    [InlineData("sprk_ipright", "sprk_title")]
    public void LocalMarksFor_AColumnThatDoesNotFollowTheFamily_OrAnotherTable_MarksNothing(string table, string column)
    {
        IpFieldOwnership.LocalMarksFor(table, [column]).Should().BeEmpty();
    }

    // =====================================================================================
    // The party rows (FR-13)
    // =====================================================================================

    private static readonly Guid InventorA = Guid.Parse("a0350000-0000-4000-8000-0000000000a1");
    private static readonly Guid InventorB = Guid.Parse("a0350000-0000-4000-8000-0000000000a2");
    private static readonly Guid InventorC = Guid.Parse("a0350000-0000-4000-8000-0000000000a3");

    private static IpFieldOwnership.PartyRow Link(Guid inventor, bool inherited, string? order, string? share = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), IpFieldOwnership.InventorKey(inventor), inherited,
            new Dictionary<string, string?> { ["sprk_sortorder"] = order, ["sprk_sharepercent"] = share });

    private static IpFieldOwnership.PartyPlan PlanLinks(IEnumerable<IpFieldOwnership.PartyRow> family, IEnumerable<IpFieldOwnership.PartyRow> right) =>
        IpFieldOwnership.PlanParties(family, right, IpFieldOwnership.InventorLinkValueColumns);

    [Fact]
    public void PlanParties_AnInheritedCopy_TakesTheFamilyRowsNewValue()
    {
        var copy = Link(InventorA, inherited: true, order: "1", share: "50");
        var plan = PlanLinks([Link(InventorA, true, "1", "60")], [copy]);

        var update = plan.Updates.Should().ContainSingle().Subject;
        update.CopyId.Should().Be(copy.Id);
        (update.Column, update.Old, update.New).Should().Be(("sprk_sharepercent", "50", "60"));
        plan.Confirms.Should().BeEmpty();
    }

    [Fact]
    public void PlanParties_ALocalRowThatDiffers_IsAConfirmWithBothValues_NeverAnUpdate()
    {
        var local = Link(InventorA, inherited: false, order: "1", share: "50");
        var plan = PlanLinks([Link(InventorA, true, "1", "60")], [local]);

        plan.Updates.Should().BeEmpty();
        var confirm = plan.Confirms.Should().ContainSingle().Subject;
        confirm.RowId.Should().Be(local.Id);
        (confirm.Column, confirm.Old, confirm.New).Should().Be(("sprk_sharepercent", "50", "60"));
    }

    [Fact]
    public void PlanParties_ADivisionalWithItsOwnInventors_KeepsItsList_WhenTheFamilyGainsAnInventor()
    {
        // The family lists A, B and a newly added C; the divisional has its own two (A, B), local.
        var family = new[] { Link(InventorA, true, "1"), Link(InventorB, true, "2"), Link(InventorC, true, "3") };
        var divisional = new[] { Link(InventorA, inherited: false, order: "1"), Link(InventorB, inherited: false, order: "2") };

        var plan = PlanLinks(family, divisional);

        plan.Adds.Should().BeEmpty("a right with its own list keeps it");
        plan.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void PlanParties_ARightThatStillFollowsTheFamily_GainsTheNewInventor()
    {
        var family = new[] { Link(InventorA, true, "1"), Link(InventorC, true, "3") };
        var follower = new[] { Link(InventorA, inherited: true, order: "1") };

        var plan = PlanLinks(family, follower);

        plan.Adds.Should().ContainSingle().Which.Key.Should().Be(IpFieldOwnership.InventorKey(InventorC));
    }

    [Fact]
    public void PlanParties_ARightWithNoRowsYet_GainsEveryFamilyRow()
    {
        PlanLinks([Link(InventorA, true, "1"), Link(InventorB, true, "2")], []).Adds.Should().HaveCount(2);
    }

    [Fact]
    public void PlanParties_AnInheritedCopyWhoseFamilyRowIsGone_IsReportedAnOrphan_NeverDeleted()
    {
        var copy = Link(InventorB, inherited: true, order: "2");

        var plan = PlanLinks([Link(InventorA, true, "1")], [copy, Link(InventorA, true, "1")]);

        plan.Orphans.Should().ContainSingle().Which.Id.Should().Be(copy.Id);
        plan.Updates.Should().BeEmpty();
    }

    [Fact]
    public void PlanParties_NothingChanged_IsAnEmptyPlan()
    {
        PlanLinks([Link(InventorA, true, "1", "50")], [Link(InventorA, true, "1", "50")]).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void PlanParties_OwnershipRows_AreMatchedByRoleAndOwner_AndCompareTheirPeriod()
    {
        var org = Guid.Parse("a0350000-0000-4000-8000-0000000000b1");
        var key = IpFieldOwnership.OwnershipKey(1, org, null);
        IpFieldOwnership.PartyRow Owner(bool inherited, string? to) =>
            new(Guid.NewGuid(), key, inherited, new Dictionary<string, string?> { ["sprk_todate"] = to });

        var update = IpFieldOwnership.PlanParties([Owner(true, "2026-12-31")], [Owner(true, null)], IpFieldOwnership.OwnershipValueColumns);
        var confirm = IpFieldOwnership.PlanParties([Owner(true, "2026-12-31")], [Owner(false, null)], IpFieldOwnership.OwnershipValueColumns);

        update.Updates.Should().ContainSingle().Which.New.Should().Be("2026-12-31");
        confirm.Confirms.Should().ContainSingle().Which.Column.Should().Be("sprk_todate");
        IpFieldOwnership.OwnershipKey(1, org, null).Should().NotBe(IpFieldOwnership.OwnershipKey(2, org, null), "a role is part of the identity");
    }
}
