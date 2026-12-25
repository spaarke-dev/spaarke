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
using Xunit;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// What a recalculation does to the held changes of a date it decides without holding anything (task 405n, slice 2c; uac-r2 2026-12-24): the date is written, it
/// stands, or this proposal's own held change is there already and closed. Each with what must close nothing, and what the person who started it reads.
/// </summary>
public sealed class HeldChangeSettlementTests
{
    private const string Member = "period:4/due";
    private const string OtherRule = "m1";
    private const string DueDate = EventStateColumns.DueDate;
    private const string ByHand =
        "The Task's date can still be changed by hand; once it is the date the plan gives, this is no longer shown. If you may not change the Task, ask someone who may.";

    private static readonly Guid Evaluation = Guid.Parse("405e2c02-0000-4000-8000-0000000e0001");
    private static readonly Guid Run1 = Guid.Parse("405e2c02-0000-4000-8000-0000000f0001");
    private static readonly Guid Run2 = Guid.Parse("405e2c02-0000-4000-8000-0000000f0002");
    private static readonly Guid Run3 = Guid.Parse("405e2c02-0000-4000-8000-0000000f0003");
    private static readonly Guid RollbackRun = Guid.Parse("405e2c02-0000-4000-8000-0000000f0009");

    private static readonly LocalDate Due = new(2026, 6, 1);
    private static readonly LocalDate NewDue = new(2026, 6, 15);
    private static readonly LocalDate LaterDue = new(2026, 7, 1);
    private static readonly DateOnly Persons = new(2026, 6, 20);

