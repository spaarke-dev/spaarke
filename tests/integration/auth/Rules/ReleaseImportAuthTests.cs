using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Auth.SpeAdmin;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 210: the rules release endpoints behind a real host. <c>POST /api/rules/releases</c> and
/// <c>GET /api/rules/releases/current</c> require the "SystemAdmin" policy (Admin or SystemAdmin app role). The importer and the store
/// are the real classes over in-memory Dataverse and blob fakes (the <see cref="RulesStoreRig"/>), so "nothing was written" is a count.
/// </summary>
public sealed class RulesHostFixture : AdminSurfaceHostFixture
{
    internal RulesStoreRig Rig { get; private set; } = new();

    /// <summary>The systemuser the caller resolves to; null = the caller has no active systemuser.</summary>
    public Guid? CallerSystemUser { get; set; } = RulesStoreRig.ActingUser;

    /// <summary>The caller's docketing administrator privilege, as Dataverse answers it (task 418). Held by default.</summary>
    internal DocketingPrivilegeProbe Probe { get; } = new();

    /// <summary>The caller's role assignments (uac-r2 K4): by default the caller holds the Docketing administrator role directly.</summary>
    internal Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld Roles { get; set; } = DirectAdministrator();

    private static Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld DirectAdministrator() =>
        new Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld()
            .Assign(RulesStoreRig.ActingUser, Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld.DocketingRootRole);

    /// <summary>The settings policy rows (task 418): <c>sprk_policy</c>, <c>sprk_policyversion</c>, <c>sprk_rulesimulation</c>.</summary>
    internal RuleSetFake SettingsRows { get; private set; } = new();

    /// <summary>The docket candidate store of this test (task 501); null = the one the host registers.</summary>
    internal ICandidateStore? Candidates { get; set; }

    /// <summary>The read check of this test (task 502); null = the one the host registers.</summary>
    internal ICandidateAccess? CandidateAccess { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            var registeredCandidates = RegisteredDefault.Of<ICandidateStore>(services);
            services.RemoveAll<ICandidateStore>();
            services.AddScoped(sp => Candidates ?? registeredCandidates(sp));
            var registeredAccess = RegisteredDefault.Of<ICandidateAccess>(services);
            services.RemoveAll<ICandidateAccess>();
            services.AddScoped(sp => CandidateAccess ?? registeredAccess(sp));
            var registeredRuns = RegisteredDefault.Of<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>(services);
            services.RemoveAll<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>();
            services.AddScoped(sp => Candidates is null ? registeredRuns(sp) : new Sprk.Bff.Api.Tests.Services.Rules.Intake.ReviewQueue.FakeCloseRecords()); // no close that was not finished
            services.RemoveAll<ReleaseImporter>();
            services.RemoveAll<RuleStore>();
            services.AddScoped(_ => Rig.Importer);
            services.AddScoped(_ => Rig.Store);
            services.RemoveAll<ICallerSystemUserResolver>();
            services.AddSingleton<ICallerSystemUserResolver>(new StubResolver(this));
            services.RemoveAll<CallerRecordAccessProbe>();
            services.AddSingleton<CallerRecordAccessProbe>(Probe);
            services.RemoveAll<DocketingAdminRoleGrant>();
            services.AddScoped(_ => Roles.Grant(() => CallerSystemUser));
            services.RemoveAll<DocketingSettingsService>();
            services.AddScoped(_ =>
            {
                var owners = new Mock<IRecordOwnershipResolver>();
                owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(RecordOwnerResolution.Owned(Guid.Parse("7e470000-0000-4000-8000-000000000418")));
                return new DocketingSettingsService(
                    new DocketingSettingsStore(SettingsRows.Service), SettingsRows.Service, Rig.Store, Rig.Cache, owners.Object,
                    new AdminAuditWriter(NullLogger<AdminAuditWriter>.Instance), Rig.Time, new ConfigurationBuilder().Build(), NullLogger<DocketingSettingsService>.Instance);
            });
        });
    }

    /// <summary>Replaces the rig (a test that needs the malware scan on).</summary>
    internal void UseRig(RulesStoreRig rig) => Rig = rig;

    public void ResetRules()
    {
        Rig = new RulesStoreRig();
        SettingsRows = new RuleSetFake();
        CallerSystemUser = RulesStoreRig.ActingUser;
        Candidates = null;
        CandidateAccess = null;
        Probe.Reset();
        Roles = DirectAdministrator();
        Reset();
    }

    private sealed class StubResolver(RulesHostFixture fixture) : ICallerSystemUserResolver
    {
        public Task<CallerSystemUserResolution> ResolveAsync(ClaimsPrincipal? caller, CancellationToken ct) =>
            Task.FromResult(fixture.CallerSystemUser is { } id
                ? CallerSystemUserResolution.Resolved(id.ToString("D"))
                : CallerSystemUserResolution.Unresolved("no-matching-systemuser"));
    }
}

