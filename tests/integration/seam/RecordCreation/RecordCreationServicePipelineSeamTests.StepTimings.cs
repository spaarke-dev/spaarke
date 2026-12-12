using FluentAssertions;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// bff-performance-r1 task 004 (FR-08) — each step the pipeline records is also a <c>bff.step.duration</c> measurement, tagged with the
/// create's route, the step and its state. Over the pipeline seam's real service (see the class remarks).
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    /// <summary>The telemetry the service records its step timings on; null for every other test in this class.</summary>
    private CommunicationTelemetry? _telemetry;

    private static readonly string[] TimingTagKeys = ["route", "step", "outcome"];

    [Fact]
    public async Task CreateAsync_RecordsOneDurationPerPipelineStep_WithTheTablesRouteTheStepAndItsState()
    {
        using var telemetry = new CommunicationTelemetry();
        _telemetry = telemetry;
        using var capture = new StepTimingCapture(telemetry);

        var outcome = await Service().CreateAsync(
            WebApiRequest("sprk_event", new { sprk_eventname = "Hearing", sprk_RegardingMatter_bind = $"/sprk_matters({OrdinaryMatter:D})" }),
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        capture.Steps.Select(s => (s.Route, s.Name, s.Outcome)).Should().Equal(
            outcome.Steps.Select(s => ("sprk_event-create", s.Step.ToString(), s.State.ToString())),
            "one measurement per recorded step, in order, with the step's own state as the outcome");
        capture.Steps.Should().OnlyContain(s => s.TagKeys.SequenceEqual(TimingTagKeys) && s.Milliseconds >= 0,
            "route, step and outcome only: no record id, user or name");
    }

    [Fact]
    public async Task CreateAsync_AThrowingMetricsListener_DoesNotChangeTheCreate()
    {
        using var telemetry = new CommunicationTelemetry();
        _telemetry = telemetry;
        using var capture = new StepTimingCapture(telemetry, throwOnMeasurement: true);

        var outcome = await Service().CreateAsync(
            WebApiRequest("sprk_event", new { sprk_eventname = "Hearing", sprk_RegardingMatter_bind = $"/sprk_matters({OrdinaryMatter:D})" }),
            AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _creates.Should().ContainSingle("the one create still happens, once");
        outcome.Steps.Should().HaveCount(12);
        capture.Faults.Should().BeGreaterThan(0, "the listener really was hit and really threw");
    }
}
