using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using Moq;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp.LegalOperations;

/// <summary>
/// <c>spaarke_review_agreement</c> (specialist-legal-agents-contracts-r2 task 020; FR-02, FR-03, FR-09, FR-13, FR-16, NFR-06): the tool is a thin
/// adapter, so these tests pin what it owns: the closed argument set (no profile or agent argument), the retry key, the translation of each of the
/// service's closed codes to a fixed answer, the result's shape, and its registration (profile-governed, a declared model-callable write). The
/// service is doubled; its own behaviour is <see cref="Sprk.Bff.Api.Tests.Services.Ai.ContractEngine.ContractReviewServiceTests"/>.
/// </summary>
public sealed class ReviewAgreementToolTests
{
    private static readonly Guid DocumentId = Guid.Parse("0a0a0a0a-0020-4020-8020-000000000001");
    private static readonly Guid RunId = Guid.Parse("0a0a0a0a-0020-4020-8020-0000000000a1");
    private const string ReviewId = "spk-rv-0a0a0a0a002040208020" + "0000000000a1";
    private const string Route = "SPK-C-K7QM";
    private const string RouteDisplay = "⟨SPK·C·K7QM⟩";

    private static Dictionary<string, JsonElement> Args(object values) =>
        JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private static object Valid(string key = "key-1", string practice = "msa", string side = "customer", Guid? documentId = null) => new
    {
        practice,
        side,
        documentId = (documentId ?? DocumentId).ToString("D"),
        idempotencyKey = key,
    };

    private static HttpContext Caller(Guid? oid = null) => new DefaultHttpContext
    {
        User = AgentProfileTestData.TenantPrincipal(oid ?? AgentProfileTestData.CallerAOid),
        TraceIdentifier = "trace-020-tool",
    };

    private static ContractReviewStartResult StartedResult(string? link = "https://spaarke-test.crm.dynamics.com/main.aspx?pagetype=custom") => new()
    {
        Outcome = ContractReviewStartOutcome.Started,
        RunId = RunId,
        ReviewId = ReviewId,
        RouteCode = Route,
        RouteCodeDisplay = RouteDisplay,
        ContractType = "msa",
        Side = "customer",
        ConsoleLink = link,
    };

    private static Mock<IContractReviewAi> Service(ContractReviewStartResult? result = null)
    {
        var service = new Mock<IContractReviewAi>();
        service.Setup(s => s.StartAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result ?? StartedResult());
        return service;
    }

    private static Task<CallToolResult> RunAsync(
        Mock<IContractReviewAi> service, object arguments, HttpContext? http = null, InMemoryTenantCache? cache = null) =>
        ReviewAgreementTool.RunAsync(
            Args(arguments), http ?? Caller(), cache ?? new InMemoryTenantCache(), service.Object, NullLogger.Instance, CancellationToken.None);

    private static JsonElement Body(CallToolResult result) => result.StructuredContent!.Value;

    private static string Text(CallToolResult result) => ((TextContentBlock)result.Content.Single()).Text;

