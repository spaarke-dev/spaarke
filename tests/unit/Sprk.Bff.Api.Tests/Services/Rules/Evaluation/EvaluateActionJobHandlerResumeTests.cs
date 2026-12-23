using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 PR review P1: once a delivery may have written effects, every later delivery of the run executes THAT plan with
/// the release it was evaluated under, never a plan re-evaluated on the release applied since (the executor's claims are keyed on the plan's
/// intent ids, so another plan would create its effects again). A run whose stored plan is gone fails closed; a run whose earlier
/// deliveries never reached execution is evaluated again as before.
/// </summary>
public class EvaluateActionJobHandlerResumeTests
{
    private const string LaterRelease = "docketing/us/2027.Q2-draft";

    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload)> RigWithIntentsAsync()
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.Count > 0);
        found.Should().NotBeNull("the committed release plans at least one intent for some fixture and trigger");
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        return (rig, new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture)));
    }

    private static IServiceProvider Provider(EvaluationRig rig, IPlanExecutor executor) =>
        new ServiceCollection()
            .AddSingleton(rig.Rows.Service).AddSingleton(rig.Recorder).AddSingleton(rig.Store.Store)
            .AddSingleton(rig.Facts).AddSingleton(executor)
            .BuildServiceProvider();

    /// <summary>A later release is applied between deliveries: a re-evaluation would now plan under it.</summary>
    private static async Task ApplyLaterReleaseAsync(EvaluationRig rig)
    {
        rig.Time.Advance(TimeSpan.FromDays(1));
        var (bundle, manifest) = RulesReleaseFiles.Another(LaterRelease);
        (await rig.Store.ImportAsync(bundle, manifest)).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        var current = await rig.Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        current.Index!.Content.ReleaseId.Should().Be(LaterRelease, "the test's premise: the applied release changed between deliveries");
    }

    private static int StatusOf(EvaluationRig rig) =>
        rig.Rows.Runs.Single().GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value;

    // (a) must-fire: a partial execution fails, a later release is applied, and the redelivery executes the stored plan under the original release.
    [Fact]
    public async Task Redelivery_after_a_partial_execution_executes_the_stored_plan_with_the_original_release()
    {
        var (rig, payload) = await RigWithIntentsAsync();
        var runId = EvaluationRig.RunId(payload);
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial",
            [new IntentOutcome("intent-1", "CreateTask", "Auto", "Applied"), new IntentOutcome("intent-2", "CreateTask", "Auto", "Failed", "rules.exec.partial")]);

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        var first = rig.Executor.Requests.Should().ContainSingle().Subject;
        rig.StoredState(runId).Execution!.State.Should().Be(nameof(PlanExecutionState.Failed));

        await ApplyLaterReleaseAsync(rig);
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed);

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        rig.Executor.Requests.Should().HaveCount(2);
        var second = rig.Executor.Requests[1];
        second.ReleaseId.Should().Be(first.ReleaseId).And.NotBe(LaterRelease);
        second.SettingsVersion.Should().Be(first.SettingsVersion);
        PlanJson.Hash(second.Plan).Should().Be(PlanJson.Hash(first.Plan));
        var state = rig.StoredState(runId);
        state.Status.Should().NotBe(RulesRunStatus.Failed);
        state.ReleaseId.Should().Be(first.ReleaseId);
        state.PlanHash.Should().Be(PlanJson.Hash(first.Plan));
        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
    }

    // (b) crash window: the host stops while the executor runs; the row holds the plan and the started marker, and the redelivery resumes it.
    [Fact]
    public async Task Redelivery_after_a_crash_mid_execution_resumes_the_stored_plan()
    {
        var (rig, payload) = await RigWithIntentsAsync();
        var runId = EvaluationRig.RunId(payload);
        using var cts = new CancellationTokenSource();
        var crashing = new ScriptedExecutor(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        var crash = () => rig.Handler(Provider(rig, crashing)).ProcessAsync(rig.JobFor(payload), cts.Token);

        await crash.Should().ThrowAsync<OperationCanceledException>();
        var first = crashing.Requests.Should().ContainSingle().Subject;
        var stored = rig.StoredState(runId);
        stored.Execution!.State.Should().Be(EvaluateActionJobHandler.ExecutionStarted);
        stored.PlanStored.Should().BeTrue();
        stored.PlanHash.Should().Be(PlanJson.Hash(first.Plan));
        stored.ReleaseId.Should().Be(first.ReleaseId);
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.InProgress);

        await ApplyLaterReleaseAsync(rig);

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        var resumed = rig.Executor.Requests.Should().ContainSingle().Subject;
        resumed.ReleaseId.Should().Be(first.ReleaseId).And.NotBe(LaterRelease);
        PlanJson.Hash(resumed.Plan).Should().Be(PlanJson.Hash(first.Plan));
        rig.StoredState(runId).Status.Should().NotBe(RulesRunStatus.Failed);
    }

    // Task 407a (uac-r2 rulings 2026-12-13): only the job knows its retry budget, so it tells the executor which delivery is the last. A handler that
    // would throw to have the run retried (a Notify transient fault) ends its intent as a coded, counted drop on that delivery instead.
    [Fact]
    public async Task The_executor_is_told_which_delivery_is_the_final_one()
    {
        var (rig, payload) = await RigWithIntentsAsync();
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.handler_fault");

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.handler_fault");
        (await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount - 1)).Status.Should().Be(JobStatus.Failed);
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed);
        (await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount)).Status.Should().Be(JobStatus.Completed);

        rig.Executor.Requests.Select(r => r.FinalDelivery).Should().Equal(false, false, true);
    }

    // (c) execution began and the stored plan is gone (dropped, or not the hashed one): failed closed, never retried, never executed again.
    [Theory]
    [InlineData("dropped")]
    [InlineData("hash_mismatch")]
    public async Task Execution_began_and_the_stored_plan_is_not_available_fails_with_plan_lost_and_does_not_execute(string damage)
    {
        var (rig, payload) = await RigWithIntentsAsync();
        var runId = EvaluationRig.RunId(payload);
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial");
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        rig.Executor.Requests.Should().ContainSingle();

        // The application's own later write (Serialize dropping an oversized plan, or a plan that is not the one hashed).
        var state = rig.StoredState(runId);
        if (damage == "dropped")
        {
            state.PlanStored = false;
            state.Plan = null;
        }
        else
        {
            state.PlanHash = "sha256:" + new string('0', 64);
        }

        rig.Rows.ForeignWrite(runId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = state.Serialize() });

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(EvaluateActionJobHandler.PlanLostCode);
        rig.Executor.Requests.Should().ContainSingle("a run whose plan is lost is neither executed again nor re-evaluated");
        StatusOf(rig).Should().Be((int)ProcessingJobStatus.Failed);
        var failed = rig.StoredState(runId);
        failed.Status.Should().Be(RulesRunStatus.Failed);
        failed.ErrorCode.Should().Be(EvaluateActionJobHandler.PlanLostCode);
        failed.Execution.Should().NotBeNull("the execution state stays, so a re-drive fails the same way");
    }

    // ── A stored plan that a newer build wrote (tests/fixtures/rules-plans): the reader ships one build before the writer ──

    /// <summary>A run whose execution began, with <paramref name="plan"/> as its stored plan: what a rollback leaves for this build to take up.</summary>
    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload, Guid RunId)> RigWithStoredPlanAsync(OutcomePlan plan)
    {
        var (rig, payload) = await RigWithIntentsAsync();
        var runId = EvaluationRig.RunId(payload);
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial");
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);

        var state = rig.StoredState(runId);
        state.Plan = System.Text.Json.JsonDocument.Parse(PlanJson.Canonical(plan)).RootElement.Clone();
        state.PlanHash = PlanJson.Hash(plan);
        rig.Rows.ForeignWrite(runId, new Dictionary<string, object> { [RunRecorder.ResultColumn] = state.Serialize() });
        rig.Executor.Requests.Clear();
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed);
        return (rig, payload, runId);
    }

    [Theory(DisplayName = "A stored plan with either member of a later build is refused, never retried, and stays as it is for that build")]
    [InlineData(StoredPlanFixtures.Case.Both)]
    [InlineData(StoredPlanFixtures.Case.AlternativeOnly)]
    [InlineData(StoredPlanFixtures.Case.ClosedOutcomeOnly)]
    public async Task A_stored_plan_that_needs_a_newer_build_is_refused_and_kept(StoredPlanFixtures.Case held)
    {
        var (rig, payload, runId) = await RigWithStoredPlanAsync(StoredPlanFixtures.DoNotRenew(held));
        var before = rig.StoredState(runId);

        // The message arrives, and is sent again later: the same answer both times, and nothing on the run is lost.
        for (var delivery = 0; delivery < 2; delivery++)
        {
            var outcome = await rig.RunAsync(payload);

            outcome.Status.Should().Be(JobStatus.Poisoned, "nothing this build can do changes on a retry");
            outcome.ErrorMessage.Should().Be(ExecutorCodes.PlanNeedsNewerBuild);
            rig.Executor.Requests.Should().BeEmpty("the plan never reaches the executor");
            StatusOf(rig).Should().Be((int)ProcessingJobStatus.Failed);
            var after = rig.StoredState(runId);
            after.Status.Should().Be(RulesRunStatus.Failed);
            after.ErrorCode.Should().Be(ExecutorCodes.PlanNeedsNewerBuild);
            after.PlanStored.Should().BeTrue();
            after.Plan!.Value.GetRawText().Should().Be(before.Plan!.Value.GetRawText());
            after.PlanHash.Should().Be(before.PlanHash);
            after.Execution.Should().BeEquivalentTo(before.Execution, "the newer build resumes the run by it");
            after.ReleaseId.Should().Be(before.ReleaseId);
            after.SettingsVersion.Should().Be(before.SettingsVersion);
            RunRecorder.ExecutionBegan(after).Should().BeTrue();
            EvaluateActionJobHandler.StoredPlanOf(after).Should().NotBeNull();
        }
    }

    [Theory(DisplayName = "A stored plan whose new content needs no newer build to execute is resumed and executed")]
    [MemberData(nameof(StoredPlanFixtures.Resumed), MemberType = typeof(StoredPlanFixtures))]
    public async Task A_stored_plan_with_new_content_that_needs_no_newer_build_is_executed_on_resume(string fixture)
    {
        var (rig, payload, runId) = await RigWithStoredPlanAsync(PlanJson.Parse(StoredPlanFixtures.Json(fixture)));

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        PlanJson.Hash(rig.Executor.Requests.Should().ContainSingle().Subject.Plan).Should().Be(StoredPlanFixtures.Hash(fixture));
        var state = rig.StoredState(runId);
        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        state.PlanHash.Should().Be(StoredPlanFixtures.Hash(fixture));
        state.ErrorCode.Should().BeNull();
    }

    // (d) must-not-fire: an earlier delivery failed before execution (a facts fault), so the redelivery evaluates on the release applied now.
    [Fact]
    public async Task Redelivery_after_a_failure_before_execution_evaluates_on_the_current_release()
    {
        var (rig, payload) = await RigWithIntentsAsync();
        var runId = EvaluationRig.RunId(payload);
        var fixture = rig.Facts;
        rig.Facts = new ThrowingFactResolver(new IOException("facts down"));

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        rig.Executor.Requests.Should().BeEmpty();
        rig.StoredState(runId).Execution.Should().BeNull();

        await ApplyLaterReleaseAsync(rig);
        rig.Facts = fixture;

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        rig.Executor.Requests.Should().ContainSingle().Subject.ReleaseId.Should().Be(LaterRelease);
        rig.StoredState(runId).ReleaseId.Should().Be(LaterRelease);
    }

    // Contract item 6: a plan that would be dropped from the run record is not executed (a later delivery could not find it).
    [Fact]
    public async Task Plan_that_does_not_fit_the_run_record_is_not_executed_and_fails_non_retryable()
    {
        var (rig, payload) = await RigWithIntentsAsync();
        var runId = EvaluationRig.RunId(payload);
        rig.Facts = new PaddedFactResolver(rig.Facts);

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(EvaluateActionJobHandler.PlanTooLargeCode);
        rig.Executor.Requests.Should().BeEmpty();
        var state = rig.StoredState(runId);
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be(EvaluateActionJobHandler.PlanTooLargeCode);
        state.Execution.Should().BeNull("nothing was executed");
    }

    // ── Task 411-pre: the office zones of the run's own release ──

    /// <summary>A partial execution, then a later release applied: the redelivery resumes the stored plan.</summary>
    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload, PlanExecutionRequest First)> PartialThenLaterReleaseAsync()
    {
        var (rig, payload) = await RigWithIntentsAsync();
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial");
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        var first = rig.Executor.Requests.Should().ContainSingle().Subject;
        await ApplyLaterReleaseAsync(rig);
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed);
        return (rig, payload, first);
    }

    private static Guid ReleaseRowOf(string releaseId) =>
        Sprk.Bff.Api.Services.Rules.Release.ReleaseManifestRow.RuleSetIdFor(Sprk.Bff.Api.Services.Signals.RuleDomains.PolicyDomainDocketing, releaseId);

    [Fact(DisplayName = "411-pre: the job's evaluation hands the executor the zone of every calendar of the release it evaluated under")]
    public async Task The_evaluation_hands_the_executor_its_releases_office_zones()
    {
        var (rig, payload) = await RigWithIntentsAsync();

        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Completed);

        var zones = rig.Executor.Requests.Should().ContainSingle().Subject.OfficeZones;
        zones.Should().NotBeNull().And.NotBeEmpty();
        zones!.Values.Should().Contain("America/New_York", "the committed release's USPTO calendar is New York's");
        zones.Values.Should().OnlyContain(id => Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns.ZoneIdProblem(id) == null);
    }

    [Fact(DisplayName = "411-pre must-not-fire: a resumed plan is handed the zones of its own release, read by its id after a later release was applied")]
    public async Task A_resumed_plan_gets_the_zones_of_its_own_release()
    {
        var (rig, payload, first) = await PartialThenLaterReleaseAsync();

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        var resumed = rig.Executor.Requests[1];
        resumed.ReleaseId.Should().Be(first.ReleaseId);
        resumed.OfficeZones.Should().NotBeNull().And.BeEquivalentTo(first.OfficeZones);
    }

    [Theory(DisplayName = "411-pre must-fire: a resumed plan whose release cannot be read by its id (gone, not the content the run recorded, or the run recorded none) is handed no zones, never the current release's; the plan still executes")]
    [InlineData("gone")]
    [InlineData("content_hash_changed")]
    [InlineData("content_hash_missing")]
    public async Task A_resumed_plan_whose_release_cannot_be_read_gets_no_zones(string damage)
    {
        var (rig, payload, first) = await PartialThenLaterReleaseAsync();
        var row = ReleaseRowOf(first.ReleaseId);
        rig.Store.RuleSets.Rows.Should().ContainKey(row, "the test's premise: the run's release row is the one read by its id");
        if (damage == "gone")
            rig.Store.RuleSets.Rows.TryRemove(row, out _);
        else
        {
            // The row and its bundle still verify; only the run's own record of its release content differs (a release id re-used) or is absent.
            var state = rig.StoredState(EvaluationRig.RunId(payload));
            state.ReleaseContentHash.Should().NotBeNull("the test's premise: the run recorded its release's content hash");
            state.ReleaseContentHash = damage == "content_hash_missing" ? null : "sha256:" + new string('b', 64); // uac-r2 pass 1 K-b
            rig.Rows.ForeignWrite(EvaluationRig.RunId(payload), new Dictionary<string, object> { [RunRecorder.ResultColumn] = state.Serialize() });
        }

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed, "a missing zone never stops the plan");

        var resumed = rig.Executor.Requests[1];
        resumed.ReleaseId.Should().Be(first.ReleaseId);
        PlanJson.Hash(resumed.Plan).Should().Be(PlanJson.Hash(first.Plan));
        resumed.OfficeZones.Should().BeNull("the current release is never read in the run's release's place");
    }

    /// <summary>An executor that records the request and answers through a script (which may throw).</summary>
    private sealed class ScriptedExecutor(Func<PlanExecutionRequest, PlanExecutionResult> answer) : IPlanExecutor
    {
        public List<PlanExecutionRequest> Requests { get; } = [];

        public Task<PlanExecutionResult> ExecuteAsync(PlanExecutionRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    /// <summary>The inner resolver's snapshot with thousands of extra unknown fact names: the run record no longer fits with the plan in it.</summary>
    private sealed class PaddedFactResolver(IFactResolver inner) : IFactResolver
    {
        public async Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
        {
            var snapshot = (await inner.ResolveAsync(request, cancellationToken)).Snapshot!;
            return FactResolution.Found(new FactSnapshot
            {
                RightId = snapshot.RightId,
                FamilyId = snapshot.FamilyId,
                ContractVersion = snapshot.ContractVersion,
                ReferenceRelease = snapshot.ReferenceRelease,
                AsOf = snapshot.AsOf,
                ActionId = snapshot.ActionId,
                Source = snapshot.Source,
                Facts = snapshot.Facts,
                NullFacts = [.. snapshot.NullFacts, .. Enumerable.Range(0, 2_000).Select(i => new NullFact($"asset.padding.{i:D5}.{new string('x', 24)}", NullFactMeaning.Unknown))],
            });
        }
    }
}
