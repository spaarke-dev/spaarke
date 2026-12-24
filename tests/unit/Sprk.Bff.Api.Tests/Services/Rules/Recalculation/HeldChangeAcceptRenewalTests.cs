using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// Accepting the date a recalculation held back on a renewal period's Task (task 405n, slice 2c), in both positions of the renewal switch, and what a new
/// recalculation does to the date held before it. The person's own date on the due date of the Task of period 4 is what makes the recalculation hold its date.
/// </summary>
public sealed class HeldChangeAcceptRenewalTests
{
    private const string Member = "period:4/due";
    private const string DueDate = EventStateColumns.DueDate;

    private static readonly Guid Evaluation = Guid.Parse("405e2c01-0000-4000-8000-0000000e0001");
    private static readonly Guid Run1 = Guid.Parse("405e2c01-0000-4000-8000-0000000f0001");
    private static readonly Guid Run2 = Guid.Parse("405e2c01-0000-4000-8000-0000000f0002");
    private static readonly Guid Run3 = Guid.Parse("405e2c01-0000-4000-8000-0000000f0003");

    private static readonly LocalDate Due = new(2026, 6, 1);
    private static readonly LocalDate NewDue = new(2026, 6, 15);
    private static readonly LocalDate LaterDue = new(2026, 7, 1);
    private static readonly DateOnly Persons = new(2026, 6, 20);

