using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Dataverse;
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
/// uac-r2 pass 1 on 413a-3 (<c>notes/task-413-design-escalation.md</c>): apply and rollback no longer trust what compute saw. Each Task is
/// re-checked when it is written: still open work (F1-1), not secure or Restricted and still carrying its matching key (F1-2), and, for a
/// rollback, still the change set's run's row (F1-3). A secure Task that errors in compute is counted waiting, never as an error (F4-1).
/// </summary>
public class RecalculationWriteTimeRecheckTests
{
    private static readonly Guid EvaluationV1 = Guid.Parse("413a3000-0000-4000-8000-0000000e1001");
    private static readonly Guid RunA = Guid.Parse("413a3000-0000-4000-8000-0000000f1001");
    private static readonly Guid RunB = Guid.Parse("413a3000-0000-4000-8000-0000000f1002");
    private static readonly Guid RollbackRun = Guid.Parse("413a3000-0000-4000-8000-0000000f10b1");
    private static readonly Guid EvaluationV2 = Guid.Parse("413a3000-0000-4000-8000-0000000e1002");

    private static readonly LocalDate Due = new(2027, 3, 1);
    private static readonly LocalDate Final = new(2027, 6, 1);
    private static readonly LocalDate NewDue = new(2027, 3, 15);
    private static readonly LocalDate NewFinal = new(2027, 6, 15);

    private static async Task<W> DocketAsync()
    {
        var world = new W();
        (await world.EvaluateAsync(W.Plan(W.Release1, W.TaskIntent("m1", 1, Due, Final)), EvaluationV1, W.Release1)).State
            .Should().Be(PlanExecutionState.Executed);
        return world;
    }

