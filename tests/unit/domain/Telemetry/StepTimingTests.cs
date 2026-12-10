using FluentAssertions;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Telemetry;

/// <summary>
/// bff-performance-r1 task 004 (FR-08) — the timing helper the send's stages and the post-send job's stages use. The create steps and the
/// send and job stages themselves are proven next to their harnesses (RecordCreationServicePipelineSeamTests.StepTimings,
/// CommunicationPostSendTests.StepTimings); this class holds the helper's own contract: what it records, and that it never changes the work.
/// </summary>
public sealed class StepTimingTests
{
    [Fact]
    public async Task TimeStepAsync_RecordsOneDurationWithRouteStepAndOutcome_AndReturnsTheWorksResult()
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry);

        var result = await CommunicationTelemetry.TimeStepAsync(telemetry, "route-x", "step-y", () => Task.FromResult(42));

        result.Should().Be(42);
        var step = capture.Steps.Should().ContainSingle().Subject;
        (step.Route, step.Name, step.Outcome).Should().Be(("route-x", "step-y", CommunicationTelemetry.OutcomeOk));
        step.TagKeys.Should().BeEquivalentTo("route", "step", "outcome");
        step.Milliseconds.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task TimeStepAsync_AWorkThatThrows_RecordsFailed_AndThrowsTheSameExceptionUnchanged()
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry);
        var fault = new InvalidOperationException("the work failed");

        var act = () => CommunicationTelemetry.TimeStepAsync(telemetry, "r", "s", async () =>
        {
            await Task.Yield();
            throw fault;
        });

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(fault);
        capture.Steps.Should().ContainSingle().Which.Outcome.Should().Be(CommunicationTelemetry.OutcomeFailed);
    }

    [Fact]
    public async Task TimeStepAsync_ACancelledWork_RecordsCancelled_NotFailed_AndThrowsTheSameExceptionUnchanged()
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry);
        var cancelled = new OperationCanceledException("the caller went away");
        var cancelledTask = new TaskCanceledException("the request was cancelled");

        var typed = () => CommunicationTelemetry.TimeStepAsync(telemetry, "r", "typed", async () =>
        {
            await Task.Yield();
            throw cancelled;
        });
        var untyped = () => CommunicationTelemetry.TimeStepAsync<int>(telemetry, "r", "untyped", async () =>
        {
            await Task.Yield();
            throw cancelledTask;
        });

        (await typed.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(cancelled);
        (await untyped.Should().ThrowAsync<TaskCanceledException>()).Which.Should().BeSameAs(cancelledTask);
        capture.Steps.Select(s => (s.Name, s.Outcome)).Should().Equal(("typed", "cancelled"), ("untyped", "cancelled"));
    }

    [Fact]
    public async Task TimeStepAsync_AThrowingMetricsListener_DoesNotFailTheWork()
    {
        using var telemetry = new CommunicationTelemetry();
        using var capture = new StepTimingCapture(telemetry, throwOnMeasurement: true);
        var ran = 0;

        var result = await CommunicationTelemetry.TimeStepAsync(telemetry, "r", "s", () => { ran++; return Task.FromResult("done"); });
        await CommunicationTelemetry.TimeStepAsync(telemetry, "r", "s", () => { ran++; return Task.CompletedTask; });
        telemetry.RecordStepDuration("r", "s", CommunicationTelemetry.OutcomeOk, 1);

        result.Should().Be("done");
        ran.Should().Be(2);
        capture.Faults.Should().BeGreaterThan(0, "the listener really was hit and really threw");
    }

    [Fact]
    public async Task TimeStepAsync_WithNoTelemetry_JustRunsTheWork()
    {
        (await CommunicationTelemetry.TimeStepAsync(null, "r", "s", () => Task.FromResult(7))).Should().Be(7);
    }
}
