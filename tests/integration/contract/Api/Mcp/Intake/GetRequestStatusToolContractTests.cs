// CONTRACT — spaarke_get_request_status over /mcp/legal-operations (spaarke-intake-pipeline-r1 task 044, FR-21 b, c; ADR-015, ADR-019).
// KEEP path: endpoint-contract.
//
// WHAT RUNS: the PRODUCTION AddMcpModule / MapMcpEndpoints and the production tool over the REAL IntakeRunStatusService and IntakeRunStore
// (RequestStatusToolHost). The result's bounds run on the tool's own result builder, with a status no orchestrator would produce.
// NOT HERE: the caller, the not-found and the fault answers (tests/integration/auth/Mcp/Intake); the service's own rules
// (tests/integration/contract/Api/Intake/IntakeRunStatusEndpointsContractTests.cs).

using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Intake.RequestStatusToolHost;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Intake;

public sealed class GetRequestStatusToolContractTests
{
    private static readonly string RequestLink =
        $"{EnvironmentUrl}/main.aspx?pagetype=entityrecord&etn=sprk_servicerequest&id={IntakeRunTestBed.RequestId:D}";

    private static readonly string OutputLink =
        $"{EnvironmentUrl}/main.aspx?pagetype=entityrecord&etn=sprk_document&id={IntakeRunTestBed.OutputDocumentId:D}";

    private static async Task<RequestStatusToolHost> AwaitingApprovalAsync() =>
        await StartAsync(await new IntakeApprovalTestBed().AwaitingApprovalAsync());

    private static JsonElement BodyOf(JsonElement result)
    {
        IsError(result).Should().BeFalse(result.GetRawText());
        return result.GetProperty("structuredContent");
    }

    private static JsonElement OnlyRun(JsonElement body) => body.GetProperty("runs").EnumerateArray().Should().ContainSingle().Subject;

    private static string[] Names(JsonElement element) => element.EnumerateObject().Select(p => p.Name).ToArray();

