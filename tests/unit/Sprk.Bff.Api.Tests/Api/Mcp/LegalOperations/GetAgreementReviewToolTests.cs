using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using Moq;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp.LegalOperations;

/// <summary>
/// <c>spaarke_get_agreement_review</c> (specialist-legal-agents-contracts-r2 task 020; FR-02, FR-06, FR-13, NFR-01): the status read. The service decides who
/// may read a review (only the run's own caller); the tool turns its answer into the shared status shape and answers an unknown run and another caller's
/// run with the same not-found. Doubled service; the owner check itself is tested against the real store in <see cref="Sprk.Bff.Api.Tests.Services.Ai.ContractEngine.ContractReviewServiceTests"/>.
/// </summary>
public sealed class GetAgreementReviewToolTests
{
    private static readonly Guid RunId = Guid.Parse("0a0a0a0a-0020-4020-8020-0000000000a1");
    private const string ReviewId = "spk-rv-0a0a0a0a0020402080200000000000a1";
    private const string Route = "SPK-C-K7QM";
    private const string RouteDisplay = "⟨SPK·C·K7QM⟩";

    private static Dictionary<string, JsonElement> Args(object values) =>
        JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private static HttpContext Caller() => new DefaultHttpContext
    {
        User = AgentProfileTestData.TenantPrincipal(AgentProfileTestData.CallerAOid),
        TraceIdentifier = "trace-020-get",
    };

    private static ContractReviewView View(ContractReviewState state, string? failure = null, params (string Topic, string Outcome)[] outcomes) => new()
    {
        RunId = RunId,
        ReviewId = ReviewId,
        RouteCode = Route,
        RouteCodeDisplay = RouteDisplay,
        ContractType = "msa",
        Side = "customer",
        State = state,
        FailureCode = failure,
        Outcomes = outcomes.Select(o => new ContractReviewPositionOutcome(o.Topic, o.Outcome)).ToList(),
    };

