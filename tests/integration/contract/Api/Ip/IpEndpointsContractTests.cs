using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.Integration.Workspace;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021: the IP write path's HTTP contract. IP records are created through
/// <c>POST /api/v1/child-records/{table}</c>; the typed key-field change is <c>PATCH /api/ip/{table}/{id}/key-fields</c>. Both
/// require authentication (ADR-008, CLAUDE.md §9); an IP refusal is ProblemDetails with its <c>ip_</c> code as
/// <c>errorCode</c> and <c>reasonCode</c> (the shared refusal map, so the code a client matches is the one the fixtures name).
/// Every <c>/api/ip</c> route is for internal users only: any other caller is 403 before anything is read.
/// </summary>
/// <remarks><see cref="CustomWebAppFactory"/>'s fake handler authenticates on any <c>Authorization</c> header and answers 401
/// without one, so the unauthenticated cases need no other fixture.</remarks>
public partial class IpEndpointsContractTests
    : SharedHostTest<IpEndpointsContractTests.IpHostFixture>, IClassFixture<IpEndpointsContractTests.IpHostFixture>
{
    private static readonly Guid Right = Guid.Parse("a0210000-0000-4000-8000-0000000000c1");
    private static readonly Guid Renewal = Guid.Parse("a0210000-0000-4000-8000-0000000000c2");
    private readonly IpHostFixture _factory;

    public IpEndpointsContractTests(IpHostFixture factory) : base(factory)
    {
        _factory = factory;
        CallerIs("internal");
    }

    /// <summary>Who the signed-in caller is, for the shared internal-caller filter: internal unless a test says otherwise.</summary>
    private void CallerIs(string kind)
    {
        var me = Guid.Parse("a0210000-0000-4000-8000-0000000000b1");
        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>())).Returns(() => kind switch
        {
            "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
            "not known" => Task.FromException<CallerSystemUserResolution>(new TimeoutException("scripted")),
            _ => Task.FromResult(CallerSystemUserResolution.Resolved(me.ToString("D"))),
        });
        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(i => i.IsExternalAsync(me, It.IsAny<CancellationToken>())).ReturnsAsync(kind == "flagged external");
        _factory.WhoSlot.Set(callers.Object);
        _factory.IdentitySlot.Set(identities.Object);
    }

    /// <summary>One BFF host for the class. The caller's client and the application's Dataverse are slots a test sets (a call to one that is not set
    /// throws, so a test that sets neither also shows that nothing was read); the access probe is the host's own unless a test sets one.</summary>
    public sealed class IpHostFixture : CustomWebAppFactory, ISharedHostFixture
    {
        public IpHostFixture()
        {
            SharedHost = new SharedHostFixture(GetType());
            CallerSlot = SharedHost.CreateSlot<IDataverseUserClient>();
            ProbeSlot = SharedHost.CreateSlot<CallerRecordAccessProbe>();
            AppSlot = SharedHost.CreateSlot<IGenericEntityService>();
            WhoSlot = SharedHost.CreateSlot<ICallerSystemUserResolver>();
            IdentitySlot = SharedHost.CreateSlot<ISystemUserIdentityResolver>();
            RecordsSlot = SharedHost.CreateSlot<DecisionRecordWriter>();
            GatewaySlot = SharedHost.CreateSlot<IIpRulesEngineGateway>();
            InProgressSlot = SharedHost.CreateSlot<IIpRenewalCloseInProgress>();
            MetadataSlot = SharedHost.CreateSlot<DataverseWebApiClient>();
            SharedHost.Register(_callerOid.NewCaller);
        }

        /// <summary>A new caller for every test: "dataverse-query" allows 50 requests a minute per caller, and on the host this class shares
        /// the requests over that wait in its queue for up to a minute (#2067).</summary>
        private readonly FakeCallerOid _callerOid = new();

        public SharedHostFixture SharedHost { get; }

        public Slot<IDataverseUserClient> CallerSlot { get; }

        public Slot<CallerRecordAccessProbe> ProbeSlot { get; }

        public Slot<IGenericEntityService> AppSlot { get; }

        public Slot<ICallerSystemUserResolver> WhoSlot { get; }

        public Slot<ISystemUserIdentityResolver> IdentitySlot { get; }

        /// <summary>The Decision Record writer over a test's Dataverse doubles; the host's own unless a test sets one.</summary>
        public Slot<DecisionRecordWriter> RecordsSlot { get; }

        /// <summary>The rules engine's seam; the host's own unless a test sets one.</summary>
        internal Slot<IIpRulesEngineGateway> GatewaySlot { get; }

        /// <summary>Whether a Task of a period is being closed; the host's own answer unless a test sets one.</summary>
        internal Slot<IIpRenewalCloseInProgress> InProgressSlot { get; }

        /// <summary>The attribute metadata; the host's own client unless a test sets one.</summary>
        public Slot<DataverseWebApiClient> MetadataSlot { get; }

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(_callerOid);
                var defaultProbe = RegisteredDefault.Of<CallerRecordAccessProbe>(services);
                services.RemoveAll<CallerRecordAccessProbe>();
                services.AddTransient(sp => ProbeSlot.IsSet ? ProbeSlot.Current : defaultProbe(sp));
                services.RemoveAll<IDataverseUserClient>();
                services.AddScoped(_ => CallerSlot.Proxy);
                services.RemoveAll<IGenericEntityService>();
                services.AddSingleton(AppSlot.Proxy);
                services.RemoveAll<ICallerSystemUserResolver>();
                services.AddSingleton(WhoSlot.Proxy);
                services.RemoveAll<ISystemUserIdentityResolver>();
                services.AddSingleton(IdentitySlot.Proxy);
                var defaultRecords = RegisteredDefault.Of<DecisionRecordWriter>(services);
                services.RemoveAll<DecisionRecordWriter>();
                services.AddTransient(sp => RecordsSlot.IsSet ? RecordsSlot.Current : defaultRecords(sp));
                var defaultGateway = RegisteredDefault.Of<IIpRulesEngineGateway>(services);
                services.RemoveAll<IIpRulesEngineGateway>();
                services.AddScoped(sp => GatewaySlot.IsSet ? GatewaySlot.Current : defaultGateway(sp));
                var defaultInProgress = RegisteredDefault.Of<IIpRenewalCloseInProgress>(services);
                services.RemoveAll<IIpRenewalCloseInProgress>();
                services.AddTransient(sp => InProgressSlot.IsSet ? InProgressSlot.Current : defaultInProgress(sp));
                var defaultMetadata = RegisteredDefault.Of<DataverseWebApiClient>(services);
                services.RemoveAll<DataverseWebApiClient>();
                services.AddTransient(sp => MetadataSlot.IsSet ? MetadataSlot.Current : defaultMetadata(sp));
            });
        }
    }

    /// <summary>As the application is registered, the rules engine takes no raise for a period closed by hand, so nothing may close one or correct its outcome.</summary>
    [Fact]
    public async Task ClosingAPeriodByHand_IsNotAvailable_WhileTheRulesEngineTakesNoRaiseForIt()
    {
        using var scope = _factory.Services.CreateScope();
        var availability = scope.ServiceProvider.GetRequiredService<IpRenewalCloseAvailability>();

        var engine = scope.ServiceProvider.GetRequiredService<IIpRulesEngineGateway>().Capabilities;

        foreach (var route in Enum.GetValues<IpRenewalCloseRoute>())
        {
            IpRenewalCloseAvailability.MissingOf(route, IpRenewalDecisionKey.OutcomePaid, engine, switchedOn: true, IpFactReadModel.ContractVersion)
                .Should().Be(IpRenewalCloseAvailability.EngineCode, "that is the reason, whatever the switch says");
            (await availability.IsAvailableAsync(route, IpRenewalDecisionKey.OutcomePaid, CancellationToken.None)).Should().BeFalse(route.ToString());
        }
    }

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

    // ── Internal users only ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One complete request for each route of the group, so that an internal caller's reads the record it names.</summary>
    private static readonly (string Method, string Path, object? Body)[] GroupRequests =
    [
        ("PATCH", $"/api/ip/sprk_ipright/{Right:D}/key-fields", new { sprk_applicationnumber = "17/123,456" }),
        ("PATCH", $"/api/ip/sprk_ipinventorlink/{Right:D}/party", new { sprk_sortorder = 1 }),
        ("DELETE", $"/api/ip/iprightlinks/{Right:D}", null),
        ("PATCH", $"/api/ip/rights/{Right:D}/stage", new { sprk_stageid = Right }),
        ("PATCH", $"/api/ip/rights/{Right:D}/base-date", new { sprk_filingdate = "2020-12-01" }),
        ("GET", $"/api/ip/rights/{Right:D}/reinstatement?reinstatedOn=2020-12-01", null),
        ("POST", $"/api/ip/rights/{Right:D}/reinstate",
            new { stageId = Right, reinstatedOn = "2020-12-01", fee = "NOT_APPLICABLE", shownLapsedPeriod = (int?)null, rowVersion = "7" }),
    ];

    /// <summary>One complete request for each route of the group about a renewal. They ask for the caller's rights before anything else, so the read they reach first
    /// is another one than that of <see cref="GroupRequests"/>.</summary>
    private static readonly (string Method, string Path, object? Body)[] RenewalRequests =
    [
        ("GET", $"/api/ip/renewals/{Renewal:D}/close-period", null),
        ("POST", $"/api/ip/renewals/{Renewal:D}/close-period", new { outcome = "PAID_OTHER_CHANNEL", reason = "why", rowVersion = "1" }),
        ("GET", $"/api/ip/renewals/{Renewal:D}/decision", null),
        ("POST", $"/api/ip/renewals/{Renewal:D}/decision", new { decision = "PAY", rowVersion = "1" }),
        ("GET", $"/api/ip/renewals/{Renewal:D}/closed-by-mistake", null),
        ("POST", $"/api/ip/renewals/{Renewal:D}/closed-by-mistake", new { reason = "why", rowVersion = "1" }),
        ("POST", $"/api/ip/renewals/{Renewal:D}/true-outcome", new { statementId = Right, outcome = "NOT_PAYABLE", reason = "why", rowVersion = "1" }),
    ];

    private async Task<HttpResponseMessage> SendAsync((string Method, string Path, object? Body) request)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return await client.SendAsync(new HttpRequestMessage(new HttpMethod(request.Method), request.Path)
        {
            Content = request.Body is null ? null : JsonContent.Create(request.Body),
        });
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("flagged external")]
    [InlineData("not known")]
    public async Task EveryRouteOfTheGroup_ForACallerWhoIsNotAnInternalUser_Returns403_AndNothingIsReadOrWritten(string caller)
    {
        var dataverse = new Mock<IDataverseUserClient>(MockBehavior.Strict);
        var application = new Mock<IGenericEntityService>(MockBehavior.Strict);
        _factory.CallerSlot.Set(dataverse.Object);
        _factory.AppSlot.Set(application.Object);
        CallerIs(caller);

        foreach (var request in GroupRequests.Concat(RenewalRequests))
        {
            var response = await SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, request.Path);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            body.RootElement.GetProperty("reasonCode").GetString().Should().Be(
                caller == "not known" ? Sprk.Bff.Api.Api.Filters.FinanceAuthorizationFilter.SystemFailureReasonCode : RulesEndpoints.InternalCallersOnlyReasonCode, request.Path);
        }

        dataverse.Invocations.Should().BeEmpty();
        application.Invocations.Should().BeEmpty();
    }

    /// <summary>The control: each of the same requests, from an internal user, reads the record it names as that user.</summary>
    [Fact]
    public async Task EveryRouteOfTheGroup_ForAnInternalUser_ReachesTheReadOfItsRecord()
    {
        var asked = new IpKeyFieldChangeTests.ScriptedCaller();
        asked.Denied.UnionWith([$"sprk_iprights({Right:D})", $"sprk_iprightlinks({Right:D})", $"sprk_ipinventorlinks({Right:D})"]);
        _factory.CallerSlot.Set(asked);

        foreach (var request in GroupRequests)
        {
            asked.Reads.Clear();
            (await SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.NotFound, request.Path);
            asked.Reads.Should().ContainSingle(request.Path);
        }
    }

    [Theory]
    [InlineData("/api/ip/{table}/{id:guid}/key-fields")]
    [InlineData("/api/ip/rights/{id:guid}/base-date")]
    public void AChangeThatIsRecordedForTheFollowUp_DeclaresThatItMayNotBeAvailable(string route) =>
        _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Single(e => e.RoutePattern.RawText == route)
            .Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(m => m.StatusCode)
            .Should().Contain([StatusCodes.Status500InternalServerError, StatusCodes.Status503ServiceUnavailable]);

    [Fact]
    public async Task ChangeIpRightBaseDate_WithoutAnOwnerTeamForItsChangeRequest_Returns503_AndWritesNothing()
    {
        var caller = new IpKeyFieldChangeTests.ScriptedCaller();
        caller.Rows[$"sprk_iprights({Right:D})"] = new() { ["sprk_iptype"] = 100000000L, ["sprk_filingdate"] = "2020-11-01", ["versionnumber"] = 7L };
        caller.Rows["WhoAmI()"] = new() { ["UserId"] = Guid.NewGuid().ToString("D") };
        caller.Rows["sprk_iprightlinks"] = new() { ["value"] = Array.Empty<object>() };
        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync(It.IsAny<string?>(), It.IsAny<IReadOnlyList<(string, Guid)>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([AccessRights.Read | AccessRights.Write | AccessRights.Append]);
        var application = new Mock<IGenericEntityService>(MockBehavior.Strict);
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(application, caller, Right);
        application.Setup(a => a.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.EntityCollection());
        _factory.CallerSlot.Set(caller);
        _factory.ProbeSlot.Set(probe.Object);
        _factory.AppSlot.Set(application.Object);

        var response = await SendAsync(GroupRequests.Single(r => r.Path.EndsWith("/base-date", StringComparison.Ordinal)));

        var json = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, json);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(json);
        body.RootElement.GetProperty("errorCode").GetString().Should().Be("ip_change_not_available");
        body.RootElement.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        application.Invocations.Should().OnlyContain(i => i.Method.Name.StartsWith("Retrieve", StringComparison.Ordinal), "a strict mock: nothing is written");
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

    // ── Task 064 slice R1a: the reinstatement and its preview ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Reinstatement_WithoutAuthentication_Returns401_OnBothRoutes()
    {
        var client = _factory.CreateClient();

        (await client.GetAsync($"/api/ip/rights/{Right:D}/reinstatement?reinstatedOn=2026-12-01")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync($"/api/ip/rights/{Right:D}/reinstate", new { stageId = Guid.NewGuid() })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?reinstatedOn=1%20December")]
    public async Task ReinstatementPreview_WithNoDate_Returns400_BeforeAnythingIsRead(string query)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        await IsReinstatementInvalidAsync(await client.GetAsync($"/api/ip/rights/{Right:D}/reinstatement{query}"));
    }

    [Fact]
    public async Task Reinstate_WithAPropertyItDoesNotKnow_Returns400_BeforeAnythingIsRead()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        await IsReinstatementInvalidAsync(await client.PostAsJsonAsync($"/api/ip/rights/{Right:D}/reinstate", new
        {
            stageId = Guid.NewGuid(),
            reinstatedOn = "2020-01-01",
            fee = "NOT_APPLICABLE",
            shownLapsedPeriod = (int?)null,
            rowVersion = "7",
            sprk_lifecycle = 659490002,
        }));
    }

    private static async Task IsReinstatementInvalidAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("errorCode").GetString().Should().Be(IpErrorCodes.ReinstatementInvalid);
    }

    private static Mock<IIpRulesEngineGateway> EngineThatTakesAReinstatement()
    {
        var gateway = new Mock<IIpRulesEngineGateway>(MockBehavior.Strict);
        gateway.SetupGet(g => g.Capabilities).Returns(new IpRulesEngineCapabilities(false, false, TakesReinstatement: true));
        return gateway;
    }

    private static readonly (string Method, string Path, object? Body) PreviewRequest = GroupRequests.Single(r => r.Path.Contains("/reinstatement?"));
    private static readonly (string Method, string Path, object? Body) ReinstateRequest = GroupRequests.Single(r => r.Path.EndsWith("/reinstate"));

    [Fact]
    public Task ReinstatementPreview_AsTheApplicationIsRegistered_Returns409NotAvailable_AndReadsNoRenewalAndNoRecord() => IsNotAvailableAsync(PreviewRequest);

    [Fact]
    public Task Reinstate_AsTheApplicationIsRegistered_Returns409NotAvailable_AndReadsNoRenewalAndNoRecord_AndWritesNothing() => IsNotAvailableAsync(ReinstateRequest);

    /// <summary>The host's own rules engine gateway: it does not take a reinstatement. The caller may change the right, which is closed as lapsed.</summary>
    private async Task IsNotAvailableAsync((string Method, string Path, object? Body) request)
    {
        var caller = new IpKeyFieldChangeTests.ScriptedCaller { OnPatch = () => throw new InvalidOperationException("nothing is written") };
        caller.Rows[$"sprk_iprights({Right:D})"] = new()
        {
            ["sprk_iptype"] = 100000000L,
            ["_sprk_stageid_value"] = Guid.NewGuid().ToString("D"),
            ["sprk_lifecycle"] = 659490003L,
            ["_sprk_closedreasonid_value"] = Guid.NewGuid().ToString("D"),
            ["versionnumber"] = 7L,
        };
        caller.Rows["WhoAmI()"] = new() { ["UserId"] = Guid.NewGuid().ToString("D") };
        caller.Rows["sprk_iprightlinks"] = new() { ["value"] = Array.Empty<object>() };
        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(It.IsAny<string?>(), "sprk_iprights", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.Read | AccessRights.Write | AccessRights.Append);
        var application = new Mock<IGenericEntityService>(MockBehavior.Strict);
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(application, caller, Right);
        var writer = new DecisionRecordWriterTests.Harness();
        _factory.CallerSlot.Set(caller);
        _factory.ProbeSlot.Set(probe.Object);
        _factory.AppSlot.Set(application.Object);
        _factory.RecordsSlot.Set(IpReinstatementTests.WriterOver(writer));

        var response = await SendAsync(request);

        var json = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Conflict, json);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(json);
        body.RootElement.GetProperty("errorCode").GetString().Should().Be("ip_reinstatement.not_available");
        body.RootElement.GetProperty("reasonCode").GetString().Should().Be("ip_reinstatement.not_available");
        body.RootElement.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        body.RootElement.GetProperty("detail").GetString().Should().Be("Reinstating a right is not available yet.");
        application.Invocations.Should().ContainSingle("the one read is the right's own stored status")
            .Which.Arguments.Should().Contain("sprk_ipright").And.Contain(Right);
        caller.Reads.Should().OnlyContain(r => r == IpKeyFieldChangeTests.ApplicationRead || r.StartsWith("sprk_iprights(")
            || r.StartsWith("sprk_iprightlinks?") || r.StartsWith("WhoAmI"), "the right as the caller, and who they are");
        writer.Org.Invocations.Should().BeEmpty();
        writer.Entities.Invocations.Should().BeEmpty();
    }

    /// <summary>A right the caller may not read and a right that does not exist have one answer, so neither route says which it is.</summary>
    [Fact]
    public async Task ReinstatementRoutes_ForARightTheCallerCannotRead_AnswerAsForOneThatDoesNotExist()
    {
        foreach (var request in new[] { PreviewRequest, ReinstateRequest })
        {
            var answers = new List<string>();
            foreach (var denied in new[] { true, false })
            {
                var caller = new IpKeyFieldChangeTests.ScriptedCaller();
                (denied ? caller.Denied : caller.Missing).Add($"sprk_iprights({Right:D})");
                _factory.CallerSlot.Set(caller);
                var response = await SendAsync(request);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                answers.Add($"{(int)response.StatusCode} " + string.Join("|", body.RootElement.EnumerateObject()
                    .Where(p => p.Name is not ("correlationId" or "traceId")).Select(p => $"{p.Name}={p.Value}")));
            }

            answers[0].Should().StartWith("404 ").And.Contain(IpErrorCodes.RecordNotFound).And.Be(answers[1]);
        }
    }

    /// <summary>The preview over HTTP: the JSON names the form reads, for a lapsed right with one open lapsed period.</summary>
    [Fact]
    public async Task ReinstatementPreview_ForALapsedRight_AnswersTheFormsJson()
    {
        Guid stage = Guid.NewGuid(), lapsed = Guid.NewGuid(), app = Guid.NewGuid();
        var caller = new IpKeyFieldChangeTests.ScriptedCaller();
        caller.Rows[$"sprk_iprights({Right:D})"] = new()
        {
            ["sprk_iptype"] = 100000000L,
            ["_sprk_stageid_value"] = stage.ToString("D"),
            ["sprk_lifecycle"] = 659490003L,
            ["_sprk_closedreasonid_value"] = lapsed.ToString("D"),
            ["sprk_filingdate"] = null,
            ["versionnumber"] = 7L,
        };
        caller.Rows["WhoAmI()"] = new() { ["UserId"] = Guid.NewGuid().ToString("D") };
        caller.Rows["sprk_iprightlinks"] = new() { ["value"] = Array.Empty<object>() };
        caller.Rows[$"sprk_ipclosedreason_refs({lapsed:D})"] = new() { ["sprk_code"] = "LAPSED", ["sprk_nonroutine"] = false, ["sprk_st27state"] = 659490001L };
        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(It.IsAny<string?>(), "sprk_iprights", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.Read | AccessRights.Write | AccessRights.Append);
        var application = new Mock<IGenericEntityService>(MockBehavior.Strict);
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(application, caller, Right);
        var onRenewals = new RenewalRowRights();
        onRenewals.On(application);
        onRenewals.On(probe);
        application.Setup(a => a.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(app);
        // The right has no statement that a period was closed by mistake.
        application.Setup(a => a.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.EntityCollection());
        application.Setup(a => a.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_iprenewal"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.EntityCollection(
            [
                new Microsoft.Xrm.Sdk.Entity("sprk_iprenewal", Spaarke.Dataverse.Ip.IpRenewalRowId.RowIdOf(Right, null, 5))
                {
                    ["createdby"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", app),
                    ["sprk_rightid"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipright", Right),
                    ["sprk_periodnumber"] = 5,
                    ["sprk_duedate"] = new DateTime(2020, 3, 31),
                },
            ]));
        _factory.CallerSlot.Set(caller);
        _factory.ProbeSlot.Set(probe.Object);
        _factory.AppSlot.Set(application.Object);
        _factory.RecordsSlot.Set(IpReinstatementTests.WriterOver(new DecisionRecordWriterTests.Harness()));
        _factory.GatewaySlot.Set(EngineThatTakesAReinstatement().Object);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        var response = await client.GetAsync($"/api/ip/rights/{Right:D}/reinstatement?reinstatedOn=2020-12-01");

        var json = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, json);
        json.Should().Be("{\"lapsedPeriod\":5,\"lapsedPeriodDueDate\":\"2020-03-31\",\"lapsedPeriodOpen\":true,\"hasDesignItemRows\":false,\"rowVersion\":\"7\"}");
    }

    /// <summary>The whole reinstatement over HTTP: written in one transaction, and the rules engine is told which record, right and person.</summary>
    [Fact]
    public async Task Reinstate_ALapsedRight_Returns204_AndHandsTheRecordTheRightAndThePersonToTheEngine()
    {
        const long patent = 100000000, inForce = 659490002, closedLifecycle = 659490003;
        Guid closed = Guid.NewGuid(), granted = Guid.NewGuid(), lapsed = Guid.NewGuid(), office = Guid.NewGuid(), type = Guid.NewGuid(), family = Guid.NewGuid();
        Guid person = Guid.NewGuid(), app = Guid.NewGuid();
        var caller = new IpKeyFieldChangeTests.ScriptedCaller();
        caller.Rows[$"sprk_iprights({Right:D})"] = new()
        {
            ["_sprk_officeid_value"] = office.ToString("D"),
            ["sprk_iptype"] = patent,
            ["_sprk_filingtypeid_value"] = type.ToString("D"),
            ["_sprk_familyid_value"] = family.ToString("D"),
            ["_sprk_stageid_value"] = closed.ToString("D"),
            ["sprk_lifecycle"] = closedLifecycle,
            ["_sprk_closedreasonid_value"] = lapsed.ToString("D"),
            ["sprk_filingdate"] = "2010-03-01",
            ["versionnumber"] = 7L,
        };
        caller.Rows["WhoAmI()"] = new() { ["UserId"] = person.ToString("D") };
        caller.Rows["sprk_iprightlinks"] = new() { ["value"] = Array.Empty<object>() };
        caller.Rows[$"sprk_ipfilingtype_refs({type:D})"] = IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        caller.Rows[$"sprk_ipfilingtype_refs({type:D})"]["sprk_creatingactioncode"] = IpCreatingActionRaiser.FilingCode;
        caller.Rows[$"sprk_countryregion_refs({office:D})"] = IpKeyFieldChangeTests.OfficeRow("TT");
        caller.Rows[$"sprk_ipstage_refs({granted:D})"] = new()
        {
            ["sprk_code"] = "GRANTED",
            ["sprk_iptype"] = patent,
            ["sprk_lifecycle"] = inForce,
            ["sprk_st27state"] = 659490000L,
            ["sprk_st27stage"] = 659490003L,
        };
        caller.Rows[$"sprk_ipclosedreason_refs({lapsed:D})"] = new() { ["sprk_code"] = "LAPSED", ["sprk_nonroutine"] = false, ["sprk_st27state"] = 659490001L };
        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(It.IsAny<string?>(), "sprk_iprights", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.Read | AccessRights.Write | AccessRights.Append);
        // The application finds no renewal and no earlier record of this reinstatement.
        var application = new Mock<IGenericEntityService>(MockBehavior.Strict);
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(application, caller, Right);
        var onRenewals = new RenewalRowRights();
        onRenewals.On(application);
        onRenewals.On(probe);
        application.Setup(a => a.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(app);
        application.Setup(a => a.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.EntityCollection());
        var writer = new DecisionRecordWriterTests.Harness();
        IpReinstatementTests.FiledUnder(writer, Right, family);
        writer.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ExecuteTransactionResponse());
        var gateway = EngineThatTakesAReinstatement();
        gateway.Setup(g => g.RaiseReinstatementAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(IpRaiseOutcome.NoEngine);
        _factory.CallerSlot.Set(caller);
        _factory.ProbeSlot.Set(probe.Object);
        _factory.AppSlot.Set(application.Object);
        _factory.RecordsSlot.Set(IpReinstatementTests.WriterOver(writer));
        _factory.GatewaySlot.Set(gateway.Object);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        var response = await client.PostAsJsonAsync($"/api/ip/rights/{Right:D}/reinstate", new
        {
            stageId = granted,
            reinstatedOn = "2020-12-01",
            fee = "NOT_APPLICABLE",
            shownLapsedPeriod = (int?)null,
            rowVersion = "7",
        });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var record = IpReinstateDecisionKey.RecordIdOf(Right, "7");
        writer.Org.Verify(o => o.ExecuteAsync(
            It.Is<ExecuteTransactionRequest>(t => t.Requests.OfType<CreateRequest>().Single().Target.Id == record), It.IsAny<CancellationToken>()), Times.Once);
        gateway.Verify(g => g.RaiseReinstatementAsync(record, Right, person, It.IsAny<CancellationToken>()), Times.Once);
        gateway.VerifyGet(g => g.Capabilities);
        gateway.VerifyNoOtherCalls();
    }

    /// <summary>A reopen over HTTP: the writer's one transaction with its Decision Record, and the rules engine is told which right, which version it left and which person.</summary>
    [Fact]
    public async Task ChangeIpStage_FromClosedToAnActiveStage_Returns204_AndTellsTheEngineOfTheReopen()
    {
        const long patent = 100000000;
        Guid closed = Guid.NewGuid(), granted = Guid.NewGuid(), notFiled = Guid.NewGuid(), office = Guid.NewGuid(), type = Guid.NewGuid();
        Guid person = Guid.NewGuid();
        var caller = new IpKeyFieldChangeTests.ScriptedCaller();
        caller.Rows[$"sprk_iprights({Right:D})"] = new()
        {
            ["_sprk_officeid_value"] = office.ToString("D"),
            ["sprk_iptype"] = patent,
            ["_sprk_filingtypeid_value"] = type.ToString("D"),
            ["_sprk_familyid_value"] = Guid.NewGuid().ToString("D"),
            ["_sprk_stageid_value"] = closed.ToString("D"),
            ["sprk_lifecycle"] = 659490003L,
            ["_sprk_closedreasonid_value"] = notFiled.ToString("D"),
            ["sprk_filingdate"] = "2010-03-01",
            ["versionnumber"] = 7L,
        };
        caller.Rows["WhoAmI()"] = new() { ["UserId"] = person.ToString("D") };
        caller.Rows["sprk_iprightlinks"] = new() { ["value"] = Array.Empty<object>() };
        caller.Rows[$"sprk_ipfilingtype_refs({type:D})"] = IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        caller.Rows[$"sprk_ipfilingtype_refs({type:D})"]["sprk_creatingactioncode"] = IpCreatingActionRaiser.FilingCode;
        caller.Rows[$"sprk_countryregion_refs({office:D})"] = IpKeyFieldChangeTests.OfficeRow("TT");
        caller.Rows[$"sprk_ipstage_refs({granted:D})"] = new()
        {
            ["sprk_code"] = "GRANTED",
            ["sprk_iptype"] = patent,
            ["sprk_lifecycle"] = 659490002L,
            ["sprk_st27state"] = 659490000L,
            ["sprk_st27stage"] = 659490003L,
        };
        caller.Rows[$"sprk_ipclosedreason_refs({notFiled:D})"] = new() { ["sprk_code"] = "NOT_FILED", ["sprk_nonroutine"] = false, ["sprk_st27state"] = 659490003L };
        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(It.IsAny<string?>(), "sprk_iprights", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.Read | AccessRights.Write | AccessRights.Append);
        var application = new Mock<IGenericEntityService>(MockBehavior.Strict);
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(application, caller, Right);
        var writer = new DecisionRecordWriterTests.Harness();
        IpReinstatementTests.FiledUnder(writer, Right, Guid.NewGuid());
        writer.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ExecuteTransactionResponse());
        var gateway = new Mock<IIpRulesEngineGateway>(MockBehavior.Strict);
        gateway.Setup(g => g.RaiseReopenedAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(IpRaiseOutcome.NoEngine);
        _factory.CallerSlot.Set(caller);
        _factory.ProbeSlot.Set(probe.Object);
        _factory.AppSlot.Set(application.Object);
        _factory.RecordsSlot.Set(IpReinstatementTests.WriterOver(writer));
        _factory.GatewaySlot.Set(gateway.Object);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        var response = await client.PatchAsJsonAsync($"/api/ip/rights/{Right:D}/stage", new { sprk_stageid = granted });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var record = DecisionRecordWriter.DecisionRecordIdOf(IpRightStateDecisionKey.IdOf(Right, "7"));
        writer.Org.Verify(o => o.ExecuteAsync(
            It.Is<ExecuteTransactionRequest>(t => t.Requests.OfType<CreateRequest>().Single().Target.Id == record), It.IsAny<CancellationToken>()), Times.Once);
        gateway.Verify(g => g.RaiseReopenedAsync(Right, 7, person, It.IsAny<CancellationToken>()), Times.Once);
        gateway.VerifyNoOtherCalls();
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

    /// <summary>
    /// DEF-40 (c) (uac-r2 OQ-3): a caller whose Write and Append on the right are denied, unknown or could not be asked, or who may not append to the
    /// stage or the closed reason, gets ONE answer over HTTP: the same status, code and body, on a routine move and on a non-routine close.
    /// </summary>
    [Fact]
    public async Task ChangeIpStage_ARefusalIsOne403_AndNoAnswerOne503_OnBothBranches()
    {
        Guid stage = Guid.NewGuid(), closed = Guid.NewGuid(), abandoned = Guid.NewGuid(), office = Guid.NewGuid(), type = Guid.NewGuid(), me = Guid.NewGuid();
        const long patent = 100000000, pending = 659490001, closedLifecycle = 659490003;
        AccessRights? answer = null;
        var faults = false;

        var caller = new IpKeyFieldChangeTests.ScriptedCaller();
        caller.OnPatch = () => throw new InvalidOperationException("never written as the user");
        caller.Rows[$"sprk_iprights({Right:D})"] = new()
        {
            ["_sprk_officeid_value"] = office.ToString("D"),
            ["sprk_iptype"] = patent,
            ["_sprk_filingtypeid_value"] = type.ToString("D"),
            ["_sprk_stageid_value"] = Guid.NewGuid().ToString("D"),
            ["sprk_lifecycle"] = pending,
            ["versionnumber"] = 7L,
        };
        caller.Rows["WhoAmI()"] = new() { ["UserId"] = me.ToString("D") };
        caller.Rows["sprk_iprightlinks"] = new() { ["value"] = Array.Empty<object>() };
        caller.Rows[$"sprk_ipfilingtype_refs({type:D})"] = IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        caller.Rows[$"sprk_countryregion_refs({office:D})"] = IpKeyFieldChangeTests.OfficeRow("TT");
        caller.Rows[$"sprk_ipstage_refs({stage:D})"] = new() { ["sprk_code"] = "FILED", ["sprk_iptype"] = patent, ["sprk_lifecycle"] = pending };
        caller.Rows[$"sprk_ipstage_refs({closed:D})"] = new() { ["sprk_code"] = "CLOSED", ["sprk_iptype"] = patent, ["sprk_lifecycle"] = closedLifecycle };
        caller.Rows[$"sprk_ipclosedreason_refs({abandoned:D})"] = new() { ["sprk_code"] = "ABANDONED", ["sprk_nonroutine"] = true, ["sprk_st27state"] = 659490001 };

        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(It.IsAny<string?>(), "sprk_iprights", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(() => faults ? throw new HttpRequestException("transport") : Task.FromResult(answer));
        var application = new Mock<IGenericEntityService>(MockBehavior.Loose);
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(application, caller, Right);

        _factory.CallerSlot.Set(caller);
        _factory.ProbeSlot.Set(probe.Object);
        _factory.AppSlot.Set(application.Object);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        async Task<string> Answer(object body)
        {
            var response = await client.PatchAsJsonAsync($"/api/ip/rights/{Right:D}/stage", body);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            // Everything the caller sees but the request's own trace id.
            var shown = json.RootElement.EnumerateObject().Where(p => p.Name is not ("traceId" or "correlationId")).OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => $"{p.Name}={p.Value}");
            return $"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {string.Join(" | ", shown)}";
        }

        var refused = new List<string>();
        var unanswered = new List<string>();
        foreach (var body in new object[] { new { sprk_stageid = stage }, new { sprk_stageid = closed, sprk_closedreasonid = abandoned } })
        {
            (faults, answer) = (false, AccessRights.Read);
            refused.Add(await Answer(body)); // denied
            answer = null;
            unanswered.Add(await Answer(body)); // unknown
            faults = true;
            unanswered.Add(await Answer(body)); // faulted
            (faults, answer) = (false, AccessRights.Read | AccessRights.Write | AccessRights.Append);
            caller.NoAppendToPrivilege.Add("sprk_ipstage_ref");
            refused.Add(await Answer(body)); // no AppendTo on the stage
            caller.NoAppendToPrivilege.Clear();
        }

        refused.Distinct().Should().ContainSingle("nothing in the answer says which it was").Which.Should()
            .StartWith("403 application/problem+json").And.Contain($"errorCode={RecordCreationRefusal.DeniedCode}")
            .And.Contain("detail=Your permission to make this change could not be confirmed, so nothing was changed.");
        unanswered.Distinct().Should().ContainSingle("a question without an answer is one fault").Which.Should()
            .StartWith("503 application/problem+json").And.Contain($"errorCode={RecordCreationRefusal.UpstreamCode}");
        application.Verify(e => e.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(),
            It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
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
