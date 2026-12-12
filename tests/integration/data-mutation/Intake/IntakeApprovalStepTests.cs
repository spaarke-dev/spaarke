using FluentAssertions;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 016 follow-up: the approval slot (stage 8) of the REAL orchestrator over <see cref="IntakeRunTestBed"/>
/// obeys the triage step's rule. <see cref="SignalEvaluationTrigger.EnqueueAsync"/> never throws and answers false when it queued nothing;
/// that false is a retryable failure, and the final delivery holds the run, so a request is never left Awaiting approval with no Work Item
/// until the nightly pass. The <c>approve</c> marker is written only once the trigger was queued (one marker, the same key on a retry).
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/integration/data-mutation/**</c>).</remarks>
public sealed class IntakeApprovalStepTests
{
    private static void Queue(IntakeRunTestBed bed, bool queued)
    {
        bed.Signals.Setup(s => s.EnqueueAsync(It.IsAny<SignalTriggerKind>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((SignalTriggerKind kind, string entity, Guid subject, Guid source, string? _, CancellationToken _) =>
            {
                if (queued)
                {
                    bed.Triggers.Add((kind, entity, subject, source));
                }
            })
            .ReturnsAsync(queued);
        bed.QueueWithContext(queued);
    }

    [Fact]
    public async Task AQueuedTrigger_MarksTheRunAsWaiting_WithOneMarkerAndOneTrigger()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        bed.Run(runId).State.Markers.Should().ContainKey("approve");
        bed.Run(runId).State.Claim.Should().BeNull("the delivery's last write releases the claim");
        bed.Triggers.Should().ContainSingle().Which.Should().Be((SignalTriggerKind.IntakeAwaitingApproval, IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, runId));
    }

    [Fact]
    public async Task TheApprovalTrigger_CarriesTheOutputAndSubmittedDocuments_AsContextEvidence_2026_12_11()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var context = bed.TriggerContexts.Should().ContainSingle("the approval trigger is the one queued with context").Subject;
        bed.TriggerContextPolicies.Should().Equal(["POL-INTAKE-APPROVAL"], "the lines name the one policy they belong to");
        context.Select(l => (l.Kind, l.Ref, l.Tier, l.Text, l.Clause)).Should().Equal(
            ("document", $"sprk_document:{IntakeRunTestBed.OutputDocumentId:D}", "Fact", "Internal Redline", (string?)null),
            ("document", $"sprk_document:{IntakeRunTestBed.DocumentId:D}", "Fact", "Submitted document", (string?)null));
    }

    [Fact]
    public void ApprovalEvidence_LabelsTheOutputRoles_NumbersSeveralSubjects_AndARunWithNothingHasNoLines_2026_12_11()
    {
        Guid Id(int n) => Guid.Parse($"02900000-0000-4000-8000-{n:D12}");
        var state = new IntakeRunState
        {
            SubjectDocumentIds = [Id(1), Id(2)],
            Outputs = new IntakePersistedOutputs(
                new Dictionary<string, Guid> { ["redline"] = Id(10), ["clean"] = Id(11), ["external"] = Id(12), ["external@1"] = Id(20), ["other-role"] = Id(13) },
                new Dictionary<string, Guid>(), Id(10), ApprovalRequired: true, ReturnDocumentRoles: ["external", "clean"]),
        };

        IntakeRunJobHandler.ApprovalEvidence(state).Select(l => l.Text).Should().Equal(
            "External Redline (document 1)", "Clean copy (document 1)", "Internal Redline (document 1)", "other-role (document 1)",
            "External Redline (document 2)", "Submitted document 1", "Submitted document 2");
        IntakeRunJobHandler.ApprovalEvidence(state).Should().OnlyContain(l => l.Ref.StartsWith("sprk_document:") && l.Clause == null);

        IntakeRunJobHandler.ApprovalEvidence(new IntakeRunState { SubjectDocumentIds = [Id(1)] }).Select(l => l.Text)
            .Should().Equal(["Submitted document"], "no outputs: the submitted document only");
        // K4 (review): the clause table (the run's sprk_analysis row) is listed too, per subject, before the submitted documents.
        var withTable = new IntakeRunState
        {
            SubjectDocumentIds = [Id(1)],
            Outputs = new IntakePersistedOutputs(
                new Dictionary<string, Guid> { ["redline"] = Id(10) },
                new Dictionary<string, Guid> { ["analysis"] = Id(30), ["clause-table"] = Id(31) },
                Id(10), ApprovalRequired: true, ReturnDocumentRoles: ["external"]),
        };
        var lines = IntakeRunJobHandler.ApprovalEvidence(withTable);
        lines.Select(l => (l.Text, l.Ref)).Should().Equal(
            ("Internal Redline", $"sprk_document:{Id(10):D}"),
            ("Clause table", $"sprk_analysis:{Id(30):D}"),
            ("Submitted document", $"sprk_document:{Id(1):D}"));
        lines.Should().OnlyContain(l => l.Clause == null);

        IntakeRunJobHandler.ApprovalEvidence(new IntakeRunState()).Should().BeEmpty("nothing to cite: no lines, and the trigger is queued the same way");
    }

    [Fact]
    public async Task ATriggerThatWasNotQueued_IsARetryableFailure_AndTheRunIsNotMarkedAsWaiting()
    {
        var bed = new IntakeRunTestBed();
        Queue(bed, queued: false);
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed, "a false from the never-throwing enqueue is a transient failure: redelivered");
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress);
        bed.Run(runId).State.Markers.Should().NotContainKey("approve", "the run is not marked as waiting without its trigger");
        bed.Logs.AllText().Should().Contain(IntakeRunCodes.ApprovalTriggerNotQueued);
    }

    [Fact]
    public async Task ATriggerNotQueuedOnTheFinalDelivery_HoldsTheRun_AndARedriveCompletesIt()
    {
        var bed = new IntakeRunTestBed();
        Queue(bed, queued: false);
        var runId = await bed.CreateRunAsync();

        var final = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, deliveryCount: 5), CancellationToken.None);

        final.Status.Should().Be(JobStatus.Poisoned, "dead-lettered for an administrator");
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress, "held: never Completed, never Failed");
        var held = bed.Run(runId);
        held.State.Held!.Code.Should().Be(IntakeRunCodes.Exhausted);
        held.State.Markers.Should().NotContainKey("approve", "the approval marker is not written for a trigger that was never queued");
        held.State.Claim.Should().BeNull("the hold releases the claim");
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorMessage)
            .Should().Contain(IntakeRunCodes.ApprovalTriggerNotQueued);

        // The queue is back: a re-drive resumes at the approval slot, queues the trigger and marks the run as waiting.
        Queue(bed, queued: true);
        var redriven = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        redriven.Status.Should().Be(JobStatus.Completed);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress, "waiting for the approval");
        var waiting = bed.Run(runId);
        waiting.State.Markers.Should().ContainKey("approve");
        waiting.State.Held.Should().BeNull();
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        bed.Triggers.Should().ContainSingle().Which.Kind.Should().Be(SignalTriggerKind.IntakeAwaitingApproval);
        bed.ClassifyCalls.Should().Be(1, "the stored classification is never computed again");
        bed.Harness.PersistCalls.Should().Be(1, "the stored outputs are never filed again");
    }

    [Fact]
    public async Task ARedeliveryWhileWaiting_KeepsTheOneMarkerAndItsKey_AndResendsTheSameTrigger()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        var markers = bed.Run(runId).State.Markers.ToDictionary(kv => kv.Key, kv => kv.Value);

        var again = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        again.Status.Should().Be(JobStatus.Completed);
        bed.Run(runId).State.Markers.Should().BeEquivalentTo(markers, "one marker, the same key");
        var expected = (SignalTriggerKind.IntakeAwaitingApproval, IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId, runId);
        bed.Triggers.Should().HaveCount(2).And.OnlyContain(t => t.Equals(expected), "the same key: the evaluation raises no second Signal");
    }
}
