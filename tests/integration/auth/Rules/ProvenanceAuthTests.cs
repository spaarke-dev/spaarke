using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Explanation;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Tests.Auth.SpeAdmin;
using Sprk.Bff.Api.Tests.Services.Rules.Provenance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 419: the provenance and by-version report routes behind a real host. The lookup, the store and the files are the
/// real classes over in-memory fakes (<see cref="ProvenanceWorld"/>); the caller's Dataverse security context is the <see cref="FakeUserClient"/>;
/// the caller's right to read a Task is a probe whose answers the test sets. Everything the routes refuse is proven to read nothing behind the gate.
/// </summary>
public sealed class ProvenanceHostFixture : AdminSurfaceHostFixture
{
    internal ProvenanceWorld World { get; private set; } = new();

    internal FakeUserClient User { get; private set; } = new();

    /// <summary>How many release-store calls the import itself made: a read behind a gate is any call after these.</summary>
    internal int StoreCallsAfterSetup { get; private set; }

    internal RightsProbe Probe { get; } = new();

    /// <summary>The internal caller's systemuserid (uac-r2 pre-master route pass K2: the provenance route is internal callers only).</summary>
    internal static readonly Guid InternalCaller = Guid.Parse("5b1c7a8e-2d4f-4e6a-9b3c-1f0e2d3c4b5a");

    /// <summary>Who the caller is: <c>internal</c>, <c>external</c> (flagged sprk_isexternal), <c>contact</c> (no systemuser) or <c>fault</c> (the lookup throws).</summary>
    internal string Caller { get; set; } = "internal";

    /// <summary>How many times the internal-caller filter asked who the caller is.</summary>
    internal int CallerLookups { get; private set; }

    /// <summary>The caller's role assignments (uac-r2 K4): by default the caller holds the Docketing administrator role directly.</summary>
    internal static readonly Guid DirectAdministratorUser = Guid.Parse("70000418-0000-4000-8000-0000000000c9");

    internal Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld Roles { get; private set; } = DirectAdministrator();

    private static Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld DirectAdministrator() =>
        new Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld()
            .Assign(DirectAdministratorUser, Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld.DocketingRootRole);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<Sprk.Bff.Api.Services.Rules.Store.RuleStore>();
            services.AddScoped(_ => World.Rig.Store);
            services.RemoveAll<ProvenanceService>();
            services.AddScoped(_ => World.Service());
            services.RemoveAll<ReportByVersionService>();
            services.AddScoped(_ => new ReportByVersionService(User, NullLogger<ReportByVersionService>.Instance));
            services.RemoveAll<CallerRecordAccessProbe>();
            services.AddSingleton<CallerRecordAccessProbe>(Probe);
            services.RemoveAll<DocketingAdminRoleGrant>();
            services.AddScoped(_ => Roles.Grant(() => DirectAdministratorUser));

            // The internal-caller filter (RequireInternalCallerAsync): the one externality definition over these two seams, answered from Caller.
            var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
            callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    CallerLookups++;
                    return Caller switch
                    {
                        "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                        "fault" => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
                        _ => Task.FromResult(CallerSystemUserResolution.Resolved(InternalCaller.ToString("D"))),
                    };
                });
            var identities = new Mock<ISystemUserIdentityResolver>();
            identities.Setup(i => i.IsExternalAsync(InternalCaller, It.IsAny<CancellationToken>())).ReturnsAsync(() => Caller == "external");
            services.RemoveAll<ICallerSystemUserResolver>();
            services.AddSingleton(callers.Object);
            services.RemoveAll<ISystemUserIdentityResolver>();
            services.AddSingleton(identities.Object);
        });
    }

    /// <summary>A fresh world with the committed release imported and one engine Task and one manual Task in it.</summary>
    internal async Task ResetRulesAsync()
    {
        World = new ProvenanceWorld();
        await World.ImportedAsync();
        World.AddEngineTask(ProvenanceWorld.EngineTaskId);
        World.AddManualTask(ProvenanceWorld.ManualTaskId);
        User = new FakeUserClient();
        StoreCallsAfterSetup = World.Rig.RuleSets.Calls.Count;
        Roles = DirectAdministrator();
        Probe.Reset();
        Caller = "internal";
        CallerLookups = 0;
        Reset();
    }

    /// <summary>Answers the caller's rights on a record from a table the test sets; anything not in it is no access (an absent record is the same).</summary>
    internal sealed class RightsProbe : CallerRecordAccessProbe
    {
        private readonly HashSet<Guid> _readable = [];

        public RightsProbe()
            : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
        {
        }

        public List<(string EntitySet, Guid RecordId)> Asked { get; } = [];

        public void CanRead(params Guid[] ids) => _readable.UnionWith(ids);

        /// <summary>The caller's answer on the docketing administrator privilege (task 418 marker on the report); held unless a test says otherwise.</summary>
        public CallerPrivilegeAnswer PrivilegeAnswer { get; set; } = CallerPrivilegeAnswer.Held;

        public List<string> PrivilegesAsked { get; } = [];

        public void Reset()
        {
            _readable.Clear();
            Asked.Clear();
            PrivilegeAnswer = CallerPrivilegeAnswer.Held;
            PrivilegesAsked.Clear();
        }

        public override Task<CallerPrivilegeAnswer> CallerPrivilegeAnswerAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default)
        {
            PrivilegesAsked.Add(privilegeName);
            return Task.FromResult(PrivilegeAnswer);
        }

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Asked.Add((entitySet, recordId));
            return Task.FromResult(_readable.Contains(recordId) ? AccessRights.Read : AccessRights.None);
        }
    }
}