    private static OutcomePlan V2() => W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal));

    private static (DateOnly? Due, DateOnly? Final, string? Run) DatesOf(W world, Guid task) => (
        W.DateOf(world.Rows[task], EventStateColumns.DueDate), W.DateOf(world.Rows[task], EngineEventColumns.FinalDueDate),
        world.Rows[task].GetAttributeValue<string>(EngineEventColumns.RunId));

    // ── F1-1: a Task that is no longer open work is not moved by apply or by rollback ──

    public static TheoryData<string> NotOpenWork => new() { "completed", "closed", "pending confirmation" };

    private static void MakeNotOpenWork(W world, Guid task, string state)
    {
        switch (state)
        {
            case "completed":
                world.Rows[task][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
                break;
            case "closed":
                world.Rows[task][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Closed);
                break;
            default:
                world.Rows[task][EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
                break;
        }
    }

    [Theory]
    [MemberData(nameof(NotOpenWork))]
    public async Task F1_1_MustFire_ATaskThatStoppedBeingOpenWorkAfterCompute_IsNotMovedByApply(string state)
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        set.Items.Should().HaveCount(2).And.OnlyContain(i => i.Kind == ChangeSetItemKind.Changed, "the Task was open work at compute");
        MakeNotOpenWork(world, task, state);
        var before = DatesOf(world, task);

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.NotOpenWorkCode);
        world.Updates.Should().BeEmpty("nothing is written to a Task that is not open work");
        DatesOf(world, task).Should().Be(before);
    }

    [Theory]
    [MemberData(nameof(NotOpenWork))]
    public async Task F1_1_MustFire_ATaskThatStoppedBeingOpenWorkAfterApply_IsNotMovedByRollback(string state)
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        (await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Items.Should().OnlyContain(i => i.State == RecalculationItemState.Written);
        MakeNotOpenWork(world, task, state);
        var updates = world.Updates.Count;
        var before = DatesOf(world, task);

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.NotOpenWorkCode);
        world.Updates.Should().HaveCount(updates, "nothing is written to a Task that is not open work");
        DatesOf(world, task).Should().Be(before);
        before.Due.Should().Be(new DateOnly(2027, 3, 15), "the applied value stays");
    }

    // ── F1-2: a Task that became secure or Restricted after compute is written nothing; a changed matching key is refused ──

    public static TheoryData<string> SecureShapes => new()
    {
        "owned by the Secure Record owner team", "filed under a secure matter", "Restricted",
    };

    private static void MakeSecure(W world, Guid task, string shape)
    {
        switch (shape)
        {
            case "owned by the Secure Record owner team":
                world.Rows[task]["owningteam"] = new EntityReference("team", W.SecureTeam);
                break;
            case "filed under a secure matter":
                world.Rows[task]["sprk_regardingmatter"] = new EntityReference("sprk_matter", W.SecureMatter);
                break;
            default:
                world.Rows[task][InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
                break;
        }
    }

    [Theory]
    [MemberData(nameof(SecureShapes))]
    public async Task F1_2_MustFire_ATaskThatBecameSecureAfterCompute_IsWrittenNothingByApply_AllItsItemsWait(string shape)
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        set.Items.Should().HaveCount(2, "the Task was ordinary at compute");
        MakeSecure(world, task, shape);
        var rows = world.EngineRows.Count;
        var before = DatesOf(world, task);

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().HaveCount(2).And.OnlyContain(i =>
            i.State == RecalculationItemState.HeldSecureWaiting && i.Code == UpdateFieldHandler.HeldSecureWaitingCode && i.HeldChangeId == null);
        applied.Claims.Should().BeEmpty("a secure Task is not claimed, as compute treats one");
        world.Updates.Should().BeEmpty("nothing is written to the Task");
        world.EngineRows.Should().HaveCount(rows, "no held change or claim row is created");
        DatesOf(world, task).Should().Be(before);
    }

    [Theory]
    [MemberData(nameof(SecureShapes))]
    public async Task F1_2_MustFire_ATaskThatBecameSecureAfterApply_IsWrittenNothingByRollback_AllItsItemsWait(string shape)
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        MakeSecure(world, task, shape);
        var rows = world.EngineRows.Count;
        var updates = world.Updates.Count;
        var before = DatesOf(world, task);

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.Items.Should().HaveCount(2).And.OnlyContain(i =>
            i.State == RecalculationItemState.HeldSecureWaiting && i.Code == UpdateFieldHandler.HeldSecureWaitingCode);
        world.Updates.Should().HaveCount(updates, "nothing is written to the Task");
        world.EngineRows.Should().HaveCount(rows);
        DatesOf(world, task).Should().Be(before);
    }

    public static TheoryData<string> ChangedKeys => new() { "member key", "source Action" };

    private static void ChangeKey(W world, Guid task, string key)
    {
        if (key == "member key")
            world.Rows[task][EngineEventColumns.MemberKey] = "m1-renamed";
        else
            world.Rows[task][EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, W.OtherAction);
        world.Rows[task].Sealed();
    }

    [Theory]
    [MemberData(nameof(ChangedKeys))]
    public async Task F1_2_MustFire_ATaskWhoseMatchingKeyChangedAfterCompute_IsRefusedByApply(string key)
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        ChangeKey(world, task, key);
        var before = DatesOf(world, task);

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.MatchKeyChangedCode);
        applied.Claims.Should().BeEmpty("a Task refused for its key is not claimed (coordinator 2026-12-11)");
        world.Updates.Should().BeEmpty();
        DatesOf(world, task).Should().Be(before);
    }

    [Theory]
    [MemberData(nameof(ChangedKeys))]
    public async Task F1_2_MustFire_ATaskWhoseMatchingKeyChangedAfterApply_IsRefusedByRollback(string key)
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        ChangeKey(world, task, key);
        var updates = world.Updates.Count;

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.MatchKeyChangedCode);
        world.Updates.Should().HaveCount(updates);
    }

    // ── F1-3: rollback stops when a later run has taken the row ──

    [Fact]
    public async Task F1_3_MustFire_RollingBackRunA_AfterRunBMovedTheSameTask_IsRefusedSuperseded_AndWritesNothing()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;

        // Run A moves the due date (a corrected anchor); run B then moves the statutory bar.
        var runA = await world.ComputeAsync(RunA, W.Plan(W.Release1, W.TaskIntent("m1", 1, NewDue, Final)), W.Release1);
        runA.Items.Should().ContainSingle().Which.Column.Should().Be(EventStateColumns.DueDate);
        await world.Service().ApplyAsync(runA, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var runB = await world.ComputeAsync(RunB, W.Plan(W.Release1, W.TaskIntent("m1", 1, NewDue, NewFinal)), W.Release1);
        runB.Items.Should().ContainSingle().Which.Column.Should().Be(EngineEventColumns.FinalDueDate);
        await world.Service().ApplyAsync(runB, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var updates = world.Updates.Count;

        var rolledBack = await world.Rollback().RollbackAsync(runA, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.Items.Should().ContainSingle().Which.Should().Be(
            new RecalculationItemOutcome(task, EventStateColumns.DueDate, RecalculationItemState.Refused, RecalculationCodes.RollbackSuperseded));
        world.Updates.Should().HaveCount(updates, "nothing is written: run B's stamp is not replaced with run A's earlier one");
        DatesOf(world, task).Should().Be((new DateOnly(2027, 3, 15), new DateOnly(2027, 6, 15), RunB.ToString("D")));
    }

    [Fact]
    public async Task F1_3_MustFire_RollingBackASetThatWasNeverApplied_IsRefused_AndWritesNothing()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == RecalculationCodes.RollbackSuperseded);
        world.Updates.Should().BeEmpty("the evaluation's stamp is not rewritten by a rollback of a run that never wrote the Task");
        world.Rows[task].GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(EvaluationV1.ToString("D"));
    }

    [Fact]
    public async Task F1_3_Control_ARepeatedRollback_IsARepeat_NotSuperseded()
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        (await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Items
            .Should().OnlyContain(i => i.State == RecalculationItemState.Written);

        var again = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        again.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Written, "the row is this rollback's own");
    }

    // ── F4-1: a secure Task that errors in compute is counted waiting, never in the stored error count ──

    private static Guid DuplicateOf(W world, Guid task)
    {
        var source = world.Rows[task];
        var copy = new Entity(source.LogicalName, world.NextId()) { RowVersion = "1" };
        foreach (var (column, value) in source.Attributes)
            copy[column] = value;
        world.Rows[copy.Id] = copy.Sealed();
        return copy.Id;
    }

    [Fact]
    public async Task F4_1_MustFire_ASecureTaskThatErrors_AddsToSecureWaiting_NotToTheErrorCount()
    {
        var world = await DocketAsync();
        var duplicate = DuplicateOf(world, world.TaskOf("m1").Id); // two Tasks under one matching key: an error
        world.Rows[duplicate]["owningteam"] = new EntityReference("team", W.SecureTeam);

        var set = await world.ComputeAsync(RunA, V2(), W.Release2);

        set.ErrorCount.Should().Be(0, "the error is about a secure Task: the stored count must not reveal it");
        set.SecureWaiting.Should().Be(new SecureWaiting(1, 1));
        set.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task F4_1_Control_AnOrdinaryTaskThatErrors_IsCountedAsAnError()
    {
        var world = await DocketAsync();
        DuplicateOf(world, world.TaskOf("m1").Id);

        var set = await world.ComputeAsync(RunA, V2(), W.Release2);

        set.ErrorCount.Should().Be(1);
        set.SecureWaiting.Should().Be(SecureWaiting.None);
        set.Items.Should().BeEmpty();
    }

    // ── uac-r2 K3 ruling: the stamp columns are writer-only on BFF paths only, so selection also needs the intent key and the app creator ──

    [Fact]
    public async Task K3_MustFire_ATaskNativelyRePointedAtThisAction_IsNotSelected_CountedAndNeverWritten()
    {
        var world = await DocketAsync();
        await world.EvaluateAsync(W.PlanFor(W.OtherAction, W.Release1, W.TaskIntent("m7", 1, Due, Final, W.OtherAction)), EvaluationV1, W.Release1, W.OtherAction);
        var foreign = world.EngineRows.Single(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == "m7").Id;
        world.Rows[foreign][EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, W.Action); // a native PATCH

        var set = await world.ComputeAsync(RunA, W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal), W.TaskIntent("m7", 2, NewDue, NewFinal)), W.Release2);
        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        set.Items.Should().NotContain(i => i.TaskId == foreign, "its intent key is the other Action's");
        set.Items.Single(i => i.Key.MemberKey == "m7").Kind.Should().Be(ChangeSetItemKind.Created);
        set.NotSelectedCount.Should().Be(1);
        set.ErrorCount.Should().Be(1, "counted under rules.recalc.row_not_selected, never dropped silently");
        world.Log.Text.Should().Contain(RecalculationCodes.RowNotSelected);
        world.Updates.Should().NotContain(u => u.Id == foreign);
        applied.Items.Should().OnlyContain(i => i.TaskId == world.TaskOf("m1").Id, "control: the Action's own Task is still moved");
    }

    [Fact]
    public async Task K3_MustFire_ATaskAPersonCreatedWithCopiedStamps_IsNotSelected_CountedAndNeverWritten()
    {
        var world = await DocketAsync();
        var copy = DuplicateOf(world, world.TaskOf("m1").Id);
        world.Rows[copy][EngineEventColumns.MemberKey] = "m2";
        world.Rows[copy][EngineEventColumns.IntentKey] = W.TaskIntent("m2", 1, Due).IntentId; // the key the engine would derive: computable
        world.Rows[copy]["createdby"] = new EntityReference("systemuser", W.Person);
        world.Rows[copy]["modifiedby"] = new EntityReference("systemuser", W.Person);

        var set = await world.ComputeAsync(RunA, V2Of("m1", "m2"), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        set.Items.Should().NotContain(i => i.TaskId == copy);
        set.Items.Single(i => i.Key.MemberKey == "m2").Kind.Should().Be(ChangeSetItemKind.Created);
        set.NotSelectedCount.Should().Be(1);
        set.ErrorCount.Should().Be(1);
        world.Updates.Should().NotContain(u => u.Id == copy);
        set.Items.Where(i => i.Kind == ChangeSetItemKind.Changed).Should().OnlyContain(i => i.TaskId == world.TaskOf("m1").Id, "control");
    }

    [Fact]
    public async Task K3_MustFire_ATaskWhoseIntentKeyWasPatchedAfterCompute_IsRefusedByApply()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        world.Rows[task][EngineEventColumns.IntentKey] = "sha256:" + new string('c', 64);
        world.Rows[task].Sealed();

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.NotEngineTaskCode);
        applied.Claims.Should().BeEmpty("a row refused as not an engine Task is not claimed (coordinator 2026-12-11)");
        world.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task K3_ASecureRowThatIsNotSelected_IsCountedWaitingOnly()
    {
        var world = await DocketAsync();
        var copy = DuplicateOf(world, world.TaskOf("m1").Id);
        world.Rows[copy][EngineEventColumns.MemberKey] = "m2";
        world.Rows[copy]["createdby"] = new EntityReference("systemuser", W.Person);
        world.Rows[copy]["owningteam"] = new EntityReference("team", W.SecureTeam);

        var set = await world.ComputeAsync(RunA, V2(), W.Release2);

        set.NotSelectedCount.Should().Be(0);
        set.ErrorCount.Should().Be(0);
        set.SecureWaiting.Should().Be(new SecureWaiting(1, 1));
    }

    private static OutcomePlan V2Of(params string[] members) =>
        W.Plan(W.Release2, members.Select(m => (PlanIntent)W.TaskIntent(m, 2, NewDue, NewFinal)).ToArray());

    // ── Follow-up 1 (coordinator 2026-12-11): a Task refused as no longer open work at apply is still claimed, as compute claims one (D12) ──

    [Theory]
    [MemberData(nameof(NotOpenWork))]
    public async Task NotOpenWorkAtApply_MustFire_TheNewVersionIntentIsClaimed_SoTheNextEvaluateIsAlreadyApplied(string state)
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        MakeNotOpenWork(world, task, state);

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.NotOpenWorkCode);
        var claim = applied.Claims.Should().ContainSingle().Which;
        claim.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        ClaimOnlyRow.Is(world.Rows[claim.ClaimEventId!.Value].Verified(W.App)).Should().BeTrue("D7: a claim-only row, the Task itself is not touched");
        world.Updates.Should().BeEmpty();
        var rows = world.EngineRows.Count;

        var evaluated = await world.EvaluateAsync(V2(), EvaluationV2, W.Release2);

        evaluated.Intents.Should().ContainSingle().Which.State.Should().Be(nameof(IntentState.AlreadyApplied));
        world.EngineRows.Should().HaveCount(rows, "the obligation does not come back as a new Task");
    }

    // ── Follow-up 2 and the uac-r2 F1-4 ruling: rollback names what the apply held and lists the held changes it leaves open ──

    /// <summary>Docketed, computed V2, then a person moves both dates before the apply, so the apply holds every column of m1.</summary>
    private static async Task<(W World, Guid Task, RecalculationChangeSet Set, RecalculationWriteResult Applied)> AppliedAllHeldAsync()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        world.PersonEdits(task, EventStateColumns.DueDate, new DateOnly(2027, 3, 9));
        world.PersonEdits(task, EngineEventColumns.FinalDueDate, new DateOnly(2027, 6, 9));
        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        applied.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Held && i.HeldChangeId != null);
        return (world, task, set, applied);
    }

    [Fact]
    public async Task RollbackOfATaskTheApplyHeldWhole_MustFire_IsNotApplied_NotSuperseded_AndNamesTheHeldChange()
    {
        var (world, task, set, applied) = await AppliedAllHeldAsync();
        var updates = world.Updates.Count;

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.Items.Should().BeEquivalentTo(applied.Items.Select(i =>
            new RecalculationItemOutcome(task, i.Column, RecalculationItemState.Refused, RecalculationCodes.RollbackNotApplied, i.HeldChangeId)));
        world.Updates.Should().HaveCount(updates, "the run never wrote the Task, so nothing is rolled back");
        DatesOf(world, task).Should().Be((new DateOnly(2027, 3, 9), new DateOnly(2027, 6, 9), EvaluationV1.ToString("D")));
    }

    [Fact]
    public async Task Rollback_MustFire_ListsTheOpenHeldChangesTheApplyRaised()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        world.PersonEdits(task, EngineEventColumns.FinalDueDate, new DateOnly(2027, 6, 20)); // after compute: the apply holds this column only
        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var heldId = applied.Items.Single(i => i.State == RecalculationItemState.Held).HeldChangeId!.Value;

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.OpenHeldChangeIds.Should().Equal([heldId], "accepting it later would write the rolled-back value; the operator must see it");
        rolledBack.Items.Single(i => i.Column == EventStateColumns.DueDate).State.Should().Be(RecalculationItemState.Written);
    }

    [Fact]
    public async Task Rollback_Control_AClosedHeldChangeIsNotListed()
    {
        var (world, _, set, applied) = await AppliedAllHeldAsync();
        var closed = applied.Items[0].HeldChangeId!.Value;
        world.Rows[closed][EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Closed); // task 405n: the status says it, and Closed is an Active row

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.OpenHeldChangeIds.Should().Equal([applied.Items[1].HeldChangeId!.Value]);
    }

    [Fact]
    public async Task Rollback_MustFire_AHeldChangeAPersonCreated_IsNotListed_AndDoesNotMakeAnItemNotApplied()
    {
        var (world, task, set, applied) = await AppliedAllHeldAsync();
        foreach (var held in applied.Items.Select(i => i.HeldChangeId!.Value))
            world.Rows[held][RunRecorder.CreatedByColumn] = new EntityReference("systemuser", W.Person); // K3: the stamps are not field-secured

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.OpenHeldChangeIds.Should().BeEmpty();
        rolledBack.Items.Should().HaveCount(2).And.OnlyContain(i => i.Code == RecalculationCodes.RollbackSuperseded && i.HeldChangeId == null);
        DatesOf(world, task).Run.Should().Be(EvaluationV1.ToString("D"));
    }

    [Fact(DisplayName = "405h must-fire: a held change that does not match its seal is not listed as the run's")]
    public async Task Rollback_AHeldChangeThatIsNotVerified_IsNotListed()
    {
        var (world, _, set, applied) = await AppliedAllHeldAsync();
        world.Rows[applied.Items[0].HeldChangeId!.Value][EngineEventColumns.ReleaseId] = "another-release";

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.OpenHeldChangeIds.Should().Equal([applied.Items[1].HeldChangeId!.Value]);
    }

    // ── uac-r2 pass 2 on 413a-3 ──

    [Fact]
    public async Task Pass2F1_MustFire_ATaskTheBffCreatedForAPerson_IsNotSelected_CountedAndNeverWritten()
    {
        var world = await DocketAsync();
        var forPerson = DuplicateOf(world, world.TaskOf("m1").Id);
        world.Rows[forPerson][EngineEventColumns.MemberKey] = "m2";
        world.Rows[forPerson][EngineEventColumns.IntentKey] = W.TaskIntent("m2", 1, Due).IntentId;
        // createdby is the app and createdonbehalfby is empty, as for an Office quick-create; the person is in sprk_createdbyperson.
        world.Rows[forPerson][RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", W.Person);

        var set = await world.ComputeAsync(RunA, V2Of("m1", "m2"), W.Release2);
        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        set.Items.Should().NotContain(i => i.TaskId == forPerson);
        set.NotSelectedCount.Should().Be(1);
        world.Updates.Should().NotContain(u => u.Id == forPerson);
        applied.Items.Should().OnlyContain(i => i.TaskId == world.TaskOf("m1").Id, "control: the engine's own Task is still moved");
    }

    [Fact]
    public async Task Pass2F1_MustFire_ATaskMarkedCreatedForAPersonAfterCompute_IsRefusedByApply_AndNotClaimed()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        world.Rows[task][RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", W.Person);

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.NotEngineTaskCode);
        applied.Claims.Should().BeEmpty();
        world.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Pass2F1_MustFire_ATaskRePointedAndCompletedAfterCompute_IsRefusedForItsKey_AndNotClaimed()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        ChangeKey(world, task, "source Action");
        MakeNotOpenWork(world, task, "completed");

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == EngineEventWriter.MatchKeyChangedCode);
        applied.Claims.Should().BeEmpty("never a claim for an Action the row no longer belongs to");
        world.EngineRows.Should().NotContain(r => EngineRowSeal.Verify(r, W.App).Verified != null && ClaimOnlyRow.Is(r.Verified(W.App)));
    }

    [Theory]
    [MemberData(nameof(SecureShapes))]
    public async Task Pass2F4_MustFire_AnOpenHeldChangeOfATaskThatBecameSecure_IsNotListedOrCounted(string shape)
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        world.PersonEdits(task, EngineEventColumns.FinalDueDate, new DateOnly(2027, 6, 20));
        (await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Items.Should().Contain(i => i.State == RecalculationItemState.Held);
        MakeSecure(world, task, shape);

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.OpenHeldChangeIds.Should().BeEmpty("a secure Task's held change id would tell a reader the Task exists");
        rolledBack.Items.Should().OnlyContain(i => i.State == RecalculationItemState.HeldSecureWaiting);
    }

    [Theory]
    [MemberData(nameof(SecureShapes))]
    public async Task Pass2K1_MustFire_AnActionThatBecameSecureAfterCompute_IsWrittenNothingAndClaimedNothing(string shape)
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        MakeSecure(world, W.Action, shape);
        var rows = world.EngineRows.Count;

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.HeldSecureWaiting);
        applied.Claims.Should().BeEmpty();
        world.Updates.Should().BeEmpty();
        world.EngineRows.Should().HaveCount(rows);
    }

    [Theory]
    [MemberData(nameof(SecureShapes))]
    public async Task Pass2K1_MustFire_AnActionThatBecameSecureAfterApply_IsNotRolledBack(string shape)
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        MakeSecure(world, W.Action, shape);
        var updates = world.Updates.Count;

        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        rolledBack.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.HeldSecureWaiting);
        world.Updates.Should().HaveCount(updates);
    }

    [Fact]
    public async Task Pass2K1_MustFire_ATaskThatBecameSecureDuringAConflict_IsNotWrittenOnTheRetry()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        world.BeforeUpdate = id =>
        {
            world.BeforeUpdate = null;
            MakeSecure(world, id, "Restricted");
            world.Rows[id].RowVersion = "90000"; // changed under the write
        };

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().HaveCount(2).And.OnlyContain(i => i.State == RecalculationItemState.HeldSecureWaiting,
            "the retried item and every later item of the Task wait");
        world.Updates.Should().BeEmpty();
        DatesOf(world, task).Should().Be((new DateOnly(2027, 3, 1), new DateOnly(2027, 6, 1), EvaluationV1.ToString("D")));
    }

    [Fact]
    public async Task Pass2_MustFire_AClaimOnlyRowGivenAMemberKeyNatively_IsNotTakenForATask()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1").Id;
        var set = await world.ComputeAsync(RunA, V2(), W.Release2);
        MakeNotOpenWork(world, task, "completed");
        var claim = (await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Claims.Single().ClaimEventId!.Value;
        world.Rows[claim][EngineEventColumns.MemberKey] = "m1"; // a native PATCH: the claim row already carries m1's CreateTask intent key
        world.Rows[claim].Sealed();

        var again = await world.ComputeAsync(RunB, V2(), W.Release2);

        again.Items.Should().NotContain(i => i.TaskId == claim);
        again.ErrorCount.Should().Be(0, "the claim row is not a second Task for m1");
    }

    [Fact]
    public void TheNewCodes_FitTheErrorCodeColumn()
    {
        RecalculationCodes.RollbackSuperseded.Should().Be("rules.recalc.rollback_superseded");
        RecalculationCodes.RollbackNotApplied.Should().Be("rules.recalc.rollback_not_applied");
        RecalculationCodes.RowNotSelected.Should().Be("rules.recalc.row_not_selected");
        new[] { EngineEventWriter.NotOpenWorkCode, EngineEventWriter.MatchKeyChangedCode, EngineEventWriter.RunSupersededCode, EngineEventWriter.NotEngineTaskCode }
            .Should().OnlyContain(c => c.Length <= 50 && c.StartsWith("engine_write.", StringComparison.Ordinal));
    }
}