/// <summary>The caller's answer to the docketing administrator privilege (task 418), recording every question asked.</summary>
internal sealed class DocketingPrivilegeProbe : CallerRecordAccessProbe
{
    public DocketingPrivilegeProbe()
        : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
    }

    public CallerPrivilegeAnswer Answer { get; set; } = CallerPrivilegeAnswer.Held;

    public Exception? Throws { get; set; }

    public List<string> Asked { get; } = [];

    public void Reset()
    {
        Answer = CallerPrivilegeAnswer.Held;
        Throws = null;
        Asked.Clear();
    }

    public override Task<CallerPrivilegeAnswer> CallerPrivilegeAnswerAsync(string? callerBearerToken, string privilegeName, CancellationToken ct = default)
    {
        Asked.Add(privilegeName);
        return Throws is { } ex ? Task.FromException<CallerPrivilegeAnswer>(ex) : Task.FromResult(Answer);
    }
}

public sealed class ReleaseImportAuthTests : IClassFixture<RulesHostFixture>
{
    private const string ImportUrl = "/api/rules/releases";
    private const string CurrentUrl = "/api/rules/releases/current";

    /// <summary>Task 606a (FR-39): the rules browser reads.</summary>
    private const string RulesUrl = "/api/rules/releases/current/rules";

    private static readonly string RuleUrl = $"/api/rules/releases/{Uri.EscapeDataString(RulesReleaseFiles.ReleaseId)}/rules/US-PAT-OA-NONFINAL";

    private readonly RulesHostFixture _fixture;

    public ReleaseImportAuthTests(RulesHostFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetRules();
    }

    public static TheoryData<string, string> Routes() => new()
    {
        { "POST", ImportUrl },
        { "GET", CurrentUrl },
        { "GET", RulesUrl },
        { "GET", RuleUrl },
        // Gate before validation: a caller who is refused is never told a query is bad (403, not 400).
        { "GET", RulesUrl + "?top=0" },
        { "GET", RulesUrl + "?stage=NOT-A-STAGE" }, // task 606b: an unknown stage is 400 only for a caller the gate lets in
        { "GET", RuleUrl + "?version=x" },
    };

    [Theory(DisplayName = "Auth (AC 6): a caller with a User role only is forbidden, and nothing is read or written")]
    [MemberData(nameof(Routes))]
    public async Task UserRoleOnly_IsForbidden(string method, string url)
    {
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        NothingTouched();
    }

    [Theory(DisplayName = "Auth: a delegated caller with a scope but no app role is forbidden")]
    [MemberData(nameof(Routes))]
    public async Task DelegatedWithoutARole_IsForbidden(string method, string url)
    {
        using var client = _fixture.CreateCaller(scopes: "user_impersonation");

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        NothingTouched();
    }

    [Theory(DisplayName = "Auth: an anonymous caller is unauthorized")]
    [MemberData(nameof(Routes))]
    public async Task Anonymous_IsUnauthorized(string method, string url)
    {
        using var client = _fixture.CreateAnonymous();

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        NothingTouched();
    }

