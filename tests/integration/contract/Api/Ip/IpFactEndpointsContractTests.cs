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
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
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
/// spaarke-ip-module-r1 task 061: <c>GET /api/ip/rights/{id}/facts</c> as hosted. 401 without a token; 403 for a caller who is not an internal user,
/// whatever the right, with nothing read; for an internal user ONE uniform 404, byte for byte (apart from
/// the trace ids), for a caller who cannot read the right, an id that names no right, a right that is gone after the access check and a read the
/// handler refuses (no person, an external-flagged user, the family unreadable): nothing shows whether a walled right exists; 200 with the
/// contract's document and version; a linked right of another family the caller cannot read is absent from <c>links</c>; and the engine's port
/// resolves to the same adapter (no second one).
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
            SharedHost.Register(() => CallerKind = StepZeroCallerKind.FlagFalse);
        }

        public SharedHostFixture SharedHost { get; }

        public Slot<CallerRecordAccessProbe> ProbeSlot { get; }

        public Slot<IGenericEntityService> AppSlot { get; }

        /// <summary>Who the signed-in caller is, for the shared internal-caller filter; internal again before every test.</summary>
        public StepZeroCallerKind CallerKind { get; set; }

        /// <summary>The stated caller, with the lookups the filter made.</summary>
        public StatedCaller Caller { get; private set; } = null!;

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddTransient<CallerRecordAccessProbe>(_ => ProbeSlot.Current);
                services.AddSingleton<IGenericEntityService>(AppSlot.Proxy);
                Caller = StatedCaller.Register(services, kindSource: () => CallerKind);
                Caller.ExpectedOid = IpFactsScenario.CallerOid;

                // The host has no Ontology writer to ask who it is; the records themselves are read from the application's Dataverse above.
                services.AddScoped(_ => IpReinstatementSamples.Reader(AppSlot.Proxy));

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

    /// <summary>A caller who is not an internal user is 403 before the access question: the same answer for a right that exists and an id that names none.</summary>
    [Theory]
    [InlineData(StepZeroCallerKind.FlagTrue)]
    [InlineData(StepZeroCallerKind.NoSystemUserRow)]
    [InlineData(StepZeroCallerKind.LookupFault)]
    public async Task GetFacts_ForACallerWhoIsNotAnInternalUser_Returns403_WhateverTheRight_AndNothingIsRead(StepZeroCallerKind kind)
    {
        var scenario = new IpFactsScenario();
        var probe = scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read);
        var client = ClientFor(scenario, probe);
        _factory.CallerKind = kind;

        foreach (var right in new[] { IpFactsScenario.Open, IpFactsScenario.Unknown })
            await _factory.Caller.AssertRefusedAsync(await client.GetAsync($"/api/ip/rights/{right:D}/facts"), kind, uniformNotFound: false);

        probe.Calls.Should().BeEmpty();
        scenario.World.Queried.Should().BeEmpty();

        _factory.CallerKind = StepZeroCallerKind.FlagFalse;
        (await client.GetAsync($"/api/ip/rights/{IpFactsScenario.Open:D}/facts")).StatusCode.Should().Be(HttpStatusCode.OK, "the control: an internal user's same request is answered");
    }

    [Fact]
    public void GetFacts_IsDescribed_ByTheContractsVersion_AndByWhatMakesAFactUnavailable()
    {
        var endpoint = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/api/ip/rights/{id:guid}/facts");

        endpoint.Metadata.GetMetadata<IEndpointSummaryMetadata>()!.Summary.Should().Contain($"contract {IpFactReadModel.ContractVersion})");
        endpoint.Metadata.GetMetadata<IEndpointDescriptionMetadata>()!.Description.Should().ContainAll(
            "linksPending", "unavailableFacts", "renewal history cannot be read", "parent.lastPaidPeriod", "parent.lastPaidOn", IpFactReadModel.ReinstatementPath);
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
        document.GetProperty("contractVersion").GetString().Should().Be("1.13.0");
        document.GetProperty("rightId").GetString().Should().Be(IpFactsScenario.Open.ToString("D"));
        document.GetProperty("ipType").GetString().Should().Be("PATENT");
        document.GetProperty("filingType").GetProperty("routeCode").GetString().Should().Be("PCT_NATIONAL_PHASE");
        document.GetProperty("linksPending").GetBoolean().Should().BeFalse();
        document.GetProperty("links").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task GetFacts_ForARightTheCallerCannotRead_AndForAnIdThatNamesNoRight_AnswerTheSameUniform404_AndNothingIsRead()
    {
        var walledScenario = new IpFactsScenario();
        var walled = await GetAsync(walledScenario, walledScenario.Outsider().Answer(Set, IpFactsScenario.Walled, AccessRights.None), IpFactsScenario.Walled);
        var missingScenario = new IpFactsScenario();
        var missing = await GetAsync(missingScenario, missingScenario.Outsider(), IpFactsScenario.Unknown);

        walled.Status.Should().Be(HttpStatusCode.NotFound);
        missing.Status.Should().Be(walled.Status, "nothing shows whether a walled right exists");
        missing.Body.Should().Be(walled.Body, "the same answer, byte for byte, apart from the trace ids");
        walled.Body.Should().NotContain(IpFactsScenario.Walled.ToString("D")).And.NotContain(IpFactsScenario.Unknown.ToString("D"));
        walledScenario.World.Queried.Should().NotContain("sprk_ipright", "the filter answers before the handler reads the right");
    }

    [Fact]
    public async Task GetFacts_ForARightThatIsGoneAfterTheAccessCheck_AnswersTheSameUniform404_AsADeniedRight()
    {
        var deniedScenario = new IpFactsScenario();
        var denied = await GetAsync(deniedScenario, deniedScenario.Outsider(), IpFactsScenario.Walled);
        var scenario = new IpFactsScenario();
        var probe = scenario.Insider().Answer(Set, IpFactsScenario.Unknown, AccessRights.Read);
        probe.AnswerAppOnly(IpFactsScenario.CallerSystemUser, Set, IpFactsScenario.Unknown, AccessRights.Read);

        var gone = await GetAsync(scenario, probe, IpFactsScenario.Unknown);

        gone.Status.Should().Be(HttpStatusCode.NotFound);
        gone.ContentType.Should().Be("application/problem+json");
        gone.Body.Should().Be(denied.Body, "a record that disappears between the check and the handler is the uniform answer too");
    }

    [Fact]
    public async Task GetFacts_WhenTheHandlerRefusesTheRead_AnswersTheFiltersOwn404_NotItsOwn403()
    {
        var deniedScenario = new IpFactsScenario();
        var denied = await GetAsync(deniedScenario, deniedScenario.Outsider(), IpFactsScenario.Walled);

        // The filter allows Read on the right; the handler then refuses: the family cannot be read.
        var familyScenario = new IpFactsScenario();
        var familyProbe = familyScenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read)
            .AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_ipfamilies", IpFactsScenario.FamilyId, AccessRights.None);
        var family = await GetAsync(familyScenario, familyProbe, IpFactsScenario.Open);

        // The handler's own read of the caller says external, although the route's filter let them in: it does not rely on that answer.
        var externalScenario = new IpFactsScenario();
        externalScenario.World.Row("systemuser", IpFactsScenario.CallerSystemUser)["sprk_isexternal"] = true;
        var external = await GetAsync(externalScenario, externalScenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read), IpFactsScenario.Open);

        // A related right's access question has no answer.
        var unansweredScenario = new IpFactsScenario();
        var unansweredProbe = unansweredScenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read)
            .AnswerAppOnly(IpFactsScenario.CallerSystemUser, Set, IpFactsScenario.WalledTarget, null);
        var unanswered = await GetAsync(unansweredScenario, unansweredProbe, IpFactsScenario.Open);

        new[] { family, external, unanswered }.Should().OnlyContain(r => r.Status == HttpStatusCode.NotFound && r.Body == denied.Body,
            "every refusal is the one 404, never an 'ip_facts_forbidden' of the handler's own");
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

    /// <summary>The renewal facts follow the caller's rights on the renewal rows: without Read on the table they are unavailable, and the body is the same with and without rows.</summary>
    [Fact]
    public async Task GetFacts_WithoutReadOnTheRenewalTable_NamesTheRenewalFactsUnavailable_WithTheSameBody_WithAndWithoutRows()
    {
        async Task<string> BodyAsync(bool rows, bool mayReadTheTable)
        {
            var scenario = new IpFactsScenario();
            if (rows)
            {
                IpRenewalHistoryCases.Store(scenario.World, IpRenewalHistoryCases.ById("our intact rows"), IpFactsScenario.Open);
                scenario.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_nextrenewaldate"] = InMemoryEntityWorld.Day("2027-07-15");
            }

            var probe = scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read);
            probe.AppOnlyHeldPrivileges[(IpFactsScenario.CallerSystemUser, IpFactsScenario.ReadRenewals)] = mayReadTheTable;
            var response = await ClientFor(scenario, probe).GetAsync($"/api/ip/rights/{IpFactsScenario.Open:D}/facts");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            // The one part that tells two requests apart is when each was asked.
            var node = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            node.Remove("asOf").Should().BeTrue();
            return node.ToJsonString();
        }

        var body = await BodyAsync(rows: true, mayReadTheTable: false);

        body.Should().Be(await BodyAsync(rows: false, mayReadTheTable: false));
        using var document = JsonDocument.Parse(body);
        document.RootElement.TryGetProperty("renewal", out _).Should().BeFalse("left out, never null");
        document.RootElement.GetProperty("unavailableFacts").EnumerateArray().Select(f => f.GetString()).Should().Equal("renewal", "dates.nextRenewal");
        document.RootElement.GetProperty("dates").GetProperty("nextRenewal").ValueKind.Should().Be(JsonValueKind.Null);
        using var allowed = JsonDocument.Parse(await BodyAsync(rows: true, mayReadTheTable: true));
        allowed.RootElement.GetProperty("renewal").GetProperty("lastPaidPeriod").GetInt32().Should().Be(3, "the control");
        allowed.RootElement.GetProperty("dates").GetProperty("nextRenewal").GetString().Should().Be("2027-07-15");
        allowed.RootElement.TryGetProperty("unavailableFacts", out _).Should().BeFalse();
    }

    /// <summary>A question about the renewal rows that has no answer is the one 404, as for every other question of the read.</summary>
    [Fact]
    public async Task GetFacts_WhenAQuestionAboutTheRenewalRowsHasNoAnswer_AnswersTheUniform404()
    {
        var deniedScenario = new IpFactsScenario();
        var denied = await GetAsync(deniedScenario, deniedScenario.Outsider(), IpFactsScenario.Walled);
        var scenario = new IpFactsScenario();
        var rows = IpRenewalHistoryCases.Store(scenario.World, IpRenewalHistoryCases.ById("our intact rows"), IpFactsScenario.Open);

        var table = await GetAsync(scenario, scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read)
            .PrivilegeUnansweredAppOnly(IpFactsScenario.CallerSystemUser, IpFactsScenario.ReadRenewals), IpFactsScenario.Open);
        var row = await GetAsync(scenario, scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read)
            .AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_iprenewals", rows[0].Id, null), IpFactsScenario.Open);

        new[] { table, row }.Should().OnlyContain(r => r.Status == HttpStatusCode.NotFound && r.Body == denied.Body);
    }

    /// <summary>A reinstatement that cannot be checked now answers as a renewal row's creator that cannot be read: the same status and the same body.</summary>
    [Fact]
    public async Task GetFacts_WhenTheReinstatementCannotBeReadNow_AnswersAsAFailedNeighbouringRead()
    {
        var neighbour = new IpFactsScenario();
        IpRenewalHistoryCases.Store(neighbour.World, IpRenewalHistoryCases.All.First(c => c.Rows(IpFactsScenario.Open).Any(r =>
            r.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("createdby")?.Id == IpRenewalHistoryCases.Person)), IpFactsScenario.Open);
        neighbour.World.UnreadableUsers.Add(IpRenewalHistoryCases.Person);
        var expected = await GetAsync(neighbour, neighbour.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read), IpFactsScenario.Open);

        var scenario = new IpFactsScenario();
        var record = IpReinstatementSamples.Record(IpReinstatementSamples.Facts(IpFactsScenario.Open, 4));
        record["modifiedby"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", Guid.NewGuid());
        IpReinstatementSamples.Store(scenario.World, record);
        var answer = await GetAsync(scenario, scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read), IpFactsScenario.Open);

        expected.Status.Should().Be(HttpStatusCode.InternalServerError, "the test's premise");
        WithoutItsId(answer.Body).Should().Be(WithoutItsId(expected.Body));
        (answer.Status, answer.ContentType).Should().Be((expected.Status, expected.ContentType));
        static string WithoutItsId(string body) => System.Text.RegularExpressions.Regex.Replace(body, "\"correlationId\":\"[^\"]*\"", "");
        answer.Body.Should().NotContain("reinstatement").And.NotContain(record.Id.ToString("D"));
    }

    /// <summary>Rules engine task 405ag, slice 6: a family that cannot be read now is a failed read for a caller who may read it, and the uniform 404 for one who may not.</summary>
    [Fact]
    public async Task GetFacts_WhenTheFamilyCannotBeReadNow_IsAFailedRead_AndTheUniform404ForACallerWhoMayNotReadTheFamily()
    {
        var deniedScenario = new IpFactsScenario();
        var denied = await GetAsync(deniedScenario, deniedScenario.Outsider(), IpFactsScenario.Walled);
        var scenario = new IpFactsScenario();
        scenario.World.Remove("sprk_ipfamily", IpFactsScenario.FamilyId);

        var allowed = await GetAsync(scenario, scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read), IpFactsScenario.Open);
        var refused = await GetAsync(scenario, scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read)
            .AnswerAppOnly(IpFactsScenario.CallerSystemUser, "sprk_ipfamilies", IpFactsScenario.FamilyId, AccessRights.None), IpFactsScenario.Open);

        allowed.Status.Should().Be(HttpStatusCode.InternalServerError);
        allowed.Body.Should().NotContain(IpFactsScenario.FamilyId.ToString("D"));
        (refused.Status, refused.Body).Should().Be((HttpStatusCode.NotFound, denied.Body));
    }

    /// <summary>Rules engine task 405ag, slice 6: the 500 of a family that cannot be read holds no message of the fault and no id of the family, and is not cached.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetFacts_WhenTheFamilyCannotBeReadNow_TheAnswerHoldsNoMessageAndNoFamily_AndIsNotCached(bool faults)
    {
        const string Message = "the family store said no";
        var scenario = new IpFactsScenario();
        scenario.World.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipfamily"), It.IsAny<CancellationToken>()))
            .Returns(() => faults ? Task.FromException<EntityCollection>(new TimeoutException(Message)) : Task.FromResult(new EntityCollection()));

        var response = await ClientFor(scenario, scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read))
            .GetAsync($"/api/ip/rights/{IpFactsScenario.Open:D}/facts");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("server_error").And.NotContain(Message).And.NotContain(nameof(TimeoutException)).And.NotContain(new IpFamilyUnreadException().Message);
        body.Should().NotContainEquivalentOf(IpFactsScenario.FamilyId.ToString("D")).And.NotContainEquivalentOf(IpFactsScenario.FamilyId.ToString("N"));
    }

    /// <summary>
    /// Contract 1.11.0: a fault while a filing date's parent is read answers as the same fault of any other read of the document, body and all: nothing says which row, or that there is one.
    /// </summary>
    [Fact]
    public async Task GetFacts_WhenAFilingDatesParentCannotBeReadNow_AnswersAsAnyFailedRead_AndSaysNothingOfThatParent()
    {
        var other = new IpFactsScenario();
        other.World.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipownership"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("the ownership rows"));
        var expected = await GetAsync(other, other.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read), IpFactsScenario.Open);

        var pct = Guid.NewGuid();
        var scenario = new IpFactsScenario();
        scenario.World.Row("sprk_ipright", IpFactsScenario.ReadableTarget)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", pct);
        scenario.World.Entities.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright" && q.Criteria.Conditions.Any(c => c.Values.Contains(pct))), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException($"the PCT application {pct:D}"));
        var probe = scenario.Insider().Answer(Set, IpFactsScenario.Open, AccessRights.Read).AnswerAppOnly(IpFactsScenario.CallerSystemUser, Set, pct, AccessRights.Read);

        var answer = await GetAsync(scenario, probe, IpFactsScenario.Open);

        expected.Status.Should().Be(HttpStatusCode.InternalServerError, "the test's premise");
        (answer.Status, answer.ContentType, WithoutItsId(answer.Body)).Should().Be((expected.Status, expected.ContentType, WithoutItsId(expected.Body)));
        answer.Body.Should().NotContain(pct.ToString("D")).And.NotContain("PCT");
        static string WithoutItsId(string body) => System.Text.RegularExpressions.Regex.Replace(body, "\"correlationId\":\"[^\"]*\"", "");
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

    /// <summary>One request for <paramref name="rightId"/>: its status, content type and body with the per-request trace ids removed (the only part that may differ).</summary>
    private async Task<(HttpStatusCode Status, string? ContentType, string Body)> GetAsync(IpFactsScenario scenario, CallerRecordAccessProbeDouble probe, Guid rightId)
    {
        var response = await ClientFor(scenario, probe).GetAsync($"/api/ip/rights/{rightId:D}/facts");
        var node = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        node.Remove("traceId");
        node.Remove("correlationId");
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, node.ToJsonString());
    }

    private HttpClient ClientFor(IpFactsScenario scenario, CallerRecordAccessProbeDouble probe)
    {
        _factory.ProbeSlot.Set(probe);
        _factory.AppSlot.Set(scenario.World.Entities.Object);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return client;
    }
}
