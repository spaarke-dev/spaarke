using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using W = Sprk.Bff.Api.Tests.Services.Rules.Recalculation.RecalculationWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Recalculation;

/// <summary>
/// Task 411c S2 (uac-r2 pass 1 F2 of ruling C): recalculation never refuses a mismatched right unless it compares the Task's own K3-checked
/// <c>sprk_engineright</c> with the right of its source Action's trusted evaluate run. A person who edits the column natively (R to X) must not
/// get a held change or a claim row stamped X. Compute leaves the Task out and counts it; apply and rollback carry the Action's right in the change
/// set and refuse on a difference, and on a set that carries none.
/// </summary>
public class RecalculationEngineRightMismatchTests
{
    private static readonly Guid EvaluationV1 = Guid.Parse("413a3000-0000-4000-8000-0000000e0001");
    private static readonly Guid RecalcRun = Guid.Parse("413a3000-0000-4000-8000-0000000f0001");
    private static readonly Guid RollbackRun = Guid.Parse("413a3000-0000-4000-8000-0000000f00b1");
    private static readonly Guid OtherRight = Guid.Parse("413a3000-0000-4000-8000-0000000000b2");

    private static readonly LocalDate Due = new(2027, 3, 1);
    private static readonly LocalDate Final = new(2027, 6, 1);
    private static readonly LocalDate NewDue = new(2027, 3, 15);
    private static readonly LocalDate NewFinal = new(2027, 6, 15);

    private static async Task<W> DocketAsync(params string[] members)
    {
        var world = new W();
        var plan = W.Plan(W.Release1, (members.Length == 0 ? ["m1"] : members).Select(m => (PlanIntent)W.TaskIntent(m, 1, Due, Final)).ToArray());
        (await world.EvaluateAsync(plan, EvaluationV1, W.Release1)).State.Should().Be(PlanExecutionState.Executed);
        return world;
    }

    /// <summary>The Task is about another right than its Action, and matches its seal (task 405h): the right's own check refuses it.</summary>
    private static void PersonSetsRight(W world, string member)
    {
        var task = world.TaskOf(member);
        task[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, OtherRight);
        task.Sealed();
    }

    private static OutcomePlan V2(params string[] members) =>
        W.Plan(W.Release2, (members.Length == 0 ? ["m1"] : members).Select(m => (PlanIntent)W.TaskIntent(m, 2, NewDue, NewFinal)).ToArray());

    private static int Recalcs(W world) => world.Creator.Creates.Count(c => c.Route.Kind == EngineRunKind.Recalculation);