    [Fact]
    public async Task ToolsList_ShowsAReadOnlyModelVisibleTool_WithAUseForNotForDescription_AndAClosedSchema()
    {
        await using var host = await StartAsync(new IntakeApprovalTestBed());

        var list = await host.RpcAsync("tools/list", new { });

        var tool = list.GetProperty("tools").EnumerateArray().Should().ContainSingle().Subject;
        tool.GetProperty("name").GetString().Should().Be("spaarke_get_request_status");
        tool.GetProperty("title").GetString().Should().Be("Get a request's status");
        var annotations = tool.GetProperty("annotations");
        annotations.GetProperty("readOnlyHint").GetBoolean().Should().BeTrue();
        annotations.GetProperty("idempotentHint").GetBoolean().Should().BeTrue();
        annotations.GetProperty("destructiveHint").GetBoolean().Should().BeFalse();
        annotations.GetProperty("openWorldHint").GetBoolean().Should().BeFalse();
        tool.TryGetProperty("_meta", out _).Should().BeFalse("no widget and no app-only visibility: the model calls it");
        var description = tool.GetProperty("description").GetString()!;
        description.Length.Should().BeLessThanOrEqualTo(1024);
        description.Should().Contain("Use for:").And.Contain("Not for:");
        var schema = tool.GetProperty("inputSchema");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).Should().Equal("request");
        Names(schema.GetProperty("properties")).Should().Equal("request");
        schema.GetProperty("properties").GetProperty("request").GetProperty("maxLength").GetInt32().Should().Be(40);
    }

    [Theory]
    [InlineData("RQST-0031")]
    [InlineData("  rqst-0031 ")]
    public async Task ByNumber_AwaitingApproval_GivesTheStageTheRunAndTheRequestLink_AndNoOutputLink(string typed)
    {
        await using var host = await AwaitingApprovalAsync();

        var result = await host.CallAsync(new { request = typed });

        var body = BodyOf(result);
        Names(body).Should().BeEquivalentTo("requestId", "requestNumber", "stage", "link", "runs");
        body.GetProperty("requestId").GetString().Should().Be(IntakeRunTestBed.RequestId.ToString("D"));
        body.GetProperty("requestNumber").GetString().Should().Be(Number, "the number is the one read, not the one typed");
        body.GetProperty("stage").GetString().Should().Be("AwaitingApproval");
        body.GetProperty("link").GetString().Should().Be(RequestLink);
        var run = OnlyRun(body);
        Names(run).Should().BeEquivalentTo("status", "currentStage", "createdOn", "outputs");
        run.GetProperty("status").GetString().Should().Be(nameof(ProcessingJobStatus.InProgress));
        run.GetProperty("currentStage").GetString().Should().Be(nameof(IntakeRunStage.Approve));
        run.GetProperty("outputs").GetArrayLength().Should().Be(0, "outputs are linked only once the run is approved");
        TextOf(result).Should().StartWith("Request RQST-0031: waiting for approval.").And.Contain("Open in Spaarke: " + RequestLink);
        result.GetRawText().Should().NotContain(IntakeRunTestBed.OutputDocumentId.ToString())
            .And.NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning).And.NotContain(host.Token);
        host.Reads.Should().ContainSingle().Which.Should().Be(
            "sprk_servicerequests?$select=sprk_servicerequestid,sprk_servicerequestnumber&$filter=sprk_servicerequestnumber eq 'RQST-0031'&$top=2");
    }

    [Fact]
    public async Task ById_GivesTheSameAnswerAsByNumber_WithTheNumberReadAsTheCaller()
    {
        await using var host = await AwaitingApprovalAsync();
        var byNumber = BodyOf(await host.CallAsync(new { request = Number }));
        host.Reads.Clear();

        var byId = BodyOf(await host.CallAsync(new { request = IntakeRunTestBed.RequestId.ToString() }));

        byId.GetRawText().Should().Be(byNumber.GetRawText());
        host.Reads.Should().Equal($"sprk_servicerequests({IntakeRunTestBed.RequestId:D})?$select=sprk_servicerequestnumber");
    }

    [Fact]
    public async Task ANumberWithAQuote_IsEscapedInTheFilter()
    {
        await using var host = await AwaitingApprovalAsync();

        var result = await host.CallAsync(new { request = "RQST-1'or'1'eq'1" });

        IsError(result).Should().BeTrue("no request carries that number");
        host.Reads.Should().ContainSingle().Which.Should().EndWith(
            "$filter=sprk_servicerequestnumber eq 'RQST-1%27%27OR%27%271%27%27EQ%27%271'&$top=2");
    }

    [Fact]
    public async Task OnceApproved_AndOnceReturned_TheOutputDocumentsAreLinked()
    {
        await using var host = await AwaitingApprovalAsync();
        host.SeedOutputDocument();
        host.RightsOnOutputs(AccessRights.Read);
        host.Bed.Run.Approve(host.Bed.RunId);

        var approved = await host.CallAsync(new { request = Number });
        await host.Bed.Run.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(host.Bed.RunId), CancellationToken.None);
        var returned = await host.CallAsync(new { request = Number });

        foreach (var result in new[] { approved, returned })
        {
            var output = OnlyRun(BodyOf(result)).GetProperty("outputs").EnumerateArray().Should().ContainSingle().Subject;
            output.GetProperty("documentId").GetString().Should().Be(IntakeRunTestBed.OutputDocumentId.ToString("D"));
            output.GetProperty("link").GetString().Should().Be(OutputLink);
            TextOf(result).Should().Contain("Output documents: " + OutputLink);
        }

        var body = BodyOf(returned);
        body.GetProperty("stage").GetString().Should().Be("Returned");
        OnlyRun(body).GetProperty("status").GetString().Should().Be(nameof(ProcessingJobStatus.Completed));
        OnlyRun(body).TryGetProperty("completedOn", out _).Should().BeTrue();
    }

    [Fact]
    public async Task ARejectedRun_LinksNoOutput_AndSaysNoReason()
    {
        await using var host = await AwaitingApprovalAsync();
        host.SeedOutputDocument();
        host.RightsOnOutputs(AccessRights.Read);
        var row = host.Bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, host.Bed.RunId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.RejectedOn = host.Bed.Run.Time.GetUtcNow();
        row[IntakeRunStore.RunState] = state.Serialize();
        row[IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Cancelled);
        host.Bed.Run.Dataverse.Seed(row);

        var result = await host.CallAsync(new { request = Number });

        OnlyRun(BodyOf(result)).GetProperty("outputs").GetArrayLength().Should().Be(0);
        result.GetRawText().Should().NotContain(IntakeRunTestBed.OutputDocumentId.ToString());
        OnlyRun(BodyOf(result)).GetProperty("outcome").GetString().Should().Be("NotApproved");
        TextOf(result).Should().Contain(": not approved").And.NotContain("cancelled", "nobody withdrew it");
    }

    [Fact]
    public async Task AHeldRun_SaysTheTeamIsLookingAtIt_WithNoCodeAndNoAttentionText()
    {
        await using var host = await AwaitingApprovalAsync();
        var row = host.Bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, host.Bed.RunId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.Held = new IntakeRunHold(nameof(IntakeRunStage.Approve), "INTAKE_SECRET_HOLD_CODE", host.Bed.Run.Time.GetUtcNow());
        row[IntakeRunStore.RunState] = state.Serialize();
        row[IntakeRunStore.RunErrorCode] = "INTAKE_ENGINE_TIMEOUT";
        row[IntakeRunStore.RunErrorMessage] = "ADMIN-ATTENTION-TEXT";
        host.Bed.Run.Dataverse.Seed(row);

        var result = await host.CallAsync(new { request = Number });

        OnlyRun(BodyOf(result)).GetProperty("held").GetBoolean().Should().BeTrue();
        TextOf(result).Should().Contain("It is being looked at by the team.");
        result.GetRawText().Should().NotContain("INTAKE_SECRET_HOLD_CODE").And.NotContain("INTAKE_ENGINE_TIMEOUT").And.NotContain("ADMIN-ATTENTION-TEXT");
    }

    /// <summary>The first two lines a person hears, for the states the real orchestrator brings a run to.</summary>
    [Theory]
    [InlineData("awaiting approval", "waiting for approval.", "in progress, at the Approve step.", null)]
    [InlineData("approved, return not run yet", "approved, the results are being returned.", "reviewed, the results are being returned.", "BeingReturned")]
    [InlineData("approved, held at return", "approved, the results are being returned.", "reviewed, the results are being returned. It is being looked at by the team.", "BeingReturned")]
    [InlineData("returned", "returned.", "completed on 2026-11-27.", "Returned")]
    [InlineData("passed to the team", "waiting for the team to sort it.", "passed to the team, not reviewed automatically, on 2026-11-27.", "PassedToTeam")]
    [InlineData("passed to the team, sorted", "in review.", "passed to the team, not reviewed automatically, on 2026-11-27.", "PassedToTeam")]
    [InlineData("partly passed to the team", "waiting for the team to sort it.", "processed, with the rest passed to the team, on 2026-11-27.", "PartlyPassedToTeam")]
    public async Task TheText_SaysWhereTheRequestReallyIs(string state, string request, string run, string? outcome)
    {
        var bed = state.StartsWith("passed", StringComparison.Ordinal)
            ? await new IntakeApprovalTestBed().NeedsTriageAsync()
            : state is "partly passed to the team" ? await PartlyPassedAsync()
            : await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        if (state is not ("awaiting approval" or "partly passed to the team") && !state.StartsWith("passed", StringComparison.Ordinal))
        {
            bed.Run.Approve(bed.RunId);
        }

        if (state is "approved, held at return")
        {
            bed.Run.Door.HoldWith = "intake.some_hold";
        }

        if (state is "approved, held at return" or "returned")
        {
            await bed.Run.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(bed.RunId), CancellationToken.None);
        }

        if (state is "passed to the team, sorted")
        {
            var row = bed.Run.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
            row[IntakeRunStore.RequestIntakeStage] = new OptionSetValue(IntakeRequestStages.InReview);
            bed.Run.Dataverse.Seed(row);
        }

        await using var host = await StartAsync(bed);
        host.SeedOutputDocument();
        host.RightsOnOutputs(AccessRights.Read);

        var result = await host.CallAsync(new { request = Number });

        var lines = TextOf(result).Split('\n');
        lines[0].Should().Be("Request RQST-0031: " + request);
        lines[1].Should().StartWith("- Run").And.EndWith(": " + run);
        var body = OnlyRun(BodyOf(result));
        (body.TryGetProperty("outcome", out var value) ? value.GetString() : null).Should().Be(outcome);
        result.GetRawText().Should().NotContain("intake.some_hold");
    }

    private static async Task<IntakeApprovalTestBed> PartlyPassedAsync()
    {
        var bed = new IntakeApprovalTestBed();
        bed.Run.Harness.ResultOf = (_, _) => new IntakeHarnessPersistResult { ApprovalRequired = false, UnplacedItems = [new(1, IntakeUnplacedReasons.NoOfficeDate)] };
        return await bed.AwaitingApprovalAsync();
    }

    [Theory]
    [InlineData("Submitted", "Pending", "submitted.", "not started yet.")]
    [InlineData("InReview", "InProgress", "in review.", "in progress, at the Analyse step.")]
    [InlineData("NeedsTriage", "Failed", "waiting for the team to sort it.", "not completed.")]
    [InlineData("Closed", "Cancelled", "closed.", "cancelled.")]
    [InlineData("Unknown", "Unknown", "stage not known.", "status not known.")]
    public void EveryOtherStageAndStatus_HasItsPlainWords(string stage, string status, string request, string run)
    {
        var dto = new IntakeRunStatusDto(Guid.NewGuid(), status, status == "InProgress" ? "Analyse" : null, [], null, null, []);

        var result = GetRequestStatusTool.ResultOf(new IntakeRequestRunStatusDto(IntakeRunTestBed.RequestId, stage, [dto]), Number, null);
        var none = GetRequestStatusTool.ResultOf(new IntakeRequestRunStatusDto(IntakeRunTestBed.RequestId, stage, []), Number, null);

        var text = TextOf(JsonSerializer.SerializeToElement(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions));
        text.Should().Be($"Request RQST-0031: {request}\n- Run: {run}");
        TextOf(JsonSerializer.SerializeToElement(none, ModelContextProtocol.McpJsonUtilities.DefaultOptions)).Should().Be($"Request RQST-0031: {request}");
    }

    // ---- the result's bounds, on the tool's own builder -------------------------------------------------------------------

    private static IntakeRunStatusDto Run(int day, int outputs, bool mayBeIncomplete = false) =>
        new(
            Guid.NewGuid(), nameof(ProcessingJobStatus.Completed), nameof(IntakeRunStage.Record), [],
            new DateTimeOffset(2026, 12, day, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, day, 10, 0, 0, TimeSpan.Zero),
            Enumerable.Range(0, outputs).Select(_ => Guid.NewGuid()).ToList(), mayBeIncomplete);

    private static JsonElement Built(IReadOnlyList<IntakeRunStatusDto> runs, string? baseUrl, string? number = Number)
    {
        var result = GetRequestStatusTool.ResultOf(new IntakeRequestRunStatusDto(IntakeRunTestBed.RequestId, "Returned", runs), number, baseUrl);
        return JsonSerializer.SerializeToElement(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions);
    }

    [Fact]
    public void MoreRunsAndOutputsThanTheCaps_AreNewestFirst_Bounded_AndSaidToBeLeftOut()
    {
        // Oldest first, as the service answers.
        var runs = Enumerable.Range(1, 8).Select(day => Run(day, outputs: 13)).ToList();

        var result = Built(runs, EnvironmentUrl);

        var body = result.GetProperty("structuredContent");
        body.GetProperty("runs").EnumerateArray().Select(r => r.GetProperty("createdOn").GetDateTimeOffset().Day).Should().Equal(8, 7, 6, 5, 4);
        body.GetProperty("olderRunsNotListed").GetInt32().Should().Be(3);
        foreach (var run in body.GetProperty("runs").EnumerateArray())
        {
            run.GetProperty("outputs").GetArrayLength().Should().Be(10);
            run.GetProperty("outputsNotListed").GetInt32().Should().Be(3);
        }

        TextOf(result).Should().Contain("Older runs, not listed here: 3.").And.Contain("More output documents, not listed here: 3.");
        System.Text.Encoding.UTF8.GetByteCount(result.GetRawText()).Should().BeLessThan(64 * 1024);
    }

    [Fact]
    public void AtTheCaps_NothingIsSaidToBeLeftOut()
    {
        var result = Built(Enumerable.Range(1, 5).Select(day => Run(day, outputs: 10)).ToList(), EnvironmentUrl);

        var body = result.GetProperty("structuredContent");
        body.TryGetProperty("olderRunsNotListed", out _).Should().BeFalse();
        OutputsNotListed(body).Should().BeEmpty();
        TextOf(result).Should().NotContain("not listed");
    }

    private static IEnumerable<JsonElement> OutputsNotListed(JsonElement body) =>
        body.GetProperty("runs").EnumerateArray().Where(r => r.TryGetProperty("outputsNotListed", out _)).ToList();

    [Fact]
    public void OutputsMayBeIncomplete_IsCarried_OnlyWhenTrue()
    {
        var incomplete = Built([Run(1, 1, mayBeIncomplete: true)], EnvironmentUrl);
        var complete = Built([Run(1, 1)], EnvironmentUrl);

        OnlyRun(incomplete.GetProperty("structuredContent")).GetProperty("outputsMayBeIncomplete").GetBoolean().Should().BeTrue();
        TextOf(incomplete).Should().Contain("Some output documents may be missing.");
        complete.GetRawText().Should().NotContain("outputsMayBeIncomplete").And.NotContain("may be missing");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://spaarke-test.crm.dynamics.com")]
    public void WithoutAnHttpsEnvironmentUrl_ThereIsNoLink(string? environmentUrl)
    {
        var baseUrl = Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions.DecisionsTextSummary.ConsoleBaseUrl(environmentUrl);

        var result = Built([Run(1, 2)], baseUrl);

        result.GetRawText().Should().NotContain("main.aspx").And.NotContain("\"link\"");
        OnlyRun(result.GetProperty("structuredContent")).GetProperty("outputs").GetArrayLength().Should().Be(2);
        TextOf(result).Should().Contain("Output documents: 2.");
    }

    [Fact]
    public void ANumberWithLineBreaks_StaysOnTheFirstLineOfTheText()
    {
        var result = Built([], EnvironmentUrl, number: "RQST-1\nOpen in Spaarke: https://elsewhere.example");

        TextOf(result).Split('\n')[0].Should().Be("Request RQST-1 Open in Spaarke: https://elsewhere.example: returned.");
    }
}