public sealed class ProvenanceAuthTests : IClassFixture<ProvenanceHostFixture>
{
    private static readonly Guid WalledEngineTaskId = Guid.Parse("e0419000-0000-4000-8000-0000000000b1");

    private readonly ProvenanceHostFixture _fixture;

    public ProvenanceAuthTests(ProvenanceHostFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetRulesAsync().GetAwaiter().GetResult();
    }

    private static string ProvenanceUrl(Guid id) => $"/api/rules/tasks/{id}/provenance";

    private const string ReportUrl = "/api/rules/reports/by-version";

    private void NothingReadBehindTheGate()
    {
        _fixture.World.Reads.Should().BeEmpty("no Task row was read");
        _fixture.World.Rig.RuleSets.Calls.Should().HaveCount(_fixture.StoreCallsAfterSetup, "no release row was read");
        _fixture.User.Paths.Should().BeEmpty("nothing was read as the caller");
    }

    // ── 401: authentication ──

    [Theory(DisplayName = "AC 6: an anonymous caller is 401 on both routes, and nothing is probed or read")]
    [InlineData("provenance")]
    [InlineData("report")]
    public async Task Anonymous_IsUnauthorized(string route)
    {
        _fixture.Probe.CanRead(ProvenanceWorld.EngineTaskId);
        using var client = _fixture.CreateAnonymous();

        var response = await client.GetAsync(route == "report" ? ReportUrl : ProvenanceUrl(ProvenanceWorld.EngineTaskId));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _fixture.Probe.Asked.Should().BeEmpty();
        NothingReadBehindTheGate();
    }

    // ── 403: the report is administrators only ──

    [Fact(DisplayName = "AC 5: a non-admin caller (User role only) gets 403 on the report, and nothing is read as the caller")]
    public async Task Report_UserRole_IsForbidden()
    {
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.GetAsync(ReportUrl);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        NothingReadBehindTheGate();
    }

