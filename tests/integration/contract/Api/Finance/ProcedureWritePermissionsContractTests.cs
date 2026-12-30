using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Xunit;
using Host = Sprk.Bff.Api.Tests.Api.Finance.ProcedureEndpointsTests.Host;

namespace Sprk.Bff.Api.Tests.Api.Finance;

/// <summary>
/// ebilling-r1 task 196 (owner option A; uac-r2 conditions 1-3): <c>GET /api/finance/procedures/{id}</c> carries the caller's Procedure write
/// flags (<see cref="ProcedurePermissions"/>, and <see cref="ProcedureVersionView.CanUploadFile"/> / <see cref="ProcedureVersionView.CanDraft"/>
/// on each Draft version), computed from each write route's own declaration. One host (<see cref="ProcedureEndpointsTests.Host"/>) maps the
/// REAL routes and filters; every service call a write route reaches after its authorization answers the marker refusal 409
/// <see cref="Reached"/>, so "the route allowed the caller" is "the answer carries the marker". The flag and its route are asked of the same
/// caller, rights and probe across the role matrix (the approach of <see cref="RecordWritePermissionsContractTests"/>, task 084g).
/// </summary>
public sealed class ProcedureWritePermissionsContractTests
{
    private const string Base = "/api/finance/procedures";
    private const string Reached = "test.reached";
    private const string ProcedureSet = "sprk_procedures";
    private static readonly Guid ProcedureId = ProcedureEndpointsTests.ProcedureId;
    private static readonly Guid VersionId = ProcedureEndpointsTests.VersionId;

    /// <summary>Each write route by its <c>WithName</c>, as the test calls it (<see cref="ProcedureEndpoints.FlagOfWriteRoute"/> keys).</summary>
    private static readonly IReadOnlyDictionary<string, (string Method, string Url)> Routes = new Dictionary<string, (string, string)>
    {
        ["CreateProcedure"] = ("POST", Base),
        ["UpdateProcedure"] = ("PATCH", $"{Base}/{ProcedureId}"),
        ["CreateProcedureVersion"] = ("POST", $"{Base}/{ProcedureId}/versions"),
        ["ChangeProcedureVersionDates"] = ("PATCH", $"{Base}/{ProcedureId}/versions/{VersionId}"),
        ["PublishProcedureVersion"] = ("POST", $"{Base}/{ProcedureId}/versions/{VersionId}/publish"),
        ["DraftProcedureVersionRules"] = ("POST", $"{Base}/{ProcedureId}/versions/{VersionId}/draft"),
        ["PutProcedureVersionFile"] = ("PUT", $"{Base}/{ProcedureId}/versions/{VersionId}/file"),
        ["RetireProcedureVersion"] = ("POST", $"{Base}/{ProcedureId}/versions/{VersionId}/retire"),
        ["PreviewRetireProcedure"] = ("GET", $"{Base}/{ProcedureId}/retire-preview"),
        ["RetireProcedure"] = ("POST", $"{Base}/{ProcedureId}/retire"),
    };

    /// <summary>The preview's checks are a subset of the retire's: its flag (CanRetire) implies the preview, not the other way round.</summary>
    private const string SubsetRoute = "PreviewRetireProcedure";

    private static readonly string[] AllFlags =
    {
        "CanCreate", "CanEdit", "CanChangeVersion", "CanRetireVersion", "CanAddVersion", "CanPublish", "CanRetire", "CanUploadFile", "CanDraft",
    };

    // ═══════════════════════════════════════════════════════════════════════════
    // The role matrix
    // ═══════════════════════════════════════════════════════════════════════════

    private sealed record Role(string Name, ProcedureType Type, Action<Host> Arrange, string[] Expected);

    private static string[] AllBut(params string[] not) => AllFlags.Except(not).ToArray();

