using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Timeline;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 420 (ADR-008, ADR-003, ADR-019, uac-r2): <c>GET /api/rules/rights/{id}/timeline</c> and
/// <c>GET /api/rules/families/{id}/timeline</c> over the real <see cref="RulesEndpoints.MapRulesEndpoints"/> and the real
/// <see cref="TimelineService"/> (committed release, golden-style fact fixtures, a fake of the caller's Dataverse client). The right is read AS THE CALLER,
/// so the checks are: anonymous is 401; a right the caller cannot read is the uniform 404 byte for byte like an absent one, with nothing read behind it;
/// the caller's own Dataverse refusals are 403 with a stable code; and no route writes.
/// </summary>
public sealed class TimelineAuthTests : IAsyncLifetime
{
    private static readonly Guid Right = Guid.Parse("5b1c2d3e-0000-4000-8000-000000000901");

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private TimelineHarness _harness = null!;
    private GrantedPatentFixtures _fixtures = null!;

    private bool FactsUnreadable { get; set; }

    private bool ServiceBuildFails { get; set; }

    /// <summary>Who the caller is: internal, flagged external, a contact (no systemuser), or a lookup that faults.</summary>
    private string Caller { get; set; } = "internal";

    private static readonly Guid Person = Guid.Parse("a1c70000-0000-4000-8000-000000000420");