    /// <summary>A world with the renewal Task, a Task of another rule, and a person's own due date on both.</summary>
    private static async Task<W> WorldAsync(bool switchedOn)
    {
        var world = new W { SwitchedOn = switchedOn };
        world.AddPeriod(4);
        (await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent(Member, 1, Due), W.TaskIntent("m1", 1, Due)), Evaluation, W.Release1))
            .State.Should().Be(PlanExecutionState.Executed);
        foreach (var member in new[] { Member, "m1" })
            world.PersonEdits(world.TaskOf(member).Id, DueDate, Persons);
        return world;
    }

    /// <summary>One recalculation that proposes <paramref name="due"/>: its set is stored and applied. The held change of <paramref name="member"/>.</summary>
    private static async Task<Guid> RecalculateAsync(W world, Guid run, LocalDate due, string member = Member, Func<RecalculationChangeSet, RecalculationChangeSet?>? stored = null)
    {
        var plan = W.Plan(W.Release2, W.TaskIntent(Member, 2, due), W.TaskIntent("m1", 2, due));
        var set = await world.ComputeAsync(run, plan, W.Release2);
        if ((stored is null ? set : stored(set)) is { } toStore)
            (await world.ChangeSets.SaveAsync(toStore)).Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        applied.RetryCode.Should().BeNull();
        var held = applied.Items.Single(i => i.TaskId == world.TaskOf(member).Id);
        held.State.Should().Be(RecalculationItemState.Held);
        world.Steps.Clear();
        world.Updates.Clear();
        return held.HeldChangeId!.Value;
    }

    private static async Task<(W World, Guid Held)> HeldAsync(
        bool switchedOn, string member = Member, Func<RecalculationChangeSet, RecalculationChangeSet?>? stored = null)
    {
        var world = await WorldAsync(switchedOn);
        return (world, await RecalculateAsync(world, Run1, NewDue, member, stored));
    }

    private static Task<FieldWriteResult> AcceptAsync(W world, Guid held, string? version = "now", string member = Member) =>
        world.Accept().AcceptAsync(held, world.TaskOf(member).Id, W.Person, version == "now" ? world.Rows[held].RowVersion : version, CancellationToken.None);

    private static void Accepted(W world, FieldWriteResult result, LocalDate due, string? note = null)
    {
        (result.Outcome, result.Code, result.Note).Should().Be((FieldWriteOutcome.Written, null, note));
        W.DateOf(world.TaskOf(Member), DueDate).Should().Be(due.ToDateOnly());
        Released(world);
    }

    private static void NothingWritten(W world, FieldWriteResult result, string code)
    {
        (result.Outcome, result.Code).Should().Be((FieldWriteOutcome.Refused, code));
        world.Updates.Should().BeEmpty();
        W.DateOf(world.TaskOf(Member), DueDate).Should().Be(Persons);
        Released(world);
    }

    private static void Released(W world) => world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(W.Right)).Should().BeFalse("the lease is given back");

    private static void OutOfDateOrNoted(W world, FieldWriteResult result, bool switchedOn)
    {
        if (switchedOn)
            NothingWritten(world, result, "rules.renewal.item_out_of_date");
        else
            Accepted(world, result, NewDue, note: "rules.renewal.item_out_of_date");
    }

    private static bool IsOpen(W world, Guid held) => EventStatusCode.IsOpenWork(world.Rows[held].GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode).Value);

    // ── The comparison ──

    [Theory(DisplayName = "405n: a held renewal date whose recalculation still holds is accepted, in order: the lease, the versions, the facts, the lease again, the write")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unchanged_IsAccepted(bool switchedOn)
    {
        var (world, held) = await HeldAsync(switchedOn);

        Accepted(world, await AcceptAsync(world, held), NewDue);

        string[] each = ["version", "facts", "lease renewed", "write"];
        world.Steps.Where(s => each.Contains(s)).Should().Equal("version", "version", "facts", "lease renewed", "write");
    }

    [Theory(DisplayName = "405n must-fire: a fact or the release changed, or the period got an outcome, since the recalculation: out of date with the renewal switch on, nothing is written and the held change stays open and is named; off, it is accepted with the note")]
    [InlineData("fact", true)]
    [InlineData("fact", false)]
    [InlineData("release", true)]
    [InlineData("release", false)]
    [InlineData("paid", true)]
    [InlineData("paid", false)]
    public async Task Changed_IsOutOfDate_OrNoted(string change, bool switchedOn)
    {
        var (world, held) = await HeldAsync(switchedOn);
        if (change == "fact")
            world.Grant = new LocalDate(2022, 9, 1);
        else if (change == "release")
            world.InForce = W.Release1;
        else
            world.AddPeriod(4, outcome: 100000001);

        var result = await AcceptAsync(world, held);

        OutOfDateOrNoted(world, result, switchedOn);
        if (!switchedOn)
            return;
        IsOpen(world, held).Should().BeTrue();
        result.Now.Should().Be(new HeldChangeNow(held, world.Rows[held].GetAttributeValue<string>(CreateTaskHandler.NameColumn), world.Rows[held].RowVersion, NewDue.ToDateOnly()));
    }

    public static TheoryData<string, bool> Sets()
    {
        var data = new TheoryData<string, bool>();
        foreach (var set in new[] { "no set (a rollback's run)", "another date", "another Task", "another field", "another Action", "nothing recorded", "an earlier planner's", "a later planner's" })
        {
            data.Add(set, true);
            data.Add(set, false);
        }

        return data;
    }

    [Theory(DisplayName = "405n must-fire: a held renewal date whose run stored no change set, or one that does not hold exactly this change or recorded no inputs, or the inputs of another planner's plan, is out of date with the renewal switch on; off, it is accepted with the note")]
    [MemberData(nameof(Sets))]
    public async Task ASetThatIsNotTheItems_IsOutOfDate_OrNoted(string kind, bool switchedOn)
    {
        (W world, Guid held) = await HeldAsync(switchedOn, stored: set => kind switch
        {
            "no set (a rollback's run)" => null,
            "nothing recorded" => set with { Origin = null, Renewals = [] },
            "an earlier planner's" or "a later planner's" => set with
            {
                Renewals = set.Renewals.Select(r => r with { Inputs = r.Inputs! with { PlannerNumber = r.Inputs.PlannerNumber + (kind == "a later planner's" ? 1 : -1) } }).ToList(),
            },
            _ => set with
            {
                Items = set.Items.Select(i => i.Key.MemberKey != Member ? i : kind switch
                {
                    "another date" => Like(i, after: LaterDue.ToDateOnly()),
                    "another Task" => Like(i, taskId: Guid.Parse("405e2c01-0000-4000-8000-0000000000e9")),
                    "another field" => Like(i, column: EngineEventColumns.FinalDueDate),
                    _ => Like(i, key: i.Key with { SourceActionId = W.OtherAction }),
                }).ToList(),
            },
        });

        OutOfDateOrNoted(world, await AcceptAsync(world, held), switchedOn);

        static ChangeSetItem Like(ChangeSetItem i, DateOnly? after = null, Guid? taskId = null, string? column = null, ChangeSetMatchKey? key = null) =>
            ChangeSetItem.Changed(taskId ?? i.TaskId!.Value, column ?? i.Column!, i.Before, after ?? i.After!.Value, key ?? i.Key, i.NewIntentId!,
                i.NewRuleVersion!, i.NewContentHash!, i.BeforeStamp!, i.NewEngineVersion, i.NewCalendarVersion, i.ActionRightId);
    }

    [Theory(DisplayName = "405n must-fire: the change set, or what is so now, cannot be read: 503 to try again with the renewal switch on, never out of date, and the next try accepts; off, it is accepted with the note")]
    [InlineData("set", true)]
    [InlineData("set", false)]
    [InlineData("facts", true)]
    [InlineData("facts", false)]
    public async Task NotReadable_IsUnavailable_OrNoted(string what, bool switchedOn)
    {
        var (world, held) = await HeldAsync(switchedOn);
        var rows = world.ChangeSets.Rows.Rows.ToList();
        if (what == "facts")
            world.BeforeFacts = () => throw new TimeoutException("throttled");
        else
            foreach (var (id, row) in rows)
                world.ChangeSets.Rows.Rows[id] = Unfinished(row);

        var first = await AcceptAsync(world, held);

        if (!switchedOn)
        {
            Accepted(world, first, NewDue, note: "rules.renewal.unavailable");
            return;
        }

        NothingWritten(world, first, "rules.renewal.unavailable");
        world.BeforeFacts = null;
        foreach (var (id, row) in rows)
            world.ChangeSets.Rows.Rows[id] = row;
        Accepted(world, await AcceptAsync(world, held), NewDue);

        static Entity Unfinished(Entity row)
        {
            // The row as the store creates it, before its report is there.
            var early = new Entity(row.LogicalName, row.Id);
            foreach (var (column, value) in row.Attributes)
                early[column] = value;
            early[ChangeSetStore.StatusColumn] = null;
            return early;
        }
    }

    [Theory(DisplayName = "405n must-fire: another run holds the right's lease: 503 in both positions of the renewal switch; no fact is read and nothing is written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeaseHeld_IsUnavailable_InBothPositions(bool switchedOn)
    {
        var (world, held) = await HeldAsync(switchedOn);
        (await world.Lease.TryAcquireAsync(RenewalRightGuard.LeaseIdOf(W.Right), null, TimeSpan.FromMinutes(5), CancellationToken.None)).Token.Should().NotBeNull();

        var result = await AcceptAsync(world, held);

        result.Code.Should().Be("rules.renewal.unavailable");
        world.Updates.Should().BeEmpty();
        world.Steps.Should().NotContain("facts");
    }

    // ── The version the person looked at, and the version of the Task ──

    [Theory(DisplayName = "405n must-fire: a held renewal date without a version is refused, and at another version refused with the new one, in both positions of the switch, before any comparison; with that version it is accepted")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheVersion_IsRequired_AndChecked(bool switchedOn)
    {
        var (world, held) = await HeldAsync(switchedOn);
        var seen = world.Rows[held].RowVersion;
        world.Edit(held, "sprk_priority", 1);

        NothingWritten(world, await AcceptAsync(world, held, version: null), "rules.renewal.version_required");
        var updated = await AcceptAsync(world, held, version: seen);

        NothingWritten(world, updated, "rules.renewal.item_updated");
        updated.Now!.Version.Should().Be(world.Rows[held].RowVersion).And.NotBe(seen);
        updated.Now.ProposedDate.Should().Be(NewDue.ToDateOnly());
        world.Steps.Should().NotContain("facts");
        Accepted(world, await AcceptAsync(world, held, updated.Now.Version), NewDue);
    }

    [Fact(DisplayName = "405n must-fire: the held change changed between its version check and the lease's read: refused with the new version, nothing written")]
    public async Task HeldChangeMovedBeforeTheLease_IsUpdated()
    {
        var (world, held) = await HeldAsync(true);
        var seen = world.Rows[held].RowVersion;
        world.Lease.Fails = (operation, _) =>
        {
            if (operation == "acquire")
                world.Edit(held, "sprk_priority", 1);
            return false;
        };

        var result = await AcceptAsync(world, held, seen);

        NothingWritten(world, result, "rules.renewal.item_updated");
        result.Now!.Version.Should().Be(world.Rows[held].RowVersion);
    }

    [Theory(DisplayName = "405n must-fire: the Task changed after its version was read under the lease: the acceptance is a conflict, never a write over the change, in both positions of the switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TaskMovedAfterTheFacts_IsAConflict(bool switchedOn)
    {
        var (world, held) = await HeldAsync(switchedOn);
        world.AfterFacts = () => world.Edit(world.TaskOf(Member).Id, "sprk_priority", 1);

        var result = await AcceptAsync(world, held);

        result.Outcome.Should().Be(FieldWriteOutcome.Conflict);
        world.Updates.Should().BeEmpty();
    }

    // ── As before ──

    [Theory(DisplayName = "405n: a held date of another rule's Task meets no lease, no comparison and no change set; a version is checked when it is given")]
    [InlineData(null, true)]
    [InlineData("1", true)]
    [InlineData("7", false)]
    public async Task AnotherHeldChange_IsAsBefore(string? version, bool accepted)
    {
        var (world, held) = await HeldAsync(true, member: "m1", stored: _ => null);
        world.Lease.Calls.Clear();
        world.Grant = new LocalDate(2022, 9, 1);

        var result = await AcceptAsync(world, held, version, "m1");

        (result.Outcome, result.Code, result.Note).Should().Be(accepted
            ? (FieldWriteOutcome.Written, (string?)null, (string?)null)
            : (FieldWriteOutcome.Refused, "rules.renewal.item_updated", null));
        world.Lease.Calls.Should().BeEmpty();
        world.Steps.Should().NotContain("facts");
    }

    [Theory(DisplayName = "405n: whether a held change is open follows its status, not the row being active")]
    [InlineData(EventStatusCode.Closed, 0, false)]
    [InlineData(EventStatusCode.Open, 1, true)]
    public async Task Open_IsTheStatus(int status, int state, bool accepted)
    {
        var (world, held) = await HeldAsync(true);
        world.Rows[held][EventStateColumns.StatusCode] = new OptionSetValue(status);
        world.Rows[held][EventStateColumns.StateCode] = new OptionSetValue(state);

        var result = await AcceptAsync(world, held);

        if (accepted)
            Accepted(world, result, NewDue);
        else
            NothingWritten(world, result, AcceptHeldChangeService.HeldChangeClosedCode);
    }

    // ── A new recalculation replaces the item ──

    private static List<Guid> OpenHeldChanges(W world, string member = Member) => world.EngineRows
        .Where(r => HeldFieldChange.TryParseKey(r.GetAttributeValue<string>(EngineEventColumns.IntentKey))?.TargetId == world.TaskOf(member).Id && IsOpen(world, r.Id))
        .Select(r => r.Id).ToList();

    [Theory(DisplayName = "405n must-fire: the way on from out of date: a new recalculation with another date replaces the held one, so there is one open item, not two, and it is accepted")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANewRecalculation_WithAnotherDate_ReplacesTheItem(bool switchedOn)
    {
        var (world, first) = await HeldAsync(switchedOn);
        world.Grant = new LocalDate(2022, 9, 1);
        if (switchedOn)
            NothingWritten(world, await AcceptAsync(world, first), "rules.renewal.item_out_of_date");

        var second = await RecalculateAsync(world, Run2, LaterDue);

        second.Should().NotBe(first);
        OpenHeldChanges(world).Should().Equal(second);
        var replaced = world.Rows[first];
        replaced.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode).Value.Should().Be(EventStatusCode.Closed);
        replaced.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome).Value.Should().Be(CompletionOutcomeChoice.Of(ContentCompletionOutcome.NotApplicable));
        EngineRowSeal.Verify(replaced, W.App).Verified.Should().NotBeNull("the closed item is still the engine's own row");
        NothingWritten(world, await AcceptAsync(world, first), AcceptHeldChangeService.HeldChangeClosedCode);
        Accepted(world, await AcceptAsync(world, second), LaterDue);
        OpenHeldChanges(world, "m1").Should().HaveCount(2, "a Task of another rule goes on as before");
    }

    [Fact(DisplayName = "405n must-fire: a new recalculation with the same date makes no second item: the one there is follows from the new run, so it can be accepted; the version seen before is refused")]
    public async Task ANewRecalculation_WithTheSameDate_RefreshesTheItem()
    {
        var (world, first) = await HeldAsync(true);
        var seen = world.Rows[first].RowVersion;
        world.Grant = new LocalDate(2022, 9, 1);
        NothingWritten(world, await AcceptAsync(world, first), "rules.renewal.item_out_of_date");

        (await RecalculateAsync(world, Run2, NewDue)).Should().Be(first);

        OpenHeldChanges(world).Should().Equal(first);
        world.Rows[first].GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(Run2.ToString("D"));
        NothingWritten(world, await AcceptAsync(world, first, seen), "rules.renewal.item_updated");
        Accepted(world, await AcceptAsync(world, first), NewDue);
    }

    [Fact(DisplayName = "405n: a date proposed again after another one replaced it is open again, and is the only one")]
    public async Task ADateProposedAgain_IsOpenAgain()
    {
        var (world, first) = await HeldAsync(true);
        var second = await RecalculateAsync(world, Run2, LaterDue);

        (await RecalculateAsync(world, Run3, NewDue)).Should().Be(first);

        OpenHeldChanges(world).Should().Equal(first);
        IsOpen(world, second).Should().BeFalse();
        world.Rows[first].GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome).Should().BeNull();
        Accepted(world, await AcceptAsync(world, first), NewDue);
    }

    [Theory(DisplayName = "405n must-fire: a held change a person changed or closed, or one that is not verified, is never written by a new recalculation")]
    [InlineData("person changed")]
    [InlineData("person closed")]
    [InlineData("not verified")]
    public async Task ReplacementLeavesAPersonsRowAlone(string kind)
    {
        var (world, first) = await HeldAsync(true);
        var row = world.Rows[first];
        if (kind == "not verified")
        {
            row[EngineEventColumns.ReleaseId] = "another-release";
        }
        else
        {
            row["modifiedby"] = new EntityReference("systemuser", W.Person);
            if (kind == "person closed")
                row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Closed);
        }

        var before = row.Attributes.ToDictionary(a => a.Key, a => a.Value);

        await RecalculateAsync(world, Run2, LaterDue);

        world.Rows[first].Attributes.ToDictionary(a => a.Key, a => a.Value).Should().Equal(before);
    }

    [Fact(DisplayName = "405n must-fire: only a recalculation's route replaces held changes; any other is refused before anything is read")]
    public async Task OnlyARecalculation_Replaces()
    {
        var writer = new EngineEventWriter(new Moq.Mock<IGenericEntityService>(Moq.MockBehavior.Strict).Object, FailClosedManualValueGuard.Instance,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EngineEventWriter>.Instance);
        var replacement = new EngineEventHeldReplacement(new EngineEventStamp(W.RuleKey, "2", W.Release2, W.Hash2), W.Action, Run1, DueDate, Run2, "text");

        foreach (var kind in Enum.GetValues<EngineRunKind>().Except([EngineRunKind.Unknown, EngineRunKind.Recalculation]))
        {
            var result = await writer.ReplaceHeldChangesAsync(new EngineRunRoute(kind, Run1), replacement, CancellationToken.None);

            (result.Outcome, result.ReasonCode).Should().Be((EngineEventWriteOutcome.Refused, "engine_write.replace_route"), "a {0} run replaces nothing", kind);
        }
    }

    [Fact(DisplayName = "405n must-fire: the older held change changes while it is replaced: nothing of the replacement is written and the run faults, so it is tried again, which completes it")]
    public async Task ReplacementConflict_IsRetried()
    {
        var (world, first) = await HeldAsync(true);
        var moved = false;
        world.BeforeBulkUpdate = () =>
        {
            if (!moved)
                world.Edit(first, "sprk_priority", 1);
            moved = true;
        };
        var set = await world.ComputeAsync(Run2, W.Plan(W.Release2, W.TaskIntent(Member, 2, LaterDue)), W.Release2);
        Func<Task> apply = () => world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        await apply.Should().ThrowAsync<InvalidOperationException>().WithMessage("rules.field.held_change_unavailable*");
        IsOpen(world, first).Should().BeTrue();
        await apply();

        OpenHeldChanges(world).Should().ContainSingle().Which.Should().NotBe(first);
    }
}
