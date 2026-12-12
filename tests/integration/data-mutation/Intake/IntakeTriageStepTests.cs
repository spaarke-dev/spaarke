using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 016 (FR-10, owner decision 2026-11-28): the triage step of the REAL orchestrator over
/// <see cref="IntakeRunTestBed"/>. A request that is not an agreement, has no harness, or is classified below the threshold moves to Needs
/// triage, the run raises exactly ONE <see cref="SignalTriggerKind.IntakeNeedsTriage"/> trigger about the request (the Work Item itself is
/// the evaluation's: <c>SignalReevaluationJobTests.IntakeTriage</c>), and the run ends Completed (a no-op), the terminal write last. No AI
/// step, Action, door return or outbound message follows. A trigger that was not queued is a retryable failure, never a Completed run.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/integration/data-mutation/**</c>).</remarks>
public sealed class IntakeTriageStepTests
{
    public static TheoryData<string, int, double, bool> TriageCases => new()
    {
        { IntakeRunCodes.TriageNotAgreement, 100000000, 0.93, false },
        { IntakeRunCodes.TriageNoHarness, 100000002, 0.93, true },
        { IntakeRunCodes.TriageLowConfidence, 100000000, 0.84, true },
    };

    private static IntakeRunTestBed Bed(int requestType, double confidence, bool isAgreement)
    {
        var bed = new IntakeRunTestBed(requestType, confidence);
        if (!isAgreement)
        {
            bed.AgreementAi
                .Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
                .Callback(() => Interlocked.Increment(ref bed.ClassifyCalls))
                .ReturnsAsync(new AgreementClassifyResult { IsAgreement = false, Candidates = [], Composite = false, Reasoning = IntakeRunTestBed.SecretReasoning });
        }

        return bed;
    }

    [Theory]
    [MemberData(nameof(TriageCases))]
    public async Task ATriagedRequest_IsNeedsTriage_WithOneTrigger_AndTheRunCompletedLast(string code, int requestType, double confidence, bool isAgreement)
    {
        var bed = Bed(requestType, confidence, isAgreement);
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.Run(runId).State.Route!.TriageCode.Should().Be(code);
        bed.Triggers.Should().ContainSingle("exactly one triage trigger about the request, sourced by the run")
            .Which.Should().Be((SignalTriggerKind.IntakeNeedsTriage, IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, runId));
        SignalEvaluationTrigger.KindName(SignalTriggerKind.IntakeNeedsTriage).Should().Be("intake-needs-triage");
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed, "a triaged run ends Completed (a no-op), never Failed");
        bed.Dataverse.Writes[^1].Entity.Should().Be(IntakeRunStore.RunEntity);
        bed.Dataverse.Writes[^1].Fields[IntakeRunStore.RunStatus].Should().BeOfType<OptionSetValue>()
            .Which.Value.Should().Be((int)ProcessingJobStatus.Completed, "the terminal write is the run's last");

        // (d) Nothing after the classification that decided triage: no harness step, no persist, no door return, no job, no AI call more.
        // Task 021c-4: a request type with no classifier (policy question) is never sent to the agreement classifier.
        bed.ClassifyCalls.Should().Be(requestType == 100000002 ? 0 : 1);
        bed.Harness.StepCalls.Should().BeEmpty();
        bed.Harness.PersistCalls.Should().Be(0);
        bed.Door.Keys.Should().BeEmpty("no reply and no return through the door");
        bed.Enqueued.Should().BeEmpty("no job, no Action dispatch, no outbound message");