    private static readonly Role[] Matrix =
    {
        new("billing admin with Write on the Procedure", ProcedureType.Guideline, h => h.GrantAdmin(), AllFlags),
        new("Read only on the Procedure, no privilege", ProcedureType.Guideline,
            h => h.Access.Grant(ProcedureSet, ProcedureId, AccessRights.Read), Array.Empty<string>()),
        new("billing admin with only Read on the Procedure", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Access.Grant(ProcedureSet, ProcedureId, AccessRights.Read); }, new[] { "CanCreate" }), // create names no record
        new("Write on the Procedure without the billing-admin marker", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Probe.Release(BillingAdminAuthorization.WriteRuleSetPrivilege); }, Array.Empty<string>()),
        new("billing admin without Write on sprk_policy", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Probe.Release(BillingAdminAuthorization.WritePolicyPrivilege); }, AllBut("CanPublish", "CanRetire")),
        new("billing admin without Write on sprk_policyversion", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Probe.Release(BillingAdminAuthorization.WritePolicyVersionPrivilege); }, AllBut("CanPublish", "CanDraft")),
        new("billing admin without Create on sprk_policyversion", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Probe.Release(BillingAdminAuthorization.CreatePolicyVersionPrivilege); }, AllBut("CanAddVersion", "CanDraft")),
        new("billing admin without Create on sprk_policy", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Probe.Release(BillingAdminAuthorization.CreatePolicyPrivilege); }, AllBut("CanDraft")),
        new("billing admin with only Read on the version", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Files.GrantVersion(VersionId, ProcedureId, AccessRights.Read); },
            AllBut("CanUploadFile", "CanDraft")),
        new("billing admin with Write on the Procedure and no Read on the version", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Files.HideVersion(VersionId, ProcedureId); },
            AllBut("CanUploadFile", "CanDraft")),
        new("billing admin without Read on the Procedure's rule set", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Access.Grant("sprk_rulesets", ProcedureEndpointsTests.SetId, AccessRights.None); }, AllBut("CanDraft")),
        new("billing admin on a Rate card Procedure without Create on the card tables", ProcedureType.RateCard,
            h => h.GrantAdmin(), AllBut("CanAddVersion")),
        new("billing admin on a Rate card Procedure with Create on the card tables", ProcedureType.RateCard,
            h =>
            {
                h.GrantAdmin();
                h.Probe.Hold(RateCardImportEndpoints.CreateRateCardPrivilege);
                h.Probe.Hold(RateCardImportEndpoints.CreateRatePrivilege);
            },
            AllFlags),
        new("billing admin whose Write on sprk_policy has no answer (a fault)", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Probe.FaultFor.Add(BillingAdminAuthorization.WritePolicyPrivilege); }, AllBut("CanPublish", "CanRetire")),
        new("billing admin whose Create on sprk_procedure has no answer (a fault)", ProcedureType.Guideline,
            h => { h.GrantAdmin(); h.Probe.FaultFor.Add(BillingAdminAuthorization.CreateProcedurePrivilege); }, AllBut("CanCreate")),
        new("billing admin on a Rate card Procedure with Create on the card only", ProcedureType.RateCard,
            h => { h.GrantAdmin(); h.Probe.Hold(RateCardImportEndpoints.CreateRateCardPrivilege); }, AllBut("CanAddVersion")),
    };

    public static TheoryData<string> RoleNames
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var role in Matrix)
            {
                data.Add(role.Name);
            }

            return data;
        }
    }

    private static ProcedureView View(ProcedureType type, string versionStatus = "Draft") => new(
        ProcedureId, "Acme OCG", null, type.ToString(), "AllRecords", null, null, null, null, "Active", null, ProcedureEndpointsTests.SetId,
        new[] { new ProcedureVersionView(VersionId, 1, versionStatus, null, null, null) });

    private static RuleSetOutcome<T> Marker<T>() where T : class => RuleSetOutcome<T>.Refused(StatusCodes.Status409Conflict, Reached, "reached");

    /// <summary>Every service call a write route reaches after its authorization answers <see cref="Reached"/>; the GET answers the view.</summary>
    private static async Task<Host> StartAsync(ProcedureType type, string versionStatus = "Draft")
    {
        var host = await Host.StartAsync(admin: false);
        host.ProcedureIs(type);
        host.Service.Setup(s => s.GetAsync(ProcedureId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<ProcedureView>.Done(View(type, versionStatus)));
        host.Service.Setup(s => s.CreateAsync(It.IsAny<ProcedureCreateRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProcedureView>());
        host.Service.Setup(s => s.UpdateAsync(ProcedureId, It.IsAny<ProcedureUpdateRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProcedureView>());
        host.Service.Setup(s => s.CreateVersionAsync(ProcedureId, It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<Guid?>(), It.IsAny<ProcedureType>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProcedureVersionCreated>());
        host.Service.Setup(s => s.ChangeDatesAsync(ProcedureId, VersionId, It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<bool>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProcedureVersionView>());
        host.Service.Setup(s => s.GetDraftVersionForFileAsync(ProcedureId, VersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProcedureVersionView>());
        host.Service.Setup(s => s.PublishVersionAsync(ProcedureId, VersionId, It.IsAny<DateOnly?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProcedureVersionPublished>());
        host.Service.Setup(s => s.RetireVersionAsync(ProcedureId, VersionId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProcedureVersionView>());
        host.Service.Setup(s => s.PreviewRetireAsync(ProcedureId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProcedureRetirePreview>());
        host.Service.Setup(s => s.RetireAsync(ProcedureId, It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProcedureRetired>());
        host.RuleSets.Setup(r => r.GetDraftSourceAsync(ProcedureId, VersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<DraftSource>());
        return host;
    }

    private static HttpContent? BodyFor(string method, string url)
    {
        if (url.EndsWith("/file", StringComparison.Ordinal))
        {
            var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(new byte[] { 1 }), "file", "ocg.pdf");
            return form;
        }

        return method is "PATCH" or "PUT" or "POST" ? JsonContent.Create(new { }) : null;
    }

    private static async Task<bool> RouteAllowsAsync(Host host, string route)
    {
        var (method, url) = Routes[route];
        var response = await host.Client.SendAsync(RateCardImportEndpointsTests.Req(method, url, content: BodyFor(method, url)));
        var body = await response.Content.ReadAsStringAsync();
        return response.StatusCode == HttpStatusCode.Conflict && body.Contains($"\"{Reached}\"", StringComparison.Ordinal);
    }

    /// <summary>
    /// The list's create flag: <c>GET /permissions</c> answers 200 <c>{ canCreate: true }</c>, or a refusal the page reads as false. Any 200
    /// must say true; the refusal carries no flag.
    /// </summary>
    private static async Task<bool> CanCreateAsync(Host host)
    {
        var response = await host.Client.SendAsync(RateCardImportEndpointsTests.Req("GET", $"{Base}/permissions"));
        var body = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK)
        {
            body.Should().NotContain("canCreate", "a refusal carries no flag");
            return false;
        }

        var json = JsonNode.Parse(body)!.AsObject();
        json.Select(p => p.Key).Should().BeEquivalentTo(new[] { "canCreate" }, "the route returns the create right only, no record data");
        json["canCreate"]!.GetValue<bool>().Should().BeTrue("the handler is reached only by a caller the create declaration allows");
        return true;
    }

    /// <summary>The flags by name: the list's create flag, the GET's Procedure six and the one version's two (asserting the GET's 200).</summary>
    private static async Task<Dictionary<string, bool?>> FlagsAsync(Host host)
    {
        var response = await host.Client.SendAsync(RateCardImportEndpointsTests.Req("GET", $"{Base}/{ProcedureId}"));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        var permissions = json["permissions"]!.AsObject();
        var version = json["versions"]![0]!.AsObject();
        var flags = new Dictionary<string, bool?>(StringComparer.Ordinal);
        foreach (var flag in AllFlags.Where(f => f != "CanCreate"))
        {
            var camel = char.ToLowerInvariant(flag[0]) + flag[1..];
            var node = flag is "CanUploadFile" or "CanDraft" ? version[camel] : permissions[camel];
            flags[flag] = node?.GetValue<bool>();
        }

        flags["CanCreate"] = await CanCreateAsync(host);
        return flags;
    }

    [Theory(DisplayName = "196 must-fire / must-not-fire: across the role matrix each flag is true exactly when its write route lets the caller through (flag <=> route)")]
    [MemberData(nameof(RoleNames))]
    public async Task EachFlag_IsTrue_ExactlyWhenItsRouteAllowsTheCaller(string roleName)
    {
        var role = Matrix.Single(r => r.Name == roleName);
        await using var host = await StartAsync(role.Type);
        role.Arrange(host);

        var flags = await FlagsAsync(host);

        flags.Where(f => f.Value == true).Select(f => f.Key).Should().BeEquivalentTo(role.Expected, $"the expected flags of '{role.Name}'");
        foreach (var (route, flag) in ProcedureEndpoints.FlagOfWriteRoute.Where(e => Routes.ContainsKey(e.Key)))
        {
            var allowed = await RouteAllowsAsync(host, route);
            if (route == SubsetRoute)
            {
                if (flags[flag] == true)
                {
                    allowed.Should().BeTrue($"{flag} implies {route} (its checks are a subset), for '{role.Name}'");
                }

                continue;
            }

            allowed.Should().Be(flags[flag] == true, $"{flag} stands for {route}, for '{role.Name}'");
        }
    }

    [Theory(DisplayName = "ISS-083: the two rate card flags follow the rate card routes' own privileges and Write on the Procedure, on a Rate card Procedure only")]
    [InlineData(ProcedureType.RateCard, true, true, null, true, true)]
    [InlineData(ProcedureType.RateCard, true, false, null, false, false)] // Read only on the Procedure
    [InlineData(ProcedureType.RateCard, true, true, "prvCreatesprk_ratecardrate", false, true)] // the import alone creates rates
    [InlineData(ProcedureType.RateCard, true, true, "prvCreatesprk_ratecard", false, false)]
    [InlineData(ProcedureType.RateCard, false, true, null, false, false)]
    [InlineData(ProcedureType.Guideline, true, true, null, false, false)]
    public async Task TheRateCardFlags_FollowTheirRoutes(ProcedureType type, bool cardPrivileges, bool write, string? missing, bool import, bool manage)
    {
        await using var host = await StartAsync(type);
        host.GrantAdmin();
        if (cardPrivileges)
        {
            foreach (var p in new[] { RateCardImportEndpoints.CreateRateCardPrivilege, RateCardImportEndpoints.CreateRatePrivilege, RateCardImportEndpoints.CreateTimekeeperPrivilege })
            {
                host.Probe.Hold(p);
            }
        }

        if (missing is not null) host.Probe.Release(missing);
        if (!write) host.Access.Grant(ProcedureSet, ProcedureId, AccessRights.Read);

        var response = await host.Client.SendAsync(RateCardImportEndpointsTests.Req("GET", $"{Base}/{ProcedureId}"));

        var permissions = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["permissions"]!;
        permissions["canImportRateCards"]!.GetValue<bool>().Should().Be(import);
        permissions["canManageRateCards"]!.GetValue<bool>().Should().Be(manage);
    }

    [Fact(DisplayName = "196 must-fire: a caller with Read only on the Procedure gets every flag false, the version's two included")]
    public async Task ReadOnlyCaller_GetsEveryFlagFalse()
    {
        await using var host = await StartAsync(ProcedureType.Guideline);
        host.Access.Grant(ProcedureSet, ProcedureId, AccessRights.Read);

        var flags = await FlagsAsync(host);

        flags.Values.Should().AllSatisfy(v => v.Should().BeFalse());
    }

    [Fact(DisplayName = "196 must-fire: a version that is not a Draft has both version flags false, for a caller who holds every right")]
    public async Task ANonDraftVersion_HasBothVersionFlagsFalse()
    {
        await using var host = await StartAsync(ProcedureType.Guideline, versionStatus: "Active");
        host.GrantAdmin();

        var flags = await FlagsAsync(host);

        flags["CanUploadFile"].Should().BeFalse();
        flags["CanDraft"].Should().BeFalse();
        flags["CanEdit"].Should().BeTrue();
    }

    [Fact(DisplayName = "196 must-fire (uac-r2 condition 2): a privilege question with no answer gives false for the flags that declare it; the GET still answers 200")]
    public async Task APrivilegeFault_GivesFalse_AndTheGetStillAnswers()
    {
        await using var host = await StartAsync(ProcedureType.Guideline);
        host.GrantAdmin();
        host.Probe.FaultFor.Add(BillingAdminAuthorization.WritePolicyPrivilege);

        var flags = await FlagsAsync(host);

        flags.Where(f => f.Value == true).Select(f => f.Key).Should().BeEquivalentTo(AllBut("CanPublish", "CanRetire"));
    }

    [Fact(DisplayName = "196 must-fire (uac-r2 condition 2): a record-rights answer Dataverse did not complete gives every flag false; the GET still answers 200")]
    public async Task ARecordRightsFault_GivesEveryFlagFalse_AndTheGetStillAnswers()
    {
        await using var host = await StartAsync(ProcedureType.Guideline);
        host.GrantAdmin();
        host.Access.Fault(ProcedureSet, ProcedureId); // a degraded Read: the GET's Read holds, the Write cannot be told

        var flags = await FlagsAsync(host);

        flags.Where(f => f.Value == true).Select(f => f.Key).Should().BeEquivalentTo(new[] { "CanCreate" }, "create asks nothing about the Procedure");
    }

    [Fact(DisplayName = "196 must-fire: the create flag route answers a privilege fault with the filter's 403 system_failure, never 200")]
    public async Task ThePermissionsRoute_OnAPrivilegeFault_IsTheFiltersFaultAnswer()
    {
        await using var host = await StartAsync(ProcedureType.Guideline);
        host.GrantAdmin();
        host.Probe.ThrowOnEveryCall = new HttpRequestException("simulated Dataverse fault");

        var response = await host.Client.SendAsync(RateCardImportEndpointsTests.Req("GET", $"{Base}/permissions"));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        body.Should().Contain(Sprk.Bff.Api.Api.Filters.FinanceAuthorizationFilter.SystemFailureReasonCode);
        body.Should().NotContain("canCreate");
    }

    [Fact(DisplayName = "196 must-fire: a caller without Create on sprk_procedure gets the filter's 403 from the permissions route and is refused at POST")]
    public async Task ThePermissionsRoute_WithoutTheCreatePrivilege_Is403()
    {
        await using var host = await StartAsync(ProcedureType.Guideline);
        host.GrantAdmin();
        host.Probe.Release(BillingAdminAuthorization.CreateProcedurePrivilege);

        var response = await host.Client.SendAsync(RateCardImportEndpointsTests.Req("GET", $"{Base}/permissions"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RouteAllowsAsync(host, "CreateProcedure")).Should().BeFalse();
    }

    [Theory(DisplayName = "196 must-fire (uac-r2 condition 2): no answer to the version's rights question, or a timeout reading the version for it (ISS-082), gives false for the version flags only; the GET still answers 200")]
    [InlineData("no answer")]
    [InlineData("timeout")]
    public async Task AVersionRightsFault_GivesFalseForTheVersionFlags(string fault)
    {
        await using var host = await StartAsync(ProcedureType.Guideline);
        host.GrantAdmin();
        if (fault == "timeout")
        {
            host.Files.Dataverse.RetrieveFault = new TaskCanceledException("simulated Dataverse timeout");
        }
        else
        {
            host.Files.Probe.Fault = new HttpRequestException("simulated Dataverse fault");
        }

        var flags = await FlagsAsync(host);

        flags.Where(f => f.Value == true).Select(f => f.Key).Should().BeEquivalentTo(AllBut("CanUploadFile", "CanDraft"));
    }

    [Fact(DisplayName = "ISS-082: a timeout finding the Procedure's rule set is a refusal of the draft's rights: only CanDraft is false")]
    public async Task ATimeoutFindingTheRuleSet_GivesFalseForCanDraftOnly()
    {
        await using var host = await StartAsync(ProcedureType.Guideline);
        host.GrantAdmin();
        host.RuleSets.Setup(r => r.ProcedureRuleSetIdAsync(ProcedureId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("simulated HttpClient timeout"));

        var flags = await FlagsAsync(host);

        flags.Where(f => f.Value == true).Select(f => f.Key).Should().BeEquivalentTo(AllBut("CanDraft"));
    }

    [Theory(DisplayName = "196 must-fire (uac-r2 condition 3): a refused GET carries no flags (no Read is 403; an unknown Procedure is 404)")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedGet_CarriesNoFlags(bool unknown)
    {
        await using var host = await StartAsync(ProcedureType.Guideline);
        if (unknown)
        {
            host.GrantAdmin();
            host.Service.Setup(s => s.GetAsync(ProcedureId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(RuleSetOutcome<ProcedureView>.Refused(404, "procedure.not_found", "The Procedure was not found."));
        }

        var response = await host.Client.SendAsync(RateCardImportEndpointsTests.Req("GET", $"{Base}/{ProcedureId}"));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(unknown ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden);
        body.Should().NotContainAny("permissions", "canEdit", "canUploadFile", "canDraft");
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // One flag per write route (uac-r2 condition 1)
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>The write routes the host maps under the Procedures prefix: every non-GET endpoint, plus the retire preview.</summary>
    private static IReadOnlyList<string> MappedWriteRoutes(IServiceProvider services) =>
        services.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith(Base, StringComparison.OrdinalIgnoreCase))
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Any(m => m != "GET") == true
                        || e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == SubsetRoute)
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? $"(unnamed) {e.RoutePattern.RawText}")
            .ToList();

    private static IReadOnlyList<string> FlagTableViolations(IReadOnlyList<string> mapped, IReadOnlyDictionary<string, string> table) =>
        mapped.Where(r => !table.ContainsKey(r) || string.IsNullOrWhiteSpace(table[r])).Select(r => $"{r}: a write route with no flag")
            .Concat(table.Keys.Where(k => !mapped.Contains(k)).Select(k => $"{k}: a flag for a route that is not mapped"))
            .Concat(mapped.GroupBy(r => r).Where(g => g.Count() > 1).Select(g => $"{g.Key}: mapped {g.Count()} times"))
            .ToList();

    [Fact(DisplayName = "196 guard: every Procedures write route the host maps (and the retire preview) has exactly one flag, and every flag's route is mapped")]
    public async Task EveryWriteRoute_HasExactlyOneFlag()
    {
        await using var host = await Host.StartAsync();

        var mapped = MappedWriteRoutes(host.Services);

        mapped.Should().HaveCountGreaterThanOrEqualTo(10, "not vacuous: the Procedures routes were mapped");
        FlagTableViolations(mapped, ProcedureEndpoints.FlagOfWriteRoute).Should().BeEmpty();
        Routes.Keys.Should().BeEquivalentTo(ProcedureEndpoints.FlagOfWriteRoute.Keys, "the matrix calls every flagged route");
        ProcedureEndpoints.FlagOfWriteRoute.Values.Should().OnlyContain(f => AllFlags.Contains(f), "every flag is one the matrix reads");
    }

    [Fact(DisplayName = "196 guard must-fire: a planted write route with no flag, and a flag whose route is gone, are each reported")]
    public void TheGuard_Fires_OnAWriteRouteWithoutAFlag()
    {
        var mapped = ProcedureEndpoints.FlagOfWriteRoute.Keys.Where(k => k != "RetireProcedure").Append("PlantedWrite").ToList();

        var violations = FlagTableViolations(mapped, ProcedureEndpoints.FlagOfWriteRoute);

        violations.Should().HaveCount(2);
        violations.Should().Contain(v => v.StartsWith("PlantedWrite: a write route with no flag", StringComparison.Ordinal));
        violations.Should().Contain(v => v.StartsWith("RetireProcedure: a flag for a route that is not mapped", StringComparison.Ordinal));
    }
}
