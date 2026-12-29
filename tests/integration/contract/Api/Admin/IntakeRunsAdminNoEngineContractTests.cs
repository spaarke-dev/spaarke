using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure.Messaging.ServiceBus;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Api.Admin;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>
/// The intake DLQ admin endpoints on a stamp with no intake engine (spaarke-intake-pipeline-r1 task 023 review): the engine request
/// queue name has a default, but with no staging endpoint and no completion queue there is no engine, so its queues are not configured
/// and not listed. The same host with the engine deployed is <see cref="IntakeRunsAdminEndpointsContractTests"/>.
/// </summary>
public sealed class IntakeRunsAdminNoEngineContractTests : IClassFixture<IntakeAdminNoEngineHostFixture>
{
    private const string Base = "/api/admin/intake";

    private readonly IntakeAdminNoEngineHostFixture _fixture;

    public IntakeRunsAdminNoEngineContractTests(IntakeAdminNoEngineHostFixture fixture)
    {
        _fixture = fixture;
    }

    private FakeDlqServiceBus Bus => _fixture.Bus;

    [Fact]
    public async Task ListDlq_OnAStampWithNoEngine_ListsTheJobsQueueOnly_AndNeverTriesTheEngineQueues()
    {
        _fixture.Arrange();
        // Were an engine queue read, this would make its section unavailable (and log an error): the test fails if one is tried.
        Bus.ReceiverFault = queue => queue == IntakeAdminHostFixture.JobsQueue
            ? null
            : new ServiceBusException("no such entity", ServiceBusFailureReason.MessagingEntityNotFound);
        using var client = _fixture.CreateAdminClient();

        var response = await client.GetAsync($"{Base}/dlq");
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var sections = body["queues"]!.AsArray();
        sections.Select(q => q!["queue"]!.GetValue<string>()).Should().Equal("jobs");
        sections[0]!["available"]!.GetValue<bool>().Should().BeTrue();
        Bus.ReceiverQueues.Should().OnlyContain(q => q == IntakeAdminHostFixture.JobsQueue, "no receiver is opened on a queue that does not exist here");
    }

    [Theory]
    [InlineData("engine-requests")]
    [InlineData("engine-completions")]
    public async Task ListDlq_ForAnEngineQueueOnAStampWithNoEngine_Is503NotConfigured_AndOpensNoReceiver(string queue)
    {
        _fixture.Arrange();
        using var client = _fixture.CreateAdminClient();

        var response = await client.GetAsync($"{Base}/dlq?queue={queue}");
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        body["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.DlqUnavailableCode);
        Bus.ReceiverQueues.Should().BeEmpty();
    }

    [Fact]
    public async Task Redrive_ToAnEngineQueueOnAStampWithNoEngine_Is503NotConfigured_AndMarksAndSendsNothing()
    {
        var bed = _fixture.Arrange();
        using var client = _fixture.CreateAdminClient();

        var response = await client.PostAsJsonAsync($"{Base}/dlq/redrive", new { queue = "engine-requests", sequenceNumbers = new[] { 1001L } });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        Bus.ReceiverQueues.Should().BeEmpty();
        Bus.Sent.Should().BeEmpty();
        bed.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public void DeadLetterQueueService_OnAStampWithNoEngine_AllowsNoEngineQueue()
    {
        _fixture.Arrange();
        using var scope = _fixture.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<DeadLetterQueueService>();

        service.EngineRequestQueueName.Should().BeNull("the request queue name defaults to a value, but no engine is deployed");
        service.EngineCompletionQueueName.Should().BeNull();
        service.AllowedQueueNames.Should().Equal(IntakeAdminHostFixture.JobsQueue, "sdap-communication");
    }
}

/// <summary>
/// Which of the engine queues <see cref="DeadLetterQueueService"/> treats as configured (task 023 review): the request queue only when the
/// engine is deployed (a staging endpoint, the dispatcher's own gate), the completion queue only when its name is set.
/// </summary>
public sealed class DeadLetterQueueServiceEngineQueueConfigurationTests
{
    private const string Jobs = "jobs-queue";
    private const string Requests = "requests-queue";
    private const string Completions = "completions-queue";

    private static DeadLetterQueueService Create(string? stagingEndpoint, string? completionQueue)
    {
        var intake = new IntakePipelineOptions();
        intake.Engine.RequestQueueName = Requests;
        intake.Engine.StagingBlobEndpoint = stagingEndpoint ?? string.Empty;
        var bus = new ServiceBusOptions { QueueName = Jobs, CommunicationQueueName = string.Empty, IntakeEngineCompletionQueueName = completionQueue ?? string.Empty };
        return new DeadLetterQueueService(
            new FakeDlqServiceBus().Client,
            new Sprk.Bff.Api.Telemetry.CommunicationTelemetry(),
            Microsoft.Extensions.Options.Options.Create(bus),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DeadLetterQueueService>.Instance,
            new TestOptionsMonitor(intake));
    }

    [Theory]
    [InlineData(null, null, null, null)] // no engine on the stamp
    [InlineData(null, Completions, null, Completions)] // the completion queue is configured by its own name
    [InlineData("https://intakestaging.blob.core.windows.net", null, Requests, null)] // the engine is deployed; no completion queue named
    [InlineData("https://intakestaging.blob.core.windows.net", Completions, Requests, Completions)]
    public void EngineQueues_AreConfigured_ByTheirOwnGate(string? staging, string? completion, string? expectedRequests, string? expectedCompletions)
    {
        var service = Create(staging, completion);

        service.EngineRequestQueueName.Should().Be(expectedRequests);
        service.EngineCompletionQueueName.Should().Be(expectedCompletions);
        service.AllowedQueueNames.Should().BeEquivalentTo(new[] { Jobs, expectedRequests, expectedCompletions }.Where(n => n is not null));
    }

    [Fact]
    public async Task ARequestQueueThatIsNotDeployed_IsRefusedByTheAllowList()
    {
        var service = Create(stagingEndpoint: null, completionQueue: null);

        var act = async () => await service.GetSummaryAsync(CancellationToken.None, Requests);

        await act.Should().ThrowAsync<ArgumentException>();
    }
}
