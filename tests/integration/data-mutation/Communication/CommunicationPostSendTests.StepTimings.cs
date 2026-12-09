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

    [Theory]
    [InlineData(SendMode.SharedMailbox)]
    [InlineData(SendMode.User)]
    public async Task Interactive_TheRequestRecordsItsInlineStages_AndTheJobRecordsItsOwn(SendMode mode)
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry);
        var h = Build(telemetry: telemetry);

        await h.Sut.SendAsync(Interactive(AssignTaskShape(defer: false) with { SendMode = mode }), UserContext());

        // In the request: no archive, enrichment, participant index or arrived stage (they are queued); the thread runs inline.
        var inline = capture.Names(CommunicationService.SendRoute);
        inline.Should().Contain(["prepare-record", "graph-send", "create-record", "thread", "enqueue-post-send"]);
        inline.Should().NotContain(["archive", "enrichment", "participant-index", "arrived"]);
        capture.Names(CommunicationPostSendJobHandler.StageRoute).Should().BeEmpty("the job has not run");

        (await h.Handler().ProcessAsync(h.PostSendJobs.Single(), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);

        // In the job: the thread was done in the request, so it is not timed again; the rest of the tail is.
        capture.Names(CommunicationPostSendJobHandler.StageRoute).Should().Equal("archive", "enrichment", "participant-index", "arrived");
        capture.Steps.Should().OnlyContain(
            s => s.TagKeys.SequenceEqual(TimingTagKeys) && s.Outcome == CommunicationTelemetry.OutcomeOk && s.Milliseconds >= 0,
            "route, stage and outcome only, and every stage here succeeded");
    }

    [Fact]
    public async Task ASendWhoseTailRunsInline_RecordsTheTailStagesInTheRequest()
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry);
        var h = Build(telemetry: telemetry);

        await h.Sut.SendAsync(AssignTaskShape(defer: false), UserContext());

        capture.Names(CommunicationService.SendRoute).Should().Contain(["archive", "enrichment", "participant-index"]);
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
