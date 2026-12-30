using System.Reflection;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// The recalculation change-set model (spaarke-rules-engine-r1 task 413a-2; <c>notes/task-413-design-escalation.md</c>, 413a decisions 1, 2
/// and 4, and the uac-r2 answer to D2): items, their invariants, the size limit, and the secure partitions as counts only.
/// </summary>
public class ChangeSetModelTests
{
    [Fact]
    public void AChangedItem_CarriesTheTask_TheColumn_BeforeAndAfter_TheMatchingKey_AndTheNewVersionIntentId()
    {
        var item = ChangeSets.Changed(7);

        item.Kind.Should().Be(ChangeSetItemKind.Changed);
        item.TaskId.Should().Be(ChangeSets.TaskId(7));
        item.Column.Should().Be(EventStateColumns.DueDate);
        item.Before.Should().Be(new DateOnly(2027, 1, 4));
        item.After.Should().Be(new DateOnly(2027, 2, 4));
        item.Key.Should().Be(new ChangeSetMatchKey(ChangeSets.SourceAction, "US-PAT-OA-3MO", "member-7"));
        item.NewIntentId.Should().Be(ChangeSets.IntentFor(7));
        item.Problem().Should().BeNull();
    }

    [Fact]
    public void TheDateColumns_AreExactlyTheEngineWritersFieldMembers()
    {
        // An item can only move a column the engine writer can write (EngineEventUpdate.Fields()).
        var update = new EngineEventUpdate(Guid.NewGuid(), new EngineEventStamp("k", "1", "r", "sha256:" + new string('0', 64)))
        {
            FinalDueDate = new DateOnly(2027, 1, 1),
            BaseDate = new DateOnly(2027, 1, 1),
            DueDate = new DateOnly(2027, 1, 1),
        };
        ChangeSetItem.DateColumns.Should().BeEquivalentTo(update.Fields().Select(f => f.Column));
    }

