using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>spaarke-rules-engine-r1 task 408b-2: the record of a close with a list (<c>RunRecorder.CloseChoice.cs</c>), without the close around it.</summary>
public sealed class CloseChoiceRecordTests
{
    private static async Task<(ListCloseRig Rig, StoredCloseChoice Closed)> ClosedAsync()
    {
        var rig = await ListCloseRig.CreateAsync();
        (await rig.CloseAsync(rig.TheFirst)).Value.Should().NotBeNull();
        return (rig, (await rig.Rows.Runs().ReadCloseChoiceAsync(rig.Records.Single().CloseId, CancellationToken.None)).Found!);
    }

    private static TaskChoiceEntry Entry(ListCloseRig rig, string? reason = null) => new()
    {
        RuleKey = rig.Tasks[0].Rule.RuleKey,
        RuleVersion = rig.Tasks[0].Rule.Version,
        BlockId = rig.Tasks[0].BlockId!,
        MemberKey = rig.Tasks[0].MemberKey,
        RightId = ClosureTestRig.Right.ToString("D"),
        SeenDueDate = rig.Tasks[0].DueDate!.Value,
        Reason = reason,
    };

    private static RunCloseChoice Close(ListCloseRig rig) => new()
    {
        CloseId = Guid.NewGuid(),
        TaskId = ClosureTestRig.TaskA,
        SourceActionId = ClosureTestRig.SourceAction,
        Outcome = "Completed",
        ClosedOn = "2027-01-15",
        ClosedBy = ClosureTestRig.Person,
        PlannedActionId = rig.Planned,
    };

    [Fact(DisplayName = "408b-2: a Completed record is never completed for a close again, and only how it stands can be written")]
    public async Task ACompletedRecord_IsNeverRewritten()
    {
        var (rig, closed) = await ClosedAsync();
        var runs = rig.Rows.Runs();

        FluentActions.Invoking(() => runs.CloseChoiceCompletion(closed)).Should().Throw<ArgumentException>();
        foreach (var change in new Func<RunCloseChoice, RunCloseChoice>[]
                 {
                     c => c with { ClosedOn = "2027-01-16" }, c => c with { ClosedBy = ListCloseRig.Other }, c => c with { Tasks = [] }, c => c with { TaskId = Guid.NewGuid() },
                 })
            await FluentActions.Awaiting(() => runs.WriteCloseChoiceAsync(closed, change, CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
        (await runs.WriteCloseChoiceAsync(closed, c => c with { Listed = true, Ended = "a_code" }, CancellationToken.None))!.Choice.Listed.Should().BeTrue();
    }

    [Fact(DisplayName = "408b-2: a write over a version that is not the stored one changes nothing")]
    public async Task AnOlderVersion_WritesNothing()
    {
        var (rig, closed) = await ClosedAsync();
        var runs = rig.Rows.Runs();
        (await runs.WriteCloseChoiceAsync(closed, c => c with { Tries = 1 }, CancellationToken.None)).Should().NotBeNull();

        (await runs.WriteCloseChoiceAsync(closed, c => c with { Tries = 7 }, CancellationToken.None)).Should().BeNull();

        rig.Records.Single().Tries.Should().Be(1);
    }

    [Fact(DisplayName = "408b-2: a list whose Tasks do not fit one row, or whose Action has no owner team, opens no record")]
    public async Task ARecordThatCannotBeKept_IsNotOpened()
    {
        var rig = await ListCloseRig.CreateAsync();
        var many = Enumerable.Range(0, 600).Select(i => Entry(rig) with { MemberKey = $"member-{i:D4}-{new string('m', 200)}" }).ToList();

        (await rig.Rows.Runs().OpenCloseChoiceAsync(Close(rig), ClosureTestRig.Right, Cand.Code, many, CancellationToken.None)).Outcome.Should().Be(TaskChoiceWriteOutcome.TooLarge);

        var undecided = new Mock<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>();
        undecided.Setup(o => o.ResolveOwnerAsync(It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Refused("no_team", "test"));
        var runs = new RunRecorder(rig.Rows.Dataverse.Object, undecided.Object, rig.Clock, rig.Log.For<RunRecorder>());
        (await runs.OpenCloseChoiceAsync(Close(rig), ClosureTestRig.Right, Cand.Code, [Entry(rig)], CancellationToken.None)).Outcome.Should().Be(TaskChoiceWriteOutcome.OwnerUndecided);

        rig.Rows.ConfirmRuns.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b-2: a record is no run of an Action, and no evaluation can have its pass key")]
    public async Task ARecord_IsNoRunOfAnAction()
    {
        var (rig, closed) = await ClosedAsync();

        closed.State.ActionEventId.Should().Be(Guid.Empty);
        closed.State.RunId.Should().Be(RunRecorder.CloseChoiceRunIdFor(closed.Choice.CloseId)).And.NotBe(closed.Choice.CloseId);
        EvaluateActionJobHandler.IsReservedPassKey(closed.State.PassKey!).Should().BeTrue();
    }

    [Fact(DisplayName = "405o: the id of a close record is this one for this close: scripts/rules/Save-CloseRecord.ps1 computes it too, and its tests hold the same pair")]
    public void TheIdOfARecord_IsTheOneTheScriptComputes() =>
        RunRecorder.CloseChoiceRunIdFor(new Guid("01234567-89ab-cdef-0123-456789abcdef")).Should().Be(new Guid("875955b0-602e-51ee-b5b4-1752142eab5a"));

    [Fact(DisplayName = "408b-2: the block id is the only thing of an entry that changes with the Action; a Task of an earlier block keeps that block's id")]
    public async Task OnlyTheBlockId_IsTranslated()
    {
        var (rig, closed) = await ClosedAsync();
        var left = closed.Choice.Tasks.Single();
        var action = Guid.NewGuid();

        var own = RunRecorder.OfAction(left, closed.Choice.PlannedActionId, action);
        var earlier = RunRecorder.OfAction(left with { BlockId = "an-earlier-block" }, closed.Choice.PlannedActionId, action);

        own.BlockId.Should().Be(rig.BlockOf(action, 0));
        earlier.BlockId.Should().Be("an-earlier-block");
        (earlier with { BlockId = own.BlockId }).Should().Be(own);
    }
}
