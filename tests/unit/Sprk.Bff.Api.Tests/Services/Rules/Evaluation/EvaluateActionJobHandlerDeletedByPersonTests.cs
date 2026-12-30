using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 405an: a delivery whose Action is gone. With the mark of a person's delete it ends well and creates nothing; without one it fails as before;
/// when that cannot be told it is retried. The real handler and run recorder over the rig's rows.
/// </summary>
public sealed class EvaluateActionJobHandlerDeletedByPersonTests
{
    private static readonly Guid MarkId = RunRecorder.DeletedActionMarkIdOf(EvaluationRig.ActionId);

    /// <summary>An Action that plans a renewal period, before it is deleted.</summary>
    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload)> RigAsync()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.OfType<RaiseRenewalIntent>().Any());
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        return (rig, new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture)));
    }

    /// <summary>A person deletes the Action: it goes, and the application writes the mark.</summary>
    private static async Task DeleteAsync(EvaluationRig rig)
    {
        rig.Rows.Rows.TryRemove(EvaluationRig.ActionId, out _);
        await rig.Rows.Service.CreateAsync(RunRecorder.DeletionMarkRequest(
            new ActionDeletionMark(EvaluationRig.ActionId, null, null, [], RunRowsFake.Person, Instant.FromUtc(2026, 12, 26, 9, 0)), ofPeriod: false, EvaluationRig.TeamId).Target);
        rig.Rows.Calls.Clear();
    }

    private static void NothingCreated(EvaluationRig rig) => rig.Rows.Creates.Should().Be(0);

    [Fact(DisplayName = "405an criterion 3: the first delivery of a deleted Action's evaluation ends well, creates nothing and leaves the mark as it is")]
    public async Task ADeletedAction_EndsWell()
    {
        var (rig, payload) = await RigAsync();
        await DeleteAsync(rig);
        var mark = (string)rig.Rows.Rows[MarkId][RunRecorder.ResultColumn];

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);
        (await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Completed);

        rig.Executor.Requests.Should().BeEmpty();
        NothingCreated(rig);
        rig.Rows.Calls.Should().NotContain(c => c.StartsWith("update", StringComparison.Ordinal) || c.StartsWith("conditional", StringComparison.Ordinal));
        rig.Rows.Runs.Should().ContainSingle().Which.Id.Should().Be(MarkId);
        rig.Rows.Rows[MarkId][RunRecorder.ResultColumn].Should().Be(mark);
    }

    [Fact(DisplayName = "405an criterion 3: a redelivery whose run was left open ends it Completed, Skipped, deleted by a person; nothing is evaluated or created")]
    public async Task AnOpenRun_EndsSkipped()
    {
        var (rig, payload) = await RigAsync();
        rig.Rows.Mock.Setup(e => e.RetrieveAsync("sprk_ipright", payload.RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("dataverse"));
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        rig.StoredState(EvaluationRig.RunId(payload)).Status.Should().Be(RulesRunStatus.InProgress, "the premise");
        await DeleteAsync(rig);

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Completed);
        state.Execution.Should().Be(new RunExecution(EvaluateActionJobHandler.SkippedExecution, EvaluateActionJobHandler.ActionDeletedByPersonCode));
        state.Diagnostics.Should().ContainSingle().Which.Should().Be(new RunDiagnostic(RunDiagnostics.ActionDeletedKind, RunDiagnosticSeverity.Info));
        rig.Executor.Requests.Should().BeEmpty();
        NothingCreated(rig);
    }

    [Fact(DisplayName = "405an criterion 3: a run that had begun to execute keeps what it recorded, is not executed again, and gets a review item that names the right")]
    public async Task ABegunRun_KeepsItsExecution()
    {
        var (rig, payload) = await RigAsync();
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial",
            [new IntentOutcome("intent-1", "RaiseRenewal", "Auto", "Applied"), new IntentOutcome("intent-2", "CreateTask", "Auto", "Failed", "rules.exec.partial")]);
        await rig.RunAsync(payload);
        var begun = rig.StoredState(EvaluationRig.RunId(payload));
        RunRecorder.ExecutionBegan(begun).Should().BeTrue("the premise");
        await DeleteAsync(rig);

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        rig.Executor.Requests.Should().ContainSingle("only the first delivery executed");
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        RunRecorder.IsComplete(state.Status).Should().BeTrue();
        state.Execution.Should().BeEquivalentTo(begun.Execution);
        state.Diagnostics.Should().HaveCount((begun.Diagnostics?.Count ?? 0) + 1);
        var item = state.Diagnostics.Should().ContainSingle(d => d.Kind == "ActionDeletedWhileRunning").Subject;
        (item.Severity, item.Code).Should().Be((RunDiagnosticSeverity.Review, EvaluateActionJobHandler.ActionDeletedByPersonCode));
        item.RowIds.Should().Equal(payload.RightId);
    }

    [Fact(DisplayName = "405an: a run that was complete is left as it is")]
    public async Task ACompleteRun_IsLeft()
    {
        var (rig, payload) = await RigAsync();
        await rig.RunAsync(payload);
        var before = (string)rig.Rows.Rows[EvaluationRig.RunId(payload)][RunRecorder.ResultColumn];
        await DeleteAsync(rig);

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        rig.Rows.Rows[EvaluationRig.RunId(payload)][RunRecorder.ResultColumn].Should().Be(before);
    }

    [Theory(DisplayName = "405an criterion 3: a mark that cannot be read or trusted is retried, creates nothing and is never taken for deleted or for gone; the last delivery does not end as done")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnreadableMark_IsRetried(bool fault)
    {
        var (rig, payload) = await RigAsync();
        await DeleteAsync(rig);
        if (fault)
            rig.Rows.Mock.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, MarkId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("dataverse"));
        else
            rig.Rows.PersonWrite(MarkId, []);

        foreach (var delivery in new[] { 1, JobContract.MaxDeliveryCount })
        {
            var outcome = await rig.RunAsync(payload, delivery);
            (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Failed, EvaluateActionJobHandler.ActionDeletedUnreadableCode));
        }

        NothingCreated(rig);
        rig.Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "405an must-not-fire: without a mark, and for an Action that exists beside a mark, everything is as before")]
    public async Task WithoutAMark_AsBefore()
    {
        var (gone, payload) = await RigAsync();
        gone.Rows.Rows.TryRemove(EvaluationRig.ActionId, out _);
        (await gone.RunAsync(payload)).ErrorMessage.Should().Be("rules.action.not_found");

        var (there, second) = await RigAsync();
        var action = there.Rows.Rows[EvaluationRig.ActionId];
        await DeleteAsync(there);
        there.Rows.Rows[EvaluationRig.ActionId] = action;
        (await there.RunAsync(second)).Status.Should().Be(JobStatus.Completed);
        there.Executor.Requests.Should().ContainSingle("the mark is asked only when the Action does not exist");
    }

    [Fact(DisplayName = "405an: the codes fit sprk_errorcode (50)")]
    public void TheCodes_FitTheColumn() => EvaluateActionJobHandler.DeletedCodes.Should().OnlyContain(c => c.Length <= 50);
}