    private static Mock<IContractReviewAi> Service(ContractReviewView? view)
    {
        var service = new Mock<IContractReviewAi>();
        service.Setup(s => s.ReadAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(view);
        return service;
    }

    private static Task<CallToolResult> RunAsync(Mock<IContractReviewAi> service, object arguments, HttpContext? http = null) =>
        GetAgreementReviewTool.RunAsync(Args(arguments), http ?? Caller(), service.Object, NullLogger.Instance, CancellationToken.None);

    private static JsonElement Body(CallToolResult result) => result.StructuredContent!.Value;

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    // ---------------------------------------------------------------------------------------------------------------------------
    // The states
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_ACompletedReview_ReturnsTheOutcomeOfEveryPosition_AndTheRouteCode()
    {
        var service = Service(View(ContractReviewState.Completed, null,
            ("msa.term", "meets"), ("msa.liability", "deviates_edited"), ("msa.indemnity", "deviates_unplaceable")));
        var http = Caller();

        var result = await RunAsync(service, new { runId = RunId.ToString("D") }, http);

        result.IsError.Should().NotBe(true);
        var body = Body(result);
        body.GetProperty("runId").GetString().Should().Be(RunId.ToString("D"));
        body.GetProperty("status").GetString().Should().Be("completed");
        var review = body.GetProperty("result");
        review.GetProperty("reviewId").GetString().Should().Be(ReviewId);
        review.GetProperty("routeCode").GetString().Should().Be(Route);
        review.GetProperty("routeCodeDisplay").GetString().Should().Be(RouteDisplay);
        review.GetProperty("contractType").GetString().Should().Be("msa");
        review.GetProperty("side").GetString().Should().Be("customer");
        review.GetProperty("outcome").GetString().Should().Be("completed");
        review.GetProperty("positionCount").GetInt32().Should().Be(3);
        review.GetProperty("positions").EnumerateArray()
            .Select(p => (p.GetProperty("topicId").GetString(), p.GetProperty("outcome").GetString()))
            .Should().Equal(("msa.term", "meets"), ("msa.liability", "deviates_edited"), ("msa.indemnity", "deviates_unplaceable"));
        Text(result).Should().Contain("3 positions").And.Contain("1 meets").And.Contain("1 deviates_edited").And.Contain("1 deviates_unplaceable").And.Contain(RouteDisplay);
        service.Verify(s => s.ReadAsCallerAsync(http, RunId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(ContractReviewState.Pending, "queued", "pending")]
    [InlineData(ContractReviewState.Running, "running", "running")]
    public async Task Get_APendingOrRunningReview_SaysSo_WithNoPositionsAndTheRouteCode(ContractReviewState state, string status, string outcome)
    {
        var result = await RunAsync(Service(View(state, null, ("msa.term", "meets"))), new { runId = RunId.ToString("D") });

        Body(result).GetProperty("status").GetString().Should().Be(status);
        var review = Body(result).GetProperty("result");
        review.GetProperty("outcome").GetString().Should().Be(outcome);
        review.GetProperty("positions").GetArrayLength().Should().Be(0, "an unfinished review shows no outcomes, even if some were recorded");
        review.GetProperty("routeCodeDisplay").GetString().Should().Be(RouteDisplay);
        Text(result).Should().Contain(RouteDisplay).And.Contain("again shortly");
    }

    [Fact]
    public async Task Get_AFailedReview_NamesTheClosedCode_AndShowsNoPositions()
    {
        var result = await RunAsync(
            Service(View(ContractReviewState.Failed, "dependency_unavailable", ("msa.term", "meets"))), new { runId = RunId.ToString("D") });

        Body(result).GetProperty("status").GetString().Should().Be("failed");
        var review = Body(result).GetProperty("result");
        review.GetProperty("outcome").GetString().Should().Be("failed");
        review.GetProperty("failureCode").GetString().Should().Be("dependency_unavailable");
        review.GetProperty("positions").GetArrayLength().Should().Be(0);
        Text(result).Should().Contain("dependency_unavailable").And.Contain(RouteDisplay);
    }

    [Fact]
    public async Task Get_ACancelledReview_IsReportedAsStopped_NotAsAFailureWithACode()
    {
        var result = await RunAsync(Service(View(ContractReviewState.Cancelled)), new { runId = RunId.ToString("D") });

        Body(result).GetProperty("status").GetString().Should().Be("failed");
        var review = Body(result).GetProperty("result");
        review.GetProperty("outcome").GetString().Should().Be("cancelled");
        (!review.TryGetProperty("failureCode", out var code) || code.ValueKind == JsonValueKind.Null).Should().BeTrue("a cancel is not a failure with a code");
        Text(result).Should().Contain("stopped");
    }

    [Fact]
    public async Task Get_ACompletedReviewWithNoPositions_SaysSo()
    {
        var result = await RunAsync(Service(View(ContractReviewState.Completed)), new { runId = RunId.ToString("D") });

        Text(result).Should().Contain("no positions");
        Body(result).GetProperty("result").GetProperty("positionCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public void CountsSentence_CountsAnOutcomeOutsideTheClosedSetAsOther_NeverPrintsIt()
    {
        var sentence = GetAgreementReviewTool.CountsSentence(
            [new("a.x", "meets"), new("a.y", "some free text the model made up"), new("a.z", "meets")]);

        sentence.Should().Be("3 positions (2 meets, 1 other).");
        sentence.Should().NotContain("free text");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Who may read, and what a fault is
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_AnUnknownRun_AnotherCallersRun_AndANonReviewRun_AreTheOneNotFound()
    {
        // The service answers null for all three (it joins on the run's own starter), so the tool's answer cannot tell them apart.
        var result = await RunAsync(Service(null), new { runId = RunId.ToString("D") });

        result.IsError.Should().BeTrue();
        Body(result).GetProperty("reasonCode").GetString().Should().Be(DocumentToolSupportNotFound);
        Body(result).GetProperty("status").GetInt32().Should().Be(404);
        Body(result).GetRawText().Should().NotContain(RunId.ToString("D"), "the answer does not echo the id it was asked about");
    }

    [Fact]
    public async Task Get_AFaultInTheService_IsCouldNotRead_NeverTheNotFound_AndLeaksNothing()
    {
        var service = new Mock<IContractReviewAi>();
        service.Setup(s => s.ReadAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("secret detail do-not-leak"));

        var result = await RunAsync(service, new { runId = RunId.ToString("D") });

        result.IsError.Should().BeTrue();
        Body(result).GetProperty("status").GetInt32().Should().Be(503);
        Body(result).GetProperty("reasonCode").GetString().Should().NotBe(DocumentToolSupportNotFound);
        Body(result).GetRawText().Should().NotContain("do-not-leak");
    }

    [Fact]
    public async Task Get_WithNoSignedInCaller_IsRefused_AndTheServiceIsNotCalled()
    {
        var service = Service(View(ContractReviewState.Running));

        var result = await RunAsync(service, new { runId = RunId.ToString("D") }, new DefaultHttpContext());

        result.IsError.Should().BeTrue();
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Get_ARunIdThatIsNotAGuid_IsRefused(string runId)
    {
        var service = Service(View(ContractReviewState.Running));

        var result = await RunAsync(service, new { runId });

        result.IsError.Should().BeTrue();
        Body(result).GetProperty("status").GetInt32().Should().Be(400);
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("profileId")]
    [InlineData("userId")]
    public async Task Get_AnotherArgument_IsRefused_ThereIsNoWayToReadAnotherUsersReview(string extra)
    {
        var service = Service(View(ContractReviewState.Running));
        var arguments = Args(new { runId = RunId.ToString("D") });
        arguments[extra] = JsonSerializer.SerializeToElement("x");

        var result = await GetAgreementReviewTool.RunAsync(arguments, Caller(), service.Object, NullLogger.Instance, CancellationToken.None);

        result.IsError.Should().BeTrue();
        service.VerifyNoOtherCalls();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Registration
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheTool_IsReadOnly_Profile_Governed_AndNeedsNoWriteAllowance()
    {
        var tool = new GetAgreementReviewTool().Create(new ServiceCollection().BuildServiceProvider());

        tool.ProtocolTool.Name.Should().Be("spaarke_get_agreement_review");
        tool.ProtocolTool.Annotations!.ReadOnlyHint.Should().BeTrue();
        tool.ProtocolTool.Annotations.OpenWorldHint.Should().BeFalse();
        McpToolAuthorization.ModelCallableWrites.Should().NotContain(GetAgreementReviewTool.ToolName);
        typeof(GetAgreementReviewTool).GetCustomAttributes(typeof(McpProfileGovernedAttribute), inherit: false).Should().HaveCount(1);
        tool.ProtocolTool.InputSchema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        tool.ProtocolTool.InputSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("runId");
    }

    private static string DocumentToolSupportNotFound =>
        Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents.DocumentToolSupport.NotFound.ReasonCode;
}
