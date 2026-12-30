// CONTRACT — spaarke_submit_request and spaarke_commit_request_submit (spaarke-intake-pipeline-r1 task 044, FR-21 a; NFR-02, ADR-015,
// ADR-019). KEEP path: endpoint-contract.
//
// WHAT RUNS: the production MCP module and both tools over a scripted service (SubmitRequestToolHost), with the real retry key.
// NOT HERE: the tools over the REAL service (tests/integration/auth/Mcp/Intake/SubmitRequestToolsAuthTests.cs), the service's own rules
// (tests/integration/data-mutation/Intake/IntakeDocumentSubmitTests.cs), the route's token refusals (tests/integration/auth/Mcp/McpAuthTests.cs).

using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Intake.SubmitRequestToolHost;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Intake;

public sealed class SubmitRequestToolsContractTests
{
    private static JsonElement Body(JsonElement result) => result.GetProperty("structuredContent");

    private static void ShouldBe(JsonElement result, string reasonCode, int status)
    {
        IsError(result).Should().BeTrue(result.GetRawText());
        Body(result).GetProperty("reasonCode").GetString().Should().Be(reasonCode);
        Body(result).GetProperty("status").GetInt32().Should().Be(status);
        TextOf(result).Should().Be(Body(result).GetProperty("message").GetString());
        result.GetRawText().Should().NotContain("PRIVATE", "an error names no file");
    }

    // ---- the listing ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ToolsList_TheOpeningToolIsReadOnlyAndOpensTheCard_AndTheCommitIsForTheCardOnly()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();

