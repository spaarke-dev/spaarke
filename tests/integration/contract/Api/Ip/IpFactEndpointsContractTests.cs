using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 061: <c>GET /api/ip/rights/{id}/facts</c> as hosted. 401 without a token; 403 for a caller who cannot read the
/// right, the SAME 403 for an id that names no right (nothing shows whether a walled right exists); 200 with the contract's document and
/// version; 404 ProblemDetails for a right that is gone after the access check; a linked right of another family the caller cannot read is
/// absent from <c>links</c>; and the engine's port resolves to the same adapter (no second one).
/// </summary>
/// <remarks>
/// Scope (one justification line, per the task's test-scope criterion): the stated negatives (401, 403, 404), the 200 with the contract
/// version, the route's metadata, and the single-adapter wiring. The application's Dataverse is the module boundary ADR-038 allows to mock
/// (<see cref="InMemoryEntityWorld"/>); the access question is the probe double.
/// </remarks>
public class IpFactEndpointsContractTests
    : SharedHostTest<IpFactEndpointsContractTests.FactsHostFixture>, IClassFixture<IpFactEndpointsContractTests.FactsHostFixture>
{
    private const string Set = "sprk_iprights";
    private readonly FactsHostFixture _factory;

    public IpFactEndpointsContractTests(FactsHostFixture factory) : base(factory) => _factory = factory;

    /// <summary>One BFF host for the class: the access probe and the application's Dataverse are slots each test sets; the caller has a GUID object id.</summary>
    public sealed class FactsHostFixture : CustomWebAppFactory, ISharedHostFixture
    {
        public FactsHostFixture()
        {
            SharedHost = new SharedHostFixture(GetType());
            ProbeSlot = SharedHost.CreateSlot<CallerRecordAccessProbe>();
            AppSlot = SharedHost.CreateSlot<IGenericEntityService>();
        }

        public SharedHostFixture SharedHost { get; }

        public Slot<CallerRecordAccessProbe> ProbeSlot { get; }

        public Slot<IGenericEntityService> AppSlot { get; }

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddTransient<CallerRecordAccessProbe>(_ => ProbeSlot.Current);
                services.AddSingleton<IGenericEntityService>(AppSlot.Proxy);

                // The shared fake caller's object id is not a GUID (a systemuser lookup needs one), so this host authenticates as a caller with one.
                services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, FactTestAuthHandler>(FactTestAuthHandler.SchemeName, _ => { });
                services.PostConfigure<AuthenticationOptions>(options =>
                {
                    options.DefaultAuthenticateScheme = FactTestAuthHandler.SchemeName;
                    options.DefaultChallengeScheme = FactTestAuthHandler.SchemeName;
                });
            });
        }
    }

    internal sealed class FactTestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "IpFactTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (string.IsNullOrWhiteSpace(Request.Headers.Authorization.ToString()))
                return Task.FromResult(AuthenticateResult.Fail("No Authorization header"));
            var identity = new ClaimsIdentity([new Claim("oid", IpFactsScenario.CallerOid.ToString("D"))], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    // =====================================================================================
    // The route
    // =====================================================================================

    [Fact]
    public async Task GetFacts_WithoutAuthentication_Returns401()
    {
        var response = await _factory.CreateClient().GetAsync($"/api/ip/rights/{IpFactsScenario.Open:D}/facts");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void GetFacts_IsAGetRoute_InTheAuthorizedRateLimitedGroup_WithItsStatuses()
    {
        var endpoint = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/api/ip/rights/{id:guid}/facts");

        endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Should().Equal("GET");
        endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Should().NotBeEmpty();
        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("dataverse-query");
        endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(m => m.StatusCode)
            .Should().Contain([StatusCodes.Status200OK, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound]);
    }

    [Fact]
    public async Task GetFacts_ForAReadableRight_Returns200_WithTheContractVersion_AndNoStore()
    {
        var scenario = new IpFactsScenario();
        var probe = scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read);

        var response = await ClientFor(scenario, probe).GetAsync($"/api/ip/rights/{IpFactsScenario.Open:D}/facts");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var document = body.RootElement;
        document.GetProperty("contractVersion").GetString().Should().Be("1.4.0");
        document.GetProperty("rightId").GetString().Should().Be(IpFactsScenario.Open.ToString("D"));
        document.GetProperty("ipType").GetString().Should().Be("PATENT");
        document.GetProperty("filingType").GetProperty("routeCode").GetString().Should().Be("PCT_NATIONAL_PHASE");
        document.GetProperty("linksPending").GetBoolean().Should().BeFalse();
        document.GetProperty("links").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task GetFacts_ForARightTheCallerCannotRead_Returns403_TheSameAsForAnIdThatNamesNoRight_AndNothingIsRead()
    {
        var walledScenario = new IpFactsScenario();
        var walled = scenarioProbe(walledScenario).Answer(Set, IpFactsScenario.Walled, AccessRights.None);
        var walledResponse = await ClientFor(walledScenario, walled).GetAsync($"/api/ip/rights/{IpFactsScenario.Walled:D}/facts");

        var missingScenario = new IpFactsScenario();
        var missingResponse = await ClientFor(missingScenario, scenarioProbe(missingScenario)).GetAsync($"/api/ip/rights/{IpFactsScenario.Unknown:D}/facts");

        walledResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        missingResponse.StatusCode.Should().Be(walledResponse.StatusCode, "nothing shows whether a walled right exists");
        (await walledResponse.Content.ReadAsStringAsync()).Should().NotContain(IpFactsScenario.Walled.ToString("D"));
        walledScenario.World.Queried.Should().NotContain("sprk_ipright", "the filter answers before the handler reads the right");

        static CallerRecordAccessProbeDouble scenarioProbe(IpFactsScenario s) => s.Outsider();
    }

    [Fact]
    public async Task GetFacts_ForARightThatIsGoneAfterTheAccessCheck_Returns404ProblemDetails()
    {
        var scenario = new IpFactsScenario();
        var probe = scenario.Insider().Answer(Set, IpFactsScenario.Unknown, AccessRights.Read);
        probe.AnswerAppOnly(IpFactsScenario.CallerSystemUser, Set, IpFactsScenario.Unknown, AccessRights.Read);

        var response = await ClientFor(scenario, probe).GetAsync($"/api/ip/rights/{IpFactsScenario.Unknown:D}/facts");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errorCode").GetString().Should().Be(IpErrorCodes.RecordNotFound);
    }

    [Fact]
    public async Task GetFacts_ForAnOutsider_LeavesTheWalledLinkOutOfLinks_AndNamesTheWalledRightNowhere()
    {
        var scenario = new IpFactsScenario();
        var probe = scenario.Outsider().Answer(Set, IpFactsScenario.Open, AccessRights.Read);

        var response = await ClientFor(scenario, probe).GetAsync($"/api/ip/rights/{IpFactsScenario.Open:D}/facts");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var raw = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(raw);
        body.RootElement.GetProperty("links").EnumerateArray().Select(l => l.GetProperty("otherRightId").GetString())
            .Should().Equal(IpFactsScenario.ReadableTarget.ToString("D"));
        raw.Should().NotContain(IpFactsScenario.WalledTarget.ToString("D"));
    }

    // =====================================================================================
    // One adapter
    // =====================================================================================

    [Fact]
    public void TheEnginesPort_ResolvesToTheIpFactSource_NotTheUnavailablePlaceholder()
    {
        _factory.ProbeSlot.Set(new CallerRecordAccessProbeDouble());
        _factory.AppSlot.Set(new InMemoryEntityWorld().Entities.Object);
        using var scope = _factory.Services.CreateScope();

        var resolved = scope.ServiceProvider.GetRequiredService<IIpFactSource>();

        resolved.Should().BeOfType<IpFactSource>("the IP module's registration wins over the rules engine's TryAdd placeholder: one adapter");
        resolved.Should().NotBeOfType<UnavailableIpFactSource>();
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private HttpClient ClientFor(IpFactsScenario scenario, CallerRecordAccessProbeDouble probe)
    {
        _factory.ProbeSlot.Set(probe);
        _factory.AppSlot.Set(scenario.World.Entities.Object);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return client;
    }
}
