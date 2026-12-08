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
/// Intake's admin DLQ re-drive refuses a dead-lettered contract completion (specialist-legal-agents-contracts-r2 task 014 part A). A contract
/// operation's completion shares intake's job type and queue, but its run id is a <c>sprk_playbookrun</c>, never a <c>sprk_processingjob</c>: the
/// re-drive looks the id up in intake's run table, finds no run and refuses it, so intake's tooling can never re-drive (or mark) a contract run.
/// The contract agents re-drive their own completions through their own tooling. Intake's endpoint and its own tests are untouched.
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
    public async Task Redrive_OfADeadLetteredContractCompletion_IsRefusedAsRunNotFound_AndSendsAndMarksNothing(string operation)
    {
        var bed = _fixture.Arrange();
        var contractRunId = Guid.NewGuid(); // a sprk_playbookrun id: no sprk_processingjob has it
        var dispatch = new IntakeEngineDispatchId(contractRunId, operation, 1);
        var completion = new JobContract
        {
            JobType = IntakeEngineJobTypes.Completed,
            SubjectId = contractRunId.ToString("D"),
            CorrelationId = IntakeRunTestBed.CorrelationId,
            IdempotencyKey = $"IntakeEngineCompleted:{contractRunId:D}:{operation}:1",
            Attempt = 5,
            MaxAttempts = 5,
            Payload = JsonDocument.Parse($"{{\"operation\":\"{operation}\",\"runId\":\"{contractRunId:D}\",\"dispatchAttempt\":1,\"outcome\":\"completed\"}}"),
        };
        var message = _fixture.Bus.AddDeadLetter(IntakeAdminHostFixture.CompletionQueue, completion, "MaxRetriesExceeded");
        dispatch.IsValid.Should().BeTrue("the completion is a well-formed engine completion");
        using var client = _fixture.CreateAdminClient();

        var response = await client.PostAsJsonAsync($"{Base}/dlq/redrive", new { queue = "engine-completions", sequenceNumbers = new[] { message.SequenceNumber } });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body["redriven"]!.GetValue<int>().Should().Be(0);
        body["refused"]!.GetValue<int>().Should().Be(1);
        body["items"]![0]!["outcome"]!.GetValue<string>().Should().Be("refused");
        body["items"]![0]!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunsAdminEndpoints.RunNotFoundCode);
        _fixture.Bus.Sent.Should().BeEmpty();
        _fixture.Bus.Completed.Should().BeEmpty("the message stays in the dead-letter queue");
        bed.Dataverse.Writes.Should().NotContain(w => w.Fields.ContainsKey(IntakeRunStore.RunRedriveCount));
    }
}