    /// <summary>A renewal Task and a Task of another rule, each with a person's own due date over which <see cref="Run1"/> held <see cref="NewDue"/>.</summary>
    private static async Task<W> WorldAsync(bool switchedOn = true)
    {
        var world = new W { SwitchedOn = switchedOn };
        world.AddPeriod(4);
        (await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent(Member, 1, Due), W.TaskIntent(OtherRule, 1, Due)), Evaluation, W.Release1))
            .State.Should().Be(PlanExecutionState.Executed);
        HandDate(world, Persons);
        await RecalculateAsync(world, Run1, NewDue);
        Open(world).Should().ContainSingle();
        return world;
    }

    /// <summary>The due date of both Tasks becomes <paramref name="value"/> by hand. The engine's own earlier date is again the engine's (its entry still fits).</summary>
    private static void HandDate(W world, DateOnly value)
    {
        foreach (var member in new[] { Member, OtherRule })
            world.PersonEdits(world.TaskOf(member).Id, DueDate, value);
    }

    private static Task<RecalculationChangeSet> ComputeAsync(W world, Guid run, LocalDate due) =>
        world.ComputeAsync(run, W.Plan(W.Release2, W.TaskIntent(Member, 2, due), W.TaskIntent(OtherRule, 2, due)), W.Release2);

    private static async Task<RecalculationWriteResult> ApplyAsync(W world, RecalculationChangeSet set)
    {
        (await world.ChangeSets.SaveAsync(set)).Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
        var loaded = await world.ChangeSets.Store.LoadAsync(set.RunId, CancellationToken.None);
        return await ApplyOnlyAsync(world, loaded.ChangeSet!);
    }

    private static Task<RecalculationWriteResult> ApplyOnlyAsync(W world, RecalculationChangeSet set) =>
        world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

    /// <summary>One recalculation that proposes <paramref name="due"/> for both Tasks: computed, stored, read back and applied.</summary>
    private static async Task<RecalculationWriteResult> RecalculateAsync(W world, Guid run, LocalDate due) =>
        await ApplyAsync(world, await ComputeAsync(world, run, due));

    private static RecalculationItemOutcome Of(RecalculationWriteResult result, W world, string member = Member) =>
        result.Items.Single(i => i.TaskId == world.TaskOf(member).Id);

    private static bool IsOpen(Entity row) => EventStatusCode.IsOpenWork(row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode).Value);

    private static List<Guid> HeldChanges(W world, string member = Member) => world.EngineRows
        .Where(r => HeldFieldChange.TryParseKey(r.GetAttributeValue<string>(EngineEventColumns.IntentKey))?.TargetId == world.TaskOf(member).Id).Select(r => r.Id).ToList();

    private static List<Guid> Open(W world, string member = Member) => HeldChanges(world, member).Where(id => IsOpen(world.Rows[id])).ToList();

    private static Dictionary<string, object> Copy(Entity row) => row.Attributes.ToDictionary(a => a.Key, a => a.Value);

    private static void ClosedByTheEngine(Entity row, Guid run)
    {
        row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode).Value.Should().Be(EventStatusCode.Closed);
        row.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome).Value.Should().Be(CompletionOutcomeChoice.Of(ContentCompletionOutcome.NotApplicable));
        row.GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(run.ToString("D"));
        FieldProvenance.Read(row.GetAttributeValue<string>(EngineEventColumns.FieldProvenance))![EngineEventColumns.CompletionOutcome].ClosedBy.Should().Be(W.App.ToString("D"));
        EngineRowSeal.Verify(row, W.App).Verified.Should().NotBeNull("the closed item is still the engine's own row");
    }

    private static void LeaseGivenBack(W world) => world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(W.Right)).Should().BeFalse("the lease is given back");

    // ── 1. The date is written ──

    [Theory(DisplayName = "405n must-fire: a renewal date that is written closes the held change that was open for it, after the write and under the right's lease; the other rule's held change, a held Task and the held change of the other date stay as they are")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Written_ClosesTheOlderHeldChange(bool switchedOn)
    {
        var world = await WorldAsync(switchedOn);
        var older = Open(world).Single();
        var heldTask = await AddHeldTaskAsync(world);
        var otherDate = AddHeldChangeOfTheOtherDate(world);
        var before = new[] { heldTask, otherDate, Open(world, OtherRule).Single() }.ToDictionary(id => id, id => Copy(world.Rows[id]));
        HandDate(world, Due.ToDateOnly());
        var underTheLease = false;
        world.BeforeBulkUpdate = () => underTheLease = world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(W.Right));
        world.Steps.Clear();

        var applied = await RecalculateAsync(world, Run2, LaterDue);

        Of(applied, world).Should().Be(new RecalculationItemOutcome(world.TaskOf(Member).Id, DueDate, RecalculationItemState.Written));
        ClosedByTheEngine(world.Rows[older], Run2);
        Open(world).Should().Equal(otherDate);
        world.Steps.Where(s => s is "write" or "bulk write").Should().Equal(["write", "write", "bulk write"], "the other rule's date, the renewal date, then the close");
        underTheLease.Should().BeTrue();
        LeaseGivenBack(world);
        foreach (var (id, row) in before)
            Copy(world.Rows[id]).Should().Equal(row);
    }

    [Fact(DisplayName = "405n must-fire: the date is written and the older held change changes under its close: the run faults, and its next try, which finds the date written, closes it")]
    public async Task Written_ButTheCloseConflicts_IsRetried()
    {
        var world = await WorldAsync();
        var older = Open(world).Single();
        HandDate(world, Due.ToDateOnly());
        var set = await ComputeAsync(world, Run2, LaterDue);
        world.BeforeBulkUpdate = () =>
        {
            world.BeforeBulkUpdate = null;
            world.Edit(older, "sprk_priority", 1);
        };
        Func<Task> apply = () => ApplyOnlyAsync(world, set);

        await apply.Should().ThrowAsync<InvalidOperationException>().WithMessage("rules.field.held_change_unavailable*");
        (W.DateOf(world.TaskOf(Member), DueDate), Open(world).Count).Should().Be((LaterDue.ToDateOnly(), 1));
        await apply();

        Open(world).Should().BeEmpty();
    }

    [Theory(DisplayName = "405n must-fire: a renewal date that is refused, not available, still changing, or whose write is not confirmed closes no held change")]
    [InlineData("a fact changed", nameof(RecalculationItemState.Refused))]
    [InlineData("the Task was closed", nameof(RecalculationItemState.Refused))]
    [InlineData("the Task is gone", nameof(RecalculationItemState.HeldSecureWaiting))]
    [InlineData("the facts cannot be read", nameof(RecalculationItemState.Unavailable))]
    [InlineData("the lease is another run's", nameof(RecalculationItemState.Unavailable))]
    [InlineData("the Task keeps changing", nameof(RecalculationItemState.Conflict))]
    [InlineData("the write faults", null)]
    public async Task NotWritten_ClosesNothing(string how, string? state)
    {
        var world = await WorldAsync();
        var older = Open(world).Single();
        HandDate(world, Due.ToDateOnly());
        var set = await ComputeAsync(world, Run2, LaterDue);
        var task = world.TaskOf(Member);
        switch (how)
        {
            case "a fact changed":
                world.Grant = new LocalDate(2022, 9, 1);
                break;
            case "the Task was closed":
                world.Edit(task.Id, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed));
                break;
            case "the Task is gone":
                world.Rows.Remove(task.Id);
                break;
            case "the facts cannot be read":
                world.BeforeFacts = () => throw new TimeoutException("throttled");
                break;
            case "the lease is another run's":
                (await world.Lease.TryAcquireAsync(RenewalRightGuard.LeaseIdOf(W.Right), null, TimeSpan.FromMinutes(5), CancellationToken.None)).Token.Should().NotBeNull();
                break;
            case "the Task keeps changing":
                world.BeforeUpdate = id => world.Edit(id, "sprk_priority", 1);
                break;
            default:
                world.BeforeUpdate = _ => throw new TimeoutException("no answer to the write");
                break;
        }

        Func<Task<RecalculationWriteResult>> apply = () => ApplyOnlyAsync(world, set);
        if (state is null)
            await apply.Should().ThrowAsync<TimeoutException>();
        else
            (await apply()).Items.Single(i => i.TaskId == task.Id).State.ToString().Should().Be(state);

        IsOpen(world.Rows[older]).Should().BeTrue();
        world.Steps.Should().NotContain("bulk write");
    }

    // ── 1. The date stands ──

    [Theory(DisplayName = "405n must-fire: a renewal date the plan leaves as it is, on facts that were read, closes the held change that was open for it, under the right's lease; nothing is written to the Task")]
    [InlineData(true, false, null)]
    [InlineData(false, false, null)]
    [InlineData(false, true, "rules.exec.renewal_superseded")]
    public async Task Unchanged_ClosesTheOlderHeldChange(bool switchedOn, bool factChanged, string? note)
    {
        var world = await WorldAsync(switchedOn);
        var older = Open(world).Single();
        HandDate(world, NewDue.ToDateOnly());
        var set = await ComputeAsync(world, Run2, NewDue);
        set.Items.Where(i => i.Kind == ChangeSetItemKind.Unchanged).Should().ContainSingle("the other rule's date is only counted")
            .Which.Should().Match<ChangeSetItem>(i => i.TaskId == world.TaskOf(Member).Id && i.Column == DueDate && i.After == NewDue.ToDateOnly());
        if (factChanged)
            world.Grant = new LocalDate(2022, 9, 1);
        var task = Copy(world.TaskOf(Member));
        var underTheLease = false;
        world.BeforeBulkUpdate = () => underTheLease = world.Lease.IsHeld(RenewalRightGuard.LeaseIdOf(W.Right));
        world.Steps.Clear();

        var applied = await ApplyAsync(world, set);

        Of(applied, world).Should().Be(new RecalculationItemOutcome(world.TaskOf(Member).Id, DueDate, RecalculationItemState.Unchanged) { Note = note });
        ClosedByTheEngine(world.Rows[older], Run2);
        Open(world).Should().BeEmpty();
        Open(world, OtherRule).Should().ContainSingle();
        Copy(world.TaskOf(Member)).Should().Equal(task);
        world.Steps.Where(s => s is "version" or "facts" or "lease renewed" or "write" or "bulk write").Should().Equal("version", "facts", "lease renewed", "bulk write");
        underTheLease.Should().BeTrue();
        LeaseGivenBack(world);
    }

    [Theory(DisplayName = "405n must-fire: a renewal date that stands closes no held change when the facts could not be read, whichever way the renewal switch stands, or when anything else refuses it")]
    [InlineData("the facts cannot be read", true, nameof(RecalculationItemState.Unavailable), "rules.exec.renewal_inputs_unavailable", null)]
    [InlineData("the facts cannot be read", false, nameof(RecalculationItemState.Unchanged), null, "rules.exec.renewal_inputs_unavailable")]
    [InlineData("a fact changed", true, nameof(RecalculationItemState.Refused), "rules.exec.renewal_superseded", null)]
    [InlineData("the date changed", true, nameof(RecalculationItemState.Refused), EngineEventWriter.ChangedSinceCode, null)]
    [InlineData("the date changed", false, nameof(RecalculationItemState.Refused), EngineEventWriter.ChangedSinceCode, null)]
    [InlineData("the Task was closed", true, nameof(RecalculationItemState.Refused), EngineEventWriter.NotOpenWorkCode, null)]
    [InlineData("the Task became secure", true, nameof(RecalculationItemState.HeldSecureWaiting), UpdateFieldHandler.HeldSecureWaitingCode, null)]
    public async Task Unchanged_ButNotDecided_ClosesNothing(string how, bool switchedOn, string state, string? code, string? note)
    {
        var world = await WorldAsync(switchedOn);
        var older = Open(world).Single();
        HandDate(world, NewDue.ToDateOnly());
        var set = await ComputeAsync(world, Run2, NewDue);
        var task = world.TaskOf(Member);
        switch (how)
        {
            case "the facts cannot be read":
                world.BeforeFacts = () => throw new TimeoutException("throttled");
                break;
            case "a fact changed":
                world.Grant = new LocalDate(2022, 9, 1);
                break;
            case "the date changed":
                world.PersonEdits(task.Id, DueDate, Persons);
                break;
            case "the Task was closed":
                world.Edit(task.Id, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed));
                break;
            default:
                world.Edit(task.Id, "sprk_regardingmatter", new EntityReference("sprk_matter", W.SecureMatter));
                break;
        }

        var applied = await ApplyOnlyAsync(world, set);

        var outcome = Of(applied, world);
        (outcome.State.ToString(), outcome.Code, outcome.Note).Should().Be((state, code, note));
        applied.RetryCode.Should().Be(state == nameof(RecalculationItemState.Unavailable) ? code : null);
        HeldChanges(world).Should().Equal([older], "none is raised either");
        IsOpen(world.Rows[older]).Should().BeTrue();
        world.Steps.Should().NotContain("bulk write");
    }

    [Fact(DisplayName = "405n: an unchanged renewal date is listed only when a held change of exactly that date is open; the counts stay what they were, and a secure Task's is neither listed nor counted as waiting")]
    public async Task Unchanged_IsListed_OnlyWithAnOpenHeldChange()
    {
        var world = await WorldAsync();
        HandDate(world, NewDue.ToDateOnly());
        await RecalculateAsync(world, Run2, NewDue);

        var none = await ComputeAsync(world, Run3, NewDue);
        AddHeldChangeOfTheOtherDate(world);
        var otherDateOnly = await ComputeAsync(world, Run3, NewDue);
        AddHeldChange(world, DueDate);
        var listed = await ComputeAsync(world, Run3, NewDue);
        world.Edit(world.TaskOf(Member).Id, "sprk_regardingmatter", new EntityReference("sprk_matter", W.SecureMatter));
        var secure = await ComputeAsync(world, Run3, NewDue);

        none.Items.Should().BeEmpty();
        otherDateOnly.Items.Should().BeEmpty("the plan gives the Task no final date");
        (listed.Items.Single().Kind, listed.Items.Single().Column).Should().Be((ChangeSetItemKind.Unchanged, DueDate));
        listed.Renewals.Should().ContainSingle("the date can be compared with the facts of now");
        (none.UnchangedCount, listed.UnchangedCount, listed.ChangedTaskCount, listed.ClaimOnlyCount).Should().Be((2, 2, 0, 0));
        (secure.Items.Count, secure.UnchangedCount, secure.SecureWaiting).Should().Be((0, 1, SecureWaiting.None));
    }

    [Theory(DisplayName = "405n must-fire: a rollback and its preview close no held change, whether they restore the date or only pass over a date that stood")]
    [InlineData("rollback", LaterDueText)]
    [InlineData("preview", LaterDueText)]
    [InlineData("rollback", NewDueText)]
    [InlineData("preview", NewDueText)]
    public async Task RollbackAndPreview_CloseNothing(string kind, string date)
    {
        var world = await WorldAsync();
        var moves = date == LaterDueText;
        HandDate(world, (moves ? Due : NewDue).ToDateOnly());
        var set = await ComputeAsync(world, Run2, moves ? LaterDue : NewDue);
        await ApplyOnlyAsync(world, set);
        Open(world).Should().BeEmpty();
        var open = AddHeldChange(world, DueDate);
        world.InForce = W.Release1;
        world.Steps.Clear();

        var result = kind == "rollback"
            ? await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None)
            : await world.Rollback().PreviewAsync(set, FactCaller.ForBackgroundRun(), CancellationToken.None);

        result.Items.Where(i => i.TaskId == world.TaskOf(Member).Id).Select(i => i.State).Should().Equal(
            !moves ? [] : kind == "rollback" ? [RecalculationItemState.Written] : [RecalculationItemState.WouldBeWritten]);
        Open(world).Should().Equal(open);
        world.Steps.Should().NotContain("bulk write");
    }

    private const string LaterDueText = "the date moved";
    private const string NewDueText = "the date stood";

    // ── 2. The proposal's own held change is there already, and closed ──

    public static TheoryData<string, string, string, string> SettledByPerson()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var member in new[] { Member, OtherRule })
        {
            data.Add(member, "accepted, then completed", "rules.field.held_accepted_before", "A person accepted this date change before and its item is closed, so it was not proposed again. ");
            data.Add(member, "cancelled", "rules.field.held_declined_before", "A person declined this date change before, so it was not proposed again. ");
            data.Add(member, "not applicable", "rules.field.held_declined_before", "A person declined this date change before, so it was not proposed again. ");
            data.Add(member, "completed by a person", "rules.field.held_closed_before", "A person closed the item of this date change before, so it was not proposed again. ");
            data.Add(member, "completed through the application", "rules.field.held_closed_unclear", "The item of this date change is closed and does not show who closed it, so it was not proposed again. ");
        }

        return data;
    }

    [Theory(DisplayName = "405n must-fire: a date whose own held change is closed for good is not held: the item says which held change it is, how it was closed as far as the row shows it, both dates, and that the date can be changed by hand; the item stays closed")]
    [MemberData(nameof(SettledByPerson))]
    public async Task Settled_IsNotHeld_AndSaysHow(string member, string how, string code, string text)
    {
        var world = await WorldAsync();
        var first = Open(world, member).Single();
        await SettleAsync(world, member, first, how);
        await RecalculateAsync(world, Run2, LaterDue); // another date is held meanwhile
        var older = Open(world, member).Single();
        var before = Copy(world.Rows[first]);

        var applied = await RecalculateAsync(world, Run3, NewDue);

        var outcome = Of(applied, world, member);
        (outcome.State, outcome.Code, outcome.HeldChangeId).Should().Be((RecalculationItemState.HeldChangeClosed, code, first));
        (outcome.DateNow, outcome.DatePlanned).Should().Be((Persons, NewDue.ToDateOnly()));
        outcome.Text.Should().Be(text + "Compare the Task's date now with the date the plan gives. " + ByHand).And.NotContain("replace").And.NotContain("Missed");
        applied.RetryCode.Should().BeNull();
        applied.Claims.Any(c => c.TaskId == world.TaskOf(member).Id).Should().Be(member != Member, "the run decided the Task; a renewal period's Task needs no claim (slice 2g)");
        Copy(world.Rows[first]).Should().Equal(before);
        HeldChanges(world, member).Should().BeEquivalentTo([first, older], "no other is raised");
        W.DateOf(world.TaskOf(member), DueDate).Should().Be(Persons);
        if (member == Member)
            ClosedByTheEngine(world.Rows[older], Run3);
        else
            IsOpen(world.Rows[older]).Should().BeTrue("the held changes of other rules go on as before");
        world.Log.Text.Should().NotContain("2026-06").And.NotContain("2026-07");
    }

    [Fact(DisplayName = "405n must-fire: a held change a recalculation replaced and a person wrote afterwards is neither opened again nor said to be settled by a person")]
    public async Task ReplacedThenWrittenByAPerson_IsUnclear()
    {
        var world = await WorldAsync();
        var first = Open(world).Single();
        await RecalculateAsync(world, Run2, LaterDue);
        world.Edit(first, "modifiedby", new EntityReference("systemuser", W.Person));

        var outcome = Of(await RecalculateAsync(world, Run3, NewDue), world);

        (outcome.State, outcome.Code, outcome.HeldChangeId).Should().Be((RecalculationItemState.HeldChangeClosed, "rules.field.held_closed_unclear", first));
        Open(world).Should().BeEmpty();
    }

    [Theory(DisplayName = "405n must-fire: a held change that cannot be verified, open or closed by a person, is refused with its own code and never named; both dates and the text are there, and no held change is closed")]
    [InlineData(Member, false)]
    [InlineData(Member, true)]
    [InlineData(OtherRule, false)]
    [InlineData(OtherRule, true)]
    public async Task NotVerified_IsItsOwnCode(string member, bool closed)
    {
        var world = await WorldAsync();
        var first = Open(world, member).Single();
        if (closed)
            await SettleAsync(world, member, first, "completed by a person");
        world.Edit(first, EngineEventColumns.ReleaseId, "another-release");
        await RecalculateAsync(world, Run2, LaterDue);
        var open = Open(world, member);

        var outcome = Of(await RecalculateAsync(world, Run3, NewDue), world, member);

        (outcome.State, outcome.Code, outcome.HeldChangeId).Should().Be((RecalculationItemState.Refused, ExecutorCodes.ClaimHolderUnverified, null));
        (outcome.DateNow, outcome.DatePlanned).Should().Be((Persons, NewDue.ToDateOnly()));
        outcome.Text.Should().StartWith("The item of this date change could not be verified, so it is not used").And.EndWith(ByHand);
        Open(world, member).Should().Equal(open);
    }

    [Fact(DisplayName = "405n must-fire: the held change stops being verified after it was found: its state is judged from the read it is decided on")]
    public async Task NoLongerVerified_WhenItsStateIsRead_IsItsOwnCode()
    {
        var world = await WorldAsync();
        var first = Open(world).Single();
        world.Creator.ClaimFound = id =>
        {
            if (id == first)
                world.Edit(first, EngineEventColumns.ReleaseId, "another-release");
        };

        var outcome = Of(await RecalculateAsync(world, Run3, NewDue), world);

        (outcome.State, outcome.Code, outcome.HeldChangeId, outcome.DateNow).Should().Be((RecalculationItemState.Refused, ExecutorCodes.ClaimHolderUnverified, null, Persons));
    }

    [Fact(DisplayName = "405n must-fire: the held change is gone after it was found: the run faults, and its next try raises it")]
    public async Task GoneAfterItWasFound_IsRetried()
    {
        var world = await WorldAsync();
        var first = Open(world).Single();
        var set = await ComputeAsync(world, Run3, NewDue);
        world.Creator.ClaimFound = id =>
        {
            if (id == first)
                world.Rows.Remove(first);
        };
        Func<Task<RecalculationWriteResult>> apply = () => ApplyOnlyAsync(world, set);

        await apply.Should().ThrowAsync<InvalidOperationException>().WithMessage("rules.field.held_change_unavailable*");
        var outcome = Of(await apply(), world);

        outcome.State.Should().Be(RecalculationItemState.Held);
        Open(world).Should().Equal(outcome.HeldChangeId!.Value).And.NotContain(first);
    }

    [Fact(DisplayName = "405n must-fire: only a renewal date opens a replaced held change again: one of another rule stays closed and is not said to be held or settled by a person")]
    public async Task ReplacedOfAnotherRule_IsUnclear()
    {
        var world = await WorldAsync();
        var first = Open(world, OtherRule).Single();
        (await world.Writer().ReplaceHeldChangesAsync(new EngineRunRoute(EngineRunKind.Recalculation, Run2), Replacement(world.TaskOf(OtherRule).Id), CancellationToken.None))
            .Outcome.Should().Be(EngineEventWriteOutcome.Written);
        ClosedByTheEngine(world.Rows[first], Run2);

        var outcome = Of(await RecalculateAsync(world, Run3, NewDue), world, OtherRule);

        (outcome.State, outcome.Code, outcome.HeldChangeId).Should().Be((RecalculationItemState.HeldChangeClosed, "rules.field.held_closed_unclear", first));
        IsOpen(world.Rows[first]).Should().BeFalse();
    }

    [Fact(DisplayName = "405n must-fire: a replacement with a kept item names its text, one without names none; anything else is refused before anything is read")]
    public async Task AReplacementNamesTheTextOfItsKeptItem_AndNothingElse()
    {
        var writer = new EngineEventWriter(new Moq.Mock<IGenericEntityService>(Moq.MockBehavior.Strict).Object, FailClosedManualValueGuard.Instance,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EngineEventWriter>.Instance);
        var none = Replacement(Guid.NewGuid());

        foreach (var wrong in new[] { none with { Description = "text" }, none with { KeptId = Run1 }, none with { KeptId = Guid.Empty, Description = "text" } })
        {
            (await writer.ReplaceHeldChangesAsync(new EngineRunRoute(EngineRunKind.Recalculation, Run1), wrong, CancellationToken.None))
                .Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        }
    }

    private static EngineEventHeldReplacement Replacement(Guid target) =>
        new(new EngineEventStamp(W.RuleKey, "2", W.Release2, W.Hash2), W.Action, target, DueDate);

    [Theory(DisplayName = "405n (must not fire): a held change that is open is held as before, also when a person changed it; a replaced one of a renewal Task is opened again")]
    [InlineData("open")]
    [InlineData("open, changed by a person")]
    [InlineData("replaced")]
    public async Task StillOpen_IsHeld(string how)
    {
        var world = await WorldAsync();
        var first = Open(world).Single();
        if (how == "replaced")
            await RecalculateAsync(world, Run2, LaterDue);
        else if (how != "open")
            world.Edit(first, "modifiedby", new EntityReference("systemuser", W.Person));

        var outcome = Of(await RecalculateAsync(world, Run3, NewDue), world);

        (outcome.State, outcome.HeldChangeId, outcome.Text, outcome.DateNow).Should().Be((RecalculationItemState.Held, first, null, null));
        Open(world).Should().Equal(first);
    }

    /// <summary>Settles <paramref name="held"/> as <paramref name="how"/> says; the Task has the person's own date afterwards.</summary>
    private static async Task SettleAsync(W world, string member, Guid held, string how)
    {
        void Close(int status, bool byPerson, ContentCompletionOutcome? outcome = null)
        {
            world.Edit(held, EventStateColumns.StatusCode, new OptionSetValue(status));
            world.Edit(held, "modifiedby", new EntityReference("systemuser", byPerson ? W.Person : W.App));
            if (outcome is { } value)
                world.Edit(held, EngineEventColumns.CompletionOutcome, new OptionSetValue(CompletionOutcomeChoice.Of(value)));
        }

        switch (how)
        {
            case "accepted, then completed":
                (await world.Accept().AcceptAsync(held, world.TaskOf(member).Id, W.Person, world.Rows[held].RowVersion, CancellationToken.None))
                    .Outcome.Should().Be(FieldWriteOutcome.Written);
                Close(EventStatusCode.Completed, byPerson: false); // the complete route writes as the application
                world.PersonEdits(world.TaskOf(member).Id, DueDate, Persons);
                break;
            case "cancelled":
                Close(EventStatusCode.Cancelled, byPerson: true);
                break;
            case "not applicable":
                Close(EventStatusCode.Closed, byPerson: true, ContentCompletionOutcome.NotApplicable);
                break;
            case "completed by a person":
                Close(EventStatusCode.Completed, byPerson: true);
                break;
            default:
                Close(EventStatusCode.Completed, byPerson: false);
                break;
        }
    }

    // ── Rows beside the held change ──

    /// <summary>A held TASK of the same Action, as the executor makes it: a period's Task that waits for a person's confirmation.</summary>
    private static async Task<Guid> AddHeldTaskAsync(W world)
    {
        world.AddPeriod(5);
        var known = world.Rows.Keys.ToHashSet();
        var intent = W.TaskIntent("period:5/due", 1, Due.PlusYears(1)) with { Gate = ContentGate.Confirm };
        await world.EvaluateAsync(W.Plan(W.Release1, intent), Guid.Parse("405e2c02-0000-4000-8000-0000000e0002"), W.Release1);
        var row = world.Rows.Values.Single(r => !known.Contains(r.Id));
        row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState).Value.Should().Be((int)EngineConfirmationState.Pending);
        IsOpen(row).Should().BeTrue();
        return row.Id;
    }

    private static Guid AddHeldChangeOfTheOtherDate(W world) => AddHeldChange(world, EngineEventColumns.FinalDueDate);

    /// <summary>An open held change of <paramref name="column"/> of the renewal Task, from an earlier recalculation.</summary>
    private static Guid AddHeldChange(W world, string column)
    {
        var raised = new HeldFieldChange(world.Creator, Microsoft.Extensions.Logging.Abstractions.NullLogger<HeldFieldChange>.Instance)
            .RaiseAsync(new EngineRunRoute(EngineRunKind.Recalculation, Run1), new HeldFieldChangeRequest(
                W.Action, W.Right, new EngineEventStamp(W.RuleKey, "2", W.Release2, W.Hash2), world.TaskOf(Member).Id, column, null, new DateOnly(2027, 1, 4), null),
                CancellationToken.None).GetAwaiter().GetResult();
        raised.Outcome.Should().Be(HeldFieldChangeOutcome.Raised);
        return raised.HeldChangeId!.Value;
    }
}