    public Task InitializeAsync() => InitializeCoreAsync();

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        _fixtures?.Dispose();
    }

    private async Task InitializeCoreAsync()
    {
        _fixtures = new GrantedPatentFixtures((Right, "2026-06-01"));
        _harness = await TimelineHarness.CreateAsync();
        _harness.Inner = new GatedFacts(this, _fixtures.Reader);
        _harness.User.OnGet = _ =>
        {
            return UserClientFake.Page([TimelineHarness.Action(Right, Guid.NewGuid(), GrantedPatentFixtures.GrantedCode, "2026-06-01")]);
        };

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = EventsAuthzTestAuthHandler.SchemeName;
                o.DefaultChallengeScheme = EventsAuthzTestAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, EventsAuthzTestAuthHandler>(EventsAuthzTestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();

        // The REAL module registrations (every area's services, so every area's routes map), with only what this test drives replaced.
        builder.Services.AddRulesModule();
        builder.Services.RemoveAll<ReleaseImporter>();
        builder.Services.AddSingleton(_harness.Rig.Store.Importer);
        builder.Services.RemoveAll<RuleStore>();
        builder.Services.AddSingleton(_harness.Rig.Store.Store);
        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns(() => Caller switch
            {
                "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                "fault" => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
                _ => Task.FromResult(CallerSystemUserResolution.Resolved(Person.ToString("D"))),
            });
        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(i => i.IsExternalAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync(() => Caller == "external");
        builder.Services.AddSingleton(callers.Object);
        builder.Services.AddSingleton(identities.Object);
        builder.Services.RemoveAll<TimelineService>();
        builder.Services.AddScoped(_ => ServiceBuildFails
            ? throw new InvalidOperationException("the fact source is not configured")
            : _harness.Service());

        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapRulesEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    private static string RightUrl(Guid id, bool? projected = null) => $"/api/rules/rights/{id:D}/timeline" + (projected is { } p ? $"?includeProjected={p.ToString().ToLowerInvariant()}" : string.Empty);

    private static string FamilyUrl(Guid id, bool? projected = null) => $"/api/rules/families/{id:D}/timeline" + (projected is { } p ? $"?includeProjected={p.ToString().ToLowerInvariant()}" : string.Empty);

    private async Task<HttpResponseMessage> GetAsync(string url, bool authenticated = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (authenticated)
        {
            request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
        }

        return await _client.SendAsync(request);
    }

    private void NothingRead()
    {
        _harness.Facts.Requests.Should().BeEmpty("the route answered before any fact was read");
        _harness.User.Gets.Should().BeEmpty("no event was read as anyone");
    }

    public static TheoryData<bool> Routes() => new() { false, true };

    private static string UrlOf(bool family, Guid id, bool? projected = null) => family ? FamilyUrl(id, projected) : RightUrl(id, projected);

    [Theory(DisplayName = "420 AC: an anonymous caller is 401 and nothing is read")]
    [MemberData(nameof(Routes))]
    public async Task Anonymous_Is401(bool family)
    {
        var response = await GetAsync(UrlOf(family, family ? GrantedPatentFixtures.FamilyId : Right), authenticated: false);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        NothingRead();
    }

    [Theory(DisplayName = "420 must-fire (uac-r2): a contact, an external caller, or a caller lookup that faults is 403 on both routes, and no fact or event is read")]
    [InlineData("contact", false)]
    [InlineData("contact", true)]
    [InlineData("external", false)]
    [InlineData("external", true)]
    [InlineData("fault", false)]
    [InlineData("fault", true)]
    public async Task NotAnInternalCaller_Is403_AndNothingIsRead(string caller, bool family)
    {
        Caller = caller;
        _harness.Families = new FamilySourceFake(FamilyMembersResult.Found([Right]));

        var response = await GetAsync(UrlOf(family, family ? GrantedPatentFixtures.FamilyId : Right, true));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        NothingRead();
        _harness.Families.Requests.Should().BeEmpty("the family source was not asked either");
    }

    [Theory(DisplayName = "420 must-not-fire: an internal caller passes the filter and reaches the timeline on both routes")]
    [MemberData(nameof(Routes))]
    public async Task InternalCaller_ProceedsToTheTimeline(bool family)
    {
        Caller = "internal";
        _harness.Families = new FamilySourceFake(FamilyMembersResult.Found([Right]));

        var response = await GetAsync(UrlOf(family, family ? GrantedPatentFixtures.FamilyId : Right, true));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _harness.Facts.Requests.Should().NotBeEmpty();
    }

    [Theory(DisplayName = "420 F1 (uac-r2 pass 1): the internal-caller refusal reads for a read route (\"use this feature\"), not \"make this change\"")]
    [InlineData("external", "Only internal users can use this feature.")]
    [InlineData("fault", "Whether you may use this feature could not be verified, so this operation is refused.")]
    public async Task InternalCallerRefusal_UsesFeatureWording(string caller, string detail)
    {
        Caller = caller;

        var response = await GetAsync(RightUrl(Right));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["detail"]!.GetValue<string>().Should().Be(detail);
    }

    [Fact(DisplayName = "420: a signed-in caller who can read the right gets the timeline (includeProjected off by default, on when asked)")]
    public async Task Right_ReadableByTheCaller_Is200()
    {
        var plain = await GetAsync(RightUrl(Right));
        var projected = await GetAsync(RightUrl(Right, true));

        plain.StatusCode.Should().Be(HttpStatusCode.OK);
        projected.StatusCode.Should().Be(HttpStatusCode.OK);
        var plainBody = JsonNode.Parse(await plain.Content.ReadAsStringAsync())!;
        var projectedBody = JsonNode.Parse(await projected.Content.ReadAsStringAsync())!;
        plainBody["includeProjected"]!.GetValue<bool>().Should().BeFalse();
        plainBody["entries"]!.AsArray().Should().ContainSingle();
        projectedBody["includeProjected"]!.GetValue<bool>().Should().BeTrue();
        projectedBody["entries"]!.AsArray().Select(e => e!["source"]!.GetValue<string>()).Should().Contain(["Actual", "Projected"]);
        projectedBody["diagnostics"]!.AsArray().Should().ContainSingle().Which!["code"]!.GetValue<string>().Should().Be("rules.timeline.caller_scoped_facts");
        plainBody["diagnostics"]!.AsArray().Should().BeEmpty();
        projectedBody["entries"]![1]!["projected"].Should().NotBeNull();
        _harness.Facts.Requests.Should().OnlyContain(r => r.Caller.Kind == FactCallerKind.User);
    }

    [Theory(DisplayName = "420 AC (uac-r2): a right or family the caller cannot read is the uniform 404, identical to an absent one, and nothing is read behind it")]
    [MemberData(nameof(Routes))]
    public async Task Unreadable_IsTheUniform404_SameAsAbsent(bool family)
    {
        FactsUnreadable = true;
        _harness.Families = new FamilySourceFake(FamilyMembersResult.Found([Right]));

        var unreadable = await GetAsync(UrlOf(family, family ? GrantedPatentFixtures.FamilyId : Right, true));
        var absent = await GetAsync(UrlOf(family, Guid.NewGuid(), true));

        unreadable.StatusCode.Should().Be(HttpStatusCode.NotFound);
        absent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Normalised(unreadable)).Should().Be(await Normalised(absent), "no byte tells a right the caller may not read from one that does not exist");
        _harness.User.Gets.Should().BeEmpty();
    }

    [Theory(DisplayName = "420: the caller's own Dataverse refusal is a 403 ProblemDetails with a stable errorCode, and not an empty timeline")]
    [InlineData(DataverseUserClientErrorCodes.AccessDenied, TimelineCodes.EventsForbidden)]
    [InlineData(DataverseUserClientErrorCodes.UserContextRequired, TimelineCodes.UserContextRequired)]
    public async Task DataverseRefusal_Is403(string clientCode, string errorCode)
    {
        _harness.User.OnGet = _ => DataverseUserResponse.Fail(403, clientCode, "x");

        var response = await GetAsync(RightUrl(Right));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(errorCode);
    }

    [Fact(DisplayName = "420: a family timeline needs a family source; with none it is a 503 with a stable code, and over 30 members a 422")]
    public async Task Family_WithoutSource_Is503_AndOversize_Is422()
    {
        var none = await GetAsync(FamilyUrl(GrantedPatentFixtures.FamilyId));
        _harness.Families = new FamilySourceFake(FamilyMembersResult.Found(Enumerable.Range(0, 31).Select(_ => Guid.NewGuid()).ToList()));
        var big = await GetAsync(FamilyUrl(GrantedPatentFixtures.FamilyId));

        none.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        JsonNode.Parse(await none.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(TimelineCodes.FamilyUnavailable);
        big.StatusCode.Should().Be((HttpStatusCode)422);
        JsonNode.Parse(await big.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(TimelineCodes.FamilyTooLarge);
    }

    [Fact(DisplayName = "420: a family the caller can read is a 200 with every member's entries merged")]
    public async Task Family_Readable_Is200()
    {
        _harness.Families = new FamilySourceFake(FamilyMembersResult.Found([Right]));

        var response = await GetAsync(FamilyUrl(GrantedPatentFixtures.FamilyId, true));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["members"]!.AsArray().Should().ContainSingle();
        body["entries"]!.AsArray().Should().HaveCountGreaterThan(1);
    }

    [Theory(DisplayName = "420: a service that cannot be built here (an unconfigured fact source) is a 503, not a 500")]
    [MemberData(nameof(Routes))]
    public async Task ServiceBuildFailure_Is503(bool family)
    {
        ServiceBuildFails = true;

        var response = await GetAsync(UrlOf(family, family ? GrantedPatentFixtures.FamilyId : Right));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(TimelineCodes.NotConfigured);
    }

    [Theory(DisplayName = "420: the timeline routes only read: any other verb is refused, and no write reaches the caller's Dataverse client")]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task OnlyGetIsMapped(string verb)
    {
        var request = new HttpRequestMessage(new HttpMethod(verb), RightUrl(Right));
        request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");

        var response = await _client.SendAsync(request);
        await GetAsync(RightUrl(Right, true));

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        _harness.User.Writes.Should().BeEmpty();
    }

    private static async Task<string> Normalised(HttpResponseMessage response)
    {
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        node.Remove("correlationId");
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private sealed class GatedFacts(TimelineAuthTests test, IFactResolver inner) : IFactResolver
    {
        public Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default) =>
            test.FactsUnreadable ? Task.FromResult(FactResolution.NotFound) : inner.ResolveAsync(request, cancellationToken);
    }
}
