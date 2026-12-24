using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Api.Admin;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>
/// Intake's admin DLQ listing and re-drive refuse a dead-lettered contract completion (specialist-legal-agents-contracts-r2 task 014 part A). A
/// contract operation's completion shares intake's job type and queue, but its run id is a <c>sprk_playbookrun</c>, never a
/// <c>sprk_processingjob</c>: the listing marks a completion whose operation is not one of intake's as not re-drivable, and the re-drive
/// refuses it (<see cref="IntakeRunsAdminEndpoints.DlqNotRedrivableCode"/>) before any run lookup, so intake's tooling can never re-drive (or
/// mark) a contract run. An intake segment or redline completion stays re-drivable. The contract agents re-drive their own completions
/// through their own tooling.
/// </summary>
public sealed class ContractCompletionRedriveRefusalContractTests : IClassFixture<IntakeAdminHostFixture>
{
    private const string Base = "/api/admin/intake";

    private readonly IntakeAdminHostFixture _fixture;

    public ContractCompletionRedriveRefusalContractTests(IntakeAdminHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public async Task Redrive_OfADeadLetteredContractCompletion_IsRefusedAsNotRedrivable_AndSendsAndMarksNothing(string operation)
    {
        var bed = _fixture.Arrange();
        var contractRunId = Guid.NewGuid(); // a sprk_playbookrun id: no sprk_processingjob has it
        var message = _fixture.Bus.AddDeadLetter(IntakeAdminHostFixture.CompletionQueue, Completion(contractRunId, operation), "MaxRetriesExceeded");
        using var client = _fixture.CreateAdminClient();

        var response = await client.PostAsJsonAsync($"{Base}/dlq/redrive", new { queue = "engine-completions", sequenceNumbers = new[] { message.SequenceNumber } });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body["redriven"]!.GetValue<int>().Should().Be(0);
        body["refused"]!.GetValue<int>().Should().Be(1);
        body["items"]![0]!["outcome"]!.GetValue<string>().Should().Be("refused");
        body["items"]![0]!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.DlqNotRedrivableCode);
        _fixture.Bus.Sent.Should().BeEmpty();
        _fixture.Bus.Completed.Should().BeEmpty("the message stays in the dead-letter queue");
        bed.Dataverse.Writes.Should().NotContain(w => w.Fields.ContainsKey(IntakeRunStore.RunRedriveCount));
    }

    [Fact]
    public async Task Listing_ShowsAContractCompletionAsNotRedrivable_AndAnIntakeSegmentOrRedlineCompletionStaysRedrivable()
    {
        _fixture.Arrange();
        var intakeRunId = Guid.NewGuid();
        var segment = _fixture.Bus.AddDeadLetter(IntakeAdminHostFixture.CompletionQueue, Completion(intakeRunId, IntakeEngineOperations.Segment), "MaxRetriesExceeded");
        var redline = _fixture.Bus.AddDeadLetter(IntakeAdminHostFixture.CompletionQueue, Completion(intakeRunId, IntakeEngineOperations.Redline), "MaxRetriesExceeded");
        var contract = ContractEngineOperations.ReviewSegment;
        var contractMessages = new[] { contract, ContractEngineOperations.Markup, ContractEngineOperations.LibraryGrid, ContractEngineOperations.ExportPlaybook }
            .Select(o => _fixture.Bus.AddDeadLetter(IntakeAdminHostFixture.CompletionQueue, Completion(Guid.NewGuid(), o), "MaxRetriesExceeded"))
            .ToList();
        using var client = _fixture.CreateAdminClient();

        var response = await client.GetAsync($"{Base}/dlq");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        var completions = body["queues"]!.AsArray().Single(q => q!["queue"]!.GetValue<string>() == "engine-completions")!["messages"]!.AsArray()
            .ToDictionary(m => m!["sequenceNumber"]!.GetValue<long>(), m => m!);
        completions[segment.SequenceNumber]["redrivable"]!.GetValue<bool>().Should().BeTrue();
        completions[redline.SequenceNumber]["redrivable"]!.GetValue<bool>().Should().BeTrue();
        foreach (var m in contractMessages)
        {
            completions[m.SequenceNumber]["redrivable"]!.GetValue<bool>().Should().BeFalse("a contract completion is listed but never re-driven by intake");
            completions[m.SequenceNumber]["jobType"]!.GetValue<string>().Should().Be(IntakeEngineJobTypes.Completed, "the rest of the projection is unchanged");
        }
    }

