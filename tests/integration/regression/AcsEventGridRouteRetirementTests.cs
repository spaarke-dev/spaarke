using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using Xunit;

namespace Sprk.Bff.Api.Tests;

/// <summary>
/// REGRESSION GUARD — messaging-communication-app-r4 task 023 (ADR-046 Amendment A1; ADR-038 A3 condition c).
///
/// <para><c>POST /api/communications/acs/eventgrid</c> was the ANONYMOUS Azure Communication Services Event Grid webhook
/// (<c>AcsEventGridEndpoints</c>, AllowAnonymous, rate-limited per IP). The Message channel is Spaarke-native now: it has no
/// inbound transport, so the route, its ingress service, the <c>IncomingMessaging</c> job and <c>IncomingMessagingJobHandler</c>
/// were DELETED together (task 023). <b>WHAT WOULD BREAK IF THIS FILE WERE DELETED:</b> the webhook is restored (or mapped again
/// under another name) and an anonymous endpoint that enqueues jobs returns without a per-record authorization decision.</para>
///
/// <para><b>Shape</b> (same instrument as <see cref="AnalysisRouteRetirementTests"/>): the endpoint table proves no handler
/// exists at all; the HTTP half is SIGNED IN, because the authorization FallbackPolicy answers an anonymous request 401 whether or
/// not a route matches it; and the positive control reads a surviving sibling from the same table, so an empty or mis-built host
/// cannot make the absence pass.</para>
/// </summary>
[Trait("status", "repaired")]
public class AcsEventGridRouteRetirementTests : IClassFixture<CustomWebAppFactory>
{
    private const string RetiredPath = "/api/communications/acs/eventgrid";

    private readonly CustomWebAppFactory _factory;

    public AcsEventGridRouteRetirementTests(CustomWebAppFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void RetiredRoute_IsAbsentFromTheEndpointTable()
    {
        EndpointTable.Endpoints(_factory).Should().NotBeEmpty("an empty table would make the absence check trivially true");

        EndpointTable.Maps(_factory, "POST", RetiredPath).Should().BeFalse(
            $"POST {RetiredPath} was RETIRED by messaging-communication-app-r4 task 023 (ACS removed; no inbound Message transport); "
            + "a restored route needs a per-record decision, not an anonymous webhook");
    }

    [Fact]
    public async Task RetiredRoute_WithAValidBearer_Is404NotRouted()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        using var request = new HttpRequestMessage(HttpMethod.Post, RetiredPath)
        {
            Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json"),
        };

        var response = await client.SendAsync(request);

        response.StatusCode.Should().BeOneOf(new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed },
            $"POST {RetiredPath} was retired by task 023; anything else means a handler exists again");
    }

    [Fact]
    public async Task RetiredRoute_Anonymous_IsNotServedByAWebhookHandler()
    {
        // No bearer: the FallbackPolicy challenges (401) or the host answers 404; what must never happen is a 200/202 from a
        // webhook handler that accepts an unauthenticated Event Grid payload (the old route answered 200 to a subscription
        // validation handshake with no token).
        var client = _factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, RetiredPath)
        {
            Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json"),
        };

        var response = await client.SendAsync(request);

        response.StatusCode.Should().BeOneOf(new[] { HttpStatusCode.Unauthorized, HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
    }

    [Fact]
    public void SurvivingSibling_TheMessageSendRoute_IsStillMapped()
    {
        // The positive control for the absence above: the same host maps the communications send route.
        EndpointTable.AssertMapped(_factory, "POST", "/api/communications/send");
    }
}
