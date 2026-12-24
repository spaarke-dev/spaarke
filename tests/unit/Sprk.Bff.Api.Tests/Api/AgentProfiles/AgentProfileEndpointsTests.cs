using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Core.Auth;
using AccessRights = Spaarke.Dataverse.AccessRights;
using Sprk.Bff.Api.Api.AgentProfiles;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.AgentProfiles;

/// <summary>
/// The profile page's routes (specialist-legal-agents-contracts-r2 task 030; spec FR-15, FR-26; uac-r2 CR2-AGENTPROFILE). The REAL endpoint group,
/// writer, resolver, store and compiler run on a TestServer over the in-memory Dataverse; only the caller's matter rights (the OBO probe) and the
/// caller's identity are doubles. In scope: every route needs a sign-in; the matter routes fail closed (no Read is the uniform 404 and reaches no
/// handler, Read without Write is a 403 on a write); a put, rollback and import answer with the new version; each refusal is a ProblemDetails with a
/// stable errorCode and correlationId; GET returns the compiled profile, each layer with its diff against the firm layer, and the versions; no
/// route assigns a row or sets an owner; another user's version is the same 404 as an unknown one. Data is synthetic.
/// </summary>
public sealed class AgentProfileEndpointsTests
{
    private const string Profile = "## House positions\n\n- nda.term: One year from disclosure.\n";

    private static string PersonBody(string tools = "\"review_nda\"") =>
        "{\"layer\":{\"layer\":\"person\",\"allowedTools\":[" + tools + "],\"positions\":[{\"topicId\":\"nda.term\",\"onBehalfOf\":\"mutual\",\"text\":\"One year.\",\"source\":\"person\"}]}}";

    private static string MatterBody() =>
        "{\"layer\":{\"layer\":\"matter\",\"positions\":[{\"topicId\":\"nda.term\",\"onBehalfOf\":\"mutual\",\"text\":\"Matter term.\",\"source\":\"matter\"}]}}";

