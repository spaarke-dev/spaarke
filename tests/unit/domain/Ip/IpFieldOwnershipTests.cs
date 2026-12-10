using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 035 (FR-13, FR-20): which copied fields of a right are inherited and which are local, what a family push
/// does with each, and what a change to the family's party rows does to a right's copies. Domain-logic tests (ADR-038): the core takes
/// no caller and no reader, so nothing is mocked and nothing does I/O. The stated contract and its negatives only.
/// </summary>
public class IpFieldOwnershipTests
{
    // =====================================================================================
    // The list: parse, format, mark, clear
    // =====================================================================================

    [Fact]
    public void Parse_NoList_IsTheEmptySet_SoEveryFieldIsInherited()
    {
        IpFieldOwnership.Parse(null).Should().BeEmpty();
        IpFieldOwnership.Parse("  ").Should().BeEmpty();
    }

    [Fact]
    public void Parse_And_Format_RoundTrip_SortedLowerCaseDeduplicated()
    {
        IpFieldOwnership.Parse("sprk_title, SPRK_Applicant;sprk_title").Should().BeEquivalentTo(["sprk_title", "sprk_applicant"]);
        IpFieldOwnership.Format(["sprk_title", "SPRK_Applicant", "sprk_title"]).Should().Be("sprk_applicant,sprk_title");
        IpFieldOwnership.Format([]).Should().BeNull("an empty list is a cleared column");
    }

    [Fact]
    public void WithLocal_AddsTheEditedNames_ButNeverTheListItself()
    {
        IpFieldOwnership.WithLocal("sprk_a", ["sprk_b", "SPRK_A", "sprk_localfields", " "]).Should().Be("sprk_a,sprk_b");
    }

    [Fact]
    public void TryWithLocal_ARefusalWhenTheListWouldNotFit_NeverATruncatedList()
    {
        var edited = Enumerable.Range(0, 400).Select(i => $"sprk_field_number_{i:D4}").ToList();

        IpFieldOwnership.TryWithLocal(null, edited, out _).Should().BeFalse();
        IpFieldOwnership.TryWithLocal(null, edited.Take(10), out var list).Should().BeTrue();
        list!.Length.Should().BeLessOrEqualTo(IpFieldOwnership.LocalFieldsLength);
    }

    [Fact]
    public void WithoutLocal_TheConfirmedNamesBecomeInheritedAgain_AndTheRestStay()
    {
        IpFieldOwnership.WithoutLocal("sprk_a,sprk_b", ["SPRK_A"]).Should().Be("sprk_b");
        IpFieldOwnership.WithoutLocal("sprk_a", ["sprk_a"]).Should().BeNull();
    }

    // =====================================================================================
    // The push decision
    // =====================================================================================

    private static IpFieldOwnership.Candidate Cand(string column, string? old, string? now, bool same = false) => new(column, old, now, same);

    [Fact]
    public void DecidePush_AnInheritedField_IsWritten_NoConfirm()
    {
        var decision = IpFieldOwnership.DecidePush(null, null, [Cand("sprk_title", "Old", "New")]);

        decision.Write.Should().Equal("sprk_title");
        decision.Confirm.Should().BeEmpty();
        decision.ListChanged.Should().BeFalse();
    }

    [Fact]
    public void DecidePush_ALocalField_KeepsItsValue_AndIsAConfirmItemWithOldAndNew()
    {
        var decision = IpFieldOwnership.DecidePush("sprk_title", null, [Cand("sprk_title", "Mine", "Family's"), Cand("sprk_other", "a", "b")]);

        decision.Write.Should().Equal("sprk_other");
        var confirm = decision.Confirm.Should().ContainSingle().Subject;
        confirm.Column.Should().Be("sprk_title");
        confirm.Old.Should().Be("Mine");
        confirm.New.Should().Be("Family's");
        decision.ListChanged.Should().BeFalse("nothing was overwritten, so the field stays local");
    }

    [Fact]
    public void DecidePush_AConfirmedLocalField_IsOverwritten_AndBecomesInherited()
    {
        var decision = IpFieldOwnership.DecidePush("sprk_title,sprk_keep", ["SPRK_TITLE"], [Cand("sprk_title", "Mine", "Family's")]);

        decision.Write.Should().Equal("sprk_title");
        decision.Confirm.Should().BeEmpty();
        decision.Flipped.Should().Equal("sprk_title");
        decision.ListChanged.Should().BeTrue();
        decision.NewList.Should().Be("sprk_keep");
    }

    [Fact]
    public void DecidePush_AConfirmationForAnInheritedOrAnotherField_ChangesNothing()
    {
        var decision = IpFieldOwnership.DecidePush("sprk_title", ["sprk_other"], [Cand("sprk_title", "Mine", "Family's"), Cand("sprk_other", "a", "b")]);

        decision.Write.Should().Equal("sprk_other");
        decision.Confirm.Should().ContainSingle().Which.Column.Should().Be("sprk_title");
        decision.ListChanged.Should().BeFalse("the confirmed name was not local, so the list is untouched");
    }

    [Fact]
    public void DecidePush_ALocalFieldAlreadyEqualToTheFamilys_IsNeitherWrittenNorAskedAbout()
    {
        var decision = IpFieldOwnership.DecidePush("sprk_title", null, [Cand("sprk_title", "Same", "Same", same: true)]);

        decision.Write.Should().BeEmpty();
        decision.Confirm.Should().BeEmpty();
    }

    [Fact]
    public void DecidePush_ACandidateNamedTwice_IsDecidedOnce()
    {
        var decision = IpFieldOwnership.DecidePush(null, null, [Cand("sprk_title", "a", "b"), Cand("SPRK_TITLE", "a", "c")]);

        decision.Write.Should().Equal("sprk_title");
    }

    // =====================================================================================
    // A user's edit marks local
    // =====================================================================================

    [Fact]
    public void LocalMarksFor_AnEditOfARight_AddsTheEditedNamesToTheList()
    {
        var marks = IpFieldOwnership.LocalMarksFor("sprk_ipright", "sprk_a", ["sprk_B", "sprk_a"])!;

        marks[IpFieldOwnership.LocalFieldsColumn].Should().Be("sprk_a,sprk_b");
    }

    [Fact]
    public void LocalMarksFor_AnEditAlreadyOnTheList_WritesNothingExtra()
    {
        IpFieldOwnership.LocalMarksFor("sprk_ipright", "sprk_a", ["sprk_a"])!.Should().BeEmpty();
    }

    [Fact]
    public void LocalMarksFor_TheListWouldNotFit_IsNull_SoTheEditIsRefused()
    {
        var edited = Enumerable.Range(0, 400).Select(i => $"sprk_field_number_{i:D4}");

        IpFieldOwnership.LocalMarksFor("sprk_ipright", null, edited).Should().BeNull();
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_asfiledname")]
    [InlineData("sprk_ipownership", "sprk_recordedatofficedate")]
    public void LocalMarksFor_AnEditOfAPartyRowsValue_ClearsTheInheritedFlag(string table, string column)
    {
        var marks = IpFieldOwnership.LocalMarksFor(table, null, [column])!;

        marks[IpFieldOwnership.InheritedFromFamilyColumn].Should().Be(false);
    }

    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_name")]
    [InlineData("sprk_iprightlink", "sprk_anything")]
    [InlineData("sprk_ipfamily", "sprk_title")]
    public void LocalMarksFor_AColumnThatDoesNotFollowTheFamily_OrAnotherTable_MarksNothing(string table, string column)
    {
        IpFieldOwnership.LocalMarksFor(table, null, [column])!.Should().BeEmpty();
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