    [Fact]
    public async Task Listing_ShowsAContractEngineRequestAsNotRedrivable_AndAnIntakeSegmentOrRedlineRequestStaysRedrivable()
    {
        _fixture.Arrange();
        var intakeRunId = Guid.NewGuid();
        var segment = _fixture.Bus.AddDeadLetter(IntakeAdminHostFixture.RequestQueue, Request(intakeRunId, IntakeEngineOperations.Segment), "MaxDeliveryCountExceeded");
        var redline = _fixture.Bus.AddDeadLetter(IntakeAdminHostFixture.RequestQueue, Request(intakeRunId, IntakeEngineOperations.Redline), "MaxDeliveryCountExceeded");
        var contractMessages = new[] { ContractEngineOperations.ReviewSegment, ContractEngineOperations.Markup, ContractEngineOperations.LibraryGrid, ContractEngineOperations.ExportPlaybook }
            .Select(o => _fixture.Bus.AddDeadLetter(IntakeAdminHostFixture.RequestQueue, Request(Guid.NewGuid(), o), "MaxDeliveryCountExceeded"))
            .ToList();
        using var client = _fixture.CreateAdminClient();

        var response = await client.GetAsync($"{Base}/dlq");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        var requests = body["queues"]!.AsArray().Single(q => q!["queue"]!.GetValue<string>() == "engine-requests")!["messages"]!.AsArray()
            .ToDictionary(m => m!["sequenceNumber"]!.GetValue<long>(), m => m!);
        requests[segment.SequenceNumber]["redrivable"]!.GetValue<bool>().Should().BeTrue();
        requests[redline.SequenceNumber]["redrivable"]!.GetValue<bool>().Should().BeTrue();
        foreach (var m in contractMessages)
        {
            requests[m.SequenceNumber]["redrivable"]!.GetValue<bool>().Should().BeFalse("a contract engine request is listed but never re-driven by intake");
            requests[m.SequenceNumber]["jobType"]!.GetValue<string>().Should().Be(IntakeEngineJobTypes.Request, "the rest of the projection is unchanged");
        }
    }

    /// <summary>A dead-lettered engine request as the dispatcher sends it: the dispatch key as the idempotency key.</summary>
    private static JobContract Request(Guid runId, string operation) => new()
    {
        JobType = IntakeEngineJobTypes.Request,
        SubjectId = runId.ToString("D"),
        CorrelationId = IntakeRunTestBed.CorrelationId,
        IdempotencyKey = new IntakeEngineDispatchId(runId, operation, 1).Key,
        Attempt = 1,
        MaxAttempts = 1,
        Payload = JsonDocument.Parse($"{{\"operation\":\"{operation}\",\"runId\":\"{runId:D}\",\"dispatchAttempt\":1}}"),
    };

    /// <summary>A dead-lettered completion as the engine writes it: the request's idempotency key echoed, the operation in the payload.</summary>
    private static JobContract Completion(Guid runId, string operation) => new()
    {
        JobType = IntakeEngineJobTypes.Completed,
        SubjectId = runId.ToString("D"),
        CorrelationId = IntakeRunTestBed.CorrelationId,
        IdempotencyKey = new IntakeEngineDispatchId(runId, operation, 1).Key,
        Attempt = 5,
        MaxAttempts = 5,
        Payload = JsonDocument.Parse($"{{\"operation\":\"{operation}\",\"runId\":\"{runId:D}\",\"dispatchAttempt\":1,\"outcome\":\"completed\"}}"),
    };
}
