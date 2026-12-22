using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 418: the docketing settings routes behind a real host. Every route requires the "SystemAdmin" policy AND
/// the docketing administrator marker (the caller's own <c>prvReadsprk_RuleSimulation</c>, owner decision 2026-12-11). The service is the
/// real class over in-memory policy rows and the real rules store (<see cref="RulesHostFixture"/>), so "nothing was written" is a count.
/// </summary>
public sealed class AdminAuthTests : IClassFixture<RulesHostFixture>
{
    private const string SettingsUrl = "/api/rules/settings";
    private const string ProposalsUrl = "/api/rules/settings/proposals";

    private static readonly Guid SomeVersion = Guid.Parse("5e771000-0000-4000-8000-000000000418");

    private readonly RulesHostFixture _fixture;

    public AdminAuthTests(RulesHostFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetRules();
    }

    public static TheoryData<string, string> Routes() => new()
    {
        { "GET", SettingsUrl },
        { "GET", $"{SettingsUrl}/versions/{SomeVersion}" },
        { "POST", ProposalsUrl },
        { "POST", $"{ProposalsUrl}/{SomeVersion}/apply" },
    };

    [Theory(DisplayName = "Auth (AC 6): an anonymous caller is unauthorized on every settings route")]
    [MemberData(nameof(Routes))]
    public async Task Anonymous_IsUnauthorized(string method, string url)
    {
        using var client = _fixture.CreateAnonymous();

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        NothingTouched();
    }

    [Theory(DisplayName = "Auth (AC 5, must-fire): a non-administrator who HOLDS the docketing privilege is forbidden on every settings route")]
    [MemberData(nameof(Routes))]
    public async Task NonAdministratorWithThePrivilege_IsForbidden(string method, string url)
    {
        _fixture.Probe.Answer = CallerPrivilegeAnswer.Held;
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        NothingTouched();
    }

