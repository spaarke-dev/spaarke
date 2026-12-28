using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

namespace Sprk.Bff.Api.Tests;

/// <summary>
/// The intake switches for a test that constructs <c>CommunicationEnrichmentService</c> (task 041), like <see cref="TestRoutingGate"/>.
/// <see cref="Off"/> is a stamp that sets nothing: no "Submit as request" suggestion is made.
/// </summary>
internal static class TestIntakeOptions
{
    public static IOptionsMonitor<IntakePipelineOptions> Off() => new TestOptionsMonitor(new IntakePipelineOptions());

    public static IOptionsMonitor<IntakePipelineOptions> WithDoor(string door, bool enabled) =>
        new TestOptionsMonitor(new IntakePipelineOptions { Doors = { [door] = enabled } });
}
