using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021: the IP write path's HTTP contract. IP records are created through
/// <c>POST /api/v1/child-records/{table}</c>; the typed key-field change is <c>PATCH /api/ip/{table}/{id}/key-fields</c>. Both
/// require authentication (ADR-008, CLAUDE.md §9); an IP refusal is ProblemDetails with its <c>ip_</c> code as
/// <c>errorCode</c> and <c>reasonCode</c> (the shared refusal map, so the code a client matches is the one the fixtures name).
/// </summary>
/// <remarks><see cref="CustomWebAppFactory"/>'s fake handler authenticates on any <c>Authorization</c> header and answers 401
/// without one, so the unauthenticated cases need no other fixture.</remarks>
public class IpEndpointsContractTests : IClassFixture<CustomWebAppFactory>
{
    private static readonly Guid Right = Guid.Parse("a0210000-0000-4000-8000-0000000000c1");
    private readonly CustomWebAppFactory _factory;

    public IpEndpointsContractTests(CustomWebAppFactory factory) => _factory = factory;

    [Fact]
    public async Task CreateIpRight_WithoutAuthentication_Returns401()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/v1/child-records/sprk_ipright", new { sprk_name = "Widget" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChangeIpKeyFields_WithoutAuthentication_Returns401()
    {
        var response = await _factory.CreateClient().PatchAsJsonAsync($"/api/ip/sprk_ipright/{Right:D}/key-fields",
            new { sprk_applicationnumber = "17/123,456" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── Task 025: the one BFF delete of an IP link ────────────────────────────────────────────────────────────

    [Fact]
    public async Task DeleteIpLink_WithoutAuthentication_Returns401()
    {
        var response = await _factory.CreateClient().DeleteAsync($"/api/ip/iprightlinks/{Right:D}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void DeleteIpLink_IsADeleteRoute_InTheAuthorizedRateLimitedIpGroup_WithItsStatuses()
    {
        var endpoint = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/api/ip/iprightlinks/{id:guid}");

        endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Should().Equal("DELETE");
        endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Should().NotBeEmpty("the group requires authorization like the other /api/ip routes");
        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("dataverse-query");
        endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(m => m.StatusCode)
            .Should().Contain([StatusCodes.Status204NoContent, StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized,
                StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound]);
    }

    [Theory]
    [InlineData(StatusCodes.Status400BadRequest, IpErrorCodes.RequiredLinkMissing)]
    [InlineData(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound)]
    public void DeleteIpLink_ARefusal_IsProblemDetails_WithTheIpCodeAsErrorCodeAndReasonCode(int status, string code)
    {
        var problem = IpKeyFieldChange.Problem(status, code, "Nothing was deleted.", "trace-025")
            .Should().BeOfType<ProblemHttpResult>().Subject;

        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(code);
    }

    [Fact]
    public async Task ChangeIpKeyFields_TheLifecycle_Returns400LifecycleWrittenDirectly_BeforeAnythingIsRead()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        var response = await client.PatchAsJsonAsync($"/api/ip/sprk_ipright/{Right:D}/key-fields", new { sprk_lifecycle = 100000001 });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errorCode").GetString().Should().Be(IpErrorCodes.LifecycleWrittenDirectly);
        body.RootElement.GetProperty("reasonCode").GetString().Should().Be(IpErrorCodes.LifecycleWrittenDirectly);
    }

    [Fact]
    public async Task ChangeIpStage_WithoutAuthentication_Returns401()
    {
        var response = await _factory.CreateClient().PatchAsJsonAsync($"/api/ip/rights/{Right:D}/stage", new { sprk_stageid = Guid.NewGuid() });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ChangeIpStage_TheLifecycle_Returns400LifecycleWrittenDirectly_BeforeAnythingIsRead()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        var response = await client.PatchAsJsonAsync($"/api/ip/rights/{Right:D}/stage", new { sprk_lifecycle = 659490003 });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errorCode").GetString().Should().Be(IpErrorCodes.LifecycleWrittenDirectly);
    }

    [Fact]
    public async Task ChangeIpStage_ANonStageColumn_Returns400KeyChangeInvalid()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        var response = await client.PatchAsJsonAsync($"/api/ip/rights/{Right:D}/stage",
            new { sprk_stageid = Guid.NewGuid(), sprk_applicationnumber = "17/123,456" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errorCode").GetString().Should().Be(IpErrorCodes.KeyChangeInvalid);
    }

    [Theory]
    [InlineData((int)RecordCreationRefusalKind.Conflict, IpErrorCodes.IdentityDuplicate, StatusCodes.Status409Conflict)]
    [InlineData((int)RecordCreationRefusalKind.Invalid, IpErrorCodes.FamilyMissing, StatusCodes.Status400BadRequest)]
    [InlineData((int)RecordCreationRefusalKind.Invalid, IpErrorCodes.ReferenceRowProtected, StatusCodes.Status400BadRequest)]
    [InlineData((int)RecordCreationRefusalKind.Invalid, IpErrorCodes.NonRoutineCloseNeedsStageChange, StatusCodes.Status400BadRequest)]
    [InlineData((int)RecordCreationRefusalKind.Undecided, IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError)]
    public void ChildRecordRefusal_AnIpCode_IsTheSharedMapsProblem_WithTheIpCode(int kind, string code, int status)
    {
        var problem = ChildRecordEndpoints.RefusalResult(
                new RecordCreationRefusal((RecordCreationRefusalKind)kind, code, "the service's words"), "sprk_ipright", "trace-021")
            .Should().BeOfType<ProblemHttpResult>().Subject;

        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(code);
        problem.ProblemDetails.Detail.Should().Be("the service's words");
    }
}
