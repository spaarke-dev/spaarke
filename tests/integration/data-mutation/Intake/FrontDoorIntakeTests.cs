using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 021a: the Front Door trigger's store interactions that the upload route's contract tests cannot
/// reach (<c>ExternalRecordDocumentRoutesTests</c> covers the route: one run, a second upload, the kill switch, the request gate and the
/// held send). Here the REAL <see cref="FrontDoorIntake"/> and <see cref="IntakeRunStore"/> run over <see cref="IntakeRunTestBed"/>'s
/// in-memory Dataverse, with faults placed between the run create, the send, the marker and the hold.
/// </summary>
/// <remarks>Maintain-class (ADR-038, <c>tests/integration/data-mutation/**</c>): each test pins a write-order rule of the door.</remarks>
public sealed class FrontDoorIntakeTests
{
    private static readonly Guid UploadedDocument = Guid.Parse("02100000-0000-4000-8000-0000000000d1");

    private static FrontDoorIntake Door(IntakeRunTestBed bed) =>
        new(bed.Store, bed.Jobs.Object, bed.Options, bed.Time, bed.Logs.CreateLogger<FrontDoorIntake>());

    private static Guid RunId => IntakeRunStore.RunIdFor(IntakeRunTestBed.RequestId, FrontDoorIntake.PassKey);

    private static void SendFails(IntakeRunTestBed bed, Action? before = null) =>
        bed.Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback(() => before?.Invoke())
            .ThrowsAsync(new InvalidOperationException("SYNTHETIC-QUEUE-FAULT-TEXT"));

    [Fact]
    public async Task OnDocumentUploaded_ARunWhoseMarkerWasLostAfterTheSend_IsSentOnceMoreAndMarked()
    {
        // A crash between the send and the marker leaves a Pending run with no marker: the next upload sends it again (one harmless extra
        // job; the run's claim makes it idempotent) and writes the marker, so a third upload sends nothing.
        var bed = new IntakeRunTestBed();
        await bed.Store.CreateRunAsync(IntakeRunTestBed.RequestId, FrontDoorIntake.PassKey, [UploadedDocument], IntakeRunTestBed.CorrelationId, null, CancellationToken.None);

        await Door(bed).OnDocumentUploadedAsync(IntakeRunTestBed.RequestId, Guid.NewGuid(), "trace-1", CancellationToken.None);
        await Door(bed).OnDocumentUploadedAsync(IntakeRunTestBed.RequestId, Guid.NewGuid(), "trace-2", CancellationToken.None);

        bed.Enqueued.Should().ContainSingle().Which.SubjectId.Should().Be(RunId.ToString("D"));
        bed.Run(RunId).State.Markers.Should().ContainKey(FrontDoorIntake.EnqueuedMarker);
        bed.Run(RunId).State.ContentDocumentIds.Should().Equal(UploadedDocument);
    }

    [Fact]
    public async Task OnDocumentUploaded_TheSendFailsAfterADeliveryClaimedTheRun_DoesNotHoldIt()
    {
        // The send threw, but the message had arrived: a delivery already claimed the run. Holding it would stop a live run.
        var bed = new IntakeRunTestBed();
        var delivery = IntakeRunStore.ClaimOwner(Guid.NewGuid());
        SendFails(bed, () => bed.Store.TryClaimAsync(bed.Run(RunId), delivery, CancellationToken.None).GetAwaiter().GetResult());

        await Door(bed).OnDocumentUploadedAsync(IntakeRunTestBed.RequestId, UploadedDocument, "trace-1", CancellationToken.None);

        var run = bed.Run(RunId);
        run.State.Held.Should().BeNull();
        run.State.Claim!.Owner.Should().Be(delivery, "the delivery's claim is untouched");
        bed.Dataverse.Get(IntakeRunStore.RunEntity, RunId).GetAttributeValue<string>(IntakeRunStore.RunErrorCode).Should().BeNull();
    }

    [Fact]
    public async Task OnDocumentUploaded_TheSendAndTheHoldBothFail_ReturnsNormally_AndTheNextUploadSendsTheRun()
    {
        var bed = new IntakeRunTestBed();
        SendFails(bed);
        bed.Dataverse.RunWriteHook = (_, _) => new TimeoutException("synthetic Dataverse timeout");

        var act = () => Door(bed).OnDocumentUploadedAsync(IntakeRunTestBed.RequestId, UploadedDocument, "trace-1", CancellationToken.None);

        await act.Should().NotThrowAsync("the trigger never fails the upload");
        bed.RunStatus(RunId).Should().Be((int)ProcessingJobStatus.Pending, "created, never Failed");
        bed.Run(RunId).State.Held.Should().BeNull("the hold write failed");
        bed.Logs.AllText().Should().Contain(IntakeRunCodes.EnqueueFailed).And.NotContain("SYNTHETIC-QUEUE-FAULT-TEXT", "logs carry ids and codes only");

        // Not held and not marked: the next upload sends it (nothing is lost).
        bed.Dataverse.RunWriteHook = null;
        bed.Jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Callback((JobContract job, CancellationToken _) => bed.Enqueued.Add(job))
            .Returns(Task.CompletedTask);
        await Door(bed).OnDocumentUploadedAsync(IntakeRunTestBed.RequestId, Guid.NewGuid(), "trace-2", CancellationToken.None);
        bed.Enqueued.Should().ContainSingle();
    }

    [Fact]
    public async Task OnDocumentUploaded_TheRequestCannotBeRead_ReturnsNormally_AndWritesNothing()
    {
        var bed = new IntakeRunTestBed();
        bed.Dataverse.Mock.Setup(s => s.RetrieveAsync(IntakeRunStore.RequestEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("synthetic Dataverse timeout"));

        var act = () => Door(bed).OnDocumentUploadedAsync(IntakeRunTestBed.RequestId, UploadedDocument, "trace-1", CancellationToken.None);

        await act.Should().NotThrowAsync();
        bed.Enqueued.Should().BeEmpty();
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task OnDocumentUploaded_NoOwnerResolvesForTheRun_CreatesAndSendsNothing()
    {
        var bed = new IntakeRunTestBed();
        bed.Ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution(
                Sprk.Bff.Api.Services.Dataverse.RecordOwnerOutcome.Refused, null, "synthetic_refusal", "test"));

        await Door(bed).OnDocumentUploadedAsync(IntakeRunTestBed.RequestId, UploadedDocument, "trace-1", CancellationToken.None);

        bed.Enqueued.Should().BeEmpty();
        bed.Dataverse.Writes.Should().BeEmpty("the request stays Submitted with no run");
        bed.RequestStage().Should().Be(IntakeRequestStages.Submitted);
    }
}
