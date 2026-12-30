using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 408 (ADR-008, ADR-003, ADR-019, uac-r2): <c>POST /api/rules/actions/{actionId}/preview</c> and <c>/commit</c>
/// behind the REAL route filter (<c>RecordRouteAccessAuthorizationFilter</c> "write" on <c>sprk_events({actionId})</c>) over the real
/// <see cref="RulesEndpoints.MapRulesEndpoints"/>. The caller's rights are a rights table behind the probe seam; the service is the real
/// <see cref="InteractiveRulesService"/> over the committed release, the golden facts and a recording executor, so "nothing was touched" is a count.
/// </summary>
public sealed class InteractiveAuthTests : IAsyncLifetime
{
    private static readonly Guid ActionId = EvaluationRig.ActionId;
    private static readonly DateTime BaseDate = new(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
    private const string Set = "sprk_events";

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private EvaluationRig _rig = null!;
    private Guid _rightId;

    private EventEndpointsAuthorizationContractTests.RecordingProbe Probe { get; } = new();

    private RecordingExecutor Executor { get; } = new();

    private List<FactRequest> FactRequests { get; } = [];

    private bool FactsUnreadable { get; set; }

    private bool ServiceBuildFails { get; set; }

    /// <summary>The test seam (review F1): the server "knows" the Action's right, so a commit reaches evaluation. Off = production (commit refused).</summary>
    private bool RightKnown { get; set; }

    /// <summary>Who the caller is (uac-r2 pre-master ruling): internal, flagged external, a contact (no systemuser), or a lookup that faults.</summary>
    private string Caller { get; set; } = "internal";

    /// <summary>The internal caller's systemuserid.</summary>
    private static readonly Guid Person = Guid.Parse("5b1c7a8e-2d4f-4e6a-9b3c-1f0e2d3c4b5a");

    /// <summary>The world whose service answers instead of the default one.</summary>
    private StatusPreviewWorld? Status { get; set; }

    /// <summary>How many times the internal-caller filter asked who the caller is.</summary>
    private int CallerLookups { get; set; }

    public Task InitializeAsync() => InitializeCoreAsync();

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    private async Task InitializeCoreAsync()
    {
        _rig = await EvaluationRig.CreateAsync();
        var found = await _rig.FindAsync(p => p.Intents.Count > 0);
        found.Should().NotBeNull();
        _rig.Rows.AddAction(ActionId, found!.Value.Trigger, BaseDate);
        _rightId = RulesFactTestSupport.RightIdOf(found.Value.Fixture);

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
        builder.Services.AddSingleton<CallerRecordAccessProbe>(Probe);

        // Review F1 (task 408/419): MapRulesEndpoints maps EVERY area's routes, and a handler parameter whose type is not a registered service is
        // inferred as a body, which fails the host at start. So the host is built from the REAL module registrations (every area's services, the
        // ones a later area adds included), and only what this test drives is replaced. A new area's routes cannot break this host again.
        builder.Services.AddRulesModule();
        builder.Services.RemoveAll<ReleaseImporter>();
        builder.Services.AddSingleton(_rig.Store.Importer);
        builder.Services.RemoveAll<RuleStore>();
        builder.Services.AddSingleton(_rig.Store.Store);
        // The internal-caller filter (RequireInternalCallerAsync, uac-r2 pre-master ruling): the one externality definition over these two seams.
        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                CallerLookups++;
                return Caller switch
                {
                    "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                    "fault" => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
                    _ => Task.FromResult(CallerSystemUserResolution.Resolved(Person.ToString("D"))),
                };
            });
        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(i => i.IsExternalAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync(() => Caller == "external");
        builder.Services.RemoveAll<ICallerSystemUserResolver>();
        builder.Services.AddSingleton(callers.Object);
        builder.Services.RemoveAll<ISystemUserIdentityResolver>();
        builder.Services.AddSingleton(identities.Object);
        builder.Services.RemoveAll<InteractiveRulesService>();
        builder.Services.AddScoped(_ => ServiceBuildFails
            ? throw new InvalidOperationException("the fact source is not configured")
            : Status?.Service() ?? new InteractiveRulesService(
                _rig.Rows.Service, new CountingFacts(this), _rig.Store.Store, Executor, _rig.Recorder, _rig.Time,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<InteractiveRulesService>.Instance)
            {
                RightSource = RightKnown ? (_, _, _) => Task.FromResult(ActionRightCheck.Matches) : InteractiveRulesService.NoActionRightSource,
            });

        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapRulesEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    private static string Url(Guid id, string verb) => $"/api/rules/actions/{id:D}/{verb}";

    private async Task<HttpResponseMessage> PostAsync(Guid id, string verb, object body, bool authenticated = true, bool withToken = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Url(id, verb)) { Content = JsonContent.Create(body) };
        if (authenticated)
        {
            request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
        }

        if (withToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        }

        return await _client.SendAsync(request);
    }

