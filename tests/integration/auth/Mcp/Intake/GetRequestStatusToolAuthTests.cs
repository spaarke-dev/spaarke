// AUTH — spaarke_get_request_status reads only as the caller (spaarke-intake-pipeline-r1 task 044, FR-21 b; NFR-02, ADR-028 A10, ADR-034).
// KEEP path: security-auth.
//
// WHAT RUNS: the production MCP module and tool over the REAL IntakeRunStatusService and IntakeRunStore (RequestStatusToolHost); the caller's
// Dataverse reads and rights are the only doubles. NOT HERE: the token refusals of the route (tests/integration/auth/Mcp/McpAuthTests.cs).

using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Api.Mcp.Intake;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Intake.RequestStatusToolHost;

namespace Sprk.Bff.Api.Tests.Auth.Mcp.Intake;

public sealed class GetRequestStatusToolAuthTests
{
    private static readonly Guid UnknownId = Guid.Parse("04400000-0000-4000-8000-0000000000ee");

    private static async Task<RequestStatusToolHost> AwaitingApprovalAsync() =>
        await StartAsync(await new IntakeApprovalTestBed().AwaitingApprovalAsync());

    /// <summary>The whole result but its correlation id.</summary>
    private static string WithoutCorrelation(JsonElement result)
    {
        var node = JsonNode.Parse(result.GetRawText())!.AsObject();
        var content = node["structuredContent"]!.AsObject();
        content.ContainsKey("correlationId").Should().BeTrue();
        content.Remove("correlationId");
        return node.ToJsonString();
    }

    private static void ShouldBe(JsonElement result, string reasonCode, int status)
    {
        IsError(result).Should().BeTrue(result.GetRawText());
        var body = result.GetProperty("structuredContent");
        body.GetProperty("reasonCode").GetString().Should().Be(reasonCode);
        body.GetProperty("status").GetInt32().Should().Be(status);
    }