    // ---- auth ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("GET", "/api/agent-profile")]
    [InlineData("PUT", "/api/agent-profile/person")]
    [InlineData("POST", "/api/agent-profile/person/rollback")]
    [InlineData("POST", "/api/agent-profile/person/import")]
    [InlineData("GET", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001")]
    [InlineData("PUT", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001")]
    [InlineData("POST", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001/rollback")]
    public async Task EveryRoute_WithoutASignIn_Is401_AndReachesNothing(string method, string path)
    {
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync(method, path, oid: null, body: "{}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        host.Rig.Data.Queries.Should().Be(0);
        host.Probe.Asked.Should().BeEmpty();
    }

    // ---- internal users only (uac-r2 F1) -------------------------------------------------------------------------------------------------

    /// <summary>A body each route accepts past its own shape checks, so a refusal can only be the caller's.</summary>
    private static string ValidBodyFor(string method, string path) =>
        method == "GET" ? string.Empty
        : path.EndsWith("/rollback", StringComparison.Ordinal) ? "{\"versionId\":\"" + Guid.NewGuid() + "\"}"
        : path.EndsWith("/import", StringComparison.Ordinal) ? new JsonObject { ["markdown"] = Profile, ["side"] = "mutual" }.ToJsonString()
        : path.Contains("/matter/", StringComparison.Ordinal) ? MatterBody()
        : PersonBody();

    [Theory]
    [InlineData("GET", "/api/agent-profile")]
    [InlineData("PUT", "/api/agent-profile/person")]
    [InlineData("POST", "/api/agent-profile/person/rollback")]
    [InlineData("POST", "/api/agent-profile/person/import")]
    [InlineData("GET", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001")]
    [InlineData("PUT", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001")]
    [InlineData("POST", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001/rollback")]
    public async Task EveryRoute_ForACallerFlaggedExternal_Is403CallerExternal_AndReadsAndWritesNoProfileRow(string method, string path)
    {
        await using var host = await Host.StartAsync();
        host.Rig.Identity.External.Add(AgentProfileTestData.CallerAUser);

        var response = await host.SendAsync(method, path, AgentProfileTestData.CallerAOid, ValidBodyFor(method, path));
        var json = await Json(response);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, json.ToJsonString());
        json["errorCode"]!.GetValue<string>().Should().Be(AgentProfileResolutionCodes.CallerExternal);
        json["correlationId"]!.GetValue<string>().Should().NotBeNullOrEmpty();
        json.ToJsonString().Should().NotContain("Two years from disclosure.", "no firm position reaches an external caller");
        host.Rig.Data.Queries.Should().Be(0, "the caller is refused before any profile row is read");
        host.Rig.Data.Transactions.Should().BeEmpty("no Person or Matter row is created or changed");
    }

    [Theory]
    [InlineData("GET", "/api/agent-profile")]
    [InlineData("PUT", "/api/agent-profile/person")]
    [InlineData("POST", "/api/agent-profile/person/rollback")]
    [InlineData("POST", "/api/agent-profile/person/import")]
    [InlineData("GET", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001")]
    [InlineData("PUT", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001")]
    [InlineData("POST", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001/rollback")]
    public async Task EveryRoute_WhenTheCallersExternalityCannotBeRead_Is503ProfileUnavailable_AndWritesNothing(string method, string path)
    {
        await using var host = await Host.StartAsync();
        host.Rig.Identity.ExternalityFault = new InvalidOperationException("Dataverse unavailable (test).");

        var response = await host.SendAsync(method, path, AgentProfileTestData.CallerAOid, ValidBodyFor(method, path));
        var json = await Json(response);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, json.ToJsonString());
        json["errorCode"]!.GetValue<string>().Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
        host.Rig.Data.Transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData("GET", "/api/agent-profile", false)]
    [InlineData("PUT", "/api/agent-profile/person", false)]
    [InlineData("POST", "/api/agent-profile/person/import", false)]
    [InlineData("GET", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001", false)]
    [InlineData("PUT", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001", false)]
    [InlineData("GET", "/api/agent-profile", true)]
    [InlineData("PUT", "/api/agent-profile/person", true)]
    [InlineData("POST", "/api/agent-profile/person/import", true)]
    [InlineData("GET", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001", true)]
    [InlineData("PUT", "/api/agent-profile/matter/31000000-0000-4000-8000-000000000001", true)]
    public async Task Routes_ForACallerNotFlaggedExternal_AreAdmittedAsBefore(string method, string path, bool guestUpn)
    {
        // Must not fire: a flag stored false (the default here), and a Model-1 B2B guest whose UPN carries #EXT# but whose flag is not set.
        await using var host = await Host.StartAsync();
        host.Rig.Identity.External.Add(AgentProfileTestData.CallerBUser); // another user's flag never reaches A

        var response = await host.SendAsync(
            method, path, AgentProfileTestData.CallerAOid, ValidBodyFor(method, path),
            upn: guestUpn ? "alpha_partner.example#EXT#@firm.onmicrosoft.example" : null);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        host.Rig.Identity.ExternalityReads.Should().BeGreaterThan(0, "the caller was classified, then admitted");
    }

    [Theory]
    [InlineData("/api/agent-profile/person/rollback")]
    [InlineData("/api/agent-profile/matter/31000000-0000-4000-8000-000000000001/rollback")]
    public async Task Rollback_ForACallerNotFlaggedExternal_ReachesTheVersionCheck(string path)
    {
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync("POST", path, AgentProfileTestData.CallerAOid, ValidBodyFor("POST", path));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, "admitted: an unknown version is the writer's VERSION_NOT_FOUND, not a caller refusal");
        (await Json(response))["errorCode"]!.GetValue<string>().Should().Be(AgentProfileWriteCodes.VersionNotFound);
    }

    // ---- matter access (must fire) -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("GET", "/api/agent-profile/matter/", "")]
    [InlineData("PUT", "/api/agent-profile/matter/", "")]
    [InlineData("POST", "/api/agent-profile/matter/", "/rollback")]
    public async Task MatterRoutes_ForACallerWithNoAccessToTheMatter_AreTheUniform404_AndWriteNothing(string method, string prefix, string suffix)
    {
        await using var host = await Host.StartAsync();
        host.Probe.Rights = AccessRights.None;

        var response = await host.SendAsync(method, prefix + AgentProfileTestData.MatterOne + suffix, AgentProfileTestData.CallerAOid, MatterBody());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(response))["reasonCode"]!.GetValue<string>().Should().Be("sdap.access.deny.record_unavailable");
        host.Rig.Data.Transactions.Should().BeEmpty();
        host.Rig.Data.Queries.Should().Be(0, "the handler was never reached");
    }

    [Theory]
    [InlineData("PUT", "")]
    [InlineData("POST", "/rollback")]
    public async Task MatterWrites_ForACallerWhoCanReadButNotWrite_Are403(string method, string suffix)
    {
        await using var host = await Host.StartAsync();
        host.Probe.Rights = AccessRights.Read;

        var response = await host.SendAsync(
            method, "/api/agent-profile/matter/" + AgentProfileTestData.MatterOne + suffix, AgentProfileTestData.CallerAOid, MatterBody());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Rig.Data.Transactions.Should().BeEmpty();
        host.Rig.Data.Queries.Should().Be(0);
    }

    [Fact]
    public async Task MatterView_ForACallerWhoCanRead_ReturnsTheMatterLayer_AndAWriterWritesIt()
    {
        await using var host = await Host.StartAsync();
        host.Probe.Rights = AccessRights.Read | AccessRights.Write;

        var put = await host.SendAsync("PUT", "/api/agent-profile/matter/" + AgentProfileTestData.MatterOne, AgentProfileTestData.CallerAOid, MatterBody());
        var view = await host.SendAsync("GET", "/api/agent-profile/matter/" + AgentProfileTestData.MatterOne, AgentProfileTestData.CallerAOid);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        host.Probe.Asked.Should().OnlyContain(a => a.Set == "sprk_matters" && a.Id == AgentProfileTestData.MatterOne);
        var layers = (await Json(view))["layers"]!.AsArray().Select(l => l!["layer"]!.GetValue<string>()).ToList();
        layers.Should().Equal("firm", "matter");
        var editable = (await Json(view))["editable"]!.AsArray().Select(l => l!["layer"]!.GetValue<string>());
        editable.Should().Equal("person", "matter");
    }

    [Fact]
    public async Task MatterView_IsEditableOnlyWithWriteOnTheMatter()
    {
        await using var host = await Host.StartAsync();
        var matterPath = "/api/agent-profile/matter/" + AgentProfileTestData.MatterOne;
        host.Probe.Rights = AccessRights.Read | AccessRights.Write;
        await host.SendAsync("PUT", matterPath, AgentProfileTestData.CallerAOid, MatterBody());

        host.Probe.Rights = AccessRights.Read;
        var readOnly = await Json(await host.SendAsync("GET", matterPath, AgentProfileTestData.CallerAOid));
        host.Probe.Rights = AccessRights.Read | AccessRights.Write;
        var writable = await Json(await host.SendAsync("GET", matterPath, AgentProfileTestData.CallerBOid));

        EditableFlags(readOnly).Should().Equal(("firm", false), ("matter", false));
        readOnly["editable"]!.AsArray().Single(l => l!["layer"]!.GetValue<string>() == "matter")!["editable"]!.GetValue<bool>().Should().BeFalse();
        readOnly["editable"]!.AsArray().Single(l => l!["layer"]!.GetValue<string>() == "person")!["editable"]!.GetValue<bool>().Should().BeTrue();
        EditableFlags(writable).Should().Equal(("firm", false), ("matter", true));
        writable["editable"]!.AsArray().Single(l => l!["layer"]!.GetValue<string>() == "matter")!["editable"]!.GetValue<bool>().Should().BeTrue();
    }

    private static IEnumerable<(string Layer, bool Editable)> EditableFlags(JsonNode view) =>
        view["layers"]!.AsArray().Select(l => (l!["layer"]!.GetValue<string>(), l["editable"]!.GetValue<bool>()));

    // ---- reads --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_ReturnsTheCompiledProfile_EachLayerWithItsDiffAgainstTheFirm_AndTheVersions()
    {
        await using var host = await Host.StartAsync();
        host.Rig.AddPerson(
            AgentProfileTestData.CallerAUser,
            AgentProfileTestData.Layer(ProfileLayerKind.Person, AgentProfileTestData.Position("nda.term", "Mine.", "person"), AgentProfileTestData.Position("nda.new", "New.", "person")) with
            {
                AllowedTools = ["review_nda"],
            });

        var response = await host.SendAsync("GET", "/api/agent-profile", AgentProfileTestData.CallerAOid);
        var json = await Json(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        json["compiled"]!["allowedTools"]!.AsArray().Select(t => t!.GetValue<string>()).Should().Equal("review_nda");
        json["compiled"]!["versionHash"]!.GetValue<string>().Should().StartWith("sha256:");
        var layers = json["layers"]!.AsArray();
        layers[0]!["editable"]!.GetValue<bool>().Should().BeFalse("the firm layer is read-only");
        layers[0]!["diffFromFirm"].Should().BeNull();
        layers[1]!["editable"]!.GetValue<bool>().Should().BeTrue();
        var diff = layers[1]!["diffFromFirm"]!;
        diff["positions"]!.AsArray().Select(p => p!["change"]!.GetValue<string>()).Should().Equal("overrides-firm", "added");
        diff["tools"]!["removedFromFirm"]!.AsArray().Select(t => t!.GetValue<string>()).Should().Equal("export_playbook", "review_contract");
        json["editable"]![0]!["versions"]!.AsArray().Should().ContainSingle();
    }

    [Fact]
    public async Task Get_ForAnUnknownCaller_IsACodedRefusal_NotADefaultProfile()
    {
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync("GET", "/api/agent-profile", AgentProfileTestData.UnknownOid);
        var json = await Json(response);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        json["errorCode"]!.GetValue<string>().Should().Be(AgentProfileResolutionCodes.CallerUnresolved);
        json["correlationId"]!.GetValue<string>().Should().NotBeNullOrEmpty();
    }

    // ---- put, rollback, import ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Put_WritesANewVersion_AndAnswersWithTheCompiledProfile()
    {
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync("PUT", "/api/agent-profile/person", AgentProfileTestData.CallerAOid, PersonBody());
        var json = await Json(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK, json.ToJsonString());
        json["versionNumber"]!.GetValue<int>().Should().Be(1);
        json["compiled"]!["allowedTools"]!.AsArray().Should().ContainSingle();
        host.Rig.Data.Transactions.Should().ContainSingle();
    }

    [Fact]
    public async Task Put_ALoosening_Is422WithTheRatchetCodeAndTheViolations_AndWritesNothing()
    {
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync("PUT", "/api/agent-profile/person", AgentProfileTestData.CallerAOid, PersonBody("\"review_nda\",\"delete_everything\""));
        var json = await Json(response);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        json["errorCode"]!.GetValue<string>().Should().Be(AgentProfileWriteCodes.RatchetRefused);
        json["violations"]!.AsArray().Select(v => v!["kind"]!.GetValue<string>()).Should().Contain("ToolsWidened");
        json["correlationId"]!.GetValue<string>().Should().NotBeNullOrEmpty();
        host.Rig.Data.Transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData("not json", "SCHEMA_INVALID", 400)]
    [InlineData("{}", "SCHEMA_INVALID", 400)]
    [InlineData("{\"layer\":{\"layer\":\"person\",\"positions\":[],\"bogus\":true}}", "SCHEMA_INVALID", 400)]
    [InlineData("{\"layer\":{\"layer\":\"firm\",\"positions\":[]}}", "LAYER_MISMATCH", 400)]
    public async Task Put_AnInvalidBody_IsACodedRefusal(string body, string code, int status)
    {
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync("PUT", "/api/agent-profile/person", AgentProfileTestData.CallerAOid, body);

        ((int)response.StatusCode).Should().Be(status);
        (await Json(response))["errorCode"]!.GetValue<string>().Should().Be(code);
        host.Rig.Data.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task Put_ABodyOverTheCap_Is413()
    {
        await using var host = await Host.StartAsync();

        var response = await host.SendAsync("PUT", "/api/agent-profile/person", AgentProfileTestData.CallerAOid, new string('x', AgentProfileEndpoints.MaxBodyBytes + 1));

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await Json(response))["errorCode"]!.GetValue<string>().Should().Be("BODY_TOO_LARGE");
    }

    [Fact]
    public async Task Rollback_RestoresTheEarlierProfile_AsANewVersion_AndAnUnknownVersionIs404()
    {
        await using var host = await Host.StartAsync();
        var first = await Json(await host.SendAsync("PUT", "/api/agent-profile/person", AgentProfileTestData.CallerAOid, PersonBody()));
        await host.SendAsync("PUT", "/api/agent-profile/person", AgentProfileTestData.CallerAOid, PersonBody("\"review_contract\""));

        var back = await host.SendAsync(
            "POST", "/api/agent-profile/person/rollback", AgentProfileTestData.CallerAOid, "{\"versionId\":\"" + first["versionId"]!.GetValue<string>() + "\"}");
        var backJson = await Json(back);
        var unknown = await host.SendAsync(
            "POST", "/api/agent-profile/person/rollback", AgentProfileTestData.CallerAOid, "{\"versionId\":\"" + Guid.NewGuid() + "\"}");
        var malformed = await host.SendAsync("POST", "/api/agent-profile/person/rollback", AgentProfileTestData.CallerAOid, "{\"versionId\":\"x\"}");

        back.StatusCode.Should().Be(HttpStatusCode.OK, backJson.ToJsonString());
        backJson["versionNumber"]!.GetValue<int>().Should().Be(3);
        backJson["compiled"]!["versionHash"]!.GetValue<string>().Should().Be(first["compiled"]!["versionHash"]!.GetValue<string>());
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(unknown))["errorCode"]!.GetValue<string>().Should().Be(AgentProfileWriteCodes.VersionNotFound);
        malformed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Rollback_ToAnotherUsersVersion_IsTheSame404AsAnUnknownVersion()
    {
        await using var host = await Host.StartAsync();
        var theirs = await Json(await host.SendAsync("PUT", "/api/agent-profile/person", AgentProfileTestData.CallerBOid, PersonBody()));
        await host.SendAsync("PUT", "/api/agent-profile/person", AgentProfileTestData.CallerAOid, PersonBody());

        var response = await host.SendAsync(
            "POST", "/api/agent-profile/person/rollback", AgentProfileTestData.CallerAOid, "{\"versionId\":\"" + theirs["versionId"]!.GetValue<string>() + "\"}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(response))["errorCode"]!.GetValue<string>().Should().Be(AgentProfileWriteCodes.VersionNotFound);
    }

    [Fact]
    public async Task Import_WritesAPersonVersion_AndReportsWhatItRead()
    {
        await using var host = await Host.StartAsync();
        var body = new JsonObject { ["markdown"] = Profile + "- xyz.other: Unknown practice.\n", ["side"] = "mutual" }.ToJsonString();

        var response = await host.SendAsync("POST", "/api/agent-profile/person/import", AgentProfileTestData.CallerAOid, body);
        var json = await Json(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK, json.ToJsonString());
        json["import"]!["positionsRead"]!.GetValue<int>().Should().Be(1);
        json["import"]!["unmappedCount"]!.GetValue<int>().Should().Be(1);
        json["versionNumber"]!.GetValue<int>().Should().Be(1);
    }

    [Fact]
    public async Task Import_WithoutTheSection_IsACodedRefusal()
    {
        await using var host = await Host.StartAsync();
        var body = new JsonObject { ["markdown"] = "# nothing", ["side"] = "mutual" }.ToJsonString();

        var response = await host.SendAsync("POST", "/api/agent-profile/person/import", AgentProfileTestData.CallerAOid, body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Json(response))["errorCode"]!.GetValue<string>().Should().Be(AgentProfileWriteCodes.ImportInvalid);
    }

    // ---- no assignment, no owner ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task NoRoute_AssignsARow_OrSetsAnOwner_OrALink()
    {
        await using var host = await Host.StartAsync();
        host.Probe.Rights = AccessRights.Read | AccessRights.Write;
        await host.SendAsync("PUT", "/api/agent-profile/person", AgentProfileTestData.CallerAOid, PersonBody());
        await host.SendAsync("PUT", "/api/agent-profile/matter/" + AgentProfileTestData.MatterOne, AgentProfileTestData.CallerAOid, MatterBody());
        await host.SendAsync("POST", "/api/agent-profile/person/import", AgentProfileTestData.CallerAOid, new JsonObject { ["markdown"] = Profile, ["side"] = "mutual" }.ToJsonString());

        var requests = host.Rig.Data.Transactions.SelectMany(t => t).ToList();

        requests.Should().HaveCountGreaterThan(3);
        requests.Should().NotContain(r => r is AssignRequest || r is GrantAccessRequest || r is ModifyAccessRequest || r is SetStateRequest || r is DeleteRequest);
        requests.OfType<CreateRequest>().Select(c => c.Target).Should().OnlyContain(e =>
            !e.Contains("ownerid") && !e.Contains("sprk_roleprofile") && !e.Contains("sprk_practicekey"));
        host.Rig.Data.Transactions.SelectMany(t => t).OfType<UpdateRequest>().Select(u => u.Target.LogicalName).Should().OnlyContain(n => n == "sprk_agentprofile");
    }

    // ---- host ---------------------------------------------------------------------------------------------------------------------------

    private static async Task<JsonNode> Json(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    private sealed class RightsProbe() : CallerRecordAccessProbe(
        new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public AccessRights Rights { get; set; } = AccessRights.Read | AccessRights.Write;

        public List<(string Set, Guid Id)> Asked { get; } = [];

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Asked.Add((entitySet, recordId));
            return Task.FromResult(Rights);
        }
    }

    private sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "AgentProfileTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Oid", out var oid))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim> { new("oid", oid.ToString()), new("tid", AgentProfileTestData.TenantId) };
            if (Request.Headers.TryGetValue("X-Test-Upn", out var upn))
            {
                claims.Add(new Claim("upn", upn.ToString()));
            }

            var identity = new ClaimsIdentity(claims, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    private sealed class Host : IAsyncDisposable
    {
        private WebApplication _app = null!;
        private HttpClient _client = null!;

        public AgentProfileTestRig Rig { get; } = new();

        public RightsProbe Probe { get; } = new();

        public static async Task<Host> StartAsync()
        {
            var host = new Host();
            host.Rig.AddFirm();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddRateLimiter(_ => { });
            builder.Services.AddSingleton<CallerRecordAccessProbe>(host.Probe);
            builder.Services.AddSingleton(host.Rig.Data.Service);
            builder.Services.AddSingleton(host.Rig.Cache);
            builder.Services.AddSingleton<ISystemUserIdentityResolver>(host.Rig.Identity);
            builder.Services.AddScoped<ICallerSystemUserResolver>(
                sp => new CallerSystemUserResolver(host.Rig.Identity, NullLogger<CallerSystemUserResolver>.Instance));
            builder.Services.AddSingleton<AgentProfileCompiler>();
            builder.Services.AddSingleton(sp => new AgentProfileStore(host.Rig.Data.Service, NullLogger<AgentProfileStore>.Instance));
            builder.Services.AddScoped<AgentProfileResolver>();
            builder.Services.AddScoped<AgentProfileWriter>();
            builder.WebHost.UseTestServer();

            host._app = builder.Build();
            host._app.UseRouting();
            host._app.UseAuthentication();
            host._app.UseAuthorization();
            host._app.MapAgentProfileEndpoints();
            await host._app.StartAsync();
            host._client = host._app.GetTestClient();
            return host;
        }

        public Task<HttpResponseMessage> SendAsync(string method, string path, Guid? oid = null, string? body = null, string? upn = null)
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (oid is { } id)
            {
                request.Headers.Add("X-Test-Oid", id.ToString("D"));
                if (upn is not null)
                {
                    request.Headers.Add("X-Test-Upn", upn);
                }

                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
            }

            if (body is not null && method != "GET")
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            return _client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            _client?.Dispose();
            if (_app is not null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
        }
    }

}
