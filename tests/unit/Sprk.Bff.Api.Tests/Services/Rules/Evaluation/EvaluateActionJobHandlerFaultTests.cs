using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 401, review fixes F1 and F1b: a run row is never left open by a fault, and a late write never overwrites a
/// run another delivery completed.
/// </summary>
public class EvaluateActionJobHandlerFaultTests
{
    private const string UnknownTrigger = "ZZ.NO.SUCH.TRIGGER";
    private static readonly DateTime BaseDate = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static EvaluateActionPayload Payload() =>
        new(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf("patent-us-continuation"));

    private static IServiceProvider Provider(EvaluationRig rig, Func<IServiceProvider, RuleStore> store, IFactResolver? facts = null) =>
        new ServiceCollection()
            .AddSingleton(rig.Rows.Service).AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(rig.Rows.Service)).AddSingleton(rig.Recorder).AddSingleton(store)
            .AddSingleton(facts ?? rig.Facts).AddSingleton<IPlanExecutor>(rig.Executor)
            .BuildServiceProvider();

    private static int StatusOf(EvaluationRig rig) =>
        rig.Rows.Runs.Single().GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value;

    [Fact]
    public async Task Store_fault_on_the_final_delivery_ends_the_run_Failed()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var provider = Provider(rig, _ => throw new IOException("secret blob text 12345"));
        var payload = Payload();

        var outcome = await rig.Handler(provider).ProcessAsync(rig.JobFor(payload, deliveryCount: JobContract.MaxDeliveryCount), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().NotContain("secret");
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Failed);
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be("rules.run.fault");
    }

    [Fact]
    public async Task Store_fault_on_an_early_delivery_keeps_the_run_open_with_the_code_for_the_retry()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();

        var outcome = await rig.Handler(Provider(rig, _ => throw new IOException("x"))).ProcessAsync(rig.JobFor(payload), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.InProgress);
        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().Be("rules.run.fault");

        // The retry takes the same row up and completes it.
        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);
        rig.Rows.Runs.Should().ContainSingle();
        rig.StoredState(EvaluationRig.RunId(payload)).Status.Should().Be(RulesRunStatus.Completed);
    }

    [Fact]
    public async Task Http_timeout_in_the_facts_read_ends_the_run_Failed_on_the_final_delivery()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        rig.Facts = new ThrowingFactResolver(new TaskCanceledException("timed out"));
        var payload = Payload();

        var outcome = await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount);

        outcome.Status.Should().Be(JobStatus.Failed);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Failed);
        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().Be("rules.facts.fault");
    }

    [Fact]
    public async Task Http_timeout_outside_the_guarded_calls_ends_the_run_Failed_on_the_final_delivery()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();

        var outcome = await rig.Handler(Provider(rig, _ => throw new TaskCanceledException("timed out")))
            .ProcessAsync(rig.JobFor(payload, deliveryCount: JobContract.MaxDeliveryCount), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Failed);
        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().Be("rules.run.fault");
    }

    [Fact]
    public async Task Cancellation_of_the_job_token_propagates_and_writes_nothing_terminal()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        using var cts = new CancellationTokenSource();
        rig.Facts = new ThrowingFactResolver(new OperationCanceledException(cts.Token), () => cts.Cancel());

        var act = () => rig.Handler().ProcessAsync(rig.JobFor(Payload(), deliveryCount: JobContract.MaxDeliveryCount), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.InProgress);
    }

    [Fact]
    public async Task Failure_that_cannot_be_written_still_returns_failure()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        rig.Rows.BeforeConditionalUpdate = () => throw new IOException("dataverse down");

        var outcome = await rig.Handler(Provider(rig, _ => throw new IOException("x")))
            .ProcessAsync(rig.JobFor(Payload(), deliveryCount: JobContract.MaxDeliveryCount), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
    }

    [Fact]
    public async Task Action_deleted_after_the_first_delivery_ends_the_open_run_Failed()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.InProgress);
        rig.Rows.Rows.TryRemove(EvaluationRig.ActionId, out _).Should().BeTrue();

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Failed);
        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().Be("rules.action.not_found");
    }

    [Fact(DisplayName = "411c condition 5 must-fire: a redelivery refused on the Action's right ends the run an earlier delivery left open Failed, with the refusal code")]
    public async Task Action_right_changed_after_the_first_delivery_ends_the_open_run_Failed()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.InProgress);
        rig.Rows.Rows[EvaluationRig.ActionId][Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RightColumn] =
            new Microsoft.Xrm.Sdk.EntityReference("sprk_ipright", Guid.Parse("e411c000-0000-4000-8000-0000000000c3"));

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(EvaluateActionJobHandler.RightMismatchCode);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Failed, "a run is never left open");
        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().Be(EvaluateActionJobHandler.RightMismatchCode);
    }

    [Fact(DisplayName = "411c review pass 2: a refused redelivery whose Failed mark cannot be written fails retryably; the next delivery writes the mark")]
    public async Task Action_right_refused_with_the_mark_unwritable_is_retried_until_the_run_is_Failed()
    {
        var rig = await EvaluationRig.CreateAsync(importRelease: false);
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        rig.Rows.Rows[EvaluationRig.ActionId][Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RightColumn] = null;
        rig.Rows.BeforeConditionalUpdate = () => throw new IOException("dataverse down");

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Failed, "the run must not be left open: the delivery is retried");
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.InProgress);

        (await rig.RunAsync(payload, deliveryCount: 3)).Status.Should().Be(JobStatus.Poisoned);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Failed);
        rig.StoredState(EvaluationRig.RunId(payload)).ErrorCode.Should().Be(EvaluateActionJobHandler.RightAbsentCode);
    }

    [Fact(DisplayName = "411c condition 5 must-not-fire: a redelivery of a completed run whose Action's right changed since leaves the completed run alone")]
    public async Task Action_right_changed_after_the_run_completed_leaves_the_completed_run_alone()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);
        rig.Rows.Rows[EvaluationRig.ActionId][Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RightColumn] = null;

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StoredState(EvaluationRig.RunId(payload)).Status.Should().Be(RulesRunStatus.Completed);
    }

    [Fact]
    public async Task Action_deleted_after_the_run_completed_leaves_the_completed_run_alone()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);
        rig.Rows.Rows.TryRemove(EvaluationRig.ActionId, out _);

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.StoredState(EvaluationRig.RunId(payload)).Status.Should().Be(RulesRunStatus.Completed);
    }

    [Fact]
    public async Task Late_failure_write_of_a_losing_delivery_does_not_change_a_completed_run()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);

        // Delivery B has started (the row is open, its state read) ...
        var recorder = rig.Recorder;
        var started = await recorder.StartAsync(new RulesRunState { RunId = runId, ActionEventId = payload.ActionEventId, RightId = payload.RightId, PassKey = "evaluate" }, "c", CancellationToken.None);
        var stale = started.State;

        // ... delivery A completes the run ...
        var completed = new RulesRunState { RunId = runId, ActionEventId = payload.ActionEventId, RightId = payload.RightId, PassKey = "evaluate", Status = RulesRunStatus.Completed, PlanHash = "sha256:" + new string('a', 64) };
        (await recorder.FinishAsync(completed, CancellationToken.None)).Should().Be(RunWriteOutcome.Written);
        var before = rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ResultColumn);

        // ... and B's late writes change nothing.
        (await recorder.NoteAttemptFailureAsync(stale, "rules.run.fault", CancellationToken.None)).Should().Be(RunWriteOutcome.Superseded);
        stale.Status = RulesRunStatus.Failed;
        (await recorder.FinishAsync(stale, CancellationToken.None)).Should().Be(RunWriteOutcome.Superseded);

        rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(before);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Completed);
        rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ErrorCodeColumn).Should().BeNull();
    }

    [Fact]
    public async Task Failure_write_that_races_a_completion_is_refused_by_the_row_version()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);
        var recorder = rig.Recorder;
        var started = await recorder.StartAsync(new RulesRunState { RunId = runId, ActionEventId = payload.ActionEventId, RightId = payload.RightId, PassKey = "evaluate" }, "c", CancellationToken.None);
        var completedJson = new RulesRunState { RunId = runId, PassKey = "evaluate", Status = RulesRunStatus.Completed, PlanHash = "sha256:" + new string('b', 64) }.Serialize();

        // Delivery A's completion lands between B's read and B's conditional update.
        rig.Rows.BeforeConditionalUpdate = () => rig.Rows.ForeignWrite(runId, new Dictionary<string, object>
        {
            [RunRecorder.ResultColumn] = completedJson,
            [RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed),
        });

        var outcome = await recorder.NoteAttemptFailureAsync(started.State, "rules.run.fault", CancellationToken.None);

        outcome.Should().Be(RunWriteOutcome.Superseded);
        rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(completedJson);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Completed);
    }

    [Fact]
    public async Task Overlapping_deliveries_the_loser_returns_success_and_does_not_change_the_completed_row()
    {
        var rig = await EvaluationRig.CreateAsync();
        rig.Rows.AddAction(EvaluationRig.ActionId, UnknownTrigger, BaseDate);
        var payload = Payload();
        var runId = EvaluationRig.RunId(payload);
        var completedJson = new RulesRunState { RunId = runId, PassKey = "evaluate", Status = RulesRunStatus.Completed, PlanHash = "sha256:" + new string('c', 64) }.Serialize();

        // B faults (its store throws) and, as it writes the final failure, A's completion lands first.
        rig.Rows.BeforeConditionalUpdate = () => rig.Rows.ForeignWrite(runId, new Dictionary<string, object>
        {
            [RunRecorder.ResultColumn] = completedJson,
            [RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed),
        });

        var outcome = await rig.Handler(Provider(rig, _ => throw new IOException("x")))
            .ProcessAsync(rig.JobFor(payload, deliveryCount: JobContract.MaxDeliveryCount), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed, "the run is complete: this delivery is done, not retried or dead-lettered");
        rig.Rows.Runs.Single().GetAttributeValue<string>(RunRecorder.ResultColumn).Should().Be(completedJson);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Completed);
    }

    [Fact]
    public async Task Delivery_that_finds_the_run_completed_before_executing_does_not_execute()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture));
        var runId = EvaluationRig.RunId(payload);
        var completedJson = new RulesRunState { RunId = runId, PassKey = "evaluate", Status = RulesRunStatus.Completed }.Serialize();

        // A resolver wrapper completes the run (delivery A) while B is between its start and its hand-off.
        rig.Facts = new ThrowingFactResolver(null, () => rig.Rows.ForeignWrite(runId, new Dictionary<string, object>
        {
            [RunRecorder.ResultColumn] = completedJson,
            [RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed),
        }), inner: new FixtureFactResolver(RulesFactTestSupport.Options(), RulesFactTestSupport.Environment()));

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Executor.Requests.Should().BeEmpty();
    }

    [Fact]
    public void Diagnostics_cap_keeps_review_items_before_informational_ones()
    {
        var info = Enumerable.Range(0, 120).Select(i => new RunDiagnostic("NotStarted", RunDiagnosticSeverity.Info, RuleKey: "info-" + i));
        var review = Enumerable.Range(0, 5).Select(i => new RunDiagnostic("MissingFact", RunDiagnosticSeverity.Review, RuleKey: "review-" + i));

        var capped = RunDiagnostics.Capped(info.Concat(review).ToList(), out var truncated);

        truncated.Should().BeTrue();
        capped.Should().HaveCount(RulesRunState.MaxDiagnostics);
        capped.Take(5).Select(d => d.RuleKey).Should().Equal("review-0", "review-1", "review-2", "review-3", "review-4");
        capped.Count(d => d.Severity == RunDiagnosticSeverity.Review).Should().Be(5);
        RunDiagnostics.StatusOf(info.Concat(review).ToList()).Should().Be(RulesRunStatus.CompletedWithDiagnostics);
    }

    [Fact]
    public void Diagnostics_under_the_cap_are_all_kept_and_not_marked_truncated()
    {
        var all = new[] { new RunDiagnostic("NotStarted", RunDiagnosticSeverity.Info), new RunDiagnostic("MissingFact", RunDiagnosticSeverity.Review) };

        RunDiagnostics.Capped(all, out var truncated).Should().HaveCount(2);

        truncated.Should().BeFalse();
    }

    [Fact]
    public void Result_trimming_for_size_drops_informational_diagnostics_before_review_ones()
    {
        var state = new RulesRunState { RunId = Guid.NewGuid() };
        var info = Enumerable.Range(0, 60).Select(i => new RunDiagnostic("NotStarted", RunDiagnosticSeverity.Info, RuleKey: new string('i', 900) + i));
        var review = Enumerable.Range(0, 3).Select(i => new RunDiagnostic("MissingFact", RunDiagnosticSeverity.Review, RuleKey: "review-" + i));
        state.Diagnostics = info.Concat(review).ToList();

        var json = state.Serialize();

        json.Length.Should().BeLessThanOrEqualTo(RulesRunState.MaxLength);
        state.DiagnosticsTruncated.Should().BeTrue();
        state.Diagnostics!.Count(d => d.Severity == RunDiagnosticSeverity.Review).Should().Be(3);
    }
}

/// <summary>A fact resolver that throws (or runs a side effect first, then answers from <c>inner</c>).</summary>
internal sealed class ThrowingFactResolver(Exception? throws, Action? beforeAnswer = null, IFactResolver? inner = null) : IFactResolver
{
    public async Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
    {
        beforeAnswer?.Invoke();
        if (throws is { } ex)
        {
            throw ex;
        }

        return await inner!.ResolveAsync(request, cancellationToken);
    }
}