    // ---------------------------------------------------------------------------------------------------------------------------
    // A start
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Start_ReturnsTheReviewIdentityAtOnce_AndCallsTheServiceOnceWithTheCallersOwnContext()
    {
        var service = Service();
        var http = Caller();

        var result = await RunAsync(service, Valid(), http);

        result.IsError.Should().NotBe(true);
        var body = Body(result);
        body.GetProperty("runId").GetString().Should().Be(RunId.ToString("D"));
        body.GetProperty("status").GetString().Should().Be("running");
        body.GetProperty("consoleLink").GetString().Should().StartWith("https://");
        body.GetProperty("reviewId").GetString().Should().Be(ReviewId);
        body.GetProperty("routeCode").GetString().Should().Be(Route);
        body.GetProperty("routeCodeDisplay").GetString().Should().Be(RouteDisplay);
        body.GetProperty("contractType").GetString().Should().Be("msa");
        body.GetProperty("side").GetString().Should().Be("customer");
        body.GetProperty("replayed").GetBoolean().Should().BeFalse();
        Text(result).Should().Contain(ReviewId).And.Contain(RouteDisplay, "the reply to the user carries the route code (FR-13)").And.NotContain("\n");
        service.Verify(s => s.StartAsCallerAsync(http, "msa", "customer", DocumentId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Start_WithNoConsoleLink_StillAnswers_WithoutALinkMember()
    {
        var result = await RunAsync(Service(StartedResult(link: null)), Valid());

        result.IsError.Should().NotBe(true);
        Body(result).TryGetProperty("consoleLink", out _).Should().BeFalse();
        Body(result).GetProperty("runId").GetString().Should().Be(RunId.ToString("D"));
        Body(result).GetProperty("routeCodeDisplay").GetString().Should().Be(RouteDisplay);
    }

    [Fact]
    public async Task Start_TheSameKeyAndInputsAgain_ReturnsTheSameReview_WithoutASecondRun()
    {
        var service = Service();
        var cache = new InMemoryTenantCache();

        var first = await RunAsync(service, Valid("same-key"), cache: cache);
        var again = await RunAsync(service, Valid("same-key"), cache: cache);

        service.Verify(s => s.StartAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
        Body(again).GetProperty("runId").GetString().Should().Be(Body(first).GetProperty("runId").GetString());
        Body(again).GetProperty("reviewId").GetString().Should().Be(ReviewId);
        Body(again).GetProperty("routeCodeDisplay").GetString().Should().Be(RouteDisplay);
        Body(again).GetProperty("replayed").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Start_TheSameKeyWithDifferentInputs_IsRefused_NoSecondRun()
    {
        var service = Service();
        var cache = new InMemoryTenantCache();
        await RunAsync(service, Valid("k", side: "customer"), cache: cache);

        var other = await RunAsync(service, Valid("k", side: "supplier"), cache: cache);

        other.IsError.Should().BeTrue();
        Body(other).GetProperty("reasonCode").GetString().Should().Be(McpIdempotency.KeyReusedReasonCode);
        service.Verify(s => s.StartAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Start_ADifferentKey_IsANewReview()
    {
        var service = Service();
        var cache = new InMemoryTenantCache();

        await RunAsync(service, Valid("one"), cache: cache);
        await RunAsync(service, Valid("two"), cache: cache);

        service.Verify(s => s.StartAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Start_ARefusedStartIsNotRemembered_ARetryAsksTheServiceAgain()
    {
        var service = Service(ContractReviewStartResult.Refused(ContractReviewCodes.SideMismatch));
        var cache = new InMemoryTenantCache();

        var first = await RunAsync(service, Valid("k"), cache: cache);
        service.Setup(s => s.StartAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(StartedResult());
        var retry = await RunAsync(service, Valid("k"), cache: cache);

        first.IsError.Should().BeTrue();
        retry.IsError.Should().NotBe(true, "a refusal started nothing, so the key is free to start the corrected review");
        service.Verify(s => s.StartAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Refusals: the service's closed code, a fixed message, a status
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("CALLER_UNRESOLVED", ContractReviewStartOutcome.Refused, 403)]
    [InlineData("CALLER_EXTERNAL", ContractReviewStartOutcome.Refused, 403)]
    [InlineData("NO_PROFILE", ContractReviewStartOutcome.Refused, 403)]
    [InlineData("PROFILE_INVALID", ContractReviewStartOutcome.Refused, 409)]
    [InlineData("PROFILE_UNAVAILABLE", ContractReviewStartOutcome.Unavailable, 503)]
    [InlineData("SIDE_MISMATCH", ContractReviewStartOutcome.Refused, 422)]
    [InlineData("NO_POSITIONS_FOR_TYPE", ContractReviewStartOutcome.Refused, 422)]
    [InlineData("PRACTICE_UNKNOWN", ContractReviewStartOutcome.Refused, 400)]
    [InlineData("INVALID_INPUT", ContractReviewStartOutcome.Refused, 400)]
    [InlineData("DOCUMENT_NOT_READABLE", ContractReviewStartOutcome.Refused, 404)]
    [InlineData("DOCUMENT_UNSUPPORTED", ContractReviewStartOutcome.Refused, 400)]
    [InlineData("DOCUMENT_LOOKUP_FAILED", ContractReviewStartOutcome.Unavailable, 503)]
    [InlineData("ACCESS_CHECK_FAILED", ContractReviewStartOutcome.Unavailable, 503)]
    [InlineData("contract.engine_disabled", ContractReviewStartOutcome.Unavailable, 503)]
    [InlineData("RUN_RECORD_UNAVAILABLE", ContractReviewStartOutcome.Unavailable, 503)]
    [InlineData("DISPATCH_FAILED", ContractReviewStartOutcome.Unavailable, 503)]
    public async Task Start_ARefusal_IsAnIsErrorResult_WithTheClosedCode_AndAStatus(string code, ContractReviewStartOutcome outcome, int status)
    {
        var refusal = outcome == ContractReviewStartOutcome.Refused ? ContractReviewStartResult.Refused(code) : ContractReviewStartResult.Unavailable(code);

        var result = await RunAsync(Service(refusal), Valid());

        result.IsError.Should().BeTrue();
        Body(result).GetProperty("reasonCode").GetString().Should().Be(code);
        Body(result).GetProperty("status").GetInt32().Should().Be(status);
        Body(result).GetProperty("correlationId").GetString().Should().Be("trace-020-tool");
        Text(result).Should().NotBeNullOrWhiteSpace().And.NotContain(DocumentId.ToString("D"), "the answer never echoes the document id");
    }

    [Fact]
    public async Task Start_ACodeTheToolDoesNotKnow_IsTheGenericUnavailable_NeverPassedThrough()
    {
        var result = await RunAsync(Service(ContractReviewStartResult.Unavailable("some.new.internal_code")), Valid());

        result.IsError.Should().BeTrue();
        Body(result).GetProperty("reasonCode").GetString().Should().Be("contract.review-start-failed");
        Body(result).GetProperty("status").GetInt32().Should().Be(503);
        Text(result).Should().NotContain("some.new.internal_code");
    }

    [Fact]
    public async Task Start_AFaultInTheService_IsCouldNotStart_WithNoExceptionText()
    {
        var service = new Mock<IContractReviewAi>();
        service.Setup(s => s.StartAsCallerAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("secret connection string do-not-leak"));

        var result = await RunAsync(service, Valid());

        result.IsError.Should().BeTrue();
        Body(result).GetProperty("reasonCode").GetString().Should().Be("contract.review-start-failed");
        result.Content.OfType<TextContentBlock>().Single().Text.Should().NotContain("do-not-leak");
        Body(result).GetRawText().Should().NotContain("do-not-leak");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Caller and arguments: checked before the service is called at all
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Start_WithNoSignedInCaller_IsUserContextRequired_AndTheServiceIsNotCalled()
    {
        var service = Service();

        var result = await RunAsync(service, Valid(), new DefaultHttpContext());

        result.IsError.Should().BeTrue();
        service.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Start_WithNoObjectIdClaim_IsRefused_AndTheServiceIsNotCalled()
    {
        var service = Service();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("name", "no-oid")], "test")) };

        var result = await RunAsync(service, Valid(), http);

        result.IsError.Should().BeTrue();
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("agentId")]
    [InlineData("profileId")]
    [InlineData("firmId")]
    [InlineData("positions")]
    [InlineData("matterId")]
    public async Task Start_AnArgumentOutsideTheClosedSet_IsRefused_NeverIgnored_NoProfileIsEverAnArgument(string extra)
    {
        var service = Service();
        var arguments = Args(Valid());
        arguments[extra] = JsonSerializer.SerializeToElement(Guid.NewGuid().ToString("D"));

        var result = await ReviewAgreementTool.RunAsync(arguments, Caller(), new InMemoryTenantCache(), service.Object, NullLogger.Instance, CancellationToken.None);

        result.IsError.Should().BeTrue();
        Body(result).GetProperty("status").GetInt32().Should().Be(400);
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("practice")]
    [InlineData("side")]
    [InlineData("documentId")]
    [InlineData("idempotencyKey")]
    public async Task Start_ARequiredArgumentMissing_IsRefused(string missing)
    {
        var service = Service();
        var arguments = Args(Valid());
        arguments.Remove(missing);

        var result = await ReviewAgreementTool.RunAsync(arguments, Caller(), new InMemoryTenantCache(), service.Object, NullLogger.Instance, CancellationToken.None);

        result.IsError.Should().BeTrue();
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("")]
    public async Task Start_ADocumentIdThatIsNotAGuid_OrIsEmpty_IsRefused(string documentId)
    {
        var service = Service();

        var result = await RunAsync(service, new { practice = "msa", side = "customer", documentId, idempotencyKey = "k" });

        result.IsError.Should().BeTrue();
        service.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Start_AKeyLongerThanTheLimit_IsRefused_AKeyAtTheLimitIsAccepted()
    {
        var service = Service();

        var tooLong = await RunAsync(service, Valid(new string('k', ReviewAgreementTool.IdempotencyKeyMaxLength + 1)));
        var atLimit = await RunAsync(service, Valid(new string('k', ReviewAgreementTool.IdempotencyKeyMaxLength)));

        tooLong.IsError.Should().BeTrue();
        atLimit.IsError.Should().NotBe(true);
    }

    [Fact]
    public async Task Start_ANonStringArgument_IsRefused()
    {
        var service = Service();

        var result = await RunAsync(service, new { practice = 7, side = "customer", documentId = DocumentId.ToString("D"), idempotencyKey = "k" });

        result.IsError.Should().BeTrue();
        service.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Start_NoArgumentsAtAll_IsRefused()
    {
        var service = Service();

        var result = await ReviewAgreementTool.RunAsync(null, Caller(), new InMemoryTenantCache(), service.Object, NullLogger.Instance, CancellationToken.None);

        result.IsError.Should().BeTrue();
        service.VerifyNoOtherCalls();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Registration: profile-governed, a declared reversible write, a closed schema
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheTool_IsProfileGoverned_AndPassesTheCatalogsStartupValidation()
    {
        var catalog = new McpToolCatalog([typeof(ReviewAgreementTool), typeof(GetAgreementReviewTool)], new ServiceCollection().BuildServiceProvider());

        var tools = catalog.ToolsFor(McpEndpoints.LegalOperationsArea);

        tools.Select(t => t.ProtocolTool.Name).Should().BeEquivalentTo(["spaarke_review_agreement", "spaarke_get_agreement_review"]);
        tools.Should().OnlyContain(t => catalog.IsProfileGoverned(t), "FR-16: both tools are listed and callable only for a caller whose profile names them");
    }

    [Fact]
    public void TheTool_IsADeclaredModelCallableWrite_ThatIsIdempotentAndNotDestructive()
    {
        McpToolAuthorization.ModelCallableWrites.Should().Contain(ReviewAgreementTool.ToolName);
        var tool = new ReviewAgreementTool().Create(new ServiceCollection().BuildServiceProvider());

        tool.ProtocolTool.Annotations!.ReadOnlyHint.Should().BeFalse();
        tool.ProtocolTool.Annotations.IdempotentHint.Should().BeTrue();
        tool.ProtocolTool.Annotations.DestructiveHint.Should().BeFalse();
        tool.ProtocolTool.Annotations.OpenWorldHint.Should().BeFalse();
        tool.ProtocolTool.Name.Should().Be("spaarke_review_agreement");
    }

    [Fact]
    public void TheInputSchema_IsClosed_RequiresTheFourArguments_AndOffersNoProfileOrAgent()
    {
        var schema = new ReviewAgreementTool().Create(new ServiceCollection().BuildServiceProvider()).ProtocolTool.InputSchema;

        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo("practice", "side", "documentId", "idempotencyKey");
        var properties = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
        properties.Should().BeEquivalentTo("practice", "side", "documentId", "idempotencyKey");
        properties.Should().NotContain(p => p.Contains("profile", StringComparison.OrdinalIgnoreCase) || p.Contains("agent", StringComparison.OrdinalIgnoreCase));
        schema.GetProperty("properties").GetProperty("practice").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo("nda", "msa", "svc", "lic", "dpa");
        schema.GetProperty("properties").GetProperty("side").GetProperty("enum").EnumerateArray().Should().HaveCount(10);
    }

    [Fact]
    public void TheDescription_IsWithinTheLimit_AndSaysWhatItIsNotFor()
    {
        ReviewAgreementTool.Description.Length.Should().BeLessThanOrEqualTo(1024);
        ReviewAgreementTool.Description.Should().Contain("Use for").And.Contain("Not for").And.Contain("SIDE_MISMATCH").And.Contain("spaarke_get_agreement_review");
    }

    [Fact]
    public void TheTools_ThatTheCodeOffers_AreTheOnesTheProfileFixtureAllows()
    {
        // The synthetic firm profile of the review tests names exactly the tools tasks 020 and 021 add.
        ContractReviewRig.FirmBody().AllowedTools.Should().BeEquivalentTo(ReviewAgreementTool.ToolName, GetAgreementReviewTool.ToolName, SummarizeRedlineTool.ToolName);
    }
}
