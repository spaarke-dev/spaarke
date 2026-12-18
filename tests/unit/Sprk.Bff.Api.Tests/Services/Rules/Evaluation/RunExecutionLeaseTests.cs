using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// #4382 (uac-r2 access review): one execution start per run. <see cref="RunRecorder.NoteExecutionStartedAsync"/> refuses a run whose STORED
/// state shows execution began (the marker, or any execution result but "nothing to execute"), under the same row-version guard as its write,
/// so a second live delivery that evaluated before the first one wrote its marker never overwrites that plan and never executes. A delivery
/// that resumes the stored plan itself is still written.
/// </summary>
public class RunExecutionLeaseTests
{
    private const string LaterRelease = "docketing/us/2027.Q2-draft";
    private static readonly string StoredHash = "sha256:" + new string('a', 64);
    private static readonly string OtherHash = "sha256:" + new string('b', 64);

    /// <summary>A run row created InProgress by the recorder, then (optionally) the stored state <paramref name="shape"/> sets, as another delivery wrote it.</summary>
    private static async Task<(EvaluationRig Rig, RunRecorder Recorder, Guid RunId)> OpenRunAsync(Action<RulesRunState>? shape = null)
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf("patent-us-continuation"));
        var runId = EvaluationRig.RunId(payload);
        var recorder = rig.Recorder;
        await recorder.StartAsync(new RulesRunState { RunId = runId, ActionEventId = payload.ActionEventId, RightId = payload.RightId, PassKey = "evaluate" }, "c", CancellationToken.None);
        if (shape is not null)
        {
            var stored = rig.StoredState(runId);
            stored.PlanHash = StoredHash;
            shape(stored);
            rig.Rows.ForeignWrite(runId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = stored.Serialize() });
        }

        return (rig, recorder, runId);
    }

    /// <summary>This delivery's state as it goes to the executor: its plan hash and the execution-started marker.</summary>
    private static RulesRunState Starting(EvaluationRig rig, Guid runId, string planHash)
    {
        var state = rig.StoredState(runId);
        state.PlanHash = planHash;
        state.Execution = new RunExecution(EvaluateActionJobHandler.ExecutionStarted);
        return state;
    }

    private static (string Result, long Version) RowOf(EvaluationRig rig, Guid runId) =>
        (rig.Rows.Rows[runId].GetAttributeValue<string>(RunRecorder.ResultColumn), rig.Rows.Versions[runId]);

    // ── Recorder ──

    [Theory(DisplayName = "#4382 must-fire: a stored InProgress run whose execution began (the marker, or any executed result) refuses a second execution start; nothing is written")]
    [InlineData(EvaluateActionJobHandler.ExecutionStarted)]
    [InlineData(nameof(PlanExecutionState.Executed))]
    [InlineData(nameof(PlanExecutionState.Failed))]
    [InlineData(nameof(PlanExecutionState.NotExecuted))]
    public async Task Execution_start_on_a_run_whose_execution_began_is_superseded(string storedExecution)
    {
        var (rig, recorder, runId) = await OpenRunAsync(s => s.Execution = new RunExecution(storedExecution));
        var before = RowOf(rig, runId);

        var outcome = await recorder.NoteExecutionStartedAsync(Starting(rig, runId, OtherHash), resumesStoredPlan: false, CancellationToken.None);

        outcome.Should().Be(RunWriteOutcome.Superseded);
        RowOf(rig, runId).Should().Be(before, "nothing is written: the stored plan stays the executing delivery's");
        rig.StoredState(runId).Status.Should().Be(RulesRunStatus.InProgress);
    }

    [Theory(DisplayName = "#4382 must-fire: a first execution start of the SAME plan is refused too (only a delivery that resumes the stored plan may write over a started run)")]
    [InlineData(EvaluateActionJobHandler.ExecutionStarted)]
    [InlineData(nameof(PlanExecutionState.Failed))]
    public async Task Execution_start_of_the_same_plan_without_resuming_is_superseded(string storedExecution)
    {
        var (rig, recorder, runId) = await OpenRunAsync(s => s.Execution = new RunExecution(storedExecution));
        var before = RowOf(rig, runId);

        (await recorder.NoteExecutionStartedAsync(Starting(rig, runId, StoredHash), resumesStoredPlan: false, CancellationToken.None))
            .Should().Be(RunWriteOutcome.Superseded);

        RowOf(rig, runId).Should().Be(before);
    }

    [Theory(DisplayName = "#4382 must-not-fire: a stored InProgress run with no execution, or with nothing to execute, takes the execution start")]
    [InlineData(null)]
    [InlineData(EvaluateActionJobHandler.NothingToExecute)]
    public async Task Execution_start_on_a_run_whose_execution_has_not_begun_is_written(string? storedExecution)
    {
        var (rig, recorder, runId) = await OpenRunAsync(s => s.Execution = storedExecution is null ? null : new RunExecution(storedExecution));

        var outcome = await recorder.NoteExecutionStartedAsync(Starting(rig, runId, OtherHash), resumesStoredPlan: false, CancellationToken.None);

        outcome.Should().Be(RunWriteOutcome.Written);
        var stored = rig.StoredState(runId);
        stored.PlanHash.Should().Be(OtherHash);
        stored.Execution!.State.Should().Be(EvaluateActionJobHandler.ExecutionStarted);
    }

    [Theory(DisplayName = "#4382 must-not-fire: a delivery that resumes the stored plan of a started run is written (a redelivery after a crash or a failed execution)")]
    [InlineData(EvaluateActionJobHandler.ExecutionStarted)]
    [InlineData(nameof(PlanExecutionState.Failed))]
    public async Task Resuming_the_stored_plan_is_written(string storedExecution)
    {
        var (rig, recorder, runId) = await OpenRunAsync(s => s.Execution = new RunExecution(storedExecution));

        (await recorder.NoteExecutionStartedAsync(Starting(rig, runId, StoredHash), resumesStoredPlan: true, CancellationToken.None))
            .Should().Be(RunWriteOutcome.Written);

        rig.StoredState(runId).Execution!.State.Should().Be(EvaluateActionJobHandler.ExecutionStarted);
    }

    [Fact(DisplayName = "#4382 must-fire: a resume whose plan is not the stored plan is refused; nothing is written")]
    public async Task Resuming_another_plan_than_the_stored_one_is_superseded()
    {
        var (rig, recorder, runId) = await OpenRunAsync(s => s.Execution = new RunExecution(EvaluateActionJobHandler.ExecutionStarted));
        var before = RowOf(rig, runId);

        (await recorder.NoteExecutionStartedAsync(Starting(rig, runId, OtherHash), resumesStoredPlan: true, CancellationToken.None))
            .Should().Be(RunWriteOutcome.Superseded);

        RowOf(rig, runId).Should().Be(before);
    }

    [Fact(DisplayName = "#4382 must-fire (fail closed): a stored result that does not read as a run refuses the execution start; nothing is written")]
    public async Task Execution_start_on_an_unreadable_stored_result_is_superseded()
    {
        var (rig, recorder, runId) = await OpenRunAsync();
        var starting = Starting(rig, runId, OtherHash);
        rig.Rows.ForeignWrite(runId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = "{\"schema\":\"not-a-run\"}" });
        var before = RowOf(rig, runId);

        (await recorder.NoteExecutionStartedAsync(starting, resumesStoredPlan: false, CancellationToken.None)).Should().Be(RunWriteOutcome.Superseded);

        RowOf(rig, runId).Should().Be(before);
    }

    [Fact(DisplayName = "#4382 must-fire: another delivery's execution start that lands between this delivery's read and its write is seen on the re-read; nothing is written")]
    public async Task Execution_start_racing_another_start_is_superseded_by_the_row_version()
    {
        var (rig, recorder, runId) = await OpenRunAsync();
        var starting = Starting(rig, runId, OtherHash);
        string? othersResult = null;
        rig.Rows.BeforeConditionalUpdate = () =>
        {
            var other = rig.StoredState(runId);
            other.PlanHash = StoredHash;
            other.Execution = new RunExecution(EvaluateActionJobHandler.ExecutionStarted);
            othersResult = other.Serialize();
            rig.Rows.ForeignWrite(runId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = othersResult });
        };

        (await recorder.NoteExecutionStartedAsync(starting, resumesStoredPlan: false, CancellationToken.None)).Should().Be(RunWriteOutcome.Superseded);

        rig.Rows.Rows[runId].GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(othersResult);
        rig.StoredState(runId).PlanHash.Should().Be(StoredHash);
    }

    // ── Job ──

    [Fact(DisplayName = "#4382 must-fire: two live deliveries that both evaluated the run execute it once; the other ends as a success without executing")]
    public async Task Two_live_deliveries_that_both_evaluated_execute_the_run_once()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        found.Should().NotBeNull("the committed release plans at least one intent for some fixture and trigger");
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture));
        var runId = EvaluationRig.RunId(payload);

        // Delivery A's execution does not finish (a partial failure): the run stays open with A's plan and A's execution result on it.
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial");

        // Delivery B has evaluated and is about to write its execution start. In between, a later release is applied and delivery A (a
        // redelivery overlapping B) evaluates under it, writes its own start and executes.
        JobOutcome? overlapping = null;
        rig.Rows.BeforeConditionalUpdate = () => overlapping = Task.Run(async () =>
        {
            rig.Time.Advance(TimeSpan.FromDays(1));
            var (bundle, manifest) = RulesReleaseFiles.Another(LaterRelease);
            (await rig.Store.ImportAsync(bundle, manifest)).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
            return await rig.RunAsync(payload, deliveryCount: 2);
        }).GetAwaiter().GetResult();

        var outcome = await rig.RunAsync(payload);

        overlapping.Should().NotBeNull("the test's premise: the overlapping delivery ran between B's read and B's write");
        overlapping!.Status.Should().Be(JobStatus.Failed, "the executing delivery's partial failure is retried");
        outcome.Status.Should().Be(JobStatus.Completed, "the other delivery ends as a success, never retried, never dead-lettered");
        var executed = rig.Executor.Requests.Should().ContainSingle("only one delivery executes the run").Subject;
        executed.ReleaseId.Should().Be(LaterRelease);
        var stored = rig.StoredState(runId);
        stored.Status.Should().Be(RulesRunStatus.InProgress);
        stored.ReleaseId.Should().Be(LaterRelease, "the executing delivery's plan is never overwritten by the other's");
        stored.PlanHash.Should().Be(PlanJson.Hash(executed.Plan));
        stored.Execution!.State.Should().Be(nameof(PlanExecutionState.Failed));
        rig.Rows.Runs.Single().GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value.Should().Be((int)ProcessingJobStatus.InProgress);
    }
}
