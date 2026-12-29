using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// The intake run orchestrator's write path (spaarke-intake-pipeline-r1 task 013, spec FR-07 b–e, FR-10, NFR-06, NFR-08): what a
/// run writes to <c>sprk_processingjob</c> and <c>sprk_servicerequest</c>, in which order, and what it never writes twice.
/// Real handler, store and registry over the in-memory Dataverse boundary of <see cref="IntakeRunTestBed"/>.
/// </summary>
/// <remarks>Maintain-class (ADR-038): the at-least-once, terminal-last, triage and kill-switch guarantees doors, operators
/// and the approval endpoint rely on.</remarks>
public sealed class IntakeRunJobHandlerTests
{
    // ── The run from Receive to Awaiting approval ─────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_NdaRequest_StoresEveryStageAndWaitsInAwaitingApproval()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var run = bed.Run(runId);
        run.Status.Should().Be((int)ProcessingJobStatus.InProgress, "Awaiting approval is a wait, not a terminal state");
        run.CurrentStage.Should().Be(nameof(IntakeRunStage.Approve));
        run.State.Completed.Should().Equal("Receive", "Store", "Classify", "Route", "Analyse", "Build", "Persist");
        run.State.Classification.Should().Be(new IntakeClassification(true, "nda", 0.93));
        run.State.Markers.Should().ContainKey("approve");
        run.State.Claim.Should().BeNull("the delivery's last write releases the claim");
        run.HarnessKey.Should().Be("nda");
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);

        // Lookups are written as references (task 011 finding 1): the request's current run and the run's output document.
        bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId).GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun)
            .Should().BeEquivalentTo(new EntityReference(IntakeRunStore.RunEntity, runId), o => o.Including(r => r.LogicalName).Including(r => r.Id));
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<EntityReference>(IntakeRunStore.RunOutputDocument)
            .Should().BeEquivalentTo(new EntityReference(IntakeRunStore.DocumentEntity, IntakeRunTestBed.OutputDocumentId), o => o.Including(r => r.LogicalName).Including(r => r.Id));
        bed.ClassifyCalls.Should().Be(1);
        bed.Harness.PersistCalls.Should().Be(1);
        bed.Door.Keys.Should().BeEmpty("nothing returns before approval");
    }

    [Fact]
    public async Task ProcessAsync_ApprovedRun_ReturnsOnceThroughTheDoorAndWritesCompletedLast()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        bed.Approve(runId);
        var writesBefore = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        bed.Door.Keys.Should().Equal($"intake-return:{runId:N}");
        bed.ClassifyCalls.Should().Be(1, "the stored classification is reused");
        bed.Harness.PersistCalls.Should().Be(1);

        // Terminal last: the status Completed write is the last write of the run, after the request's Returned write.
        var delivery = bed.Dataverse.Writes.Skip(writesBefore).ToList();
        var last = delivery[^1];
        last.Entity.Should().Be(IntakeRunStore.RunEntity);
        ((OptionSetValue)last.Fields[IntakeRunStore.RunStatus]!).Value.Should().Be((int)ProcessingJobStatus.Completed);
        delivery.Take(delivery.Count - 1).Should().NotContain(w => w.Fields.ContainsKey(IntakeRunStore.RunStatus),
            "no other write of the delivery touches the status");
        delivery.FindIndex(w => w.Entity == IntakeRunStore.RequestEntity).Should().BeLessThan(delivery.Count - 1);
    }

    // ── FR-07c: terminal first ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_RunAlreadyCompleted_IsANoOpWithNoWrite()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        bed.Approve(runId);
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        var writes = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.Door.Keys.Should().HaveCount(1);
    }

    // ── FR-07b: duplicate delivery ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_SameMessageDeliveredTwiceConcurrently_RunsAiAndPersistOnce()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var job = IntakeRunTestBed.Job(runId);

        // The race that matters: the second delivery reads the run BEFORE the first claims it, and only acts on that read
        // once the first is already inside the AI call. A check-then-set claim lets it in on its stale read.
        var secondHasRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstIsClassifying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The first delivery stays inside the AI call until the second has finished (#2067). Otherwise the second's #3688
        // re-read could run after the first had released its claim: a redelivery of a run awaiting approval, which rightly
        // completes as a no-op, so the race this test pins (refused while the claim is live) was not always the one run.
        var oneDeliveryFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        bed.Dataverse.RunReadGate = () => Interlocked.Increment(ref reads) switch
        {
            1 => secondHasRead.Task.WaitAsync(TimeSpan.FromSeconds(30)),
            2 => SignalThenWait(secondHasRead, firstIsClassifying.Task),
            _ => Task.CompletedTask,
        };
        bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                Interlocked.Increment(ref bed.ClassifyCalls);
                firstIsClassifying.TrySetResult();
                // Only the other delivery can finish while this one is inside the call.
                await oneDeliveryFinished.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return IntakeRunTestBed.Classified();
            });

        async Task<JobOutcome> Deliver()
        {
            try
            {
                return await bed.CreateHandler().ProcessAsync(job, CancellationToken.None);
            }
            finally
            {
                oneDeliveryFinished.TrySetResult();
            }
        }

        var outcomes = await Task.WhenAll(Task.Run(Deliver), Task.Run(Deliver));

        outcomes.Select(o => o.Status).Should().BeEquivalentTo([JobStatus.Completed, JobStatus.Failed],
            "exactly one delivery claims the run; the other's claim write is refused on its stale version and it is retried");
        bed.ClassifyCalls.Should().Be(1);
        bed.Harness.StepCalls.Should().OnlyContain(kv => kv.Value == 1);
        bed.Harness.PersistCalls.Should().Be(1);
        bed.Harness.CreatedDocuments.Should().HaveCount(1);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    [Fact]
    public async Task ProcessAsync_RedeliveredWhileAwaitingApproval_CreatesNothingAndSendsNothing()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        var markers = bed.Run(runId).State.Markers.ToDictionary(kv => kv.Key, kv => kv.Value);

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.ClassifyCalls.Should().Be(1);
        bed.Harness.StepCalls.Should().OnlyContain(kv => kv.Value == 1);
        bed.Harness.PersistCalls.Should().Be(1);
        bed.Door.Keys.Should().BeEmpty();
        bed.Run(runId).State.Markers.Should().BeEquivalentTo(markers);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress);
    }

    [Fact]
    public async Task ProcessAsync_ClaimHeldByAnotherLiveDelivery_WritesNothingAndIsRetried()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        SetClaim(bed, runId, owner: "another-delivery", bed.Time.GetUtcNow());
        var writes = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        var final = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, deliveryCount: JobContract.MaxDeliveryCount), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        final.Status.Should().Be(JobStatus.Poisoned);
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task ProcessAsync_SameJobRedeliveredAfterACrashThatLeftItsClaim_TakesItBackAfterOneMinute()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var jobId = Guid.NewGuid();
        SetClaim(bed, runId, owner: IntakeRunStore.ClaimOwner(jobId), bed.Time.GetUtcNow());

        var tooSoon = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId), CancellationToken.None);
        bed.Time.Advance(IntakeRunStore.OwnerTakeoverAge);
        var redelivered = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 2), CancellationToken.None);

        tooSoon.Status.Should().Be(JobStatus.Failed, "a duplicate send of the same job arrives within seconds and must not run");
        redelivered.Status.Should().Be(JobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    // ── Review F1: the claim heartbeat ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(20)] // the default
    [InlineData(5)]  // the shortest the option allows
    public async Task ProcessAsync_SameMessageRedeliveredWhileTheFirstDeliveryIsInALongAiCall_TheHeartbeatKeepsTheClaimAndTheRedeliveryWritesNothing(
        int heartbeatSeconds)
    {
        var bed = new IntakeRunTestBed();
        bed.Options.CurrentValue = new IntakePipelineOptions { ClaimHeartbeatSeconds = heartbeatSeconds };
        var runId = await bed.CreateRunAsync();
        var jobId = Guid.NewGuid();

        // The first delivery is in the AI call for two minutes, past its message lock; Service Bus redelivers the SAME message.
        var firstInAi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstResult = new TaskCompletionSource<AgreementClassifyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstInAi.SetResult();
                    return firstResult.Task;
                }

                // Only a delivery that took the run over gets here; it answers at once so the takeover shows as a run.
                return Task.FromResult(IntakeRunTestBed.Classified());
            });

        var first = Task.Run(() => bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 1), CancellationToken.None));
        await firstInAi.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var owner = bed.Run(runId).State.Claim!.Owner;
        var claimedAt = bed.Time.GetUtcNow();

        await AdvanceThroughBeatsAsync(bed, owner, TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(heartbeatSeconds));

        var redelivered = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 2), CancellationToken.None);

        redelivered.Status.Should().Be(JobStatus.Failed, "the claim is live: the holder is still heartbeating");
        calls.Should().Be(1, "the redelivery never reaches the AI call");
        bed.Run(runId).State.Claim!.Owner.Should().Be(owner, "the redelivery did not take the run over");
        bed.Run(runId).State.Claim!.At.Should().BeAfter(claimedAt, "the holder refreshed its claim while it waited on the AI");

        firstResult.SetResult(IntakeRunTestBed.Classified());
        (await first.WaitAsync(TimeSpan.FromSeconds(30))).Status.Should().Be(JobStatus.Completed);
        bed.Harness.StepCalls.Should().OnlyContain(kv => kv.Value == 1);
        bed.Harness.PersistCalls.Should().Be(1);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    [Fact]
    public async Task ProcessAsync_HolderWhoseHeartbeatsCannotLand_IsTakenOverAfterTheTakeoverAgeAndItsAiCallIsCancelledWithNoFurtherWrite()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var jobId = Guid.NewGuid();
        var beat = IntakeRunStore.ClaimHeartbeat(bed.Options.CurrentValue.ClaimHeartbeatSeconds);

        var firstInAi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondInAi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondResult = new TaskCompletionSource<AgreementClassifyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementClassifyRequest _, CancellationToken token) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    // An AI call that honours its token and never answers on its own.
                    token.Register(() => firstCancelled.TrySetResult());
                    firstInAi.SetResult();
                    return new TaskCompletionSource<AgreementClassifyResult>().Task.WaitAsync(token);
                }

                secondInAi.SetResult();
                return secondResult.Task;
            });

        var first = Task.Run(() => bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 1), CancellationToken.None));
        await firstInAi.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var firstOwner = bed.Run(runId).State.Claim!.Owner;

        // The first delivery's heartbeats fail (its Dataverse connection is down); every other write lands.
        var heartbeatsDown = 1;
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bed.Dataverse.RunWriteHook = (state, fields) =>
        {
            if (Volatile.Read(ref heartbeatsDown) == 1 && fields.Count == 1 && state.Claim?.Owner == firstOwner)
            {
                Volatile.Read(ref refused).TrySetResult();
                return new TimeoutException("seeded: the holder's Dataverse write timed out");
            }

            return null;
        };
        for (var silent = TimeSpan.Zero; silent < IntakeRunStore.OwnerTakeoverAge; silent += beat)
        {
            Volatile.Write(ref refused, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            var thisBeat = Volatile.Read(ref refused).Task;
            bed.Time.Advance(beat);
            await thisBeat.WaitAsync(TimeSpan.FromSeconds(30));
        }

        var second = Task.Run(() => bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 2), CancellationToken.None));
        await secondInAi.Task.WaitAsync(TimeSpan.FromSeconds(30));
        bed.Run(runId).State.Claim!.Owner.Should().NotBe(firstOwner, "a claim with no landed heartbeat for the takeover age is taken over");
        var writesBeforeTheOverrunBeats = bed.Dataverse.Writes.Count;

        // The holder's connection comes back: its next beat finds the claim taken over, and its AI call is cancelled.
        Volatile.Write(ref heartbeatsDown, 0);
        bed.Time.Advance(beat);
        await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var overrun = await first.WaitAsync(TimeSpan.FromSeconds(30));

        overrun.Status.Should().Be(JobStatus.Failed, "its claim was taken over by the redelivery");
        bed.Dataverse.Writes.Skip(writesBeforeTheOverrunBeats)
            .Where(w => w.Entity == IntakeRunStore.RunEntity && w.Fields.TryGetValue(IntakeRunStore.RunState, out var json)
                && IntakeRunState.Parse(json as string).Claim?.Owner == firstOwner)
            .Should().BeEmpty("the overrun delivery's fence refuses every further write");

        secondResult.SetResult(IntakeRunTestBed.Classified());
        (await second.WaitAsync(TimeSpan.FromSeconds(30))).Status.Should().Be(JobStatus.Completed);
        calls.Should().Be(2);
        bed.Harness.StepCalls.Should().OnlyContain(kv => kv.Value == 1);
        bed.Harness.PersistCalls.Should().Be(1);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    /// <summary>
    /// Advances fake time by <paramref name="total"/> one beat at a time and lets each beat's refresh by <paramref name="owner"/>
    /// land before the next. A beat that does not land within the wait is not failed here: whether the claim stayed live is what
    /// the caller's assertions decide (and what the seeding proof, heartbeat removed, shows failing).
    /// </summary>
    private static async Task AdvanceThroughBeatsAsync(IntakeRunTestBed bed, string owner, TimeSpan total, TimeSpan beat)
    {
        for (var elapsed = TimeSpan.Zero; elapsed < total; elapsed += beat)
        {
            var target = bed.Time.GetUtcNow() + beat;
            var landed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bed.Dataverse.RunWriteHook = (state, _) =>
            {
                if (state.Claim is { } claim && claim.Owner == owner && claim.At >= target)
                {
                    landed.TrySetResult();
                }

                return null;
            };
            bed.Time.Advance(beat);
            try
            {
                await landed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                // No refresh landed for this beat (see the summary).
            }
        }

        bed.Dataverse.RunWriteHook = null;
    }

    // ── FR-10: triage slot ───────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(100000002, 0.93, IntakeRunCodes.TriageNoHarness)] // policy question: no intake-harness Binding
    [InlineData(100000000, 0.84, IntakeRunCodes.TriageLowConfidence)] // NDA below the 0.85 threshold
    public async Task ProcessAsync_NoHarnessOrConfidenceBelowThreshold_HandsOffToTriageAndCompletesNotFailed(
        int requestType, double confidence, string expectedCode)
    {
        var bed = new IntakeRunTestBed(requestType, confidence);
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed, "a triaged run ends Completed (a no-op), never Failed");
        var run = bed.Run(runId);
        run.State.Route!.TriageCode.Should().Be(expectedCode);
        run.State.Markers.Should().ContainKey("triage");
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.Harness.StepCalls.Should().BeEmpty("no AI output is produced for a triaged request");
        bed.Harness.PersistCalls.Should().Be(0);
        bed.Dataverse.RunWrites(runId)[^1].Fields[IntakeRunStore.RunStatus].Should().BeOfType<OptionSetValue>()
            .Which.Value.Should().Be((int)ProcessingJobStatus.Completed, "the terminal write is last");
    }

    [Fact]
    public async Task ProcessAsync_ConfidenceExactlyAtThreshold_RoutesToTheHarness()
    {
        var bed = new IntakeRunTestBed(confidence: 0.85);
        var runId = await bed.CreateRunAsync();

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        bed.Run(runId).State.Route!.HarnessKey.Should().Be("nda");
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    // ── NFR-08: harness kill switch ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_HarnessDisabled_HoldsWithAttention_AndReEnablingAndRedrivingResumes()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        bed.Options.CurrentValue = new IntakePipelineOptions { Harnesses = { ["nda"] = false } };

        var held = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        held.Status.Should().Be(JobStatus.Poisoned);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress, "held is neither Failed nor Completed");
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        row.GetAttributeValue<string>(IntakeRunStore.RunErrorCode).Should().Be(IntakeRunCodes.HarnessDisabled);
        row.GetAttributeValue<string>(IntakeRunStore.RunErrorMessage).Should().Contain("re-drive");
        bed.Harness.StepCalls.Should().BeEmpty();
        bed.ClassifyCalls.Should().Be(1);

        bed.Options.CurrentValue = new IntakePipelineOptions();
        var resumed = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        resumed.Status.Should().Be(JobStatus.Completed);
        bed.ClassifyCalls.Should().Be(1, "the stored classification is not repeated on resume");
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).Contains(IntakeRunStore.RunErrorCode).Should().BeFalse("resuming clears the attention text");
    }

    [Fact]
    public async Task ProcessAsync_AiSwitchedOff_HoldsTheRunInsteadOfFailingIt()
    {
        var bed = new IntakeRunTestBed();
        bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FeatureDisabledException("ai.agreement.disabled", "off"));
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress);
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorCode).Should().Be(IntakeRunCodes.AiDisabled);
    }

    // ── FR-07d: exhausted run ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_FinalDeliveryFails_IsDeadLetteredWithAttentionAndNeverCompleted()
    {
        var bed = new IntakeRunTestBed();
        bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AgreementAiException(AgreementAiException.CompletionFailed, ConsumerTypes.AgreementClassify, "model call failed"));
        var runId = await bed.CreateRunAsync();

        var early = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, deliveryCount: 1), CancellationToken.None);

        early.Status.Should().Be(JobStatus.Failed, "a transient failure before the final delivery is retried");
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorCode).Should().BeNull("a retried failure writes no attention text");

        var final = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, deliveryCount: JobContract.MaxDeliveryCount), CancellationToken.None);

        final.Status.Should().Be(JobStatus.Poisoned);
        final.ErrorMessage.Should().Be(IntakeRunCodes.Exhausted);
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        row.GetAttributeValue<OptionSetValue>(IntakeRunStore.RunStatus).Value.Should().NotBe((int)ProcessingJobStatus.Completed);
        row.GetAttributeValue<string>(IntakeRunStore.RunErrorCode).Should().Be(IntakeRunCodes.Exhausted);
        row.GetAttributeValue<string>(IntakeRunStore.RunErrorMessage).Should().Contain(AgreementAiException.CompletionFailed);
        bed.Run(runId).State.Held!.Stage.Should().Be(nameof(IntakeRunStage.Classify));
    }

    // ── FR-07e / NFR-06: no content, correlation everywhere ───────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_PayloadLogsAndRunRows_CarryNoContentAndEveryLogScopeCarriesTheCorrelationId()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var job = IntakeRunTestBed.Job(runId);

        await bed.CreateHandler().ProcessAsync(job, CancellationToken.None);
        bed.Approve(runId);
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        var payload = job.Payload!.RootElement.GetRawText();
        payload.Should().NotContain("CONFIDENTIAL").And.NotContain("CLASSIFIER");
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(payload)!.Keys.Should().BeEquivalentTo(["requestId", "runId"]);

        var written = IntakeAssertions.Json(bed.Dataverse.Writes.Select(w => w.Fields.ToDictionary(f => f.Key, f => f.Value?.ToString())));
        written.Should().NotContain("CONFIDENTIAL").And.NotContain("CLASSIFIER");

        var logs = bed.Logs.AllText();
        logs.Should().NotContain("CONFIDENTIAL").And.NotContain("CLASSIFIER");
        bed.Logs.Entries.Where(e => e.Message.Contains("Intake run", StringComparison.Ordinal) || e.Message.Contains("Intake request", StringComparison.Ordinal))
            .Should().NotBeEmpty()
            .And.OnlyContain(e => IntakeAssertions.HasCorrelation(e.Scopes, IntakeRunTestBed.CorrelationId),
                "every log line of the run is written inside the run's correlation scope");
    }

    // ── Intake rows only (notes/decisions.md 2026-11-27) ─────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_RequestWithNoIntakeStage_IsNeverProcessedOrWritten()
    {
        var bed = new IntakeRunTestBed(intakeStage: null); // an ontology outbound inquiry row
        var runId = await bed.CreateRunAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Failed);
        bed.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.RequestEntity);
        bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task ProcessAsync_ContentThatIsNotADocumentOfTheRequest_GoesToTriageBeforeAnyAiCall()
    {
        var bed = new IntakeRunTestBed();
        var stranger = Guid.Parse("01300000-0000-4000-8000-0000000000e9");
        bed.Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, stranger)
        {
            ["statecode"] = new OptionSetValue(0),
            [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, Guid.NewGuid()),
        });
        var runId = await bed.CreateRunAsync("other-key", stranger);

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage, "a person decides; the request is not left In review behind a dead run");
        bed.Run(runId).State.Markers.Should().ContainKey("triage");
        bed.TextReads.Should().Be(0);
        bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task ProcessAsync_OlderRunReDrivenWhileANewerRunIsLive_NeverTakesTheRequestFromIt()
    {
        var bed = new IntakeRunTestBed();
        var newer = await bed.CreateRunAsync("console-submit");
        bed.Dataverse.Seed(Clone(bed.Dataverse.Get(IntakeRunStore.RunEntity, newer), IntakeRunStore.RunStatus, new OptionSetValue((int)ProcessingJobStatus.InProgress)));
        bed.Dataverse.Seed(Clone(bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            IntakeRunStore.RequestCurrentRun, new EntityReference(IntakeRunStore.RunEntity, newer)));
        var older = await bed.CreateRunAsync("front-door-submit");

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(older), CancellationToken.None);

        bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId)
            .GetAttributeValue<EntityReference>(IntakeRunStore.RequestCurrentRun).Id.Should().Be(newer);
        bed.RequestStage().Should().Be(IntakeRequestStages.Submitted, "only the current run writes the request's stage");
    }

    private static Entity Clone(Entity row, string column, object value)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var attribute in row.Attributes)
        {
            copy[attribute.Key] = attribute.Value;
        }

        copy[column] = value;
        return copy;
    }

    // ── Run create (doors) ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateRunAsync_SamePassKeyTwice_CreatesOneRunWhoseRequestIsAReference()
    {
        var bed = new IntakeRunTestBed();

        var first = await bed.CreateRunAsync("front-door-submit");
        var second = await bed.CreateRunAsync("front-door-submit");

        second.Should().Be(first);
        bed.Dataverse.Writes.Where(w => w.Entity == IntakeRunStore.RunEntity).Should().ContainSingle();
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, first);
        row[IntakeRunStore.RunRequest].Should().BeOfType<EntityReference>().Which.Id.Should().Be(IntakeRunTestBed.RequestId);
        row.GetAttributeValue<OptionSetValue>(IntakeRunStore.RunJobType).Value.Should().Be((int)ProcessingJobType.IntakeRun);
        row.GetAttributeValue<OptionSetValue>(IntakeRunStore.RunStatus).Value.Should().Be((int)ProcessingJobStatus.Pending);
        row.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(
            new EntityReference("team", IntakeRunTestBed.RunOwnerTeamId), o => o.Including(r => r.LogicalName).Including(r => r.Id));
        bed.Ownership.Verify(o => o.ResolveOwnerAsync(
            It.Is<RecordOwnershipContext>(c => c.Parents.Any(p => p.EntityLogicalName == IntakeRunStore.RequestEntity && p.RecordId == IntakeRunTestBed.RequestId)),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task CreateRunAsync_NoOwnerTeamResolvesForTheRequest_RefusesAndCreatesNothing()
    {
        var bed = new IntakeRunTestBed();
        bed.Ownership
            .Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordOwnerResolution.Refused(RecordOwnerRefusal.SecureParentNotIsolated, "the request's matter is flagged secure but not isolated"));

        var create = () => bed.CreateRunAsync();

        (await create.Should().ThrowAsync<IntakeRunOwnerRefusedException>())
            .Which.RefusalCode.Should().Be(RecordOwnerRefusal.SecureParentNotIsolated);
        bed.Dataverse.Writes.Should().BeEmpty("a run the resolver gives no owner is never written (fail closed)");
    }

    // ── Task 021c-1: several subject documents in one run (design §3–§4, owner answers 2026-12-02) ───────────────────

    private static readonly Guid SecondDocumentId = Guid.Parse("01300000-0000-4000-8000-0000000000d3");
    private static readonly Guid ThirdDocumentId = Guid.Parse("01300000-0000-4000-8000-0000000000d4");
    private static readonly Guid FourthDocumentId = Guid.Parse("01300000-0000-4000-8000-0000000000d5");

    /// <summary>Two filed documents, both ticked by the requester (fixed subjects), both classified as NDAs.</summary>
    private static async Task<(IntakeRunTestBed Bed, Guid RunId)> TwoFixedSubjectsAsync(bool externalEngineSteps = false)
    {
        var bed = new IntakeRunTestBed { Harness = new RecordingHarness("nda", externalEngineSteps) };
        bed.SeedDocument(SecondDocumentId);
        bed.ClassifyAs(IntakeRunTestBed.DocumentId, "nda", 0.93);
        bed.ClassifyAs(SecondDocumentId, "nda", 0.91);
        var runId = await bed.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, SecondDocumentId]);
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId, SecondDocumentId);
        return (bed, runId);
    }

    [Fact]
    public async Task ProcessAsync_TwoFixedSubjects_RunsEachStepForEachSubjectUnderItsOwnKey_AndPersistsBothUnderOneApproval()
    {
        var (bed, runId) = await TwoFixedSubjectsAsync();

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var run = bed.Run(runId);
        run.State.Completed.Should().Equal("Receive", "Store", "Classify", "Route", "Analyse", "Build", "Persist");
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        run.State.Steps.Keys.Should().BeEquivalentTo("segment", "segment@1", "edit-plan", "edit-plan@1", "redline", "redline@1");

        // Step-major, one subject after the other; each call sees its own subject and that subject's completed steps by name.
        bed.Harness.Calls.Select(c => (c.Step, c.Subject)).Should().Equal(
            ("segment", 0), ("segment", 1), ("edit-plan", 0), ("edit-plan", 1), ("redline", 0), ("redline", 1));
        bed.Harness.Calls.Where(c => c.Subject == 0).Should().OnlyContain(c => c.Content.SequenceEqual(new[] { IntakeRunTestBed.DocumentId }));
        bed.Harness.Calls.Where(c => c.Subject == 1).Should().OnlyContain(c => c.Content.SequenceEqual(new[] { SecondDocumentId }));
        bed.Harness.Calls.Single(c => c is { Step: "redline", Subject: 1 }).Completed.Should().Equal("edit-plan", "segment");

        // Persist once per subject, merged: subject 0 keeps today's keys, subject 1's are "@1"; the run shows subject 0's output.
        bed.Harness.Persists.Select(p => p.Subject).Should().Equal(0, 1);
        bed.Harness.Persists.Should().OnlyContain(p => p.Completed.SequenceEqual(new[] { "edit-plan", "redline", "segment" }));
        run.State.Outputs!.DocumentIdsByRole.Should().BeEquivalentTo(new Dictionary<string, Guid>
        {
            ["redline"] = IntakeRunTestBed.OutputDocumentId,
            ["redline@1"] = RecordingHarness.OutputFor(1),
        });
        run.State.Outputs.OutputDocumentId.Should().Be(IntakeRunTestBed.OutputDocumentId);
        run.State.Outputs.ReturnDocumentRoles.Should().Equal("redline");
        run.State.SubjectDocumentIds.Should().Equal(IntakeRunTestBed.DocumentId, SecondDocumentId);
        run.State.Classification.Should().Be(new IntakeClassification(true, "nda", 0.93), "Classification stays subject 0's");
        run.State.Classifications.Should().HaveCount(2);
        run.State.AssertedSubjectIds.Should().BeNull("both subjects are classified as the request type's document");
        bed.ClassifyCalls.Should().Be(2);
        bed.Triggers.Should().ContainSingle(t => t.Kind == Sprk.Bff.Api.Services.Signals.SignalTriggerKind.IntakeAwaitingApproval, "one approval for the whole run");
    }

    [Fact]
    public async Task ProcessAsync_TwoFixedSubjectsApproved_PassesTheRunsSubjectCountToTheDoor()
    {
        // Task 021 review: the door returns subjects 0..N-1 from the run's own subject count, so the handler must pass it (1 when the
        // state has no subjects: a single-subject run below).
        var (bed, runId) = await TwoFixedSubjectsAsync();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        bed.Approve(runId);

        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        bed.Door.SubjectCounts.Should().Equal(2);
        bed.Door.Subjects.Single().Should().Equal(IntakeRunTestBed.DocumentId, SecondDocumentId);

        var single = new IntakeRunTestBed();
        var singleRun = await single.CreateRunAsync();
        await single.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(singleRun), CancellationToken.None);
        single.Approve(singleRun);
        await single.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(singleRun), CancellationToken.None);
        single.Door.SubjectCounts.Should().Equal(1);
        single.Door.Subjects.Single().Should().Equal(IntakeRunTestBed.DocumentId);
    }

    public static TheoryData<string> TwoSubjectCrashPoints() => new()
    {
        "classify:first-document",
        "step:segment@1",
        "step:edit-plan@1",
        "step:redline",
        "stage:Persist",
    };

    [Theory]
    [MemberData(nameof(TwoSubjectCrashPoints))]
    public async Task ProcessAsync_TwoSubjects_CrashRightAfterAResultWasStored_ResumesWithoutRunningAnyStoredStepOrClassificationAgain(string crashPoint)
    {
        var (bed, runId) = await TwoFixedSubjectsAsync();
        bed.Dataverse.CrashAfter(crashPoint switch
        {
            "classify:first-document" => s => s.Classifications is { Count: 1 },
            "stage:Persist" => s => s.IsCompleted(IntakeRunStage.Persist),
            _ => s => s.Steps.ContainsKey(crashPoint["step:".Length..]),
        });
        var jobId = Guid.NewGuid();

        var crashed = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 1), CancellationToken.None);
        var resumed = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId, jobId, deliveryCount: 2), CancellationToken.None);

        crashed.Status.Should().Be(JobStatus.Failed, "the crash is retried");
        resumed.Status.Should().Be(JobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        bed.ClassifyCalls.Should().Be(2, "each document is classified once");
        bed.Harness.StepCalls.Should().BeEquivalentTo(new Dictionary<string, int> { ["segment"] = 2, ["edit-plan"] = 2, ["redline"] = 2 },
            "each subject's step runs once: a stored step is never run again");
        bed.Run(runId).State.Steps.Should().HaveCount(6);
    }

    [Fact]
    public async Task ProcessAsync_TwoSubjects_DuplicateDeliveryWhileAwaitingApproval_AddsNothing()
    {
        var (bed, runId) = await TwoFixedSubjectsAsync();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        var before = bed.Run(runId).State;

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var after = bed.Run(runId).State;
        bed.ClassifyCalls.Should().Be(2);
        bed.Harness.StepCalls.Should().OnlyContain(kv => kv.Value == 2);
        bed.Harness.PersistCalls.Should().Be(2);
        bed.Harness.CreatedDocuments.Should().BeEquivalentTo(new[] { IntakeRunTestBed.OutputDocumentId, RecordingHarness.OutputFor(1) });
        after.Steps.Should().BeEquivalentTo(before.Steps);
        after.Outputs.Should().BeEquivalentTo(before.Outputs);
        after.Markers.Should().BeEquivalentTo(before.Markers);
        bed.Door.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_TwoSubjectsWithEngineSteps_WaitInOneSlotOneSubjectAfterTheOther_UnderDistinctAttempts()
    {
        var (bed, runId) = await TwoFixedSubjectsAsync(externalEngineSteps: true);
        Task<bool> Complete(string key) =>
            bed.Store.RecordExternalStepResultAsync(runId, key, RecordingHarness.Reference(key, runId), CancellationToken.None);

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        bed.Run(runId).State.Awaiting.Should().BeEquivalentTo(new { Step = "segment", Dispatched = true });
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None); // a duplicate delivery waits
        bed.Harness.StepCalls["segment"].Should().Be(1, "a duplicate delivery does not dispatch again");

        (await Complete("segment@1")).Should().BeFalse("only the awaited subject's step can be recorded");
        (await Complete("segment")).Should().BeTrue();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        bed.Run(runId).State.Awaiting.Should().BeEquivalentTo(new { Step = "segment@1", Dispatched = true });
        bed.Run(runId).State.Completed.Should().NotContain(nameof(IntakeRunStage.Analyse), "subject 1's segment is not stored yet");

        (await Complete("segment@1")).Should().BeTrue();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        (await Complete("redline")).Should().BeTrue();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        (await Complete("redline@1")).Should().BeTrue();
        var resumed = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        resumed.Status.Should().Be(JobStatus.Completed);
        var state = bed.Run(runId).State;
        state.Completed.Should().Equal("Receive", "Store", "Classify", "Route", "Analyse", "Build", "Persist");
        state.DispatchAttempts.Should().Equal(new Dictionary<string, int> { ["segment"] = 1, ["segment@1"] = 2, ["redline"] = 2, ["redline@1"] = 3 },
            "two steps on one engine operation never share an attempt (key, output path, dispatch order)");
        bed.Harness.Calls.Where(c => c.Step != "edit-plan").Select(c => (c.Step, c.Subject, c.DispatchAttempt))
            .Should().Equal(("segment", 0, 1), ("segment", 1, 2), ("redline", 0, 2), ("redline", 1, 3));
        bed.Harness.StepCalls.Should().BeEquivalentTo(new Dictionary<string, int> { ["segment"] = 2, ["edit-plan"] = 2, ["redline"] = 2 });
    }

    [Fact]
    public async Task ProcessAsync_FixedSubjectsTheClassifierRatesBelowThresholdOrAsAnotherType_AreReviewedAndRecordedAsAsserted()
    {
        var bed = new IntakeRunTestBed();
        bed.SeedDocument(SecondDocumentId);
        bed.SeedDocument(ThirdDocumentId);
        bed.ClassifyAs(IntakeRunTestBed.DocumentId, "msa", 0.95);
        bed.ClassifyAs(SecondDocumentId, "nda", 0.40);
        bed.ClassifyAs(ThirdDocumentId, "nda", 0.92);
        var runId = await bed.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, SecondDocumentId, ThirdDocumentId]);
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId, SecondDocumentId, ThirdDocumentId);

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var state = bed.Run(runId).State;
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval, "the requester's tick wins: no triage");
        state.Route.Should().Be(new IntakeRouteDecision("nda", "nda", "nda", null), "a run with fixed subjects routes on its request type");
        state.SubjectDocumentIds.Should().Equal(IntakeRunTestBed.DocumentId, SecondDocumentId, ThirdDocumentId);
        state.AssertedSubjectIds.Should().Equal(IntakeRunTestBed.DocumentId, SecondDocumentId);
        state.Classifications.Should().BeEquivalentTo(new Dictionary<Guid, IntakeClassification?>
        {
            [IntakeRunTestBed.DocumentId] = new(true, "msa", 0.95),
            [SecondDocumentId] = new(true, "nda", 0.40),
            [ThirdDocumentId] = new(true, "nda", 0.92),
        }, "every subject is still classified, for the picker warning and the classifier signal");
        state.Classification.Should().Be(new IntakeClassification(true, "msa", 0.95), "subject 0's");
        bed.Harness.Calls.Select(c => c.Subject).Distinct().Should().Equal(0, 1, 2);
        bed.Harness.PersistCalls.Should().Be(3);
    }

    [Fact]
    public async Task ProcessAsync_SubjectsNotFixed_TheClassifierSelectsTheRequestTypesDocumentsAtOrAboveTheThreshold_InFilingOrder()
    {
        var bed = new IntakeRunTestBed();
        bed.SeedDocument(SecondDocumentId);
        bed.SeedDocument(ThirdDocumentId);
        bed.SeedDocument(FourthDocumentId);
        bed.ClassifyAs(IntakeRunTestBed.DocumentId, "msa", 0.95);
        bed.ClassifyAs(SecondDocumentId, "nda", 0.85);
        bed.ClassifyAs(ThirdDocumentId, "nda", 0.60);
        bed.ClassifyAs(FourthDocumentId, "nda", 0.97);
        var runId = await bed.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, SecondDocumentId, ThirdDocumentId, FourthDocumentId]);

        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        var state = bed.Run(runId).State;
        bed.ClassifyCalls.Should().Be(4, "with no picker every content document is classified");
        state.SubjectDocumentIds.Should().Equal(SecondDocumentId, FourthDocumentId);
        state.AssertedSubjectIds.Should().BeNull("selected subjects are never requester-asserted");
        state.Classification.Should().Be(new IntakeClassification(true, "nda", 0.85), "subject 0's");
        bed.Harness.Calls.Where(c => c.Subject == 0).Should().OnlyContain(c => c.Content.SequenceEqual(new[] { SecondDocumentId }));
        bed.Harness.Calls.Where(c => c.Subject == 1).Should().OnlyContain(c => c.Content.SequenceEqual(new[] { FourthDocumentId }));
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
    }

    [Fact]
    public async Task ProcessAsync_SubjectsNotFixedAndNoDocumentIsTheRequestType_GoesToTriageWithTodaysCode()
    {
        var bed = new IntakeRunTestBed();
        bed.SeedDocument(SecondDocumentId);
        bed.ClassifyAs(IntakeRunTestBed.DocumentId, "nda", 0.60);
        bed.ClassifyAs(SecondDocumentId, "msa", 0.95);
        var runId = await bed.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, SecondDocumentId]);

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var state = bed.Run(runId).State;
        state.SubjectDocumentIds.Should().BeEmpty();
        state.Route!.TriageCode.Should().Be(IntakeRunCodes.TriageLowConfidence, "the first document's classification gives today's code");
        state.Route.HarnessKey.Should().BeNull();
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.Harness.StepCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_SubjectsNotFixedAndMoreThanTheCap_GoesToTriageTooManySubjects()
    {
        var bed = new IntakeRunTestBed();
        foreach (var id in new[] { SecondDocumentId, ThirdDocumentId, FourthDocumentId })
        {
            bed.SeedDocument(id);
        }

        foreach (var id in new[] { IntakeRunTestBed.DocumentId, SecondDocumentId, ThirdDocumentId, FourthDocumentId })
        {
            bed.ClassifyAs(id, "nda", 0.9);
        }

        var runId = await bed.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, SecondDocumentId, ThirdDocumentId, FourthDocumentId]);

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        new IntakePipelineOptions().EffectiveMaxSubjectsPerRun().Should().Be(3, "the default cap (owner Q2)");
        var state = bed.Run(runId).State;
        state.Route!.TriageCode.Should().Be("intake.triage.too_many_subjects");
        bed.RequestStage().Should().Be(IntakeRequestStages.NeedsTriage);
        bed.Harness.StepCalls.Should().BeEmpty();
    }

    // ── Task 021c-2: refused edits per subject (design 021c §3, "Persist") ──────────────────────────────────────────

    private static IReadOnlyList<IntakeRefusedEdit> RefusedFor(int count, string topic) =>
        Enumerable.Range(0, count).Select(i => new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, i, "not_found", topic)).ToList();

    [Fact]
    public async Task ProcessAsync_TwoSubjects_StoresEachRefusedEditWithItsSubject_AndTheExactCount()
    {
        var (bed, runId) = await TwoFixedSubjectsAsync();
        bed.Harness.RefusedEditsOf = subject => subject == 0 ? RefusedFor(2, "nda.term") : RefusedFor(3, "nda.assignment");

        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        var outputs = bed.Run(runId).State.Outputs!;
        outputs.RefusedEditCount.Should().Be(5);
        outputs.RefusedEdits!.Select(e => (e.Subject, e.Edit, e.TopicId)).Should().Equal(
            (0, 0, "nda.term"), (0, 1, "nda.term"), (1, 0, "nda.assignment"), (1, 1, "nda.assignment"), (1, 2, "nda.assignment"));
    }

    [Fact]
    public async Task ProcessAsync_TwoSubjects_MoreThanTheCapOfRefusedEdits_SharesThe25SlotsFairly_AndKeepsTheExactCount()
    {
        // Task 021c-3: the cap is dealt round robin, so subject 0 cannot take every slot (it took 20 of 25 before).
        var (bed, runId) = await TwoFixedSubjectsAsync();
        bed.Harness.RefusedEditsOf = subject => RefusedFor(20, subject == 0 ? "nda.term" : "nda.assignment");

        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        var outputs = bed.Run(runId).State.Outputs!;
        outputs.RefusedEditCount.Should().Be(40, "the count stays exact beyond the stored list");
        outputs.RefusedEdits.Should().HaveCount(IntakePersistedOutputs.MaxStoredRefusedEdits);
        outputs.RefusedEdits!.Select(e => (e.Subject, e.Edit)).Should().Equal(
            Enumerable.Range(0, 13).Select(i => ((int?)0, i)).Concat(Enumerable.Range(0, 12).Select(i => ((int?)1, i))),
            "each subject keeps its own first edits, in its own order");
    }

    [Fact]
    public async Task ProcessAsync_ThreeSubjectsWith20RefusedEditsEach_Stores25Split9_8_8_AndCounts60()
    {
        var bed = new IntakeRunTestBed { Harness = new RecordingHarness("nda") };
        bed.SeedDocument(SecondDocumentId);
        bed.SeedDocument(ThirdDocumentId);
        bed.ClassifyAs(IntakeRunTestBed.DocumentId, "nda", 0.93);
        bed.ClassifyAs(SecondDocumentId, "nda", 0.91);
        bed.ClassifyAs(ThirdDocumentId, "nda", 0.92);
        var runId = await bed.CreateRunAsync(content: [IntakeRunTestBed.DocumentId, SecondDocumentId, ThirdDocumentId]);
        bed.FixSubjects(runId, IntakeRunTestBed.DocumentId, SecondDocumentId, ThirdDocumentId);
        bed.Harness.RefusedEditsOf = subject => RefusedFor(20, $"nda.topic-{subject}");

        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        var outputs = bed.Run(runId).State.Outputs!;
        outputs.RefusedEditCount.Should().Be(60);
        outputs.RefusedEdits.Should().HaveCount(IntakePersistedOutputs.MaxStoredRefusedEdits);
        outputs.RefusedEdits!.GroupBy(e => e.Subject).Select(g => (g.Key, g.Count())).Should().Equal(((int?)0, 9), ((int?)1, 8), ((int?)2, 8));
        outputs.RefusedEdits!.Where(e => e.Subject == 2).Select(e => (e.Edit, e.TopicId)).Should().Equal(
            Enumerable.Range(0, 8).Select(i => (i, "nda.topic-2")));
    }

    [Fact]
    public async Task ProcessAsync_OneSubject_StoresRefusedEditsWithoutASubject_SoTheStoredStateIsUnchanged()
    {
        var bed = new IntakeRunTestBed();
        bed.Harness.RefusedEdits = RefusedFor(2, "nda.term");
        var runId = await bed.CreateRunAsync();

        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        bed.Run(runId).State.Outputs!.RefusedEdits.Should().Equal(RefusedFor(2, "nda.term"));
        using var stored = JsonDocument.Parse(bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunState));
        // Task 021 review F1: stored grouped by source (one group here), and with no subject anywhere, as before subjects existed.
        var groups = stored.RootElement.GetProperty("outputs").GetProperty("refusedEdits").EnumerateArray().ToList();
        groups.Should().ContainSingle().Which.GetProperty(IntakeRefusedEdit.Sources.Engine).GetArrayLength().Should().Be(2);
        stored.RootElement.GetProperty("outputs").GetProperty("refusedEdits").GetRawText()
            .Should().NotContain("\"subject\"", "a run with one subject stores no subject");
    }

    [Fact]
    public void Parse_AStateStoredBeforeSubjects_ReadsEveryRefusedEditAsSubjectZero()
    {
        const string stored = """
            {"version":1,"outputs":{"documentIdsByRole":{},"resultIdsByKind":{},"approvalRequired":true,"returnDocumentRoles":[],
            "refusedEditCount":30,"refusedEdits":[{"source":"engine","edit":3,"code":"not_found","topicId":"nda.term"},
            {"source":"precheck","edit":9,"code":"edit_invalid","topicId":""}]}}
            """;

        var state = IntakeRunState.Parse(stored);

        state.Outputs!.RefusedEdits.Should().Equal(
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 3, "not_found", "nda.term"),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 9, "edit_invalid", string.Empty));
        state.Outputs.RefusedEdits!.Should().OnlyContain(e => e.Subject == null, "no subject is subject 0");
        state.Outputs.RefusedEditCount.Should().Be(30);
        state.Serialize().Should().NotContain("\"subject\"", "it is written back as it was read");
    }

    [Fact]
    public async Task ProcessAsync_FourFixedSubjects_IsTriagedAsTooManySubjects_AndNoSubjectReachesTheHarness()
    {
        var bed = new IntakeRunTestBed();
        foreach (var id in new[] { SecondDocumentId, ThirdDocumentId, FourthDocumentId })
        {
            bed.SeedDocument(id);
        }

        var subjects = new[] { IntakeRunTestBed.DocumentId, SecondDocumentId, ThirdDocumentId, FourthDocumentId };
        var runId = await bed.CreateRunAsync(content: subjects);
        bed.FixSubjects(runId, subjects);

        (await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        bed.Run(runId).State.Route!.TriageCode.Should().Be("intake.triage.too_many_subjects");
        bed.Harness.Calls.Should().BeEmpty("a 4th subject is never reached, nor any other");
        bed.Harness.Persists.Should().BeEmpty();
        bed.Run(runId).State.Outputs.Should().BeNull();
    }

    private static Task SignalThenWait(TaskCompletionSource signal, Task wait)
    {
        signal.TrySetResult();
        return wait.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static void SetClaim(IntakeRunTestBed bed, Guid runId, string owner, DateTimeOffset at)
    {
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.Claim = new IntakeRunClaim(owner, at);
        row[IntakeRunStore.RunState] = state.Serialize();
        bed.Dataverse.Seed(row);
    }
}