    [Theory(DisplayName = "Auth (must-not-fire): Admin and SystemAdmin reach the handler")]
    [InlineData("Admin")]
    [InlineData("SystemAdmin")]
    public async Task Administrators_ReachTheHandler(string role)
    {
        using var client = _fixture.CreateCaller([role]);

        var response = await client.GetAsync(CurrentUrl);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, "nothing is applied yet: the handler ran");
        (await ErrorCodeOf(response)).Should().Be("rules.release.none_applied");
    }

    [Theory(DisplayName = "Marker (task 418, must-fire): a platform administrator without the docketing privilege is forbidden; nothing is touched")]
    [MemberData(nameof(Routes))]
    public async Task AdministratorWithoutTheDocketingPrivilege_IsForbidden(string method, string url)
    {
        _fixture.Probe.Answer = Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrivilegeAnswer.NotHeld;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCodeOf(response)).Should().Be(DocketingAdminMarker.NotDocketingAdministrator);
        _fixture.Probe.Asked.Should().Equal(DocketingAdminMarker.PrivilegeName);
        NothingTouched();
    }

    [Theory(DisplayName = "Marker (task 418, must-fire): a privilege check that faults is 403 system_failure; nothing is touched")]
    [MemberData(nameof(Routes))]
    public async Task APrivilegeFault_IsForbiddenAsASystemFailure(string method, string url)
    {
        _fixture.Probe.Answer = Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrivilegeAnswer.Faulted;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCodeOf(response)).Should().Be(DocketingAdminMarker.SystemFailure);
        NothingTouched();
    }

    [Theory(DisplayName = "Marker (task 418, must-fire): a non-administrator who holds the docketing privilege is still forbidden, before the probe")]
    [MemberData(nameof(Routes))]
    public async Task NonAdministratorWithThePrivilege_IsForbidden(string method, string url)
    {
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _fixture.Probe.Asked.Should().BeEmpty("the administrator policy refuses first");
        NothingTouched();
    }

    [Fact(DisplayName = "Import: an administrator with no active Dataverse user is refused 403 (uac-r2 K4: the direct-role check cannot resolve the caller, so the marker refuses first, fail closed); nothing is written")]
    public async Task NoSystemUser_Forbidden()
    {
        _fixture.CallerSystemUser = null;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.PostAsync(ImportUrl, Form(RulesReleaseFiles.OnDiskBundle, RulesReleaseFiles.Manifest));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // Before K4 the route's own acting-user check answered rules.release.caller_unresolved; the docketing administrator marker now resolves
        // the caller to read their own role assignments, and an unresolved caller is a system failure there (403, fail closed).
        (await ErrorCodeOf(response)).Should().Be(DocketingAdminMarker.SystemFailure);
        _fixture.Rig.RuleSets.Writes.Should().Be(0);
        _fixture.Rig.Files.Gateway.Names.Should().BeEmpty();
    }

    [Fact(DisplayName = "Import (AC 1): the committed release is imported and applied; the response carries ids and the hash only; GET current then returns it")]
    public async Task Import_AppliesTheCommittedRelease()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.PostAsync(ImportUrl, Form(RulesReleaseFiles.OnDiskBundle, RulesReleaseFiles.Manifest, effectiveFrom: "2027-01-01"));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var json = JsonDocument.Parse(body).RootElement;
        json.GetProperty("status").GetString().Should().Be("applied");
        json.GetProperty("releaseId").GetString().Should().Be(RulesReleaseFiles.ReleaseId);
        json.GetProperty("contentHash").GetString().Should().Be(RulesReleaseFiles.ManifestHash);
        json.GetProperty("ruleSetId").GetGuid().Should().Be(RulesStoreRig.RuleSetId);
        body.Should().NotContain("artifacts", "the response never carries rule content");

        var current = await client.GetAsync(CurrentUrl);
        current.StatusCode.Should().Be(HttpStatusCode.OK);
        var applied = JsonDocument.Parse(await current.Content.ReadAsStringAsync()).RootElement;
        applied.GetProperty("releaseId").GetString().Should().Be(RulesReleaseFiles.ReleaseId);
        applied.GetProperty("effectiveFrom").GetDateTime().Should().Be(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        applied.GetProperty("appliedBy").GetGuid().Should().Be(RulesStoreRig.ActingUser);
    }

    [Fact(DisplayName = "Import (task 405t): the response names each finding that does not refuse the release: code, summary, count and the first rule keys")]
    public async Task Import_ReturnsTheFindingsThatDoNotRefuse()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);
        var (bundle, manifest) = RulesReleaseFiles.WithRule("US-TM-S8-SIXTH-YEAR", rule => rule["sources"] = new System.Text.Json.Nodes.JsonArray());

        var response = await client.PostAsync(ImportUrl, Form(bundle, manifest));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var finding = JsonDocument.Parse(body).RootElement.GetProperty("findings").EnumerateArray().Should().ContainSingle().Subject;
        finding.GetProperty("code").GetString().Should().Be("RV026");
        finding.GetProperty("severity").GetString().Should().Be("warning");
        finding.GetProperty("summary").GetString().Should().Contain("citation");
        finding.GetProperty("count").GetInt32().Should().Be(1);
        finding.GetProperty("ruleKeys").EnumerateArray().Select(k => k.GetString()).Should().Equal("US-TM-S8-SIXTH-YEAR");
    }

    [Fact(DisplayName = "Import (task 405t): a rule the validator refuses is 422 content_invalid with the code, rule key and version; nothing is written")]
    public async Task ARefusedRule_Is422()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);
        var (bundle, manifest) = RulesReleaseFiles.WithRule("US-TM-RENEWAL", rule => rule["cycle"]!["dueTaskType"] = "TM.NO.SUCH.TASK");

        var response = await client.PostAsync(ImportUrl, Form(bundle, manifest));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain("RV051 rule US-TM-RENEWAL v1 ");
        (await ErrorCodeOf(response)).Should().Be("rules.release.content_invalid");
        _fixture.Rig.RuleSets.Writes.Should().Be(0);
        _fixture.Rig.Files.Gateway.Names.Should().BeEmpty();
    }

    [Fact(DisplayName = "Import (AC 2): posting the same release again answers 200 alreadyApplied and writes nothing")]
    public async Task ImportTwice_IsIdempotent()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);
        await client.PostAsync(ImportUrl, Form(RulesReleaseFiles.OnDiskBundle, RulesReleaseFiles.Manifest));
        var writes = _fixture.Rig.RuleSets.Writes + _fixture.Rig.Files.Dataverse.Writes;

        var again = await client.PostAsync(ImportUrl, Form(RulesReleaseFiles.OnDiskBundle, RulesReleaseFiles.Manifest));

        again.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonDocument.Parse(await again.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString().Should().Be("alreadyApplied");
        (_fixture.Rig.RuleSets.Writes + _fixture.Rig.Files.Dataverse.Writes).Should().Be(writes);
    }

    [Fact(DisplayName = "Import (AC 3): a tampered bundle is 422 with the stable code and the mismatch, and nothing is written")]
    public async Task TamperedBundle_Is422()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);
        var tampered = RulesReleaseFiles.Edited(root => root["artifacts"]![0]!["content"]!["tampered"] = true);

        var response = await client.PostAsync(ImportUrl, Form(tampered, RulesReleaseFiles.Manifest));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeOf(response)).Should().Be("rules.release.bundle_mismatch");
        _fixture.Rig.RuleSets.Rows.Should().BeEmpty();
        _fixture.Rig.Files.Gateway.Names.Should().BeEmpty();
    }

    [Fact(DisplayName = "Import (negative): a request with a file missing is 400 files_missing")]
    public async Task MissingFile_Is400()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);
        using var form = new MultipartFormDataContent { { new ByteArrayContent(RulesReleaseFiles.Manifest), "manifest", "manifest.json" } };

        var response = await client.PostAsync(ImportUrl, form);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be("rules.release.files_missing");
    }

    [Fact(DisplayName = "Import (negative): a body of another content type is 415 and writes nothing")]
    public async Task WrongContentType_Is415()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.PostAsync(ImportUrl, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        _fixture.Rig.RuleSets.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Import (negative): a request with no content type at all is 400 files_missing, not a 500")]
    public async Task NoContentType_Is400FilesMissing()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.PostAsync(ImportUrl, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be("rules.release.files_missing");
        _fixture.Rig.RuleSets.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Import (negative): a bad effective date is 400 effective_from_invalid; nothing is written")]
    public async Task BadEffectiveDate_Is400()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.PostAsync(ImportUrl, Form(RulesReleaseFiles.OnDiskBundle, RulesReleaseFiles.Manifest, effectiveFrom: "tomorrow"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be("rules.release.effective_from_invalid");
        _fixture.Rig.RuleSets.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Import (negative): a bundle over the size limit is 413 before it is read")]
    public async Task OversizedBundle_Is413()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.PostAsync(ImportUrl, Form(new byte[ReleaseImporter.MaxBundleBytes + 1], RulesReleaseFiles.Manifest));

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        _fixture.Rig.RuleSets.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Import (scan): with the malware scan on, the answer is 202 pendingScan, and the same post after the scan applies it")]
    public async Task PendingScan_Is202_ThenApplies()
    {
        var scanning = new RulesStoreRig(scanning: true);
        _fixture.UseRig(scanning);
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var first = await client.PostAsync(ImportUrl, Form(RulesReleaseFiles.OnDiskBundle, RulesReleaseFiles.Manifest));

        first.StatusCode.Should().Be(HttpStatusCode.Accepted);
        JsonDocument.Parse(await first.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString().Should().Be("pendingScan");
        (await client.GetAsync(CurrentUrl)).StatusCode.Should().Be(HttpStatusCode.NotFound, "an unscanned release is not the applied one");

        scanning.ScanAllClean();
        var second = await client.PostAsync(ImportUrl, Form(RulesReleaseFiles.OnDiskBundle, RulesReleaseFiles.Manifest));

        second.StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync(CurrentUrl)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName = "Source (ADR-008): the rules route group is built with the SystemAdmin policy on every route, and no route is anonymous")]
    public void Routes_AreBuiltWithTheAdminPolicy()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "server", "api", "Sprk.Bff.Api", "Api", "Rules", "RulesStoreEndpoints.cs"));

        System.Text.RegularExpressions.Regex.Matches(source, @"group\.Map(Get|Post|Put|Patch|Delete)\(").Count.Should().Be(4, "the import, the header and the two rules browser reads (task 606a)");
        source.Split("RequireAuthorization(\"SystemAdmin\")").Length.Should().Be(5, "four routes, each behind the administrator policy");
        System.Text.RegularExpressions.Regex.Matches(source, @"\.RequireAuthorization\(""SystemAdmin""\)\s*\.RequireDocketingAdministrator\(\)").Count
            .Should().Be(4, "task 418: every route carries the docketing administrator marker right after the policy");
        source.Should().NotContain("AllowAnonymous");
    }

    private void NothingTouched()
    {
        _fixture.Dataverse.Calls.Should().BeEmpty();
        _fixture.Rig.RuleSets.Calls.Should().BeEmpty();
        _fixture.Rig.Files.Gateway.StorageCalls.Should().Be(0);
    }

    private static HttpRequestMessage Request(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST")
        {
            request.Content = Form(RulesReleaseFiles.OnDiskBundle, RulesReleaseFiles.Manifest);
        }

        return request;
    }

    private static MultipartFormDataContent Form(byte[] bundle, byte[] manifest, string? effectiveFrom = null)
    {
        var form = new MultipartFormDataContent();
        form.Add(NewFile(bundle), "bundle", "bundle.json");
        form.Add(NewFile(manifest), "manifest", "manifest.json");
        if (effectiveFrom is not null)
        {
            form.Add(new StringContent(effectiveFrom), "effectiveFrom");
        }

        return form;
    }

    private static ByteArrayContent NewFile(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    private static async Task<string?> ErrorCodeOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString();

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
