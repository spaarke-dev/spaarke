using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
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

    // ── uac-r2 pass 1 F1: the other run writes keep a begun run's plan ──

    /// <summary>
    /// A run delivery B read before delivery A began executing it: B's copy (taken first), then A's begun state written (plan
    /// <see cref="StoredHash"/>, the marker). B's copy is then shaped as B's delivery leaves it.
    /// </summary>
    private static async Task<(EvaluationRig Rig, RunRecorder Recorder, Guid RunId, RulesRunState B)> BegunUnderBAsync(string shape)
    {
        var (rig, recorder, runId) = await OpenRunAsync();
        var b = rig.StoredState(runId);
        var a = rig.StoredState(runId);
        a.PlanHash = StoredHash;
        a.Execution = new RunExecution(EvaluateActionJobHandler.ExecutionStarted);
        rig.Rows.ForeignWrite(runId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = a.Serialize() });

        b.ResetForAttempt();
        switch (shape)
        {
            case "reset": // (a)/(c): failed before evaluating (base date, facts, a fault), its state reset
                break;
            case "other_plan_unstarted": // (a): evaluated another plan, failed before its marker (settings, plan too large)
                b.PlanHash = OtherHash;
                break;
            case "same_plan_unstarted": // evaluated the same plan, failed before its marker: still not the executing delivery
                b.PlanHash = StoredHash;
                break;
            case "nothing_to_execute": // (b): evaluated zero intents
                b.PlanHash = OtherHash;
                b.Execution = new RunExecution(EvaluateActionJobHandler.NothingToExecute);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape));
        }

        return (rig, recorder, runId, b);
    }

    private static Task<RunWriteOutcome> WriteAsync(RunRecorder recorder, RulesRunState state, string write)
    {
        switch (write)
        {
            case "attempt_failure":
                return recorder.NoteAttemptFailureAsync(state, "rules.facts.fault", CancellationToken.None);
            case "finish_failed":
                state.Status = RulesRunStatus.Failed;
                state.ErrorCode = "rules.action.incomplete";
                return recorder.FinishAsync(state, CancellationToken.None);
            case "finish_completed":
                state.Status = RulesRunStatus.Completed;
                state.ErrorCode = null;
                return recorder.FinishAsync(state, CancellationToken.None);
            default:
                throw new ArgumentOutOfRangeException(nameof(write));
        }
    }

    [Theory(DisplayName = "#4382 uac-r2 F1 must-fire: a delivery that read the run before another began executing it cannot overwrite the begun run (failure or finish); its plan, hash and execution stay")]
    [InlineData("reset", "attempt_failure")]
    [InlineData("reset", "finish_failed")]
    [InlineData("reset", "finish_completed")]
    [InlineData("other_plan_unstarted", "attempt_failure")]
    [InlineData("other_plan_unstarted", "finish_failed")]
    [InlineData("other_plan_unstarted", "finish_completed")]
    [InlineData("same_plan_unstarted", "attempt_failure")]
    [InlineData("same_plan_unstarted", "finish_failed")]
    [InlineData("same_plan_unstarted", "finish_completed")]
    [InlineData("nothing_to_execute", "attempt_failure")]
    [InlineData("nothing_to_execute", "finish_failed")]
    [InlineData("nothing_to_execute", "finish_completed")]
    public async Task A_stale_deliverys_write_over_a_begun_run_is_superseded(string shape, string write)
    {
        var (rig, recorder, runId, b) = await BegunUnderBAsync(shape);
        var before = RowOf(rig, runId);

        (await WriteAsync(recorder, b, write)).Should().Be(RunWriteOutcome.Superseded);

        RowOf(rig, runId).Should().Be(before, "nothing is written");
        var stored = rig.StoredState(runId);
        stored.PlanHash.Should().Be(StoredHash);
        stored.Execution!.State.Should().Be(EvaluateActionJobHandler.ExecutionStarted);
        stored.Status.Should().Be(RulesRunStatus.InProgress);
        rig.Rows.Runs.Single().GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value.Should().Be((int)ProcessingJobStatus.InProgress);
    }

    [Theory(DisplayName = "#4382 uac-r2 F1 must-not-fire: the executing delivery's own failure and finish writes, and a resume's, are written")]
    [InlineData("own", "attempt_failure", nameof(PlanExecutionState.Failed))]
    [InlineData("own", "finish_failed", nameof(PlanExecutionState.Failed))]
    [InlineData("own", "finish_completed", nameof(PlanExecutionState.Executed))]
    [InlineData("resume_plan_lost", "finish_failed", EvaluateActionJobHandler.ExecutionStarted)]
    [InlineData("resume", "attempt_failure", nameof(PlanExecutionState.Failed))]
    [InlineData("resume", "finish_completed", nameof(PlanExecutionState.Executed))]
    public async Task The_begun_runs_own_writes_are_written(string who, string write, string execution)
    {
        var (rig, recorder, runId) = await OpenRunAsync(s => s.Execution = new RunExecution(
            who == "own" ? EvaluateActionJobHandler.ExecutionStarted : nameof(PlanExecutionState.Failed)));

        // The executing delivery's own state, or a redelivery's taken up from the stored run (a plan-lost resume keeps the stored execution).
        var state = rig.StoredState(runId);
        if (who == "resume_plan_lost")
            state.Plan = null;
        else
            state.Execution = new RunExecution(execution);

        (await WriteAsync(recorder, state, write)).Should().Be(RunWriteOutcome.Written);

        rig.StoredState(runId).PlanHash.Should().Be(StoredHash);
    }

    [Theory(DisplayName = "#4382 uac-r2 F1 must-not-fire: on a run whose execution has not begun, a reset delivery's failure and finish are written as before")]
    [InlineData(null, "attempt_failure")]
    [InlineData(null, "finish_failed")]
    [InlineData(EvaluateActionJobHandler.NothingToExecute, "attempt_failure")]
    [InlineData(EvaluateActionJobHandler.NothingToExecute, "finish_completed")]
    public async Task A_reset_deliverys_write_over_an_unbegun_run_is_written(string? storedExecution, string write)
    {
        var (rig, recorder, runId) = await OpenRunAsync(s => s.Execution = storedExecution is null ? null : new RunExecution(storedExecution));
        var b = rig.StoredState(runId);
        b.ResetForAttempt();

        (await WriteAsync(recorder, b, write)).Should().Be(RunWriteOutcome.Written);
    }

    [Theory(DisplayName = "#4382 uac-r2 K-1: a write that must read an unreadable stored result is not applied and logs Warning rules.run.state_unreadable (ids only)")]
    [InlineData("execution_started")]
    [InlineData("attempt_failure")]
    [InlineData("finish_failed")]
    public async Task An_unreadable_stored_result_is_logged_at_warning_with_its_code(string write)
    {
        var (rig, _, runId) = await OpenRunAsync();
        var log = new CapturingLogger<RunRecorder>();
        var recorder = new RunRecorder(rig.Rows.Service, rig.Owners.Object, rig.Time, log);
        var state = Starting(rig, runId, OtherHash);
        rig.Rows.ForeignWrite(runId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = "{\"schema\":\"not-a-run\"}" });
        var before = RowOf(rig, runId);

        var outcome = write == "execution_started"
            ? await recorder.NoteExecutionStartedAsync(state, resumesStoredPlan: false, CancellationToken.None)
            : await WriteAsync(recorder, state, write);

        outcome.Should().Be(RunWriteOutcome.Superseded);
        RowOf(rig, runId).Should().Be(before);
        var entry = log.Entries.Should().ContainSingle(e => e.Event.Id == RulesEvaluationEvents.RunStateUnreadable.Id).Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain(RunRecorder.StateUnreadableCode).And.Contain(runId.ToString());
        log.Count(RulesEvaluationEvents.RunSuperseded).Should().Be(0, "the generic Information text is not what this case logs");
    }

    // ── Job level ──

    private static IServiceProvider Provider(EvaluationRig rig, IPlanExecutor executor, IFactResolver facts) =>
        new ServiceCollection()
            .AddSingleton(rig.Rows.Service).AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(rig.Rows.Service)).AddSingleton(rig.Recorder).AddSingleton(rig.Store.Store)
            .AddSingleton(facts).AddSingleton(executor)
            .BuildServiceProvider();

    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload, string Trigger)> RigWithIntentsAsync(string? actionCode = null)
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        found.Should().NotBeNull("the committed release plans at least one intent for some fixture and trigger");
        rig.Rows.AddAction(EvaluationRig.ActionId, actionCode ?? found!.Value.Trigger, new DateTime(2026, 12, 9));
        return (rig, new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found!.Value.Fixture)), found.Value.Trigger);
    }

    [Fact(DisplayName = "#4382 uac-r2 F1 (a) job: a delivery that read the run before another began executing it, then faults before execution, does not erase the begun plan")]
    public async Task A_stale_delivery_that_faults_leaves_the_begun_run_resumable()
    {
        var (rig, payload, _) = await RigWithIntentsAsync();
        var runId = EvaluationRig.RunId(payload);
        var fixture = rig.Facts;
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial");

        // B has taken the run up (and reset its state); as B reads its facts, A evaluates, writes its marker and executes (partially); then B's facts read faults.
        JobOutcome? a = null;
        var bFacts = new ThrowingFactResolver(new IOException("facts down"), () =>
            a = Task.Run(() => rig.Handler(Provider(rig, rig.Executor, fixture)).ProcessAsync(rig.JobFor(payload, deliveryCount: 2), CancellationToken.None))
                .GetAwaiter().GetResult());

        var b = await rig.Handler(Provider(rig, rig.Executor, bFacts)).ProcessAsync(rig.JobFor(payload), CancellationToken.None);

        a!.Status.Should().Be(JobStatus.Failed, "A's partial failure is retried");
        b.Status.Should().Be(JobStatus.Completed, "B's failure is not written: the run is A's");
        var executed = rig.Executor.Requests.Should().ContainSingle().Subject;
        var stored = rig.StoredState(runId);
        stored.Status.Should().Be(RulesRunStatus.InProgress);
        stored.PlanHash.Should().Be(PlanJson.Hash(executed.Plan), "A's plan hash is kept");
        stored.PlanStored.Should().BeTrue("A's plan is kept");
        stored.Execution!.State.Should().Be(nameof(PlanExecutionState.Failed), "A's execution state is kept");
        stored.ErrorCode.Should().Be("rules.exec.partial");
    }

    [Fact(DisplayName = "#4382 uac-r2 F1 (b) job: a delivery that evaluates zero intents while another executes does not complete the run; the executing delivery's partial failure is recorded and the run resumes and completes")]
    public async Task A_stale_nothing_to_execute_delivery_does_not_complete_a_begun_run()
    {
        // The Action first reads as a type no rule triggers on (B evaluates zero intents); A reads it after it changed to one that plans intents.
        const string NoTrigger = "ZZ.NO.SUCH.TRIGGER";
        var (rig, payload, trigger) = await RigWithIntentsAsync(NoTrigger);
        var runId = EvaluationRig.RunId(payload);
        var fixture = rig.Facts;
        var executing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new GatedExecutor(async (request, call) =>
        {
            if (call > 1)
                return new PlanExecutionResult(PlanExecutionState.Executed);
            executing.SetResult();
            await release.Task;
            return new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial");
        });

        // B has read the Action and taken the run up; before B evaluates, A starts on the changed Action and writes its marker.
        Task<JobOutcome>? a = null;
        var bFacts = new HookedFactResolver(fixture, async () =>
        {
            rig.Rows.Rows[EvaluationRig.ActionId]["sprk_eventtypecode"] = trigger;
            a = Task.Run(() => rig.Handler(Provider(rig, executor, fixture)).ProcessAsync(rig.JobFor(payload, deliveryCount: 2), CancellationToken.None));
            await executing.Task;
        });

        var b = await rig.Handler(Provider(rig, executor, bFacts)).ProcessAsync(rig.JobFor(payload), CancellationToken.None);

        // B's Completed/NothingToExecute write was refused while A executes.
        b.Status.Should().Be(JobStatus.Completed);
        var during = rig.StoredState(runId);
        during.Status.Should().Be(RulesRunStatus.InProgress, "B did not complete A's run");
        during.Execution!.State.Should().Be(EvaluateActionJobHandler.ExecutionStarted);

        release.SetResult();
        (await a!).Status.Should().Be(JobStatus.Failed, "A's partial failure is written (not refused as superseded) and retried");
        var afterA = rig.StoredState(runId);
        var first = executor.Requests.Should().ContainSingle().Subject;
        afterA.Status.Should().Be(RulesRunStatus.InProgress);
        afterA.Execution!.State.Should().Be(nameof(PlanExecutionState.Failed));
        afterA.PlanHash.Should().Be(PlanJson.Hash(first.Plan));

        // A's redelivery resumes its plan (the remaining intents run) and completes the run.
        (await rig.Handler(Provider(rig, executor, fixture)).ProcessAsync(rig.JobFor(payload, deliveryCount: 3), CancellationToken.None))
            .Status.Should().Be(JobStatus.Completed);
        executor.Requests.Should().HaveCount(2);
        PlanJson.Hash(executor.Requests[1].Plan).Should().Be(PlanJson.Hash(first.Plan), "the resumed plan is A's");
        var done = rig.StoredState(runId);
        done.Status.Should().NotBe(RulesRunStatus.Failed).And.NotBe(RulesRunStatus.InProgress);
        done.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        done.PlanHash.Should().Be(PlanJson.Hash(first.Plan));
    }

    [Fact(DisplayName = "#4382 uac-r2 F3 must-fire: a fresh delivery whose plan has the SAME hash as another delivery's begun plan does not execute it again")]
    public async Task A_fresh_delivery_with_the_same_plan_hash_does_not_execute()
    {
        var (rig, payload, _) = await RigWithIntentsAsync();
        var runId = EvaluationRig.RunId(payload);
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial");

        // B has evaluated and is about to write its execution start; A evaluates the same inputs (same release, as-of and instant: the same
        // plan hash), writes its start and executes, all in between.
        JobOutcome? a = null;
        rig.Rows.BeforeConditionalUpdate = () => a = Task.Run(() => rig.RunAsync(payload, deliveryCount: 2)).GetAwaiter().GetResult();

        var b = await rig.RunAsync(payload);

        a!.Status.Should().Be(JobStatus.Failed);
        b.Status.Should().Be(JobStatus.Completed, "B does not execute and ends as a success");
        var executed = rig.Executor.Requests.Should().ContainSingle("a fresh plan is never written over a begun run, even with the same hash").Subject;
        rig.StoredState(runId).PlanHash.Should().Be(PlanJson.Hash(executed.Plan));
    }

    /// <summary>An executor that records each request and answers through an async script (given the request and its 1-based call number).</summary>
    private sealed class GatedExecutor(Func<PlanExecutionRequest, int, Task<PlanExecutionResult>> answer) : IPlanExecutor
    {
        private int _calls;

        public List<PlanExecutionRequest> Requests { get; } = [];

        public Task<PlanExecutionResult> ExecuteAsync(PlanExecutionRequest request, CancellationToken ct)
        {
            lock (Requests)
                Requests.Add(request);
            return answer(request, Interlocked.Increment(ref _calls));
        }
    }

    /// <summary>A fact resolver that runs an async hook before its first answer, then answers from <c>inner</c>.</summary>
    private sealed class HookedFactResolver(IFactResolver inner, Func<Task> beforeFirstAnswer) : IFactResolver
    {
        private int _hooked;

        public async Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _hooked, 1) == 0)
                await beforeFirstAnswer();
            return await inner.ResolveAsync(request, cancellationToken);
        }
    }
}