    [Fact(DisplayName = "411c S2 F2 must-fire: compute leaves a Task whose engine right is not its Action's out of every item, counts it, logs the code with ids only")]
    public async Task Compute_OfATaskWhoseEngineRightIsNotItsActions_ListsNothingForIt_AndCountsIt()
    {
        var world = await DocketAsync("m1", "m2");
        var changed = world.TaskOf("m1");
        PersonSetsRight(world, "m1");

        var set = await world.ComputeAsync(RecalcRun, W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal), W.TaskIntent("m2", 2, NewDue, NewFinal)), W.Release2);

        set.Problem().Should().BeNull();
        set.Items.Should().NotContain(i => i.TaskId == changed.Id, "no item, so no held change or claim can be stamped with the person's right");
        set.Items.Select(i => i.TaskId).Distinct().Should().Equal(new Guid?[] { world.TaskOf("m2").Id }, "the Task with the Action's right is planned as before");
        set.Items.Should().OnlyContain(i => i.ActionRightId == W.Right);
        set.Items.Should().NotContain(i => i.Kind == ChangeSetItemKind.Created, "the intent is not re-created under another Task");
        set.ErrorCount.Should().Be(1);
        world.Log.Text.Should().Contain(RecalculationCodes.TaskEngineRightMismatch).And.Contain(W.Action.ToString("D"))
            .And.NotContain(OtherRight.ToString("D"), "ids of the Action only; the person's right is not logged");
    }

    [Fact(DisplayName = "411c S2 F2 must-not-fire: a Task with the Action's right is planned and the change set carries that right on every changed and claim-only item")]
    public async Task Compute_OfTasksWithTheActionsRight_CarriesTheRightOnEachItem()
    {
        var world = await DocketAsync("m1", "m2");

        var set = await world.ComputeAsync(RecalcRun, W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal), W.TaskIntent("m2", 2, Due, Final)), W.Release2);

        set.ErrorCount.Should().Be(0);
        set.Items.Select(i => i.Kind).Should().Contain([ChangeSetItemKind.Changed, ChangeSetItemKind.ClaimOnly]);
        set.Items.Should().OnlyContain(i => i.ActionRightId == W.Right);
        var read = ChangeSetReport.Read(ChangeSetReport.Write(set), RecalcRun);
        read.Should().NotBeNull();
        read!.Items.Should().BeEquivalentTo(set.Items, "the stored report carries the Action's right");
    }

    [Fact(DisplayName = "411c S2 F2 must-fire: apply writes nothing and creates nothing for a Task whose engine right changed to another since compute")]
    public async Task Apply_OfATaskWhoseEngineRightChangedSinceCompute_IsRefusedMismatch_NothingWrittenOrCreated()
    {
        var world = await DocketAsync("m1", "m2");
        var set = await world.ComputeAsync(RecalcRun, W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal), W.TaskIntent("m2", 2, Due, Final)), W.Release2);
        PersonSetsRight(world, "m1");
        PersonSetsRight(world, "m2");
        var task1 = world.TaskOf("m1").Id;
        world.PersonEdits(task1, EventStateColumns.DueDate, new DateOnly(2027, 3, 8)); // would be held, with the person's right on the held row

        var result = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().NotBeEmpty().And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == RecalculationCodes.TaskEngineRightMismatch);
        result.Claims.Should().ContainSingle("the claim-only Task m2").Which.Should()
            .Be(new RecalculationClaimOutcome(world.TaskOf("m2").Id, EngineEventCreateOutcome.Refused, null, RecalculationCodes.TaskEngineRightMismatch));
        world.Updates.Should().BeEmpty();
        Recalcs(world).Should().Be(0, "no held change and no claim row is stamped with a right a person wrote");
        world.Log.Text.Should().Contain(RecalculationCodes.TaskEngineRightMismatch);
    }

    [Fact(DisplayName = "411c S2 F2 must-fire: a change set that carries no Action right is refused for every Task (a stored report from before this fix is never trusted)")]
    public async Task Apply_OfAChangeSetWithNoActionRight_IsRefusedMismatch()
    {
        var world = await DocketAsync("m1", "m2");
        var set = await world.ComputeAsync(RecalcRun, W.Plan(W.Release2, W.TaskIntent("m1", 2, NewDue, NewFinal), W.TaskIntent("m2", 2, Due, Final)), W.Release2);
        var bare = set with { Items = set.Items.Select(i => i.WithActionRight(null)).ToList() };
        bare.Problem().Should().BeNull("an earlier report reads, and is refused at the write");

        var result = await world.Service().ApplyAsync(bare, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().NotBeEmpty().And.OnlyContain(i => i.Code == RecalculationCodes.TaskEngineRightMismatch);
        result.Claims.Should().ContainSingle().Which.Code.Should().Be(RecalculationCodes.TaskEngineRightMismatch);
        world.Updates.Should().BeEmpty();
        Recalcs(world).Should().Be(0);
    }

    [Fact(DisplayName = "411c S2 F2 must-fire: apply refuses a change set that names another Action right than the Task's own")]
    public async Task Apply_OfAChangeSetNamingAnotherActionRight_IsRefusedMismatch()
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        var other = set with { Items = set.Items.Select(i => i.WithActionRight(OtherRight)).ToList() };

        var result = await world.Service().ApplyAsync(other, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().NotBeEmpty().And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == RecalculationCodes.TaskEngineRightMismatch);
        world.Updates.Should().BeEmpty();
        Recalcs(world).Should().Be(0);
    }

    [Fact(DisplayName = "411c S2 F2 must-fire: rollback writes nothing and creates nothing for a Task whose engine right is no longer its Action's")]
    public async Task Rollback_OfATaskWhoseEngineRightChangedSinceApply_IsRefusedMismatch_NothingWrittenOrCreated()
    {
        var world = await DocketAsync();
        var task = world.TaskOf("m1");
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);
        (await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None)).Items.Should().Contain(i => i.State == RecalculationItemState.Written);
        world.PersonEdits(task.Id, EventStateColumns.DueDate, new DateOnly(2027, 3, 22)); // would be held
        PersonSetsRight(world, "m1");
        var updates = world.Updates.Count;
        var creates = world.Creator.Creates.Count;

        var result = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        result.Items.Should().NotBeEmpty().And.OnlyContain(i => i.State == RecalculationItemState.Refused && i.Code == RecalculationCodes.TaskEngineRightMismatch);
        world.Updates.Should().HaveCount(updates);
        world.Creator.Creates.Should().HaveCount(creates);
    }

    [Fact(DisplayName = "411c S2 F2 must-not-fire: with the Action's right still on the Task, apply writes and rollback restores")]
    public async Task ApplyAndRollback_OfATaskWithTheActionsRight_AreNotRefused()
    {
        var world = await DocketAsync();
        var set = await world.ComputeAsync(RecalcRun, V2(), W.Release2);

        var applied = await world.Service().ApplyAsync(set, FactCaller.ForBackgroundRun(), null, CancellationToken.None);
        var rolledBack = await world.Rollback().RollbackAsync(set, RollbackRun, FactCaller.ForBackgroundRun(), null, CancellationToken.None);

        applied.Items.Should().Contain(i => i.State == RecalculationItemState.Written).And.NotContain(i => i.Code == RecalculationCodes.TaskEngineRightMismatch);
        rolledBack.Items.Should().NotContain(i => i.Code == RecalculationCodes.TaskEngineRightMismatch);
    }

    [Fact]
    public void AnItemNamingAnEmptyActionRight_IsNotAValidItem_AndTheCodeIsListed()
    {
        ChangeSets.Changed(1).WithActionRight(Guid.Empty).Problem().Should().NotBeNull();
        ChangeSets.ClaimOnly(1).WithActionRight(Guid.Empty).Problem().Should().NotBeNull();
        ChangeSets.Changed(1).WithActionRight(W.Right).Problem().Should().BeNull();
        ChangeSets.Changed(1).WithActionRight(null).Problem().Should().BeNull("an earlier report reads; apply refuses it");
        RecalculationCodes.All.Should().Contain(RecalculationCodes.TaskEngineRightMismatch);
    }
}