    private static readonly Dictionary<string, ChangeSetItem> InvalidItemCases = new()
    {
        ["no Task"] = ChangeSets.ChangedItem(Guid.Empty, EventStateColumns.DueDate, null, new DateOnly(2027, 1, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1)),
        ["a column the writer cannot write"] = ChangeSets.ChangedItem(ChangeSets.TaskId(1), "sprk_name", null, new DateOnly(2027, 1, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1)),
        ["no change"] = ChangeSets.ChangedItem(ChangeSets.TaskId(1), EventStateColumns.DueDate, new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1)),
        ["a malformed intent id"] = ChangeSets.ChangedItem(ChangeSets.TaskId(1), EventStateColumns.DueDate, null, new DateOnly(2027, 1, 1), ChangeSets.Key(1), "intent-1"),
        ["no source Action"] = ChangeSets.ChangedItem(ChangeSets.TaskId(1), EventStateColumns.DueDate, null, new DateOnly(2027, 1, 1), new ChangeSetMatchKey(Guid.Empty, "K", "m"), ChangeSets.IntentFor(1)),
        ["a blank member key"] = ChangeSetItem.Superseded(ChangeSets.TaskId(1), new ChangeSetMatchKey(ChangeSets.SourceAction, "K", " ")),
        ["an over-long rule key"] = ChangeSetItem.Superseded(ChangeSets.TaskId(1), new ChangeSetMatchKey(ChangeSets.SourceAction, new string('K', 201), "m")),
        ["a created item with no intent id"] = ChangeSetItem.Created(ChangeSets.Key(1), "", null),
        ["a superseded item with no Task"] = ChangeSetItem.Superseded(Guid.Empty, ChangeSets.Key(1)),
        // D8 (task 413a-3): a changed item carries the new rule version and hash and the Task's earlier stamp; no other kind carries a stamp.
        ["no earlier stamp"] = ChangeSetItem.Changed(ChangeSets.TaskId(1), EventStateColumns.DueDate, null, new DateOnly(2027, 1, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1), ChangeSets.NewVersion, ChangeSets.NewHash, null!),
        ["an earlier stamp with no release"] = ChangeSetItem.Changed(ChangeSets.TaskId(1), EventStateColumns.DueDate, null, new DateOnly(2027, 1, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1), ChangeSets.NewVersion, ChangeSets.NewHash, ChangeSets.EarlierStamp with { ReleaseId = " " }),
        ["a malformed new content hash"] = ChangeSetItem.Changed(ChangeSets.TaskId(1), EventStateColumns.DueDate, null, new DateOnly(2027, 1, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1), ChangeSets.NewVersion, "hash", ChangeSets.EarlierStamp),
        ["a blank new rule version"] = ChangeSetItem.Changed(ChangeSets.TaskId(1), EventStateColumns.DueDate, null, new DateOnly(2027, 1, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1), "", ChangeSets.NewHash, ChangeSets.EarlierStamp),
        // D10 (task 413a-3): a claim-only item names its Task and carries the new intent id and stamp, and moves no date.
        ["a claim-only item with no Task"] = ChangeSetItem.ClaimOnly(Guid.Empty, ChangeSets.Key(1), ChangeSets.IntentFor(1), ChangeSets.NewVersion, ChangeSets.NewHash, null, null),
        ["a claim-only item with a malformed intent id"] = ChangeSetItem.ClaimOnly(ChangeSets.TaskId(1), ChangeSets.Key(1), "intent-1", ChangeSets.NewVersion, ChangeSets.NewHash, null, null),
        ["a claim-only item with no new rule version"] = ChangeSetItem.ClaimOnly(ChangeSets.TaskId(1), ChangeSets.Key(1), ChangeSets.IntentFor(1), "", ChangeSets.NewHash, null, null),
        // Task 405n: an unchanged item names a date column of a renewal Task and the plan's stamp.
        ["an unchanged item with no Task"] = ChangeSetItem.Unchanged(Guid.Empty, EventStateColumns.DueDate, new DateOnly(2027, 1, 1), ChangeSets.Unchanged(1).Key, ChangeSets.NewVersion, ChangeSets.NewHash, null, null),
        ["an unchanged item of another column"] = ChangeSets.Unchanged(1, "sprk_name"),
        ["an unchanged item of a Task of another rule"] = ChangeSets.Unchanged(1, member: "member-1"),
        ["an unchanged item with no rule version"] = ChangeSets.Unchanged(1, version: ""),
        // D11: the engine and calendar versions apply stamps fit their columns.
        ["an over-long new engine version"] = ChangeSetItem.ClaimOnly(ChangeSets.TaskId(1), ChangeSets.Key(1), ChangeSets.IntentFor(1), ChangeSets.NewVersion, ChangeSets.NewHash, new string('e', 101), null),
        ["an over-long new calendar version"] = ChangeSetItem.Changed(ChangeSets.TaskId(1), EventStateColumns.DueDate, null, new DateOnly(2027, 1, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1), ChangeSets.NewVersion, ChangeSets.NewHash, ChangeSets.EarlierStamp, "engine-2", new string('c', 101)),
    };

    public static TheoryData<string> InvalidItems => new(InvalidItemCases.Keys);

    public static TheoryData<string> InvalidSets => new(InvalidSetCases.Keys);

    [Theory]
    [MemberData(nameof(InvalidItems))]
    public void AnItemMissingWhatItsKindNeeds_IsAProblem(string why)
    {
        var item = InvalidItemCases[why];
        item.Problem().Should().NotBeNull(why);
        ChangeSets.Of([item]).Problem().Should().StartWith("item 0:", why);
    }

    [Fact]
    public void CreatedAndSupersededItems_AreListedAndCounted_AndChangedCountsDistinctTasks()
    {
        var set = ChangeSets.Mixed();

        set.Problem().Should().BeNull();
        set.Items.Should().HaveCount(6);
        set.ChangedTaskCount.Should().Be(2, "two Tasks change, one of them in two columns");
        set.CreatedCount.Should().Be(1);
        set.ClaimOnlyCount.Should().Be(1);
        set.SupersededCount.Should().Be(1);
        set.Items.Single(i => i.Kind == ChangeSetItemKind.Created).TaskId.Should().BeNull();
        set.Items.Single(i => i.Kind == ChangeSetItemKind.Superseded).NewIntentId.Should().BeNull();
    }

    private static readonly Guid OneRight = Guid.Parse("413a2000-0000-4000-8000-0000000000b1");
    private static readonly Guid AnotherRight = Guid.Parse("413a2000-0000-4000-8000-0000000000b2");

    private static readonly Dictionary<string, RecalculationChangeSet> InvalidSetCases = new()
    {
        ["no run"] = ChangeSets.OfChanged(1, Guid.Empty),
        ["a negative count"] = ChangeSets.OfChanged(1) with { HeldCount = -1 },
        ["a column changed twice"] = ChangeSets.Of([ChangeSets.Changed(1), ChangeSets.Changed(1)]),
        ["a Task superseded twice"] = ChangeSets.Of([ChangeSetItem.Superseded(ChangeSets.TaskId(1), ChangeSets.Key(1)), ChangeSetItem.Superseded(ChangeSets.TaskId(1), ChangeSets.Key(2))]),
        ["an intent created twice"] = ChangeSets.Of([ChangeSetItem.Created(ChangeSets.Key(1), ChangeSets.IntentFor(1), null), ChangeSetItem.Created(ChangeSets.Key(2), ChangeSets.IntentFor(1), null)]),
        ["a Task both changed and superseded"] = ChangeSets.Of([ChangeSets.Changed(1), ChangeSetItem.Superseded(ChangeSets.TaskId(1), ChangeSets.Key(1))]),
        ["a secure partition with no items"] = ChangeSets.OfChanged(1) with { SecureWaiting = new SecureWaiting(1, 0) },
        ["secure items in no partition"] = ChangeSets.OfChanged(1) with { SecureWaiting = new SecureWaiting(0, 3) },
        ["no release"] = ChangeSets.OfChanged(1) with { ReleaseId = "" },
        ["an over-long release"] = ChangeSets.OfChanged(1) with { ReleaseId = new string('r', 101) },
        ["one Task's items disagree on its stamps"] = ChangeSets.Of([ChangeSets.Changed(1), ChangeSetItem.Changed(ChangeSets.TaskId(1), EngineEventColumns.FinalDueDate, null, new DateOnly(2027, 3, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1), "3", ChangeSets.NewHash, ChangeSets.EarlierStamp)]),
        ["one Task's items disagree on the new engine version"] = ChangeSets.Of([ChangeSets.Changed(1), ChangeSetItem.Changed(ChangeSets.TaskId(1), EngineEventColumns.FinalDueDate, null, new DateOnly(2027, 3, 1), ChangeSets.Key(1), ChangeSets.IntentFor(1), ChangeSets.NewVersion, ChangeSets.NewHash, ChangeSets.EarlierStamp, "engine-3")]),
        // Task 411c S2 (uac-r2 pass 2 F4): one source Action has one trusted run right.
        ["two Tasks of one Action name different Action rights"] = ChangeSets.Of([ChangeSets.Changed(1).WithActionRight(OneRight), ChangeSets.Changed(2).WithActionRight(AnotherRight)]),
        ["a changed and a claim-only item of one Action, one naming a right and one none"] = ChangeSets.Of([ChangeSets.Changed(1).WithActionRight(OneRight), ChangeSets.ClaimOnly(2)]),
        ["a Task claimed twice"] = ChangeSets.Of([ChangeSets.ClaimOnly(1), ChangeSets.ClaimOnly(1)]),
        ["a claim-only Task also changed"] = ChangeSets.Of([ChangeSets.ClaimOnly(1), ChangeSets.Changed(1)]),
        ["a column unchanged twice"] = ChangeSets.Of([ChangeSets.Unchanged(1), ChangeSets.Unchanged(1)]),
        ["the items of one Task disagree on its rule version"] = ChangeSets.Of([ChangeSets.Unchanged(1), ChangeSets.Unchanged(1, EngineEventColumns.FinalDueDate, version: "3")]),
        ["an unchanged Task also superseded"] = ChangeSets.Of([ChangeSets.Unchanged(1), ChangeSetItem.Superseded(ChangeSets.TaskId(1), ChangeSets.Key(1))]),
        ["an unchanged and a claim-only item of one Action, one naming a right and one none"] = ChangeSets.Of([ChangeSets.Unchanged(1).WithActionRight(OneRight), ChangeSets.ClaimOnly(2)]),
        ["a claim-only Task also superseded"] = ChangeSets.Of([ChangeSets.ClaimOnly(1), ChangeSetItem.Superseded(ChangeSets.TaskId(1), ChangeSets.Key(1))]),
    };

    [Fact(DisplayName = "411c S2 pass 2 F4: items of one Action all name its one right; two Actions may name two rights; all naming none (an earlier report) is valid")]
    public void TheItemsOfOneAction_NameOneRight_AndTwoActionsMayDiffer()
    {
        var other = new Guid("413a2000-0000-4000-8000-0000000000a2");
        ChangeSetItem OfOther(int i) =>
            ChangeSetItem.Changed(ChangeSets.TaskId(i), EventStateColumns.DueDate, new DateOnly(2027, 1, 4), new DateOnly(2027, 2, 4),
                new ChangeSetMatchKey(other, "US-PAT-OA-3MO", "member-" + i), ChangeSets.IntentFor(i), ChangeSets.NewVersion, ChangeSets.NewHash, ChangeSets.EarlierStamp,
                actionRightId: AnotherRight);

        ChangeSets.Of([ChangeSets.Changed(1).WithActionRight(OneRight), ChangeSets.ClaimOnly(2).WithActionRight(OneRight), OfOther(3)]).Problem().Should().BeNull();
        ChangeSets.Of([ChangeSets.Changed(1).WithActionRight(null), ChangeSets.ClaimOnly(2).WithActionRight(null)]).Problem().Should().BeNull();
    }

    [Fact]
    public void AClaimOnlyItem_NamesItsTaskAndNewStamp_MovesNoDate_AndIsCounted()
    {
        var set = ChangeSets.Of([ChangeSets.Changed(1), ChangeSets.ClaimOnly(2)]);

        set.Problem().Should().BeNull();
        set.ClaimOnlyCount.Should().Be(1);
        set.ChangedTaskCount.Should().Be(1, "a claim-only Task moves no date");
        var claim = set.Items.Single(i => i.Kind == ChangeSetItemKind.ClaimOnly);
        (claim.Column, claim.Before, claim.After, claim.BeforeStamp).Should().Be(((string?)null, (DateOnly?)null, (DateOnly?)null, (ChangeSetStamp?)null));
        claim.NewStamp(ChangeSets.Release).Should().Be(
            new EngineEventStamp("US-PAT-OA-3MO", ChangeSets.NewVersion, ChangeSets.Release, ChangeSets.NewHash) { EngineVersion = "engine-2", CalendarVersion = "USPTO 2027.2" },
            "D11: the full new stamp, engine and calendar versions included");
    }

    [Theory]
    [MemberData(nameof(InvalidSets))]
    public void AnInconsistentChangeSet_IsAProblem(string why) =>
        InvalidSetCases[why].Problem().Should().NotBeNull(why);

    [Fact]
    public void TheSizeLimit_Is5000Items_Inclusive()
    {
        RecalculationChangeSet.MaxItems.Should().Be(5000);
        ChangeSets.OfChanged(5000).IsTooLarge.Should().BeFalse();
        ChangeSets.OfChanged(5001).IsTooLarge.Should().BeTrue();
    }

    [Fact]
    public void ASecurePartition_CanHoldCountsOnly_NoIdNameOrValue()
    {
        // uac-r2 answer to D2 (2026-12-11): secure partitions are reported "waiting" by COUNT only. Must fire on any member that could carry an
        // id, a name or a value: every property and constructor parameter of SecureWaiting is an int.
        var properties = typeof(SecureWaiting).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(p => p.Name != "EqualityContract").ToList();
        properties.Select(p => p.Name).Should().BeEquivalentTo("Partitions", "Items");
        properties.Should().OnlyContain(p => p.PropertyType == typeof(int));
        typeof(SecureWaiting).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Should().OnlyContain(f => f.FieldType == typeof(int));

        // And no item can say it is secure: an item has no partition, family or access member, so a secure Task cannot be listed.
        typeof(ChangeSetItem).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(p => p.Name).Where(n => n != "EqualityContract")
            .Should().BeEquivalentTo("Kind", "Key", "TaskId", "Column", "Before", "After", "NewIntentId", "NewRuleVersion", "NewContentHash", "NewEngineVersion",
                "NewCalendarVersion", "BeforeStamp", "ActionRightId",
                "AnsweringActionId", "PlannedByActionId"); // task 405ad: the id of the Action whose plan gives the date; never one held as secure
        typeof(ChangeSetStamp).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(p => p.Name).Where(n => n != "EqualityContract")
            .Should().BeEquivalentTo(["RuleVersion", "ReleaseId", "ContentHash", "EngineVersion", "CalendarVersion"], "D8: the earlier stamp is ids and hashes only");
        typeof(RecalculationChangeSet).GetProperty(nameof(RecalculationChangeSet.SecureWaiting))!.PropertyType.Should().Be(typeof(SecureWaiting));
    }

    [Fact]
    public void ASecurePartition_IsNotCountedInTheNonSecureCounts()
    {
        var set = ChangeSets.Mixed() with { SecureWaiting = new SecureWaiting(3, 40) };

        set.Problem().Should().BeNull();
        set.ChangedTaskCount.Should().Be(2);
        set.CreatedCount.Should().Be(1);
        set.SupersededCount.Should().Be(1);
        set.Items.Should().HaveCount(6);
    }
}