        // (f) ADR-015: ids and the reason code only.
        var logs = bed.Logs.AllText();
        logs.Should().Contain(code).And.NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning);
    }

    [Fact]
    public async Task ARedeliveryAfterTheRunCompleted_WritesNothing_AndQueuesNoSecondTrigger()
    {
        var bed = Bed(100000000, 0.93, false); // task 021c-4: a type with a classifier, so the AI call can be counted
        var runId = await bed.CreateRunAsync();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        var writes = bed.Dataverse.Writes.Count;

        var again = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        again.Status.Should().Be(JobStatus.Completed);
        bed.Dataverse.Writes.Count.Should().Be(writes, "a Completed run is terminal: a redelivery is a no-op");
        bed.Triggers.Should().ContainSingle();
        bed.ClassifyCalls.Should().Be(1, "a redelivery never calls the AI again");
    }

    [Fact]
    public async Task ARetryBeforeTheCompletedWrite_KeepsTheMarker_AndResendsTheSameTriggerKey_ThenCompletes()
    {
        var bed = Bed(100000002, 0.93, true);
        var runId = await bed.CreateRunAsync();
        var faulted = false;
        bed.Dataverse.RunWriteHook = (_, fields) =>
        {
            if (!faulted && fields.TryGetValue(IntakeRunStore.RunStatus, out var status) && status is OptionSetValue { Value: (int)ProcessingJobStatus.Completed })
            {
                faulted = true;
                return new TimeoutException("dataverse did not answer");
            }

            return null;
        };

        var first = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        first.Status.Should().Be(JobStatus.Failed, "the terminal write faulted: retried");
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress);
        bed.Run(runId).State.Markers.Should().ContainKey("triage");
        MarkerWrites(bed, runId, from: 0).Should().Be(1);
        var afterFirst = bed.Dataverse.RunWrites(runId).Count;

        var retried = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        retried.Status.Should().Be(JobStatus.Completed);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        MarkerWrites(bed, runId, from: afterFirst).Should().Be(0, "the triage marker is written once; the retry does not rewrite it");
        // Service Bus duplicate detection is off: the retry re-sends the SAME key (kind, subject, source). The evaluation raises no second
        // Signal for it (SignalReevaluationJobTests.IntakeTriage).
        var expected = (SignalTriggerKind.IntakeNeedsTriage, IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, runId);
        bed.Triggers.Should().HaveCount(2).And.OnlyContain(t => t.Equals(expected));
    }

    [Fact]
    public async Task ATriggerThatWasNotQueued_IsARetryableFailure_AndTheRunIsNotCompleted()
    {
        var bed = Bed(100000002, 0.93, true);
        bed.Signals.Setup(s => s.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed, "a false from the never-throwing enqueue is a transient failure: redelivered");
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress, "never Completed without its trigger, never Failed for a triage");
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.Logs.AllText().Should().Contain(IntakeRunCodes.TriageTriggerNotQueued);
    }

    [Fact]
    public async Task ATriggerNotQueuedOnTheFinalDelivery_HoldsTheRun_AndARedriveCompletesIt()
    {
        var bed = Bed(100000000, 0.93, false); // task 021c-4: a type with a classifier, so the AI call can be counted
        bed.Signals.Setup(s => s.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var runId = await bed.CreateRunAsync();

        var final = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, deliveryCount: 5), CancellationToken.None);

        final.Status.Should().Be(JobStatus.Poisoned, "dead-lettered for an administrator");
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress, "held: never Completed, never Failed");
        var run = bed.Run(runId);
        run.State.Held!.Code.Should().Be(IntakeRunCodes.Exhausted);
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorMessage)
            .Should().Contain(IntakeRunCodes.TriageTriggerNotQueued);

        // The queue is back: a re-drive resumes at the triage step, queues the trigger and completes the run.
        bed.Signals.Setup(s => s.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((SignalTriggerKind kind, string entity, Guid subject, Guid source, string? _, CancellationToken _) => bed.Triggers.Add((kind, entity, subject, source)))
            .ReturnsAsync(true);
        var redriven = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        redriven.Status.Should().Be(JobStatus.Completed);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.Run(runId).State.Held.Should().BeNull();
        bed.Triggers.Should().ContainSingle().Which.Kind.Should().Be(SignalTriggerKind.IntakeNeedsTriage);
        bed.ClassifyCalls.Should().Be(1, "the stored classification is never computed again");
    }

    // ── Review finding 3: a re-drive never undoes a completed triage ───────────────────────────────────────────────────────

    [Fact]
    public async Task ARedriveAfterTheTriageWasCompleted_LeavesTheStageInReview_AndOnlyResendsTheSameTrigger()
    {
        var approvals = new IntakeApprovalTestBed();
        var bed = approvals.Run;
        approvals.SetRequestColumn(IntakeRunStore.RequestType, new OptionSetValue(100000002)); // no harness: triaged
        bed.Signals.Setup(s => s.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var runId = await bed.CreateRunAsync();

        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, deliveryCount: 5), CancellationToken.None)).Status.Should().Be(JobStatus.Poisoned);
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.Run(runId).State.Markers.Should().ContainKey(IntakeRunStore.TriageStagedMarker, "the stage write is recorded on the run");

        // Before the administrator re-drives the held run, the item is raised (the nightly pass) and the claimer completes the triage.
        approvals.SetClaimer(IntakeApprovalTestBed.Alice.ContactId);
        (await approvals.Service().CompleteTriageAsync(IntakeApprovalTestBed.Http(IntakeApprovalTestBed.Alice), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None))
            .Outcome.Should().Be(IntakeApprovalOutcome.Done);
        bed.RequestStage().Should().Be(IntakeRequestStages.InReview);

        bed.Signals.Setup(s => s.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((SignalTriggerKind kind, string entity, Guid subject, Guid source, string? _, CancellationToken _) => bed.Triggers.Add((kind, entity, subject, source)))
            .ReturnsAsync(true);
        var writes = bed.Dataverse.Writes.Count;
        var redriven = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        redriven.Status.Should().Be(JobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.InReview,
            "the completed triage stands: the request is not put back in Needs triage, so the evaluation raises no second item");
        approvals.WritesSince(writes).Should().NotContain(w => w.Entity == IntakeRunStore.RequestEntity, "the stage is not written again");
        bed.Triggers.Should().ContainSingle().Which.Should().Be(
            (SignalTriggerKind.IntakeNeedsTriage, IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, runId), "the same key is sent again");
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
    }

    [Fact]
    public async Task RaiseNeedsTriage_ASecondPassOfTheSameRun_AfterTheTriageWasCompleted_WritesNoStage_TheEngineFailPathToo()
    {
        // RaiseNeedsTriageAsync is shared by the triage step and the engine-fail path (IntakeRunStore.FailFencedRunAsync), so the
        // marker guards both: a redelivered engine failure after the triage was completed is the same second pass.
        var approvals = await new IntakeApprovalTestBed().NeedsTriageAsync();
        approvals.SetClaimer(IntakeApprovalTestBed.Alice.ContactId);
        (await approvals.Service().CompleteTriageAsync(IntakeApprovalTestBed.Http(IntakeApprovalTestBed.Alice), IntakeRunTestBed.RequestId, Guid.NewGuid(), CancellationToken.None))
            .Outcome.Should().Be(IntakeApprovalOutcome.Done);
        approvals.Run.Triggers.Clear();
        var writes = approvals.Run.Dataverse.Writes.Count;

        var queued = await approvals.Run.Store.RaiseNeedsTriageAsync(IntakeRunTestBed.RequestId, approvals.RunId, null, CancellationToken.None);

        queued.Should().BeTrue();
        approvals.Run.RequestStage().Should().Be(IntakeRequestStages.InReview);
        approvals.WritesSince(writes).Should().BeEmpty("neither the stage nor the marker is written again");
        approvals.Run.Triggers.Should().ContainSingle().Which.SourceId.Should().Be(approvals.RunId);
    }

    [Fact]
    public async Task MustNotFire_RaiseNeedsTriage_OnARunThatNeverStagedIt_WritesTheStage_AndRecordsTheMarker()
    {
        var bed = Bed(100000002, 0.93, true);
        var runId = await bed.CreateRunAsync();
        // The run received the request (it is the request's current run), as the orchestrator's Receive step leaves it.
        (await bed.Store.WriteRequestStageAsync(IntakeRunTestBed.RequestId, runId, IntakeRequestStages.InReview, makeCurrentRun: true, IntakeStatusCycles.Receive, CancellationToken.None))
            .Should().BeTrue();
        bed.Run(runId).State.Markers.Should().NotContainKey(IntakeRunStore.TriageStagedMarker);

        (await bed.Store.RaiseNeedsTriageAsync(IntakeRunTestBed.RequestId, runId, null, CancellationToken.None)).Should().BeTrue();

        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.Run(runId).State.Markers[IntakeRunStore.TriageStagedMarker].Should().Be($"intake-triage-staged:{runId:N}");
    }

    [Theory]
    [InlineData(0.95, 0.93, true)] // a configured stricter threshold triages a 0.93
    [InlineData(0.90, 0.93, false)]
    [InlineData(0.20, 0.84, true)] // out of range: the default 0.85 applies, so a 0.84 is still triaged
    [InlineData(1.50, 0.93, false)] // out of range: the default applies, so a 0.93 still routes
    [InlineData(double.NaN, 0.84, true)]
    public async Task TheThreshold_IsReadFromTheOptions_AndBounded(double configured, double confidence, bool triaged)
    {
        var bed = new IntakeRunTestBed(confidence: confidence);
        bed.Options.CurrentValue = new IntakePipelineOptions { TriageConfidenceThreshold = configured };
        var runId = await bed.CreateRunAsync();

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        bed.Run(runId).State.Route!.TriageCode.Should().Be(triaged ? IntakeRunCodes.TriageLowConfidence : null);
        bed.RequestStage().Should().Be(triaged ? IntakeRequestStages.NeedsTriage : IntakeRequestStages.AwaitingApproval);
    }

    [Theory]
    [InlineData(0.85, 0.85)]
    [InlineData(0.5, 0.5)]
    [InlineData(1.0, 1.0)]
    [InlineData(0.49, IntakePipelineOptions.DefaultTriageConfidenceThreshold)]
    [InlineData(1.01, IntakePipelineOptions.DefaultTriageConfidenceThreshold)]
    [InlineData(double.PositiveInfinity, IntakePipelineOptions.DefaultTriageConfidenceThreshold)]
    public void TheEffectiveThreshold_IsTheSettingWithinItsBounds_ElseTheDefault(double configured, double effective)
    {
        new IntakePipelineOptions { TriageConfidenceThreshold = configured }.EffectiveTriageConfidenceThreshold().Should().Be(effective);
        new IntakePipelineOptions().EffectiveTriageConfidenceThreshold().Should().Be(0.85);
    }

    /// <summary>
    /// The marker writes among the run writes from <paramref name="from"/>: a stage-Route write that carries the triage marker and no
    /// status (the route decision write has no marker yet; the Completed write carries the status).
    /// </summary>
    private static int MarkerWrites(IntakeRunTestBed bed, Guid runId, int from) =>
        bed.Dataverse.RunWrites(runId).Skip(from).Count(w =>
            w.Fields.TryGetValue(IntakeRunStore.RunCurrentStage, out var stage) && stage as string == nameof(IntakeRunStage.Route)
            && !w.Fields.ContainsKey(IntakeRunStore.RunStatus)
            && w.Fields.TryGetValue(IntakeRunStore.RunState, out var json) && IntakeRunState.Parse(json as string).Markers.ContainsKey("triage"));
}