    /// <summary>The closure route's /close for the same caller (the closure routes' shared internal-caller filter answers before anything is bound or read).</summary>
    private async Task<HttpResponseMessage> PostCloseAsync(Guid taskId)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/rules/tasks/{taskId:D}/close")
        {
            Content = JsonContent.Create(new { outcome = "Completed", rightId = _rightId }),
        };
        request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        return await _client.SendAsync(request);
    }

    private object PreviewBody => new { rightId = _rightId };

    private object CommitBody(string hash, string? asOf = null) => new { rightId = _rightId, planHash = hash, asOfDate = asOf };

    public static TheoryData<string> Verbs() => new() { "preview", "commit" };

    private void NothingTouched()
    {
        FactRequests.Should().BeEmpty("the route filter answered before the service read any fact");
        Executor.Requests.Should().BeEmpty();
        _rig.Rows.Calls.Should().BeEmpty("no Action row was read or written");
    }

    [Theory(DisplayName = "408 AC5: an anonymous caller is 401 and nothing is read, evaluated or written")]
    [MemberData(nameof(Verbs))]
    public async Task Anonymous_Is401(string verb)
    {
        var response = await PostAsync(ActionId, verb, verb == "preview" ? PreviewBody : CommitBody("sha256:" + new string('a', 64)), authenticated: false);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Probe.RightsCalls.Should().BeEmpty();
        NothingTouched();
    }

    [Theory(DisplayName = "408 uac-r2 pre-master must-fire: a contact, an external caller or a caller lookup that faults is 403 internal_callers_only (as the closures) before the Action is asked about; nothing is read")]
    [InlineData("preview", "contact")]
    [InlineData("preview", "external")]
    [InlineData("preview", "fault")]
    [InlineData("commit", "contact")]
    [InlineData("commit", "external")]
    [InlineData("commit", "fault")]
    public async Task NotAnInternalCaller_Is403_BeforeAnythingIsRead(string verb, string caller)
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        RightKnown = true; // even with every later gate open, the filter answers first
        Caller = caller;

        var response = await PostAsync(ActionId, verb, verb == "preview" ? PreviewBody : CommitBody("sha256:" + new string('a', 64)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        if (caller == "fault")
        {
            problem["reasonCode"]!.GetValue<string>().Should().NotBe(RulesEndpoints.InternalCallersOnlyReasonCode, "a lookup fault is 'could not tell', refused as a system failure");
        }
        else
        {
            problem["reasonCode"]!.GetValue<string>().Should().Be(RulesEndpoints.InternalCallersOnlyReasonCode);
        }

        CallerLookups.Should().Be(1, "the filter's own lookup is the only read");
        Probe.RightsCalls.Should().BeEmpty("no record is asked about before the caller is known to be internal");
        NothingTouched();
        _rig.Rows.Runs.Should().BeEmpty();
    }

    [Theory(DisplayName = "408 uac-r2 pre-master (route pass K3): a contact or an external caller gets the SAME 403 status and body on preview and commit as on the closure route's /close (same caller, same shape)")]
    [InlineData("preview", "contact")]
    [InlineData("preview", "external")]
    [InlineData("commit", "contact")]
    [InlineData("commit", "external")]
    public async Task NotAnInternalCaller_GetsTheClosuresUniformRefusal(string verb, string caller)
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        Caller = caller;

        // The SAME caller on both routes: the interactive route and the closure route's /close (RulesClosuresEndpoints), both through the one shared
        // RequireInternalCallerAsync filter. The close is sent for the Action's own id so only the route differs.
        var interactive = await PostAsync(ActionId, verb, verb == "preview" ? PreviewBody : CommitBody("sha256:" + new string('a', 64)));
        var close = await PostCloseAsync(ActionId);

        interactive.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        close.StatusCode.Should().Be(interactive.StatusCode, "the same refusal status on both routes");
        close.Content.Headers.ContentType!.MediaType.Should().Be(interactive.Content.Headers.ContentType!.MediaType);
        var closureBody = await Normalised(close);
        closureBody.Should().Contain(RulesEndpoints.InternalCallersOnlyReasonCode, "the closure route's own refusal is the internal-callers-only one, so the comparison is not of two empty bodies");
        (await Normalised(interactive)).Should().Be(closureBody, "one refusal for an outsider, whichever rules route they ask");
        Probe.RightsCalls.Should().BeEmpty("neither route asked about a record");
        NothingTouched();
    }

    [Fact(DisplayName = "408 uac-r2 pre-master must-not-fire: an internal caller with Write passes the filter and previews (200)")]
    public async Task InternalCallerWithWrite_Proceeds()
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        Caller = "internal";

        var response = await PostAsync(ActionId, "preview", PreviewBody);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        CallerLookups.Should().Be(1);
        Probe.RightsCalls.Should().Contain((Set, ActionId, true), "the record filter runs after the internal-caller filter");
        FactRequests.Should().ContainSingle();
    }

    [Theory(DisplayName = "408 AC4: a caller with Read but not Write on the Action is 403 (ProblemDetails) and nothing is evaluated or written")]
    [MemberData(nameof(Verbs))]
    public async Task ReadWithoutWrite_Is403(string verb)
    {
        Probe.Grant(Set, ActionId, AccessRights.Read);

        var response = await PostAsync(ActionId, verb, verb == "preview" ? PreviewBody : CommitBody("sha256:" + new string('a', 64)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        NothingTouched();
    }

    [Theory(DisplayName = "408 AC6 (uac-r2): a caller with no Read on the Action gets the uniform 404, identical to an Action that does not exist")]
    [MemberData(nameof(Verbs))]
    public async Task NoRead_IsTheUniform404_SameAsAnAbsentAction(string verb)
    {
        var absent = Guid.NewGuid();
        var body = verb == "preview" ? PreviewBody : CommitBody("sha256:" + new string('a', 64));

        var denied = await PostAsync(ActionId, verb, body);
        var missing = await PostAsync(absent, verb, body);

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Normalised(denied)).Should().Be(await Normalised(missing), "no byte tells an Action the caller may not read from one that does not exist");
        NothingTouched();
    }

    [Theory(DisplayName = "408 (fail closed): a rights probe that faults denies with the uniform 404 and nothing is evaluated")]
    [MemberData(nameof(Verbs))]
    public async Task ProbeFault_FailsClosed(string verb)
    {
        Probe.ThrowOnEveryCall = new HttpRequestException("dataverse down");

        var response = await PostAsync(ActionId, verb, verb == "preview" ? PreviewBody : CommitBody("sha256:" + new string('a', 64)));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        NothingTouched();
    }

    [Fact(DisplayName = "408 (ADR-003): the rights are asked as the caller (their token) about sprk_events({actionId}), and never anything else")]
    public async Task TheCallersOwnRights_AreAskedAboutTheAction()
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);

        await PostAsync(ActionId, "preview", PreviewBody);

        Probe.RightsCalls.Should().Contain((Set, ActionId, true));
        Probe.RightsCalls.Should().OnlyContain(c => c.Set == Set && c.Id == ActionId && c.HasToken);
    }

    [Theory(DisplayName = "408 AC6 (uac-r2): a writable Action whose right the caller cannot read is the SAME uniform 404 as a denied Action, and nothing is executed")]
    [MemberData(nameof(Verbs))]
    public async Task UnreadableRight_IsTheUniform404(string verb)
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        FactsUnreadable = true;
        RightKnown = true; // the walled-right answer of a commit is reached only once the server knows the Action's right (option 1)
        var denied = await PostAsync(Guid.NewGuid(), verb, verb == "preview" ? PreviewBody : CommitBody("sha256:" + new string('a', 64)));

        var response = await PostAsync(ActionId, verb, verb == "preview" ? PreviewBody : CommitBody("sha256:" + new string('a', 64)));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Normalised(response)).Should().Be(await Normalised(denied));
        Executor.Requests.Should().BeEmpty();
        FactRequests.Should().ContainSingle("the facts were asked, as the caller, and not found");
    }

    [Fact(DisplayName = "408 AC1 + review F1 (option 2): a caller with Write previews (200); the commit of that plan is 503 commit_unavailable and nothing is executed or written")]
    public async Task Writer_Previews_AndTheCommitIsUnavailable()
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);

        var preview = await PostAsync(ActionId, "preview", PreviewBody);

        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        var plan = JsonNode.Parse(await preview.Content.ReadAsStringAsync())!.AsObject();
        var hash = plan["planHash"]!.GetValue<string>();
        plan["intents"]!.AsArray().Should().NotBeEmpty();
        plan["intents"]!.AsArray().Should().OnlyContain(i => i!["explanation"]!.GetValue<string>().Length > 0);
        Executor.Requests.Should().BeEmpty("a preview executes nothing");
        FactRequests.Should().ContainSingle().Which.Caller.Kind.Should().Be(FactCallerKind.User, "the facts are the caller's, never the background identity");

        var commit = await PostAsync(ActionId, "commit", CommitBody(hash, plan["asOfDate"]!.GetValue<string>()));

        commit.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        commit.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        JsonNode.Parse(await commit.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(InteractiveCodes.CommitUnavailable);
        Executor.Requests.Should().BeEmpty("nothing is executed");
        FactRequests.Should().ContainSingle("the refused commit reads no fact");
        _rig.Rows.Runs.Should().BeEmpty("no run is recorded");
    }

    [Theory(DisplayName = "408: the preview's explanation follows the caller's rights on the status columns")]
    [InlineData(StatusRights.MayRead, true)]
    [InlineData(StatusRights.MayNotRead, false)]
    [InlineData(StatusRights.NoGrants, false)]
    public async Task Preview_FollowsTheRightsOnTheStatusColumns(StatusRights rights, bool shown)
    {
        Status = await StatusPreviewWorld.CreateAsync();
        Status.Rights = rights;
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);

        var response = await PostAsync(ActionId, "preview", new { rightId = Status.RightId });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("asset.status.stageCode");
        body.Contains("ZZ_", StringComparison.Ordinal).Should().Be(shown);
        body.Contains("(value not shown)", StringComparison.Ordinal).Should().Be(!shown);
        Status.Asked.Should().Be(1);
    }

    [Fact(DisplayName = "408 review F1 (option 2): a caller without Write still gets the uniform 404 or 403 FIRST; only an authorized caller sees commit_unavailable")]
    public async Task CommitUnavailable_IsReachedOnlyAfterTheRouteFilter()
    {
        var body = CommitBody("sha256:" + new string('a', 64));

        var denied = await PostAsync(ActionId, "commit", body);
        Probe.Grant(Set, ActionId, AccessRights.Read);
        var forbidden = await PostAsync(ActionId, "commit", body);
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        var allowed = await PostAsync(ActionId, "commit", body);

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Normalised(denied)).Should().Be(await Normalised(await PostAsync(Guid.NewGuid(), "commit", body)), "the uniform 404, as for an absent Action");
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        allowed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        JsonNode.Parse(await allowed.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(InteractiveCodes.CommitUnavailable);
        Executor.Requests.Should().BeEmpty();
        FactRequests.Should().BeEmpty();
        _rig.Rows.Runs.Should().BeEmpty();
    }

    [Fact(DisplayName = "408 AC3: a commit with a stale hash is 409 ProblemDetails with a stable errorCode, and nothing is executed")]
    public async Task StaleHash_Is409ProblemDetails()
    {
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        RightKnown = true; // the stale check is reached only once the server knows the Action's right (option 1)

        var response = await PostAsync(ActionId, "commit", CommitBody("sha256:" + new string('0', 64)));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        problem["errorCode"]!.GetValue<string>().Should().Be(InteractiveCodes.StalePreview);
        Executor.Requests.Should().BeEmpty();
    }

    [Fact(DisplayName = "408: a body that is not a request is a 400 ProblemDetails AFTER the authorization filter (a denied caller never sees it)")]
    public async Task MalformedBody_Is400_OnlyForAnAuthorizedCaller()
    {
        var denied = await PostAsync(ActionId, "commit", new { rightId = Guid.Empty });
        denied.StatusCode.Should().Be(HttpStatusCode.NotFound, "no Read: the uniform 404 comes before any validation");

        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        var allowed = await PostAsync(ActionId, "commit", new { rightId = Guid.Empty });

        allowed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        JsonNode.Parse(await allowed.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(InteractiveCodes.InvalidRequest);
    }

    [Theory(DisplayName = "408: when the engine's services cannot be built here, an authorized caller gets 503 not_configured; a denied caller still gets 403/404, never a 500")]
    [MemberData(nameof(Verbs))]
    public async Task ServiceNotConfigured_Is503_ForAnAuthorizedCaller_AndNeverMasksADenial(string verb)
    {
        ServiceBuildFails = true;
        var body = verb == "preview" ? PreviewBody : CommitBody("sha256:" + new string('a', 64));

        var denied = await PostAsync(ActionId, verb, body);
        Probe.Grant(Set, ActionId, AccessRights.Read);
        var forbidden = await PostAsync(ActionId, verb, body);
        Probe.Grant(Set, ActionId, AccessRights.Read | AccessRights.Write);
        var allowed = await PostAsync(ActionId, verb, body);

        denied.StatusCode.Should().Be(HttpStatusCode.NotFound);
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        allowed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        JsonNode.Parse(await allowed.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be(InteractiveCodes.NotConfigured);
    }

    /// <summary>The body without the per-request ids, so two refusals can be compared byte for byte.</summary>
    private static async Task<string> Normalised(HttpResponseMessage response)
    {
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        node.Remove("correlationId");
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private sealed class CountingFacts(InteractiveAuthTests test) : IFactResolver
    {
        public async Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
        {
            test.FactRequests.Add(request);
            return test.FactsUnreadable ? FactResolution.NotFound : await test._rig.Facts.ResolveAsync(request, cancellationToken);
        }
    }
}
