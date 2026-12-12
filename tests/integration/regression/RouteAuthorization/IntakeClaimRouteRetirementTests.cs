using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Sprk.Bff.Api.Tests.Regression.RouteAuthorization;

/// <summary>
/// REGRESSION GUARD — spaarke-intake-pipeline-r1 task 025 (FR-11, uac-r2 2026-11-30).
///
/// <para><c>POST /api/v1/intake/requests/{requestId}/claim</c> (task 017) is RETIRED: it took a request id from the client. Claim is now
/// <c>POST /api/v1/signals/{signalId}/claim</c>, which authorizes the Signal as the caller and claims the Signal's own core record, so no
/// client names the request. Its contract is <c>tests/integration/contract/Api/Signals/SignalClaimContractTests.cs</c>.</para>
///
/// <para><b>Why a signed-in 404.</b> As <c>DeadRouteRetirementTests</c>: the FallbackPolicy challenges an anonymous request whether or
/// not a route matches, so the probe carries a bearer; the endpoint table is the second, independent instrument, and the replacement
/// route is its positive control (the same normalization finds it).</para>
/// </summary>
[Trait("status", "repaired")]
public class IntakeClaimRouteRetirementTests : IClassFixture<CustomWebAppFactory>
{
    private const string RetiredPath = "/api/v1/intake/requests/11111111-1111-1111-1111-111111111111/claim";
    private const string ReplacementPath = "/api/v1/signals/11111111-1111-1111-1111-111111111111/claim";

    private readonly CustomWebAppFactory _factory;
    private readonly HttpClient _client;

    public IntakeClaimRouteRetirementTests(CustomWebAppFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
    }

    [Fact]
    public async Task RetiredIntakeClaimRoute_WhenPostedSignedIn_Returns404NotRouted()
    {
        using var response = await _client.PostAsync(RetiredPath, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "the intake claim route was retired by task 025 (it took a request id from the client); claim through the Signal route");
    }

    [Fact]
    public void ReplacementSignalClaimRoute_IsMapped()
    {
        EndpointTable.AssertMapped(_factory, "POST", ReplacementPath);
    }

    [Fact]
    public void TheBuiltRouteTable_CarriesNoIntakeClaimRoute_AndCarriesTheSignalClaimRoute()
    {
        var routes = _factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(m => $"{m} {(e.RoutePattern.RawText ?? string.Empty).TrimStart('/')}"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        routes.Should().NotContain(r => r.Contains("api/v1/intake/requests", StringComparison.OrdinalIgnoreCase),
            "no intake request route remains");
        routes.Should().Contain("POST api/v1/signals/{signalId:guid}/claim",
            "the replacement must be found by the SAME normalization, or the absence half above would be vacuous");
    }
}
