using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// bff-performance-r1 task 004 (FR-08) — the send's inline stages and the post-send job's stages are <c>bff.step.duration</c> measurements
/// with route, stage and outcome as their only tags. The send now defers its tail (task 021) and keeps the thread inline, so the request
/// and the job are timed as they run: the request records what ran in it, the job records its own stages.
/// </summary>
public partial class CommunicationPostSendTests
{
    private static readonly string[] TimingTagKeys = ["route", "step", "outcome"];

    /// <summary>The documents a send attaches and archives: the attachment download, rows and archive stages only run for such a send.</summary>
    private static SendCommunicationRequest WithAttachmentsAndArchive(SendCommunicationRequest request, SendMode mode) =>
        request with
        {
            SendMode = mode,
            AttachmentDocumentIds = SourceDocuments.Select(d => d.Id.ToString()).ToArray(),
            ArchiveToSpe = true,
        };

    private static void AssertEveryStepIsTimedOk(StepTimingCapture capture) =>
        capture.Steps.Should().OnlyContain(
            s => s.TagKeys.SequenceEqual(TimingTagKeys) && s.Outcome == CommunicationTelemetry.OutcomeOk && s.Milliseconds >= 0,
            "route, stage and outcome only, and every stage here succeeded");

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task Interactive_TheRequestRecordsItsInlineStages_AndTheJobRecordsItsOwn(SendMode mode)
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry);
        var h = Build(telemetry: telemetry, stampMessageId: true, arrived: true);

        await h.Sut.SendAsync(WithAttachmentsAndArchive(Interactive(AssignTaskShape(defer: false)), mode), UserContext());

        // In the request: every stage that runs there, once each (the thread runs inline); no archive, enrichment, participant index or
        // arrived stage (they are queued). A missing or misnamed timer changes this set.
        capture.Names(CommunicationService.SendRoute).Should().BeEquivalentTo(
            ["attachments-download", "prepare-record", "graph-send", "create-record", "stamp-message-id", "thread", "attachment-rows", "enqueue-post-send"]);
        capture.Names(CommunicationPostSendJobHandler.StageRoute).Should().BeEmpty("the job has not run");

        (await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        // In the job: the thread was done in the request, so it is not timed again; the rest of the tail is.
        capture.Names(CommunicationPostSendJobHandler.StageRoute).Should().Equal("archive", "enrichment", "participant-index", "arrived");
        AssertEveryStepIsTimedOk(capture);
    }

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task ASendWhoseTailRunsInline_RecordsEveryStageInTheRequest(SendMode mode)
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry);
        var h = Build(telemetry: telemetry, stampMessageId: true, arrived: true);

        await h.Sut.SendAsync(WithAttachmentsAndArchive(AssignTaskShape(defer: false), mode), UserContext());

        capture.Names(CommunicationService.SendRoute).Should().BeEquivalentTo(
        [
            "attachments-download", "prepare-record", "graph-send", "create-record", "stamp-message-id", "thread", "attachment-rows",
            "archive", "archive-attachments", "enrichment", "participant-index", "arrived",
        ]);
        capture.Names(CommunicationPostSendJobHandler.StageRoute).Should().BeEmpty("nothing was queued");
        AssertEveryStepIsTimedOk(capture);
    }

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task Deferred_TheQueueFails_TheFallbackTimesItsThreadAndTheTail_InTheRequest(SendMode mode)
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry);
        var h = Build(
            postSendSubmit: _ => throw new Azure.Messaging.ServiceBus.ServiceBusException("queue down", Azure.Messaging.ServiceBus.ServiceBusFailureReason.ServiceCommunicationProblem),
            telemetry: telemetry, stampMessageId: true, arrived: true);

        // Not interactive: the request does not thread, so the thread stage here is the fallback's own (its own call site).
        await h.Sut.SendAsync(WithAttachmentsAndArchive(AssignTaskShape(defer: true), mode), UserContext());

        h.PostSendJobs.Should().BeEmpty("the precondition: nothing was queued");
        capture.Names(CommunicationService.SendRoute).Should().BeEquivalentTo(
        [
            "attachments-download", "prepare-record", "graph-send", "create-record", "stamp-message-id", "attachment-rows", "enqueue-post-send",
            "thread", "archive", "archive-attachments", "enrichment", "participant-index", "arrived",
        ]);
        AssertEveryStepIsTimedOk(capture);
    }

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task Deferred_WithoutAnInlineThread_TheJobTimesTheThreadStage(SendMode mode)
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry);
        var h = Build(telemetry: telemetry, arrived: true);

        // Not interactive: the request does not thread, so the row has no thread yet and the job resolves it.
        await h.Sut.SendAsync(AssignTaskShape(defer: true) with { SendMode = mode }, UserContext());
        capture.Names(CommunicationService.SendRoute).Should().NotContain("thread");

        (await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        capture.Names(CommunicationPostSendJobHandler.StageRoute).Should().Equal("thread", "archive", "enrichment", "participant-index", "arrived");
        AssertEveryStepIsTimedOk(capture);
    }

    [Fact]
    public async Task AThrowingMetricsListener_DoesNotFailTheSend_OrTheJob()
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry, throwOnMeasurement: true);
        var h = Build(telemetry: telemetry);

        var response = await h.Sut.SendAsync(Interactive(AssignTaskShape(defer: false)), UserContext());
        var job = await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None);

        response.CommunicationId.Should().NotBeNull();
        h.SendCalls.Should().Be(1, "the email went out once");
        job.Status.Should().Be(JobStatus.Completed);
        h.ArchivedEmls.Should().ContainSingle("the job's archive still ran");
        capture.Faults.Should().BeGreaterThan(0, "the listener really was hit and really threw");
    }
}