    private static void ShouldNotHaveReadTheStatus(RequestStatusToolHost host) =>
        host.Bed.Run.Dataverse.Mock.Invocations.Should().NotContain(i =>
            i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync) || i.Method.Name == nameof(IGenericEntityService.RetrieveAsync));

    [Fact]
    public async Task NoRead_UnknownNumber_UnknownId_OrNotAnIntakeRequest_AreOneNotFound_DifferingOnlyByCorrelationId()
    {
        await using var noRead = await AwaitingApprovalAsync();
        noRead.Bed.Rights[noRead.Token] = AccessRights.Write; // Write without Read is no read
        noRead.Bed.Run.Dataverse.Mock.Invocations.Clear();
        var noReadByNumber = await noRead.CallAsync(new { request = Number });
        var noReadById = await noRead.CallAsync(new { request = IntakeRunTestBed.RequestId.ToString() });

        await using var unknown = await AwaitingApprovalAsync();
        unknown.Bed.Probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), UnknownId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.None); // Dataverse gives no rights on a row that does not exist
        unknown.Bed.Run.Dataverse.Mock.Invocations.Clear();
        var unknownNumber = await unknown.CallAsync(new { request = "RQST-9999" });
        var unknownId = await unknown.CallAsync(new { request = UnknownId.ToString() });

        await using var notIntake = await AwaitingApprovalAsync();
        notIntake.Bed.SetRequestColumn(IntakeRunStore.RequestIntakeStage, null); // an outbound inquiry shares the table
        var notIntakeByNumber = await notIntake.CallAsync(new { request = Number });
        var notIntakeById = await notIntake.CallAsync(new { request = IntakeRunTestBed.RequestId.ToString() });

        await using var twoRows = await AwaitingApprovalAsync();
        twoRows.Numbers.Add((UnknownId, Number));
        var ambiguous = await twoRows.CallAsync(new { request = Number });

        await using var tableRefused = await AwaitingApprovalAsync();
        tableRefused.ReadAnswer = _ => DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no privilege");
        var refused = await tableRefused.CallAsync(new { request = Number });

        ShouldBe(unknownNumber, IntakeRunStatusService.RequestNotFoundCode, 404);
        var expected = WithoutCorrelation(unknownNumber);
        foreach (var result in new[] { noReadByNumber, noReadById, unknownId, notIntakeByNumber, notIntakeById, ambiguous, refused })
        {
            WithoutCorrelation(result).Should().Be(expected);
        }

        // A caller with no Read on the request, and a number that names none, never reach the status reads.
        ShouldNotHaveReadTheStatus(noRead);
        ShouldNotHaveReadTheStatus(unknown);
    }

    [Theory]
    [InlineData(AccessRights.Write)]
    [InlineData(AccessRights.None)]
    public async Task AnOutputTheCallerMayNotOpen_IsAbsent(AccessRights onTheDocument)
    {
        await using var host = await AwaitingApprovalAsync();
        host.SeedOutputDocument();
        host.RightsOnOutputs(onTheDocument);
        host.Bed.Run.Approve(host.Bed.RunId);

        var result = await host.CallAsync(new { request = Number });

        IsError(result).Should().BeFalse(result.GetRawText());
        result.GetProperty("structuredContent").GetProperty("runs")[0].GetProperty("outputs").GetArrayLength().Should().Be(0);
        result.GetRawText().Should().NotContain(IntakeRunTestBed.OutputDocumentId.ToString());
    }

    [Theory]
    [InlineData("null context")]
    [InlineData("unauthenticated identity")]
    public async Task WithoutASignedInCaller_IsUserContextRequired_AndNothingIsReadOrAsked(string shape)
    {
        var bed = new IntakeApprovalTestBed();
        var user = new Mock<IDataverseUserClient>(MockBehavior.Strict);
        HttpContext? context = shape == "null context" ? null : new DefaultHttpContext();

        var result = await GetRequestStatusTool.RunAsync(
            Arguments(Number), context, user.Object, Service(bed), EnvironmentUrl, NullLogger.Instance, CancellationToken.None);

        result.IsError.Should().BeTrue();
        result.StructuredContent!.Value.GetProperty("reasonCode").GetString().Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
        result.StructuredContent!.Value.GetProperty("status").GetInt32().Should().Be(401);
        user.Invocations.Should().BeEmpty();
        bed.Probe.Invocations.Should().BeEmpty();
        bed.Run.Dataverse.Mock.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"request\":\"\"}")]
    [InlineData("{\"request\":31}")]
    [InlineData("{\"request\":\"0031\"}")]
    [InlineData("{\"request\":\"my NDA request\"}")]
    [InlineData("{\"request\":\"RQST-\"}")]
    [InlineData("{\"request\":\"RQST-0031 or 1\"}")]
    [InlineData("{\"request\":\"RQST-00000000000000000000000000000000000031\"}")]
    [InlineData("{\"request\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"request\":\"RQST-0031\",\"documentId\":\"x\"}")]
    public async Task ABadArgument_IsA400ThatNamesTheArgument_AndNothingIsReadOrAsked(string arguments)
    {
        await using var host = await AwaitingApprovalAsync();
        host.Bed.Probe.Invocations.Clear();
        host.Bed.Run.Dataverse.Mock.Invocations.Clear();

        var result = await host.CallAsync(JsonSerializer.Deserialize<JsonElement>(arguments));

        ShouldBe(result, "mcp.invalid_argument", 400);
        TextOf(result).Should().Contain("request");
        host.Reads.Should().BeEmpty();
        host.Bed.Probe.Invocations.Should().BeEmpty();
        ShouldNotHaveReadTheStatus(host);
    }

    [Theory]
    [InlineData("number lookup refused by the service", Number)]
    [InlineData("number lookup throws", Number)]
    [InlineData("status read throws", Number)]
    [InlineData("number read by id fails", null)]
    [InlineData("output rights unanswered", Number)]
    public async Task AReadFault_Is503_WithNoExceptionText_AndTheLogCarriesTheTypeOnly(string fault, string? number)
    {
        const string Secret = "SECRET-QUERY-DETAIL";
        await using var host = await AwaitingApprovalAsync();
        switch (fault)
        {
            case "number lookup refused by the service":
            case "number read by id fails":
                host.ReadAnswer = _ => DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.ServiceError, Secret);
                break;
            case "number lookup throws":
                host.ReadAnswer = _ => throw new TimeoutException(Secret);
                break;
            case "status read throws":
                host.Bed.Run.Dataverse.Mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException(Secret));
                break;
            default:
                host.SeedOutputDocument();
                host.RightsOnOutputs(rights: null);
                host.Bed.Run.Approve(host.Bed.RunId);
                break;
        }

        var result = await host.CallAsync(new { request = number ?? IntakeRunTestBed.RequestId.ToString() });

        ShouldBe(result, IntakeRunStatusService.StatusUnavailableCode, 503);
        result.GetRawText().Should().NotContain(Secret).And.NotContain(IntakeRunTestBed.OutputDocumentId.ToString());
        host.Logs.Lines.Where(l => l.Contains(nameof(GetRequestStatusTool), StringComparison.Ordinal))
            .Should().NotContain(l => l.Contains(Secret, StringComparison.Ordinal) || l.Contains(host.Token, StringComparison.Ordinal) || l.Contains(Number, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheCallersOwnCancellation_Propagates()
    {
        var bed = new IntakeApprovalTestBed();
        using var cancelled = new CancellationTokenSource();
        var user = new Mock<IDataverseUserClient>(MockBehavior.Strict);
        user.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken ct) =>
            {
                cancelled.Cancel();
                return Task.FromCanceled<DataverseUserResponse>(cancelled.Token);
            });
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", "x")], "Test")) };

        var call = () => GetRequestStatusTool.RunAsync(
            Arguments(Number), http, user.Object, Service(bed), EnvironmentUrl, NullLogger.Instance, cancelled.Token);

        await call.Should().ThrowAsync<OperationCanceledException>();
    }

    private static Dictionary<string, JsonElement> Arguments(string request) =>
        new() { ["request"] = JsonSerializer.SerializeToElement(request) };

    private static IntakeRunStatusService Service(IntakeApprovalTestBed bed) =>
        new(bed.Run.Store, bed.Probe.Object, NullLogger<IntakeRunStatusService>.Instance);
}