    [Theory(DisplayName = "Auth (must-fire): a platform administrator WITHOUT the docketing privilege is forbidden on every settings route")]
    [MemberData(nameof(Routes))]
    public async Task AdministratorWithoutThePrivilege_IsForbidden(string method, string url)
    {
        _fixture.Probe.Answer = CallerPrivilegeAnswer.NotHeld;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Problem(response)).ErrorCode.Should().Be(DocketingAdminMarker.NotDocketingAdministrator);
        _fixture.Probe.Asked.Should().Equal(DocketingAdminMarker.PrivilegeName);
        NothingTouched();
    }

    [Theory(DisplayName = "Auth (uac-r2 K4, must-fire): a platform administrator who inherits the docketing privilege only through a team is forbidden on every settings route")]
    [MemberData(nameof(Routes))]
    public async Task AdministratorWithThePrivilegeOnlyThroughATeam_IsForbidden(string method, string url)
    {
        // Dataverse's own answer (RetrieveUserSetOfPrivilegesByNames) counts team roles, so the caller-scoped probe says Held.
        _fixture.Probe.Answer = CallerPrivilegeAnswer.Held;
        foreach (var team in new[] { Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld.RestrictedContentTeam, Guid.NewGuid() })
        {
            var roles = new Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld().Join(_fixture.CallerSystemUser!.Value, team);
            if (team != Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld.RestrictedContentTeam)
            {
                roles.AddTeamRole(team, Sprk.Bff.Api.Tests.Services.Rules.Admin.DocketingRoleWorld.DocketingRootRole);
            }

            _fixture.Roles = roles;
            using var client = _fixture.CreateCaller(["SystemAdmin"]);

            var response = await client.SendAsync(Request(method, url));

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"team {team}");
            (await Problem(response)).ErrorCode.Should().Be(DocketingAdminMarker.NotDocketingAdministrator);
            roles.Queries.Should().Be(1);
            NothingTouched();
        }
    }

    [Theory(DisplayName = "Auth (uac-r2 pass 2 K-3, must-fire): an administrator holding the privilege DIRECTLY only at Basic (the restricted-content owner role) is forbidden on every settings route")]
    [MemberData(nameof(Routes))]
    public async Task AdministratorWithThePrivilegeDirectlyAtBasic_IsForbidden(string method, string url)
    {
        _fixture.Probe.Answer = CallerPrivilegeAnswer.Held;
        _fixture.Roles = new DocketingRoleWorld().Assign(_fixture.CallerSystemUser!.Value, DocketingRoleWorld.RestrictedContentRole);
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Problem(response)).ErrorCode.Should().Be(DocketingAdminMarker.NotDocketingAdministrator);
        NothingTouched();
    }

    [Theory(DisplayName = "Auth (uac-r2 K4, must-fire): a direct-role check that faults is 403 system_failure on every settings route")]
    [MemberData(nameof(Routes))]
    public async Task ADirectRoleFault_IsASystemFailure(string method, string url)
    {
        _fixture.Roles.Throws = new HttpRequestException("down");
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Problem(response)).ErrorCode.Should().Be(DocketingAdminMarker.SystemFailure);
        NothingTouched();
    }

    [Theory(DisplayName = "Auth (must-fire): a privilege check that faults or throws is 403 system_failure on every settings route")]
    [MemberData(nameof(Routes))]
    public async Task APrivilegeFault_IsASystemFailure(string method, string url)
    {
        foreach (var fault in new Action[] { () => _fixture.Probe.Answer = CallerPrivilegeAnswer.Faulted, () => _fixture.Probe.Throws = new HttpRequestException("down") })
        {
            _fixture.Probe.Reset();
            fault();
            using var client = _fixture.CreateCaller(["SystemAdmin"]);

            var response = await client.SendAsync(Request(method, url));

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var problem = await Problem(response);
            problem.ErrorCode.Should().Be(DocketingAdminMarker.SystemFailure);
            problem.ReasonCode.Should().Be(Sprk.Bff.Api.Api.Filters.FinanceAuthorizationFilter.SystemFailureReasonCode);
            NothingTouched();
        }
    }

    [Theory(DisplayName = "Auth (must-not-fire): Admin and SystemAdmin with the docketing privilege get 200")]
    [InlineData("Admin")]
    [InlineData("SystemAdmin")]
    public async Task DocketingAdministrators_Get200(string role)
    {
        using var client = _fixture.CreateCaller([role]);

        var response = await client.GetAsync(SettingsUrl);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["seeded"]!.GetValue<bool>().Should().BeFalse();
        body["settings"]!["profile"]!.GetValue<string>().Should().Be("Standard");
    }

    [Fact(DisplayName = "Flow: propose (201, seeds DK-SETTINGS) then apply (200) moves the settings in force")]
    public async Task ProposeThenApply()
    {
        (await _fixture.Rig.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var proposed = await client.PostAsync(ProposalsUrl, Json(SettingsTestData.With(s =>
            s["gateOverrides"] = new JsonArray(new JsonObject { ["ruleKey"] = "US-DES-TERM", ["gate"] = "Confirm" }))));
        proposed.StatusCode.Should().Be(HttpStatusCode.Created, await proposed.Content.ReadAsStringAsync());
        var proposal = JsonNode.Parse(await proposed.Content.ReadAsStringAsync())!;
        var proposalId = proposal["proposalId"]!.GetValue<Guid>();
        proposal["versionNumber"]!.GetValue<int>().Should().Be(2);

        var applied = await client.PostAsJsonAsync($"{ProposalsUrl}/{proposalId}/apply", new { });
        applied.StatusCode.Should().Be(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());

        var current = JsonNode.Parse(await (await client.GetAsync(SettingsUrl)).Content.ReadAsStringAsync())!;
        current["versionId"]!.GetValue<Guid>().Should().Be(proposalId);
        current["settings"]!["gateOverrides"]!.AsArray().Should().ContainSingle();
    }

    [Fact(DisplayName = "Flow: a Mandatory disable is 400 with the stable code and the problem's pointer; nothing is written")]
    public async Task MandatoryDisable_Is400()
    {
        (await _fixture.Rig.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.PostAsync(ProposalsUrl, Json(SettingsTestData.With(s =>
            s["ruleApplicability"]!["excludedRuleKeys"] = new JsonArray("US-TM-OA-RESPONSE"))));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await Problem(response);
        problem.ErrorCode.Should().Be(DocketingSettingsErrors.MandatoryRule);
        problem.Body.GetProperty("problems")[0].GetProperty("pointer").GetString().Should().Be("/ruleApplicability/excludedRuleKeys/0");
        _fixture.SettingsRows.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Flow (AC 7): a settings version id that is not one of this environment's is 404 with no existence signal")]
    public async Task ForeignVersion_Is404()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var read = await client.GetAsync($"{SettingsUrl}/versions/{SomeVersion}");
        var apply = await client.PostAsJsonAsync($"{ProposalsUrl}/{SomeVersion}/apply", new { });

        read.StatusCode.Should().Be(HttpStatusCode.NotFound);
        apply.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Problem(read)).ErrorCode.Should().Be(DocketingSettingsErrors.NotFound);
        (await Problem(apply)).ErrorCode.Should().Be(DocketingSettingsErrors.NotFound);
    }

    [Fact(DisplayName = "Source (ADR-008): every settings route carries the administrator policy then the docketing marker, and none is anonymous")]
    public void Routes_AreBuiltWithThePolicyAndTheMarker()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "server", "api", "Sprk.Bff.Api", "Api", "Rules", "RulesAdminEndpoints.cs"));

        System.Text.RegularExpressions.Regex.Matches(source, @"group\.Map(Get|Post|Put|Patch|Delete)\(").Count.Should().Be(4);
        System.Text.RegularExpressions.Regex.Matches(source, @"\.RequireAuthorization\(""SystemAdmin""\)\s*\.RequireDocketingAdministrator\(\)").Count.Should().Be(4);
        source.Should().NotContain("AllowAnonymous");
    }

    private void NothingTouched()
    {
        _fixture.SettingsRows.Calls.Should().BeEmpty();
        _fixture.Rig.RuleSets.Calls.Should().BeEmpty();
    }

    private static HttpRequestMessage Request(string method, string url) =>
        method == "POST"
            ? new HttpRequestMessage(HttpMethod.Post, url) { Content = Json("{}") }
            : new HttpRequestMessage(HttpMethod.Get, url);

    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    private static async Task<(string? ErrorCode, string? ReasonCode, JsonElement Body)> Problem(HttpResponseMessage response)
    {
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        return (
            body.TryGetProperty("errorCode", out var code) ? code.GetString() : null,
            body.TryGetProperty("reasonCode", out var reason) ? reason.GetString() : null,
            body);
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "server", "api")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
