using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// spaarke-intake-pipeline-r1 #3688: every job that continues an intake run (the Front Door's first send, the continuation after
/// each engine step) is delivered within milliseconds, while its sender is still writing the "continuation enqueued" marker on the
/// run row. The job's atomic claim (a write conditional on the version it read) was refused on that version, the job logged
/// "another delivery holds run" and returned Busy, and the retry a minute later claimed cleanly: about a minute lost per
/// continuation and one of the job's five deliveries burned, with no second delivery anywhere. Now a refusal on the row version
/// alone is re-read once and retried once against the fresh version; a live claim, a second conflict or a terminal run behave as
/// before. Real handler and store over the in-memory Dataverse of <see cref="IntakeRunTestBed"/>; the gate writes the row between
/// the delivery's read and its claim, as the sender does.
/// </summary>
public sealed class Issue3688_IntakeRunClaimAfterSenderMarkerWriteTests
{
    private const string BusyLog = "another delivery holds run";

    [Fact]
    public async Task ProcessAsync_SendersMarkerWrittenBetweenReadAndClaim_ClaimsOnTheReReadAndRunsTheStages()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var reads = 0;
        bed.Dataverse.RunReadGate = () => Interlocked.Increment(ref reads) == 1
            // The sender's own write, through the production marker write (its read is read 2, ungated).
            ? bed.Store.MarkContinuationEnqueuedAsync(runId, FrontDoorIntake.EnqueuedMarker, $"intake-run-{runId:N}", CancellationToken.None)
            : Task.CompletedTask;

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed, "the conflict was the sender's marker write, not another delivery");
        bed.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        bed.ClassifyCalls.Should().Be(1);
        var run = bed.Run(runId);
        run.State.Markers.Should().ContainKey(FrontDoorIntake.EnqueuedMarker, "the claim was taken on the fresh row, so the sender's marker is kept");
        run.State.Claim.Should().BeNull();
        bed.Logs.Entries.Should().NotContain(e => e.Message.Contains(BusyLog), "no Busy warning for a conflict the retry resolved");
    }

    [Fact]
    public async Task ProcessAsync_VersionConflictAndTheReReadShowsALiveClaimOfAnotherDelivery_IsBusyAndWritesNothing()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var reads = 0;
        bed.Dataverse.RunReadGate = () =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                SetClaim(bed, runId, "another-delivery");
            }

            return Task.CompletedTask;
        };
        var writes = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed, "a live claim of another delivery is Busy, retried later");
        ClaimAttempts(bed).Should().Be(1, "a re-read that shows a live claim is not retried");
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.Run(runId).State.Claim!.Owner.Should().Be("another-delivery");
        bed.ClassifyCalls.Should().Be(0);
        bed.Logs.Entries.Should().Contain(e => e.Message.Contains(BusyLog));
    }

    [Fact]
    public async Task ProcessAsync_TheRetryAlsoConflicts_IsBusyAfterExactlyOneReReadAndOneRetry()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var reads = 0;
        bed.Dataverse.RunReadGate = () =>
        {
            // Read 1 (the delivery's read) and read 2 (its re-read) each go stale before the claim that follows them.
            if (Interlocked.Increment(ref reads) <= 2)
            {
                AddMarker(bed, runId, $"writer-{reads}");
            }

            return Task.CompletedTask;
        };
        var writes = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        reads.Should().Be(2, "one read and exactly one re-read; never a loop");
        ClaimAttempts(bed).Should().Be(2, "the claim and exactly one retry");
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.ClassifyCalls.Should().Be(0);
        bed.Logs.Entries.Should().Contain(e => e.Message.Contains(BusyLog));
    }

    [Fact]
    public async Task ProcessAsync_VersionConflictAndTheReReadShowsATerminalRun_IsANoOpSuccess()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var reads = 0;
        bed.Dataverse.RunReadGate = () =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
                row[IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Completed);
                bed.Dataverse.Seed(row);
            }

            return Task.CompletedTask;
        };
        var writes = bed.Dataverse.Writes.Count;

        var outcome = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed, "a run found terminal on the re-read is finished: the existing no-op");
        ClaimAttempts(bed).Should().Be(1, "a terminal run is never claimed");
        bed.Dataverse.Writes.Count.Should().Be(writes);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.ClassifyCalls.Should().Be(0);
    }

    /// <summary>The conditional run writes attempted, landed or refused (every claim is one).</summary>
    private static int ClaimAttempts(IntakeRunTestBed bed) => bed.Dataverse.Mock.Invocations.Count(i =>
        i.Method.Name == nameof(IGenericEntityService.UpdateIfRowVersionMatchesAsync) && (string)i.Arguments[0] == IntakeRunStore.RunEntity);

    private static void SetClaim(IntakeRunTestBed bed, Guid runId, string owner)
    {
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.Claim = new IntakeRunClaim(owner, bed.Time.GetUtcNow());
        row[IntakeRunStore.RunState] = state.Serialize();
        bed.Dataverse.Seed(row);
    }

    private static void AddMarker(IntakeRunTestBed bed, Guid runId, string marker)
    {
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.Markers[marker] = marker;
        row[IntakeRunStore.RunState] = state.Serialize();
        bed.Dataverse.Seed(row);
    }
}
