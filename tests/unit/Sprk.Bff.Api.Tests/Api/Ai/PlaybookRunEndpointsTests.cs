using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Ai;

/// <summary>
/// Tests for PlaybookRunEndpoints.
/// Verifies endpoint registration and basic auth requirements.
/// Orchestration logic is tested in PlaybookOrchestrationServiceTests.
/// </summary>
public class PlaybookRunEndpointsTests : IClassFixture<CustomWebAppFactory>
{
    private readonly HttpClient _client;
    private readonly CustomWebAppFactory _factory;
    private readonly Guid _testPlaybookId = Guid.NewGuid();
    private readonly Guid _testRunId = Guid.NewGuid();

    public PlaybookRunEndpointsTests(CustomWebAppFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    #region Validate Playbook

    [Fact]
    public async Task ValidatePlaybook_EndpointExists_AcceptsPost()
    {
        // Act
        var response = await _client.PostAsync($"/api/ai/playbooks/{_testPlaybookId}/validate", null);

        // Assert
        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        EndpointTable.AssertMapped(_factory, "POST", $"/api/ai/playbooks/{_testPlaybookId}/validate");  // the anonymous NotBe(404) above can no longer fail (FallbackPolicy, UAC-r2 task 167 f1)
    }

    [Fact]
    public async Task ValidatePlaybook_WithoutAuth_RequiresAuthentication()
    {
        // Act
        var response = await _client.PostAsync($"/api/ai/playbooks/{_testPlaybookId}/validate", null);

        // Assert
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.Unauthorized,
            HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task ValidatePlaybook_WithAuth_ProceedsToEndpoint()
    {
        // Arrange
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        // Act
        var response = await _client.PostAsync($"/api/ai/playbooks/{_testPlaybookId}/validate", null);

        // Assert
        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
    }

    #endregion

    #region Execute Playbook

    [Fact]
    public async Task ExecutePlaybook_EndpointExists_AcceptsPost()
    {
        // Arrange
        var request = new ExecutePlaybookRequest
        {
            DocumentIds = [Guid.NewGuid()]
        };

        // Act
        var response = await _client.PostAsJsonAsync($"/api/ai/playbooks/{_testPlaybookId}/execute", request);

        // Assert
        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        EndpointTable.AssertMapped(_factory, "POST", $"/api/ai/playbooks/{_testPlaybookId}/execute");  // the anonymous NotBe(404) above can no longer fail (FallbackPolicy, UAC-r2 task 167 f1)
    }

    [Fact]
    public async Task ExecutePlaybook_WithoutAuth_RequiresAuthentication()
    {
        // Arrange
        var request = new ExecutePlaybookRequest
        {
            DocumentIds = [Guid.NewGuid()]
        };

        // Act
        var response = await _client.PostAsJsonAsync($"/api/ai/playbooks/{_testPlaybookId}/execute", request);

        // Assert
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.Unauthorized,
            HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task ExecutePlaybook_MissingDocuments_ReturnsBadRequest()
    {
        // Arrange
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        var request = new ExecutePlaybookRequest
        {
            DocumentIds = [] // Empty array
        };

        // Act
        var response = await _client.PostAsJsonAsync($"/api/ai/playbooks/{_testPlaybookId}/execute", request);

        // Assert - endpoint should validate request
        // May fail with auth/service errors before validation
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.BadRequest,
            HttpStatusCode.Unauthorized,
            HttpStatusCode.Forbidden,
            HttpStatusCode.InternalServerError);
    }

    #endregion

    #region Get Run Status

    [Fact]
    public async Task GetRunStatus_EndpointExists_AcceptsGet()
    {
        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/runs/{_testRunId}");

        // Assert
        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        EndpointTable.AssertMapped(_factory, "GET", $"/api/ai/playbooks/runs/{_testRunId}");  // the anonymous NotBe(404) above can no longer fail (FallbackPolicy, UAC-r2 task 167 f1)
    }

    [Fact]
    public async Task GetRunStatus_WithoutAuth_RequiresAuthentication()
    {
        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/runs/{_testRunId}");

        // Assert
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.Unauthorized,
            HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task GetRunStatus_WithAuth_ReturnsNotFoundForUnknownRun()
    {
        // Arrange
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/runs/{_testRunId}");

        // Assert - unknown run should return 404 (or 500 if service error)
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.NotFound,
            HttpStatusCode.Unauthorized,
            HttpStatusCode.InternalServerError);
    }

    #endregion

    #region Stream Run Status

    [Fact]
    public async Task StreamRunStatus_EndpointExists_AcceptsGet()
    {
        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/runs/{_testRunId}/stream");

        // Assert
        response.StatusCode.Should().NotBe(HttpStatusCode.MethodNotAllowed);
        // The anonymous "not 405" above can no longer fail: an anonymous request answers 401 for a missing route or a
        // wrong verb alike (the authorization FallbackPolicy, UAC-r2 task 167). The endpoint table is the evidence (f2).
        EndpointTable.AssertMapped(_factory, "GET", $"/api/ai/playbooks/runs/{_testRunId}/stream");
    }

    #endregion

    #region Cancel Run

    [Fact]
    public async Task CancelRun_EndpointExists_AcceptsPost()
    {
        // Act
        var response = await _client.PostAsync($"/api/ai/playbooks/runs/{_testRunId}/cancel", null);

        // Assert
        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        EndpointTable.AssertMapped(_factory, "POST", $"/api/ai/playbooks/runs/{_testRunId}/cancel");  // the anonymous NotBe(404) above can no longer fail (FallbackPolicy, UAC-r2 task 167 f1)
    }

    [Fact]
    public async Task CancelRun_WithoutAuth_RequiresAuthentication()
    {
        // Act
        var response = await _client.PostAsync($"/api/ai/playbooks/runs/{_testRunId}/cancel", null);

        // Assert
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.Unauthorized,
            HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task CancelRun_WithAuth_ReturnsNotFoundForUnknownRun()
    {
        // Arrange
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        // Act
        var response = await _client.PostAsync($"/api/ai/playbooks/runs/{_testRunId}/cancel", null);

        // Assert
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.NotFound,
            HttpStatusCode.OK, // May return OK with Cancelled=false message
            HttpStatusCode.Unauthorized,
            HttpStatusCode.InternalServerError);
    }

    #endregion

    #region Get Run History

    [Fact]
    public async Task GetRunHistory_EndpointExists_AcceptsGet()
    {
        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/{_testPlaybookId}/runs");

        // Assert
        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        EndpointTable.AssertMapped(_factory, "GET", $"/api/ai/playbooks/{_testPlaybookId}/runs");  // the anonymous NotBe(404) above can no longer fail (FallbackPolicy, UAC-r2 task 167 f1)
    }

    [Fact]
    public async Task GetRunHistory_WithoutAuth_RequiresAuthentication()
    {
        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/{_testPlaybookId}/runs");

        // Assert
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.Unauthorized,
            HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task GetRunHistory_WithAuth_ProceedsToEndpoint()
    {
        // Arrange
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/{_testPlaybookId}/runs");

        // Assert - endpoint should respond (may fail with auth/service errors)
        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetRunHistory_WithQueryParams_AcceptsGet()
    {
        // Arrange
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/{_testPlaybookId}/runs?page=1&pageSize=10&state=Completed");

        // Assert
        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
    }

    #endregion

    #region Get Run Detail

    [Fact]
    public async Task GetRunDetail_EndpointExists_AcceptsGet()
    {
        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/runs/{_testRunId}/detail");

        // Assert
        response.StatusCode.Should().NotBe(HttpStatusCode.NotFound);
        EndpointTable.AssertMapped(_factory, "GET", $"/api/ai/playbooks/runs/{_testRunId}/detail");  // the anonymous NotBe(404) above can no longer fail (FallbackPolicy, UAC-r2 task 167 f1)
    }

    [Fact]
    public async Task GetRunDetail_WithoutAuth_RequiresAuthentication()
    {
        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/runs/{_testRunId}/detail");

        // Assert
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.Unauthorized,
            HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task GetRunDetail_WithAuth_ReturnsNotFoundForUnknownRun()
    {
        // Arrange
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        // Act
        var response = await _client.GetAsync($"/api/ai/playbooks/runs/{_testRunId}/detail");

        // Assert
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.NotFound,
            HttpStatusCode.Unauthorized,
            HttpStatusCode.InternalServerError);
    }

    #endregion
}

/// <summary>
/// Task 013 (FR-04, #3658): POST /api/ai/playbooks/runs/{runId}/cancel over the REAL route and the REAL <see cref="DetachedPlaybookRunner"/>
/// (the facade the route calls), with the engine's status read and the shared cache substituted. The run here is held by no instance's
/// run table, so the owner check is the durable status's StartedByOid, as on an instance that did not start the run.
/// </summary>
public sealed class PlaybookRunCancelRouteTests
{
    private const string StarterOid = "6f0c1a52-0000-4000-8000-000000000013";
    private const string OtherOid = "6f0c1a52-0000-4000-8000-000000000014";

    private static async Task<(PlaybookRouteAuthorizationContractTests.PlaybookAuthHost Host, PlaybookRunWorld.RecordingTenantCache Cache)> StartAsync()
    {
        var cache = new PlaybookRunWorld.RecordingTenantCache();
        var host = await PlaybookRouteAuthorizationContractTests.PlaybookAuthHost.StartAsync(services =>
        {
            services.AddSingleton<ITenantCache>(cache);
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton(new Mock<IAnalysisStartAi>().Object);
            services.AddSingleton<IPlaybookRunAi, DetachedPlaybookRunner>();
        });
        return (host, cache);
    }

    private static void StoredRun(PlaybookRouteAuthorizationContractTests.PlaybookAuthHost host, Guid runId, PlaybookRunState state) =>
        host.Orchestration.Setup(o => o.GetRunStatusAsync(runId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlaybookRunStatus
            {
                RunId = runId,
                PlaybookId = Guid.NewGuid(),
                State = state,
                StartedAt = DateTimeOffset.UtcNow,
                StartedByOid = StarterOid,
            });

    private static Task<HttpResponseMessage> CancelAsync(PlaybookRouteAuthorizationContractTests.PlaybookAuthHost host, Guid runId, string oid)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/ai/playbooks/runs/{runId}/cancel");
        request.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, oid);
        return host.SendAsync(request);
    }

    private static string[] CancelWrites(PlaybookRunWorld.RecordingTenantCache cache) =>
        cache.Writes.Where(w => w.Contains(":" + PlaybookRunRecordStore.CancelRequestResource + ":", StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task CancelRun_ByTheStarter_OfARunningRun_Is200Cancelled_AndRecordsTheStop()
    {
        var (host, cache) = await StartAsync();
        await using var _ = host;
        var runId = Guid.NewGuid();
        StoredRun(host, runId, PlaybookRunState.Running);

        var response = await CancelAsync(host, runId, StarterOid);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<CancelRunResult>();
        body!.Cancelled.Should().BeTrue();
        CancelWrites(cache).Should().ContainSingle().Which.Should().Contain(runId.ToString("D"));
    }

    [Fact]
    public async Task CancelRun_ByANonStarter_Is404_AndRecordsNothing()
    {
        var (host, cache) = await StartAsync();
        await using var _ = host;
        var runId = Guid.NewGuid();
        StoredRun(host, runId, PlaybookRunState.Running);

        var response = await CancelAsync(host, runId, OtherOid);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, "another caller's run is the same not-found as an unknown id (ADR-008)");
        CancelWrites(cache).Should().BeEmpty();
    }

    [Theory]
    [InlineData(PlaybookRunState.Completed)]
    [InlineData(PlaybookRunState.Failed)]
    public async Task CancelRun_OfAFinishedRun_Is200NotCancelled_AndRecordsNothing(PlaybookRunState state)
    {
        var (host, cache) = await StartAsync();
        await using var _ = host;
        var runId = Guid.NewGuid();
        StoredRun(host, runId, state);

        var response = await CancelAsync(host, runId, StarterOid);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<CancelRunResult>();
        body!.Cancelled.Should().BeFalse();
        body.Message.Should().Contain(state.ToString());
        CancelWrites(cache).Should().BeEmpty();
    }
}
