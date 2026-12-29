using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 405a (owner decision Q-IP-4043): a Closed right triggers no rule. Through the real <c>rules.evaluate</c> job over
/// the committed release and the golden facts, with a fixture and trigger whose plan raises a renewal period (a RaiseRenewal intent): Closed
/// ends the run Skipped <c>rules.subject.inactive</c> and the executor is never called, so the RaiseRenewal handler (and IP's W3) is never
/// reached; Planned, Pending and In force (and a right with no lifecycle) evaluate and execute as before; a lifecycle that cannot be read is
/// retried, never evaluated as active. The lifecycle is <c>sprk_lifecycle</c>, never <c>statecode</c>.
/// </summary>
public sealed class EvaluateActionJobHandlerSubjectStateTests
{
    private const long Planned = 659490000;
    private const long Pending = 659490001;
    private const long InForce = 659490002;

    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload)> RenewalRunAsync(long? lifecycle, int statecode = 0)
    {
        var rig = await EvaluationRig.CreateAsync();
        var found = await rig.FindAsync(p => p.Intents.OfType<RaiseRenewalIntent>().Any());
        found.Should().NotBeNull("the committed release raises a renewal period for some fixture and trigger");
        rig.Rows.AddAction(EvaluationRig.ActionId, found!.Value.Trigger, new DateTime(2026, 12, 9));
        var payload = new EvaluateActionPayload(EvaluationRig.ActionId, RulesFactTestSupport.RightIdOf(found.Value.Fixture));

        var right = new Entity("sprk_ipright", payload.RightId) { ["statecode"] = new OptionSetValue(statecode) };
        if (lifecycle is { } value)
            right[IpStatus.LifecycleColumn] = new OptionSetValue((int)value);
        rig.Rows.Rows[payload.RightId] = right;
        return (rig, payload);
    }

    [Fact(DisplayName = "Q-IP-4043 must-fire: a Closed right ends the run Skipped rules.subject.inactive; nothing is evaluated and the executor (so W3) is never called")]
    public async Task AClosedRight_IsSkipped_AndNeverReachesTheExecutor()
    {
        var (rig, payload) = await RenewalRunAsync(IpStatus.ClosedLifecycle);

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Completed, "a skip is an answer, not a failure: no retry");
        rig.Executor.Requests.Should().BeEmpty("no plan is executed, so no RaiseRenewal intent reaches its handler or IP's W3");
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Completed);
        state.Execution.Should().Be(new RunExecution(EvaluateActionJobHandler.SkippedExecution, EvaluateActionJobHandler.SubjectInactiveCode));
        state.Diagnostics.Should().ContainSingle().Which.Should().Be(new RunDiagnostic(RunDiagnostics.SubjectInactiveKind, RunDiagnosticSeverity.Info));
        state.PlanStored.Should().BeFalse("nothing was evaluated");
        state.PlanHash.Should().BeNull();
        state.ReleaseId.Should().BeNull("not even the release was loaded");
        RunRecorder.ExecutionBegan(state).Should().BeFalse("a skipped run never began executing");
    }

    [Fact(DisplayName = "Q-IP-4043 must-fire: a Closed right whose statecode is still Active (an IP close never changes it) is skipped: the lifecycle decides, never statecode")]
    public async Task TheLifecycleDecides_NeverStatecode()
    {
        var (closedActive, payload) = await RenewalRunAsync(IpStatus.ClosedLifecycle, statecode: 0);
        await closedActive.RunAsync(payload);
        closedActive.Executor.Requests.Should().BeEmpty();

        var (inForceInactive, payload2) = await RenewalRunAsync(InForce, statecode: 1);
        await inForceInactive.RunAsync(payload2);
        inForceInactive.Executor.Requests.Should().ContainSingle("statecode is not the engine's inactive signal");
    }

    [Theory(DisplayName = "Q-IP-4043 must-not-fire: Planned, Pending and In force (and a right with no lifecycle yet) evaluate and execute as before")]
    [InlineData(Planned)]
    [InlineData(Pending)]
    [InlineData(InForce)]
    [InlineData(null)]
    public async Task AnActiveRight_IsEvaluatedAsBefore(long? lifecycle)
    {
        var (rig, payload) = await RenewalRunAsync(lifecycle);

        var outcome = await rig.RunAsync(payload);

        outcome.Status.Should().Be(JobStatus.Completed);
        var request = rig.Executor.Requests.Should().ContainSingle().Subject;
        request.Plan.Intents.OfType<RaiseRenewalIntent>().Should().NotBeEmpty("the renewal reaches the executor, and so its handler");
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Execution!.State.Should().Be(nameof(PlanExecutionState.Executed));
        state.Diagnostics?.Should().NotContain(d => d.Kind == RunDiagnostics.SubjectInactiveKind);
    }

    [Fact(DisplayName = "Q-IP-4043 must-not-fire: a right row that does not exist is not a skip: the run goes on as before (the facts read decides)")]
    public async Task ARightWithNoRow_IsNotSkipped()
    {
        var (rig, payload) = await RenewalRunAsync(InForce);
        rig.Rows.Rows.TryRemove(payload.RightId, out _);

        await rig.RunAsync(payload);

        rig.Executor.Requests.Should().ContainSingle("the fixture facts still answer; production's facts read reports a missing right unavailable");
    }

    [Fact(DisplayName = "Q-IP-4043 fail closed: a lifecycle read that faults is retried with rules.subject.unavailable, never evaluated as active; the final delivery fails the run")]
    public async Task AnUnreadableLifecycle_IsRetried_NeverEvaluated()
    {
        var (rig, payload) = await RenewalRunAsync(InForce);
        rig.Rows.Mock.Setup(e => e.RetrieveAsync("sprk_ipright", payload.RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse"));

        var first = await rig.RunAsync(payload);

        first.Status.Should().Be(JobStatus.Failed, "retryable");
        first.ErrorMessage.Should().Be(EvaluateActionJobHandler.SubjectStateUnavailableCode);
        rig.Executor.Requests.Should().BeEmpty();
        rig.StoredState(EvaluationRig.RunId(payload)).Status.Should().Be(RulesRunStatus.InProgress, "the next delivery takes it up");

        var last = await rig.RunAsync(payload, deliveryCount: JobContract.MaxDeliveryCount);

        last.Status.Should().Be(JobStatus.Failed);
        rig.Executor.Requests.Should().BeEmpty();
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.Failed);
        state.ErrorCode.Should().Be(EvaluateActionJobHandler.SubjectStateUnavailableCode);
    }

    /// <summary>
    /// A run whose first delivery began executing its renewal plan and failed part-way (an intent applied, one failed), so the next delivery
    /// resumes the stored plan; then the right is closed before that delivery.
    /// </summary>
    private static async Task<(EvaluationRig Rig, EvaluateActionPayload Payload, RulesRunState Begun)> BegunRenewalRunAsync()
    {
        var (rig, payload) = await RenewalRunAsync(InForce);
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Failed, "rules.exec.partial",
            [new IntentOutcome("intent-1", "RaiseRenewal", "Auto", "Applied"), new IntentOutcome("intent-2", "CreateTask", "Auto", "Failed", "rules.exec.partial")]);
        (await rig.RunAsync(payload)).Status.Should().Be(JobStatus.Failed);
        rig.Executor.Requests.Should().ContainSingle().Which.Plan.Intents.OfType<RaiseRenewalIntent>().Should().NotBeEmpty();
        var begun = rig.StoredState(EvaluationRig.RunId(payload));
        RunRecorder.ExecutionBegan(begun).Should().BeTrue("the premise: the next delivery resumes the stored plan");
        rig.Executor.Result = new PlanExecutionResult(PlanExecutionState.Executed);
        return (rig, payload, begun);
    }

    [Fact(DisplayName = "Q-IP-4043 (405a review F1) must-fire: a resumed begun plan whose right is now Closed is not executed again (no executor, so no W3, call); the run completes with its stored execution kept and the diagnostic added")]
    public async Task AResumedPlan_OfAClosedRight_IsNotExecutedAgain()
    {
        var (rig, payload, begun) = await BegunRenewalRunAsync();
        ((Entity)rig.Rows.Rows[payload.RightId])[IpStatus.LifecycleColumn] = new OptionSetValue((int)IpStatus.ClosedLifecycle);

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Executor.Requests.Should().ContainSingle("only the first delivery executed; the resume executed nothing, so no RaiseRenewal reached W3");
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        RunRecorder.IsComplete(state.Status).Should().BeTrue();
        state.Execution.Should().BeEquivalentTo(begun.Execution, "the earlier delivery's execution state is kept (its effects may exist)");
        state.PlanHash.Should().Be(begun.PlanHash);
        state.Diagnostics.Should().ContainSingle(d => d.Kind == RunDiagnostics.SubjectInactiveKind);
        state.Diagnostics!.Count.Should().Be((begun.Diagnostics?.Count ?? 0) + 1, "the stored diagnostics are kept");
    }

    [Fact(DisplayName = "Q-IP-4043 (405a review F1) must-not-fire: a resumed begun plan whose right is still In force executes the stored plan as before")]
    public async Task AResumedPlan_OfAnActiveRight_IsExecuted()
    {
        var (rig, payload, begun) = await BegunRenewalRunAsync();

        (await rig.RunAsync(payload, deliveryCount: 2)).Status.Should().Be(JobStatus.Completed);

        rig.Executor.Requests.Should().HaveCount(2);
        PlanJson.Hash(rig.Executor.Requests[1].Plan).Should().Be(begun.PlanHash);
        rig.StoredState(EvaluationRig.RunId(payload)).Diagnostics?.Should().NotContain(d => d.Kind == RunDiagnostics.SubjectInactiveKind);
    }

    [Fact(DisplayName = "Q-IP-4043 (405a review F1) fail closed: a resumed plan whose right's lifecycle cannot be read is retried, never executed, and keeps its stored execution")]
    public async Task AResumedPlan_WithAnUnreadableLifecycle_IsRetried()
    {
        var (rig, payload, begun) = await BegunRenewalRunAsync();
        rig.Rows.Mock.Setup(e => e.RetrieveAsync("sprk_ipright", payload.RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse"));

        var outcome = await rig.RunAsync(payload, deliveryCount: 2);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(EvaluateActionJobHandler.SubjectStateUnavailableCode);
        rig.Executor.Requests.Should().ContainSingle();
        var state = rig.StoredState(EvaluationRig.RunId(payload));
        state.Status.Should().Be(RulesRunStatus.InProgress);
        state.Execution.Should().BeEquivalentTo(begun.Execution);
        RunRecorder.ExecutionBegan(state).Should().BeTrue("the next delivery still resumes the same plan");
    }

    [Fact(DisplayName = "Q-IP-4043 (405a review F1): the resume's diagnostic is kept under the cap: at 100 stored review items the last one gives way and the run is marked truncated")]
    public void TheResumeDiagnostic_IsNeverCappedAway()
    {
        var state = new RulesRunState();
        var stored = Enumerable.Range(0, RulesRunState.MaxDiagnostics)
            .Select(i => new RunDiagnostic("MissingFact", RunDiagnosticSeverity.Review, RuleKey: $"R{i}")).ToList();

        var kept = EvaluateActionJobHandler.WithSubjectInactive(stored, state);

        kept.Should().HaveCount(RulesRunState.MaxDiagnostics);
        kept[^1].Kind.Should().Be(RunDiagnostics.SubjectInactiveKind);
        kept.Take(RulesRunState.MaxDiagnostics - 1).Should().Equal(stored.Take(RulesRunState.MaxDiagnostics - 1));
        state.DiagnosticsTruncated.Should().BeTrue();

        var few = new RulesRunState();
        EvaluateActionJobHandler.WithSubjectInactive([stored[0]], few).Should().HaveCount(2);
        few.DiagnosticsTruncated.Should().BeFalse();
    }

    [Fact(DisplayName = "Q-IP-4043: the codes fit sprk_errorcode (50)")]
    public void TheCodes_FitTheColumn() =>
        EvaluateActionJobHandler.SubjectCodes.Should().OnlyContain(c => c.Length <= 50);

    [Fact(DisplayName = "Q-IP-4043: the lifecycle read is the right's own sprk_lifecycle, app-only through the job's service, and nothing else")]
    public async Task TheRead_IsTheLifecycleColumnOnly()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        var right = Guid.NewGuid();
        entities.Setup(e => e.RetrieveAsync("sprk_ipright", right, new[] { IpStatus.LifecycleColumn }, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_ipright", right) { [IpStatus.LifecycleColumn] = new OptionSetValue((int)IpStatus.ClosedLifecycle) });

        var (state, fault) = await EvaluateActionJobHandler.SubjectStateOfAsync(entities.Object, right, CancellationToken.None);

        state.Should().Be(EvaluateActionJobHandler.SubjectState.Closed);
        fault.Should().BeNull();
    }
}