        var tools = (await host.RpcAsync("tools/list", new { })).GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);

        var open = tools["spaarke_submit_request"];
        open.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean().Should().BeTrue();
        open.GetProperty("_meta").GetProperty("ui").GetProperty("resourceUri").GetString().Should().Be("ui://spaarke/submit-request.html");
        Visibility(open).Should().BeEquivalentTo("model", "app");
        Arguments(open).Should().Equal("documentId", "requestType");
        Required(open).Should().Equal("documentId");

        var commit = tools["spaarke_commit_request_submit"];
        commit.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean().Should().BeFalse();
        Visibility(commit).Should().Equal("app");
        Arguments(commit).Should().Equal("documentId", "idempotencyKey", "requestType");
        Required(commit).Should().Equal("documentId", "idempotencyKey");

        foreach (var tool in new[] { open, commit })
        {
            var schema = tool.GetProperty("inputSchema");
            schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
            schema.GetProperty("properties").GetProperty("requestType").GetProperty("enum").EnumerateArray().Select(v => v.GetString()).Should().Equal("nda");
            tool.GetProperty("description").GetString()!.Length.Should().BeLessThanOrEqualTo(1_024);
        }

        static IEnumerable<string?> Visibility(JsonElement tool) =>
            tool.GetProperty("_meta").GetProperty("ui").GetProperty("visibility").EnumerateArray().Select(v => v.GetString());
        static IEnumerable<string> Arguments(JsonElement tool) =>
            tool.GetProperty("inputSchema").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal);
        static IEnumerable<string?> Required(JsonElement tool) =>
            tool.GetProperty("inputSchema").GetProperty("required").EnumerateArray().Select(v => v.GetString());
    }

    // ---- spaarke_submit_request -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Open_AnswersWhatTheCardShows_WithANewKeyEachTime_AndSendsNothing()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();

        var first = await host.OpenAsync(new { documentId = Document });
        var second = await host.OpenAsync(new { documentId = Document, requestType = "nda" });

        IsError(first).Should().BeFalse(first.GetRawText());
        var body = Body(first);
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("documentId", "fileName", "requestTypes", "cardKey");
        body.GetProperty("documentId").GetString().Should().Be(Document.ToString("D"));
        body.GetProperty("fileName").GetString().Should().Be(FileName);
        body.GetProperty("requestTypes").EnumerateArray().Select(t => t.GetString()).Should().Equal("nda");
        TextOf(first).Should().Be(
            "The submit card is open for the document \"PRIVATE-stored.docx\". Nothing has been sent. The user sends the document by pressing Submit on the card.");
        Body(second).GetProperty("requestType").GetString().Should().Be("nda");

        var keys = new[] { first, second }.Select(r => Guid.Parse(Body(r).GetProperty("cardKey").GetString()!)).ToList();
        keys.Should().OnlyHaveUniqueItems().And.NotContain(Guid.Empty);
        host.Submit.Reads.Should().Equal(
            Enumerable.Repeat(new ScriptedSubmit.ReadCall(new IntakeSubmitCaller(Alex.ToString("D"), McpTestHost.TenantId), host.Token, Document), 2));
        host.Submit.Submits.Should().BeEmpty("the opening tool never submits");
        host.World.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Open_WhenTheDoorIsOff_SaysSo_AndAsksNothing()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        host.Submit.On = false;

        ShouldBe(await host.OpenAsync(new { documentId = Document }), IntakeSubmitEndpoints.DisabledCode, 503);

        host.Submit.Reads.Should().BeEmpty();
    }

    [Theory]
    [InlineData(IntakeDocumentRead.NotFound, IntakeSubmitEndpoints.DocumentNotFoundCode, 404)]
    [InlineData(IntakeDocumentRead.Unavailable, IntakeSubmitEndpoints.UnavailableCode, 503)]
    [InlineData((IntakeDocumentRead)99, IntakeSubmitEndpoints.UnavailableCode, 503)]
    public async Task Open_WithoutAnAllowedRead_NeverReadsTheName(IntakeDocumentRead read, string reasonCode, int status)
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        host.Submit.Read = read;
        host.World.Dataverse.Mock.Invocations.Clear();

        ShouldBe(await host.OpenAsync(new { documentId = Document }), reasonCode, status);

        host.World.Dataverse.Mock.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Open_WhenTheNameCannotBeRead_IsTryAgain_AndTheLogNamesNoFile()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        host.World.Dataverse.Mock
            .Setup(d => d.RetrieveAsync(IntakeRunStore.DocumentEntity, Document, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException(FileName));

        ShouldBe(await host.OpenAsync(new { documentId = Document }), IntakeSubmitEndpoints.UnavailableCode, 503);

        host.Logs.Lines.Should().Contain(l => l.Contains(nameof(TimeoutException)), "the failure is logged (non-vacuous)");
        host.Logs.Lines.Should().NotContain(l => l.Contains("PRIVATE"));
    }

    [Fact]
    public async Task Open_OfADocumentWithoutAUsableName_StillOpens_AndSaysNothingMore()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        host.World.Set(IntakeRunStore.DocumentEntity, Document, "statecode", new OptionSetValue(1));

        var result = await host.OpenAsync(new { documentId = Document });

        IsError(result).Should().BeFalse(result.GetRawText());
        Body(result).TryGetProperty("fileName", out _).Should().BeFalse();
        TextOf(result).Should().StartWith("The submit card is open for one document. Nothing has been sent.");
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"documentId":"not-a-guid"}""")]
    [InlineData("""{"documentId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"documentId":7}""")]
    [InlineData("""{"documentId":"04400000-0000-4000-8000-0000000000d1","requestType":"msa"}""")]
    [InlineData("""{"documentId":"04400000-0000-4000-8000-0000000000d1","requestType":100000000}""")]
    [InlineData("""{"documentId":"04400000-0000-4000-8000-0000000000d1","idempotencyKey":"04400000-0000-4000-8000-0000000000ca"}""")]
    public async Task Open_WithAnArgumentOutsideTheSchema_IsRefusedBeforeAnythingIsAsked(string arguments)
    {
        await using var host = await SubmitRequestToolHost.StartAsync();

        ShouldBe(await host.OpenAsync(JsonSerializer.Deserialize<JsonElement>(arguments)), "mcp.invalid_argument", 400);

        host.Submit.Reads.Should().BeEmpty();
    }

    // ---- spaarke_commit_request_submit: a submitted request ----------------------------------------------------------------------------

    [Theory]
    [InlineData("nda", FrontDoorIntake.NdaRequestType)]
    [InlineData(null, null)]
    public async Task Press_SubmitsAsThePerson_AndAnswersTheRequest(string? requestType, int? sent)
    {
        await using var host = await SubmitRequestToolHost.StartAsync();

        var result = await host.PressAsync(requestType: requestType);

        IsError(result).Should().BeFalse(result.GetRawText());
        Body(result).EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("requestId", "requestNumber", "link");
        Body(result).GetProperty("requestId").GetString().Should().Be(Request.ToString("D"));
        Body(result).GetProperty("requestNumber").GetString().Should().Be(Number);
        Body(result).GetProperty("link").GetString().Should().Be($"{EnvironmentUrl}/main.aspx?pagetype=entityrecord&etn=sprk_servicerequest&id={Request:D}");
        host.Submit.Submits.Should().Equal(new ScriptedSubmit.SubmitCall(
            new IntakeSubmitCaller(Alex.ToString("D"), McpTestHost.TenantId), host.Token, Document, sent, Card));
    }

    [Fact]
    public async Task Press_WhenTheNumberCannotBeRead_IsStillASuccess_WithoutIt()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        host.World.Unreadable(IntakeRunStore.RequestEntity, Request);

        var result = await host.PressAsync();

        IsError(result).Should().BeFalse(result.GetRawText());
        Body(result).GetProperty("requestId").GetString().Should().Be(Request.ToString("D"));
        Body(result).TryGetProperty("requestNumber", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Press_Again_WithTheSameKey_AnswersTheSameRequest_AndSubmitsOnce()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        var first = await host.PressAsync();
        host.Submit.Answer = _ => Task.FromResult(ScriptedSubmit.Submitted(Guid.NewGuid()));

        var second = await host.PressAsync();

        Body(second).GetRawText().Should().Be(Body(first).GetRawText());
        host.Submit.Submits.Should().ContainSingle();
    }

    [Fact]
    public async Task Press_Again_WithAnotherType_IsAReusedKey()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        await host.PressAsync(requestType: "nda");

        ShouldBe(await host.PressAsync(), IntakeSubmitEndpoints.KeyReusedCode, 409);

        host.Submit.Submits.Should().ContainSingle();
    }

    [Fact]
    public async Task Press_WithAnotherDocument_OrByAnotherPerson_IsAskedOnItsOwn()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        await host.PressAsync();
        host.Submit.Answers(IntakeDocumentSubmitOutcome.NotFound);

        ShouldBe(await host.PressAsync(document: Other), IntakeSubmitEndpoints.DocumentNotFoundCode, 404);
        ShouldBe(await host.PressAsync(token: McpTestHost.MintToken(Robin)), IntakeSubmitEndpoints.DocumentNotFoundCode, 404);

        host.Submit.Submits.Select(s => (s.Person.ObjectId, s.Document)).Should().Equal(
            (Alex.ToString("D"), Document), (Alex.ToString("D"), Other), (Robin.ToString("D"), Document));
    }

    // ---- spaarke_commit_request_submit: every other outcome ------------------------------------------------------------------------------

    public static TheoryData<IntakeDocumentSubmitOutcome, string, int, string> Refusals => new()
    {
        { IntakeDocumentSubmitOutcome.Unavailable, "INTAKE_UNAVAILABLE", 503, "The request could not be submitted right now. Try again." },
        { IntakeDocumentSubmitOutcome.Disabled, "INTAKE_DISABLED", 503, "Submitting a request from Copilot is not available." },
        { IntakeDocumentSubmitOutcome.Forbidden, "INTAKE_FORBIDDEN", 403, "You cannot submit requests." },
        { IntakeDocumentSubmitOutcome.RequestTypeUnsupported, "INTAKE_REQUEST_TYPE_UNSUPPORTED", 400, "This request type cannot be submitted from here." },
        { IntakeDocumentSubmitOutcome.NotFound, "INTAKE_DOCUMENT_NOT_FOUND", 404, "The document was not found." },
        { IntakeDocumentSubmitOutcome.DocumentRefused, "INTAKE_DOCUMENT_REFUSED", 409, "This document cannot be submitted from here." },
        { IntakeDocumentSubmitOutcome.NotReviewable, "INTAKE_NOT_REVIEWABLE", 400, "Only Word (.docx) files can be sent for NDA review. Choose \"Let Spaarke decide\" and press Submit again." },
        { IntakeDocumentSubmitOutcome.FileRefused, "INTAKE_FILE_REFUSED", 422, "The file of this document cannot be used, so nothing was submitted." },
        { IntakeDocumentSubmitOutcome.FileTooLarge, "INTAKE_FILE_TOO_LARGE", 413, "The file is larger than 50 MB, so it cannot be submitted." },
        { IntakeDocumentSubmitOutcome.KeyReused, "INTAKE_IDEMPOTENCY_KEY_REUSED", 409, "This card can no longer be used, and nothing more was sent. Ask Copilot to open the submit card again." },
        { IntakeDocumentSubmitOutcome.ContainerRefused, "INTAKE_CONTAINER_REFUSED", 422, "This document cannot be submitted as a request: no storage is available for it. Contact your administrator." },
        { IntakeDocumentSubmitOutcome.OwnerUnresolved, "INTAKE_OWNER_UNRESOLVED", 500, "The owning team could not be determined. Nothing was submitted; contact your administrator." },
        { (IntakeDocumentSubmitOutcome)99, "INTAKE_UNAVAILABLE", 503, "The request could not be submitted right now. Try again." },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Press_Refused_HasItsOwnCodeAndWords_AndTheNextPressAsksAgain(
        IntakeDocumentSubmitOutcome outcome, string reasonCode, int status, string message)
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        host.Submit.Answers(outcome);

        var refused = await host.PressAsync();
        host.Submit.Answer = _ => Task.FromResult(ScriptedSubmit.Submitted(Request));
        var again = await host.PressAsync();

        ShouldBe(refused, reasonCode, status);
        TextOf(refused).Should().Be(message);
        Body(refused).EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("reasonCode", "message", "status", "correlationId");
        IsError(again).Should().BeFalse("a refusal is not kept: " + again.GetRawText());
        host.Submit.Submits.Should().HaveCount(2);
    }

    [Fact]
    public void EveryOutcome_HasARowAbove() =>
        Refusals.Select(r => (IntakeDocumentSubmitOutcome)r.ToArray()[0]!).Should().Contain(
            Enum.GetValues<IntakeDocumentSubmitOutcome>().Except([IntakeDocumentSubmitOutcome.Submitted]));

    [Fact]
    public async Task TheTwoTools_AnswerNotFoundAndDoorOff_InTheSameWords()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        host.Submit.Read = IntakeDocumentRead.NotFound;
        host.Submit.Answers(IntakeDocumentSubmitOutcome.NotFound);
        TextOf(await host.PressAsync()).Should().Be(TextOf(await host.OpenAsync(new { documentId = Document })));

        host.Submit.On = false;
        host.Submit.Answers(IntakeDocumentSubmitOutcome.Disabled);
        TextOf(await host.PressAsync()).Should().Be(TextOf(await host.OpenAsync(new { documentId = Document })));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("\"\"")]
    [InlineData("\"card-1\"")]
    [InlineData("\"00000000-0000-0000-0000-000000000000\"")]
    [InlineData("7")]
    public async Task Press_WithoutARealCardKey_IsRefusedBeforeTheService(string? key)
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        var arguments = $$"""{"documentId":"{{Document}}"{{(key is null ? "" : ",\"idempotencyKey\":" + key)}}}""";

        ShouldBe(await host.CallAsync(CommitRequestSubmitTool.ToolName, JsonSerializer.Deserialize<JsonElement>(arguments)), "mcp.invalid_argument", 400);

        host.Submit.Submits.Should().BeEmpty();
    }

    [Fact]
    public async Task Press_WhileTheFirstIsStillRunning_SaysSo_AndSubmitsOnce()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        var started = new TaskCompletionSource();
        var finish = new TaskCompletionSource<IntakeDocumentSubmitResult>();
        host.Submit.Answer = _ =>
        {
            started.TrySetResult();
            return finish.Task;
        };
        var first = host.PressAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var second = await host.PressAsync();
        finish.SetResult(ScriptedSubmit.Submitted(Request));

        ShouldBe(second, "mcp.idempotency_in_progress", 409);
        TextOf(second).Should().Be("This document is still being submitted. Wait a moment, then press Submit again. It is not sent twice.");
        IsError(await first).Should().BeFalse();
        host.Submit.Submits.Should().ContainSingle();
    }

    [Fact]
    public async Task Press_LogsNoFileName()
    {
        await using var host = await SubmitRequestToolHost.StartAsync();
        await host.OpenAsync(new { documentId = Document });
        await host.PressAsync();
        host.Submit.Answers(IntakeDocumentSubmitOutcome.DocumentRefused);
        await host.PressAsync(document: Other);

        host.Logs.Lines.Should().Contain(l => l.Contains(SubmitRequestTool.ToolName)).And.Contain(l => l.Contains(CommitRequestSubmitTool.ToolName));
        host.Logs.Lines.Should().NotContain(l => l.Contains("PRIVATE"));
    }

    // ---- the submit's own deadline ---------------------------------------------------------------------------------------------------

    private static async Task<(JsonElement Result, ScriptedSubmit Submit)> RunAsync(
        ScriptedSubmit submit, SubmitAsRequestWorld world, ITenantCache cache, TimeProvider time, CancellationToken ct)
    {
        var arguments = JsonSerializer.SerializeToElement(new { documentId = Document, idempotencyKey = Card })
            .EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        var result = await CommitRequestSubmitTool.RunAsync(
            arguments, world.Http(SubmitAsRequestWorld.Alex), cache, submit, world.Intake.Service(), EnvironmentUrl, time, NullLogger.Instance, ct);
        return (JsonSerializer.SerializeToElement(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions), submit);
    }

    [Fact]
    public async Task Press_WhoseCallerStopsWaiting_IsNotCutOff_AndTheNextPressAnswersTheSameRequest()
    {
        var world = new SubmitAsRequestWorld();
        using var caller = new CancellationTokenSource();
        var cache = new InMemoryTenantCache();
        var submit = new ScriptedSubmit(world)
        {
            Answer = ct =>
            {
                caller.Cancel();
                ct.IsCancellationRequested.Should().BeFalse("the submit does not run on the caller's token");
                return Task.FromResult(ScriptedSubmit.Submitted(Request));
            },
        };

        var (first, _) = await RunAsync(submit, world, cache, TimeProvider.System, caller.Token);
        var (second, _) = await RunAsync(submit, world, cache, TimeProvider.System, CancellationToken.None);

        Body(second).GetRawText().Should().Be(Body(first).GetRawText());
        submit.Submits.Should().ContainSingle();
    }

    [Fact]
    public async Task Press_PastItsDeadline_IsTryAgain_AndTheNextPressAsksAgain()
    {
        var world = new SubmitAsRequestWorld();
        var time = new FakeTimeProvider();
        var cache = new InMemoryTenantCache();
        var submit = new ScriptedSubmit(world)
        {
            Answer = async ct =>
            {
                time.Advance(CommitRequestSubmitTool.SubmitDeadline);
                await Task.Delay(TimeSpan.FromSeconds(20), ct); // bounded, so a wrong token fails instead of hanging
                throw new InvalidOperationException("the deadline did not stop the submit");
            },
        };

        var (first, _) = await RunAsync(submit, world, cache, time, CancellationToken.None);
        submit.Answer = _ => Task.FromResult(ScriptedSubmit.Submitted(Request));
        var (second, _) = await RunAsync(submit, world, cache, time, CancellationToken.None);

        ShouldBe(first, IntakeSubmitEndpoints.UnavailableCode, 503);
        IsError(second).Should().BeFalse(second.GetRawText());
        CommitRequestSubmitTool.SubmitLockDuration.Should().BeGreaterThan(CommitRequestSubmitTool.SubmitDeadline, "the key is held for as long as a press can run");
    }
}