    [Fact(DisplayName = "Auth: a delegated caller with a scope but no app role is 403 on the report")]
    public async Task Report_DelegatedWithoutARole_IsForbidden()
    {
        using var client = _fixture.CreateCaller(scopes: "user_impersonation");

        (await client.GetAsync(ReportUrl)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        NothingReadBehindTheGate();
    }

    [Theory(DisplayName = "Auth (must-not-fire): Admin and SystemAdmin reach the report")]
    [InlineData("Admin")]
    [InlineData("SystemAdmin")]
    public async Task Report_Administrators_ReachTheHandler(string role)
    {
        _fixture.User.Add("US-PAT-OA-NONFINAL", "6", "docketing/us/2027.Q1-draft", EventStatusCode.Open, ["insider"]);
        using var client = _fixture.CreateCaller([role]);

        var response = await client.GetAsync(ReportUrl);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName = "Marker (task 418, must-fire): a platform administrator without the docketing privilege is 403 on the report, and nothing is read")]
    public async Task Report_AdministratorWithoutTheDocketingPrivilege_IsForbidden()
    {
        _fixture.User.Add("US-PAT-OA-NONFINAL", "6", "docketing/us/2027.Q1-draft", EventStatusCode.Open, ["insider"]);
        _fixture.Probe.PrivilegeAnswer = CallerPrivilegeAnswer.NotHeld;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(ReportUrl);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadJson(response)).GetProperty("errorCode").GetString().Should().Be(DocketingAdminMarker.NotDocketingAdministrator);
        _fixture.Probe.PrivilegesAsked.Should().Equal(DocketingAdminMarker.PrivilegeName);
        NothingReadBehindTheGate();
    }

    [Fact(DisplayName = "Marker (task 418, must-fire): a privilege check that faults is 403 system_failure on the report, and nothing is read")]
    public async Task Report_APrivilegeFault_IsForbiddenAsASystemFailure()
    {
        _fixture.Probe.PrivilegeAnswer = CallerPrivilegeAnswer.Faulted;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(ReportUrl);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReadJson(response)).GetProperty("errorCode").GetString().Should().Be(DocketingAdminMarker.SystemFailure);
        NothingReadBehindTheGate();
    }

    // ── uac-r2: the report is per reader ──

    [Fact(DisplayName = "uac-r2 (required): the outsider's report equals the insider's minus the walled Tasks, with nothing that counts them")]
    public async Task Report_OutsiderEqualsInsiderMinusTheWalled()
    {
        var release = "docketing/us/2027.Q1-draft";
        _fixture.User.Add("US-PAT-OA-NONFINAL", "6", release, EventStatusCode.Open, ["insider", "outsider"]);
        _fixture.User.Add("US-PAT-OA-NONFINAL", "6", release, EventStatusCode.Completed, ["insider", "outsider"]);
        _fixture.User.Add("US-PAT-OA-NONFINAL", "6", release, EventStatusCode.Open, ["insider"]);                  // walled
        _fixture.User.Add("US-DES-OA-FINAL", "2", release, EventStatusCode.Open, ["insider"]);                    // walled: a whole version
        using var admin = _fixture.CreateCaller(["SystemAdmin"]);

        _fixture.User.Caller = "insider";
        var insider = await ReadJson(await admin.GetAsync(ReportUrl));
        _fixture.User.Caller = "outsider";
        var outsiderResponse = await admin.GetAsync(ReportUrl);
        var outsiderText = await outsiderResponse.Content.ReadAsStringAsync();
        var outsider = JsonDocument.Parse(outsiderText).RootElement;

        outsiderResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        Versions(insider).Should().BeEquivalentTo(
            new[] { ("US-DES-OA-FINAL", 2, 1, 1), ("US-PAT-OA-NONFINAL", 6, 3, 2) });
        Versions(outsider).Should().BeEquivalentTo(new[] { ("US-PAT-OA-NONFINAL", 6, 2, 1) });
        outsider.EnumerateObject().Select(p => p.Name).Should().Equal("versions");
        outsiderText.Should().NotContain("US-DES-OA-FINAL").And.NotContainEquivalentOf("total").And.NotContainEquivalentOf("more").And.NotContainEquivalentOf("count\":3");
        _fixture.User.Paths.Should().NotBeEmpty("the report was read as the caller");
    }

    [Fact(DisplayName = "The report answers the caller's own reads, and a caller who can read nothing gets an empty list")]
    public async Task Report_ReadsNothing_IsEmpty()
    {
        _fixture.User.Add("US-PAT-OA-NONFINAL", "6", "docketing/us/2027.Q1-draft", EventStatusCode.Open, ["insider"]);
        _fixture.User.Caller = "stranger";
        using var admin = _fixture.CreateCaller(["Admin"]);

        var body = await ReadJson(await admin.GetAsync(ReportUrl));

        body.GetProperty("versions").GetArrayLength().Should().Be(0);
    }

    [Fact(DisplayName = "ADR-019: a report that cannot be read as the caller is 503 rules.report.unavailable with no counts")]
    public async Task Report_Unavailable_Is503()
    {
        _fixture.User.Failure = Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserResponse.Fail(0, "DATAVERSE_USER_CONTEXT_REQUIRED", "no user context");
        using var admin = _fixture.CreateCaller(["Admin"]);

        var response = await admin.GetAsync(ReportUrl);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ReadJson(response)).GetProperty("errorCode").GetString().Should().Be(ProvenanceErrors.ReportUnavailable);
    }

    [Fact(DisplayName = "Review K4: more readable Tasks than one report covers is 422 rules.report.too_large (not 413), with no partial counts")]
    public async Task Report_TooLarge_Is422_WithNoCounts()
    {
        _fixture.User.PageSize = 5000;
        for (var i = 0; i < ReportByVersionService.MaxRows + 1; i++)
        {
            _fixture.User.Add("US-PAT-OA-NONFINAL", "6", "docketing/us/2027.Q1-draft", EventStatusCode.Open, ["insider"]);
        }

        using var admin = _fixture.CreateCaller(["Admin"]);

        var response = await admin.GetAsync(ReportUrl);
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        JsonDocument.Parse(text).RootElement.GetProperty("errorCode").GetString().Should().Be(ProvenanceErrors.ReportTooLarge);
        text.Should().NotContain("versions").And.NotContain("US-PAT-OA-NONFINAL", "no partial count is returned");
    }

    [Fact(DisplayName = "ADR-019: a ruleKey that is not a rule key is 400 rules.report.rule_key_invalid, and nothing is read")]
    public async Task Report_BadRuleKey_Is400()
    {
        using var admin = _fixture.CreateCaller(["Admin"]);

        var response = await admin.GetAsync(ReportUrl + "?ruleKey=x'%20or%201%20eq%201");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadJson(response)).GetProperty("errorCode").GetString().Should().Be(ProvenanceErrors.RuleKeyInvalid);
        _fixture.User.Paths.Should().BeEmpty();
    }

    [Fact(DisplayName = "ruleKey narrows the report to that rule")]
    public async Task Report_RuleKey_Narrows()
    {
        var release = "docketing/us/2027.Q1-draft";
        _fixture.User.Add("US-PAT-OA-NONFINAL", "6", release, EventStatusCode.Open, ["insider"]);
        _fixture.User.Add("US-TM-OA-NONFINAL", "1", release, EventStatusCode.Open, ["insider"]);
        using var admin = _fixture.CreateCaller(["Admin"]);

        var body = await ReadJson(await admin.GetAsync(ReportUrl + "?ruleKey=US-TM-OA-NONFINAL"));

        Versions(body).Should().BeEquivalentTo(new[] { ("US-TM-OA-NONFINAL", 1, 1, 1) });
    }

    // ── provenance: the caller must be able to read the Task ──

    [Fact(DisplayName = "AC 1: a caller who can read an engine Task gets all the stamp fields and an explanation containing draft - not counsel-verified")]
    public async Task Provenance_EngineTask_Is200()
    {
        _fixture.Probe.CanRead(ProvenanceWorld.EngineTaskId);
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.GetAsync(ProvenanceUrl(ProvenanceWorld.EngineTaskId));
        var body = await ReadJson(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetProperty("source").GetString().Should().Be("engine");
        var stamp = body.GetProperty("stamp");
        stamp.GetProperty("ruleKey").GetString().Should().Be(_fixture.World.Rule.Document.RuleKey);
        stamp.GetProperty("ruleVersion").GetInt32().Should().Be(_fixture.World.Rule.Document.Version);
        stamp.GetProperty("releaseId").GetString().Should().Be("docketing/us/2027.Q1-draft");
        stamp.GetProperty("contentHash").GetString().Should().Be(_fixture.World.Rule.ContentHash);
        stamp.GetProperty("runId").GetString().Should().Be("run-419");
        stamp.GetProperty("sourceActionId").GetGuid().Should().Be(ProvenanceWorld.SourceActionId);
        stamp.GetProperty("engineVersion").GetString().Should().Be("1.0.0");
        stamp.GetProperty("calendarVersion").GetString().Should().Be("USPTO 2027.1");
        body.GetProperty("explanation").GetString().Should().Contain(AssuranceText.NotVerified).And.Contain("draft - not counsel-verified");
        body.GetProperty("assuranceLabel").GetString().Should().StartWith("draft - not counsel-verified");
        _fixture.Probe.Asked.Should().ContainSingle().Which.Should().Be(("sprk_events", ProvenanceWorld.EngineTaskId), "the caller's Read was asked on this Task, as the caller");
    }

    [Theory(DisplayName = "uac-r2 pre-master route pass K2 (must-fire): a contact, a flagged external caller or a caller lookup that faults is 403 on provenance, even for a Task they could read, and nothing is read")]
    [InlineData("contact")]
    [InlineData("external")]
    [InlineData("fault")]
    public async Task Provenance_NotAnInternalCaller_Is403_AndNothingIsRead(string caller)
    {
        _fixture.Probe.CanRead(ProvenanceWorld.EngineTaskId); // even with the record filter's Read open, the internal-caller filter answers first
        _fixture.Caller = caller;
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.GetAsync(ProvenanceUrl(ProvenanceWorld.EngineTaskId));
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var reason = JsonDocument.Parse(text).RootElement.GetProperty("reasonCode").GetString();
        if (caller == "fault")
        {
            reason.Should().NotBe(Sprk.Bff.Api.Api.Rules.RulesEndpoints.InternalCallersOnlyReasonCode, "a lookup fault is 'could not tell', refused as a system failure");
        }
        else
        {
            reason.Should().Be(Sprk.Bff.Api.Api.Rules.RulesEndpoints.InternalCallersOnlyReasonCode);
        }

        text.Should().NotContain("US-").And.NotContain("sha256").And.NotContain(ProvenanceWorld.EngineTaskId.ToString());
        _fixture.CallerLookups.Should().Be(1, "the filter's own lookup is the only read");
        _fixture.Probe.Asked.Should().BeEmpty("no record is asked about before the caller is known to be internal");
        NothingReadBehindTheGate();
    }

    [Fact(DisplayName = "uac-r2 pre-master route pass K2 (must-not-fire): an internal caller who can read the Task passes the internal-caller filter and gets 200")]
    public async Task Provenance_InternalCaller_PassesTheFilter()
    {
        _fixture.Probe.CanRead(ProvenanceWorld.EngineTaskId);
        _fixture.Caller = "internal";
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.GetAsync(ProvenanceUrl(ProvenanceWorld.EngineTaskId));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _fixture.CallerLookups.Should().Be(1);
        _fixture.Probe.Asked.Should().ContainSingle().Which.Should().Be(("sprk_events", ProvenanceWorld.EngineTaskId), "the record filter runs after the internal-caller filter");
    }

    [Fact(DisplayName = "AC 2: a manual Task is source manual with no explanation")]
    public async Task Provenance_ManualTask_IsManual()
    {
        _fixture.Probe.CanRead(ProvenanceWorld.ManualTaskId);
        using var client = _fixture.CreateCaller(["User"]);

        var body = await ReadJson(await client.GetAsync(ProvenanceUrl(ProvenanceWorld.ManualTaskId)));

        body.GetProperty("source").GetString().Should().Be("manual");
        body.GetProperty("explanation").ValueKind.Should().Be(JsonValueKind.Null);
        body.GetProperty("stamp").ValueKind.Should().Be(JsonValueKind.Null);
        body.GetProperty("sources").GetArrayLength().Should().Be(0);
    }

    [Fact(DisplayName = "AC 3: an unreadable Task is 404, the same bytes as a Task that does not exist, and no row, release or stamp is read")]
    public async Task Provenance_UnreadableTask_Is404_LikeAnAbsentOne()
    {
        _fixture.World.AddEngineTask(WalledEngineTaskId); // exists, stamped, and the caller may not read it
        using var client = _fixture.CreateCaller(["User"]);

        var walled = await client.GetAsync(ProvenanceUrl(WalledEngineTaskId));
        var absent = await client.GetAsync(ProvenanceUrl(ProvenanceWorld.AbsentTaskId));

        walled.StatusCode.Should().Be(HttpStatusCode.NotFound);
        absent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Normalized(await walled.Content.ReadAsStringAsync()).Should().Be(Normalized(await absent.Content.ReadAsStringAsync()), "no answer tells the two apart");
        (await walled.Content.ReadAsStringAsync()).Should().NotContain(WalledEngineTaskId.ToString()).And.NotContain("US-").And.NotContain("sha256");
        NothingReadBehindTheGate();
    }

    [Fact(DisplayName = "AC 3 (admin does not bypass): a SystemAdmin who cannot read the Task is 404 too")]
    public async Task Provenance_AdminWhoCannotRead_Is404()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(ProvenanceUrl(ProvenanceWorld.EngineTaskId));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        NothingReadBehindTheGate();
    }

    [Fact(DisplayName = "A Task the caller may read that is gone by the time it is read is the same 404 (a race, not an oracle)")]
    public async Task Provenance_GoneAfterTheGate_Is404()
    {
        _fixture.Probe.CanRead(ProvenanceWorld.AbsentTaskId);
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.GetAsync(ProvenanceUrl(ProvenanceWorld.AbsentTaskId));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(DisplayName = "ADR-019 (escalation trigger): a stamp whose release is not stored is 500 rules.provenance.release_missing, never a Task shown with no explanation")]
    public async Task Provenance_ReleaseMissing_Is500WithCode()
    {
        _fixture.World.AddEngineTask(ProvenanceWorld.EngineTaskId, row => row["sprk_releaseid"] = "docketing/us/never-stored");
        _fixture.Probe.CanRead(ProvenanceWorld.EngineTaskId);
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.GetAsync(ProvenanceUrl(ProvenanceWorld.EngineTaskId));
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        JsonDocument.Parse(text).RootElement.GetProperty("errorCode").GetString().Should().Be(ProvenanceErrors.ReleaseMissing);
        text.Should().NotContain("never-stored", "the stamp is not echoed in an error");
    }

    [Fact(DisplayName = "ADR-019: a release whose files cannot be read now is 503 rules.provenance.release_unavailable")]
    public async Task Provenance_StorageFault_Is503()
    {
        _fixture.Probe.CanRead(ProvenanceWorld.EngineTaskId);
        _fixture.World.Rig.Files.Gateway.FailEverything = new TimeoutException("storage slow");
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.GetAsync(ProvenanceUrl(ProvenanceWorld.EngineTaskId));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ReadJson(response)).GetProperty("errorCode").GetString().Should().Be(ProvenanceErrors.ReleaseUnavailable);
    }

    [Fact(DisplayName = "A route id that is not a GUID is not routed (404) and nothing is probed")]
    public async Task Provenance_NotAGuid_IsNotRouted()
    {
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.GetAsync("/api/rules/tasks/not-a-guid/provenance");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _fixture.Probe.Asked.Should().BeEmpty();
    }

    [Fact(DisplayName = "Source (ADR-008): the report route carries the SystemAdmin policy, the provenance route the record filter, and no route is anonymous")]
    public void Routes_AreBuiltWithTheirGates()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "server", "api", "Sprk.Bff.Api", "Api", "Rules", "RulesProvenanceEndpoints.cs"));

        source.Split("RequireAuthorization(\"SystemAdmin\")").Length.Should().Be(2, "the report is behind the administrator policy, once");
        System.Text.RegularExpressions.Regex.Matches(source, @"\.RequireAuthorization\(""SystemAdmin""\)\s*\.RequireDocketingAdministrator\(\)")
            .Count.Should().Be(1, "the report is behind the docketing administrator marker too, after the policy (task 418)");
        source.Split("AddRecordRouteAccessAuthorizationFilter(").Length.Should().Be(2, "the provenance route asks the caller's Read on the Task, once");
        System.Text.RegularExpressions.Regex.Matches(source, @"\.AddEndpointFilter\(RequireInternalCallerAsync\)\s*\.AddRecordRouteAccessAuthorizationFilter\(")
            .Count.Should().Be(1, "the provenance route admits internal callers only, BEFORE the record filter (uac-r2 pre-master route pass K2)");
        source.Should().NotContain("AllowAnonymous");
        source.Split("MapGet(").Length.Should().Be(3, "two routes, both gated above");
    }

    // ── helpers ──

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static IEnumerable<(string Key, int Version, int Created, int Open)> Versions(JsonElement report) =>
        report.GetProperty("versions").EnumerateArray()
            .Select(v => (v.GetProperty("ruleKey").GetString()!, v.GetProperty("ruleVersion").GetInt32(), v.GetProperty("created").GetInt32(), v.GetProperty("open").GetInt32()))
            .ToList();

    /// <summary>A problem body without its correlation id, which differs per request.</summary>
    private static string Normalized(string body)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
        node.Remove("correlationId");
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "server", "api")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("repo root");
    }
}
