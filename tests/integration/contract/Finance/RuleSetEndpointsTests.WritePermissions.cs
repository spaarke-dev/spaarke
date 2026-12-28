using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Services.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Finance;

/// <summary>
/// ISS-076 (#4301, task 196 owner option A): <c>GET /api/finance/rulesets/{ruleSetId}</c> carries the caller's rule set write flags
/// (<see cref="RuleSetPermissions"/>), computed from each write route's own declaration. The host (<see cref="Host"/>) maps the REAL routes and
/// filters; every service call a write route reaches after its authorization answers the marker refusal 409 <see cref="Reached"/>, so "the route
/// allowed the caller" is "the answer carries the marker". The flag and its route are asked of the same caller, rights and probe across the role
/// matrix (the approach of <see cref="ProcedureWritePermissionsContractTests"/>).
/// </summary>
public sealed partial class RuleSetEndpointsTests
{
    private const string Reached = "test.reached";

    /// <summary>Each write route by its <c>WithName</c> (<see cref="RuleSetEndpoints.FlagOfWriteRoute"/> keys), with a body that passes its own validation.</summary>
    private static readonly IReadOnlyDictionary<string, (string Method, string Url, object Body)> WriteRoutes =
        new Dictionary<string, (string, string, object)>
        {
            ["EditRuleSetProposal"] = ("PATCH", $"{Base}/{SetId}/proposals/{PolicyId}", new { headline = "x" }),
            ["AcceptRuleSetProposal"] = ("POST", $"{Base}/{SetId}/proposals/{PolicyId}/accept", new { rowVersion = "4711" }),
            ["RejectRuleSetProposal"] = ("POST", $"{Base}/{SetId}/proposals/{PolicyId}/reject", new { rowVersion = "4711", reason = "Wrong limit." }),
            ["PublishRuleSet"] = ("POST", $"{Base}/{SetId}/publish", new { effectiveDate = "2027-01-01" }),
            ["AssignRuleSet"] = ("PUT", $"{Base}/{SetId}/assignment", new { scope = "ClientDefault" }),
            ["SetRuleSetVisibility"] = ("PUT", $"{Base}/{SetId}/visibility", new { visibleToFirms = true }),
        };

    private static readonly string[] AllFlags = { "CanEditRule", "CanDecideRule", "CanPublish", "CanAssign", "CanSetVisibility" };

    private static string[] AllFlagsBut(params string[] not) => AllFlags.Except(not).ToArray();

    // ═══════════════════════════════════════════════════════════════════════════
    // The role matrix
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>A role: the privileges it holds and, when the set belongs to a Procedure, its rights on that Procedure (null: a legacy set).</summary>
    private sealed record PermissionRole(string Name, AccessRights? OnProcedure, Action<Host> Arrange, string[] Expected);

    private static void Holds(Host host, params string[] privileges)
    {
        foreach (var p in privileges)
        {
            host.Probe.Hold(p);
        }
    }

    private static readonly PermissionRole[] PermissionMatrix =
    {
        new("billing admin on a legacy set (no Procedure)", null, h => h.GrantAdmin(), AllFlags),
        new("billing admin with Read and Write on the set's Procedure", AccessRights.Read | AccessRights.Write, h => h.GrantAdmin(), AllFlags),
        new("billing admin with only Read on the set's Procedure", AccessRights.Read, h => h.GrantAdmin(),
            new[] { "CanPublish", "CanAssign", "CanSetVisibility" }),
        new("the billing-admin marker only (a Billing Rule Reader)", AccessRights.Read | AccessRights.Write,
            h => Holds(h, BillingAdminAuthorization.WriteRuleSetPrivilege), new[] { "CanAssign", "CanSetVisibility" }),
        new("the marker only, with only Read on the set's Procedure", AccessRights.Read,
            h => Holds(h, BillingAdminAuthorization.WriteRuleSetPrivilege), new[] { "CanAssign", "CanSetVisibility" }),
        new("billing admin without Create on sprk_policyversion", AccessRights.Read | AccessRights.Write,
            h => { h.GrantAdmin(); h.Probe.Release(BillingAdminAuthorization.CreatePolicyVersionPrivilege); }, AllFlagsBut("CanEditRule")),
        new("billing admin without Write on sprk_policyversion", AccessRights.Read | AccessRights.Write,
            h => { h.GrantAdmin(); h.Probe.Release(BillingAdminAuthorization.WritePolicyVersionPrivilege); }, new[] { "CanAssign", "CanSetVisibility" }),
        new("billing admin without Write on sprk_policy", AccessRights.Read | AccessRights.Write,
            h => { h.GrantAdmin(); h.Probe.Release(BillingAdminAuthorization.WritePolicyPrivilege); }, AllFlagsBut("CanPublish")),
        new("billing admin whose Write on sprk_policy has no answer (a fault)", AccessRights.Read | AccessRights.Write,
            h => { h.GrantAdmin(); h.Probe.FaultFor.Add(BillingAdminAuthorization.WritePolicyPrivilege); }, AllFlagsBut("CanPublish")),
        new("billing admin whose Create on sprk_policyversion has no answer (a fault)", AccessRights.Read | AccessRights.Write,
            h => { h.GrantAdmin(); h.Probe.FaultFor.Add(BillingAdminAuthorization.CreatePolicyVersionPrivilege); }, AllFlagsBut("CanEditRule")),
    };

    public static TheoryData<string> PermissionRoleNames
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var role in PermissionMatrix)
            {
                data.Add(role.Name);
            }

            return data;
        }
    }

    private static RuleSetOutcome<T> Marker<T>() where T : class => RuleSetOutcome<T>.Refused(StatusCodes.Status409Conflict, Reached, "reached");

    /// <summary>A host whose GET answers the set and whose every write service call answers <see cref="Reached"/>; the set belongs to a new
    /// Procedure on which the caller holds <paramref name="onProcedure"/>, or to none when it is null.</summary>
    private static async Task<Host> StartForPermissionsAsync(AccessRights? onProcedure)
    {
        var host = await Host.StartAsync(admin: false);
        if (onProcedure is { } rights)
        {
            var procedureId = Guid.NewGuid();
            SetBelongsToProcedure(host, procedureId);
            host.Access.Grant("sprk_procedures", procedureId, rights);
        }

        ServiceReadsTheSet(host);
        host.Service.Setup(s => s.EditAsync(SetId, PolicyId, It.IsAny<ProposalEdit>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<ProposalEdited>());
        host.Service.Setup(s => s.DecideAsync(SetId, PolicyId, It.IsAny<bool>(), It.IsAny<long>(), It.IsAny<CancellationToken>(), It.IsAny<string?>()))
            .ReturnsAsync(Marker<ProposalView>());
        host.Service.Setup(s => s.PublishAsync(SetId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<RuleSetPublished>());
        host.Service.Setup(s => s.AssignAsync(SetId, It.IsAny<RuleSetScope>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<RuleSetSummary>());
        host.Service.Setup(s => s.SetVisibilityAsync(SetId, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Marker<RuleSetSummary>());
        return host;
    }

    private static async Task<bool> RouteAllowsAsync(Host host, string route)
    {
        var (method, url, body) = WriteRoutes[route];
        var response = await host.Client.SendAsync(Req(method, url, content: JsonContent.Create(body)));
        var text = await response.Content.ReadAsStringAsync();
        return response.StatusCode == HttpStatusCode.Conflict && text.Contains($"\"{Reached}\"", StringComparison.Ordinal);
    }

    /// <summary>The GET's flags by name (asserting its 200 and the five members, camelCase, nothing else).</summary>
    private static async Task<Dictionary<string, bool>> FlagsAsync(Host host)
    {
        var response = await host.Client.SendAsync(Req("GET", $"{Base}/{SetId}"));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var permissions = (await Json(response))["permissions"]!.AsObject();
        var camel = AllFlags.Select(f => char.ToLowerInvariant(f[0]) + f[1..]).ToArray();
        permissions.Select(p => p.Key).Should().BeEquivalentTo(camel, "one flag per write route family, nothing else");
        return AllFlags.Zip(camel).ToDictionary(p => p.First, p => permissions[p.Second]!.GetValue<bool>(), StringComparer.Ordinal);
    }

    [Theory(DisplayName = "ISS-076 must-fire / must-not-fire: across the role matrix each rule set flag is true exactly when its write route lets the caller through (flag <=> route)")]
    [MemberData(nameof(PermissionRoleNames))]
    public async Task EachRuleSetFlag_IsTrue_ExactlyWhenItsRouteAllowsTheCaller(string roleName)
    {
        var role = PermissionMatrix.Single(r => r.Name == roleName);
        await using var host = await StartForPermissionsAsync(role.OnProcedure);
        role.Arrange(host);

        var flags = await FlagsAsync(host);

        flags.Where(f => f.Value).Select(f => f.Key).Should().BeEquivalentTo(role.Expected, $"the expected flags of '{role.Name}'");
        foreach (var (route, flag) in RuleSetEndpoints.FlagOfWriteRoute)
        {
            (await RouteAllowsAsync(host, route)).Should().Be(flags[flag], $"{flag} stands for {route}, for '{role.Name}'");
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // The drift guard: every privilege a rule sets route can declare, one at a time
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>Every privilege name <see cref="BillingAdminAuthorization"/> declares (its public <c>*Privilege</c> constants, by reflection),
    /// so a privilege added to ANY route declaration is covered without editing this test.</summary>
    private static readonly string[] DeclarableRuleSetPrivileges =
        typeof(BillingAdminAuthorization)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string) && f.Name.EndsWith("Privilege", StringComparison.Ordinal))
            .Select(f => (string)f.GetRawConstantValue()!)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

    public static TheoryData<string, bool> EveryPrivilegeAloneRoles
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var privilege in DeclarableRuleSetPrivileges)
            {
                data.Add(privilege, false); // the caller holds everything but this one
                data.Add(privilege, true); // the caller holds everything, but this one's probe faults
            }

            return data;
        }
    }

    [Fact(DisplayName = "ISS-076 drift guard: the reflected privileges cover the ones the flagged routes declare (not vacuous)")]
    public void TheReflectedPrivileges_CoverEveryOneTheFlaggedRoutesDeclare()
    {
        DeclarableRuleSetPrivileges.Should().HaveCountGreaterThanOrEqualTo(7);
        var declared = new[]
        {
            BillingAdminAuthorization.Admin(), BillingAdminAuthorization.EditRule(), BillingAdminAuthorization.DecideRule(),
            BillingAdminAuthorization.Publish(), BillingAdminAuthorization.CreateRuleSet(), BillingAdminAuthorization.DraftRules(),
        }.SelectMany(t => t.Checks).Select(c => c.Operation).Distinct();

        DeclarableRuleSetPrivileges.Should().Contain(declared);
    }

    [Theory(DisplayName = "ISS-076 drift guard must-fire: for each privilege, a caller lacking only it (or whose probe for it faults) gets, on every flag, exactly its route's answer")]
    [MemberData(nameof(EveryPrivilegeAloneRoles))]
    public async Task EachFlag_EqualsItsRoutesAnswer_ForACallerWhoseOnlyDifference_IsOnePrivilege(string privilege, bool faults)
    {
        await using var host = await StartForPermissionsAsync(AccessRights.Read | AccessRights.Write);
        Holds(host, DeclarableRuleSetPrivileges);
        if (faults)
        {
            host.Probe.FaultFor.Add(privilege);
        }
        else
        {
            host.Probe.Release(privilege);
        }

        var who = $"a caller {(faults ? "whose probe for" : "lacking only")} {privilege}{(faults ? " faults" : string.Empty)}";
        var get = await host.Client.SendAsync(Req("GET", $"{Base}/{SetId}"));
        if (get.StatusCode == HttpStatusCode.Forbidden)
        {
            // The GET is itself behind the billing-admin declaration (Admin()): without that privilege there are no flags, and no write route lets the caller through.
            foreach (var route in RuleSetEndpoints.FlagOfWriteRoute.Keys)
            {
                (await RouteAllowsAsync(host, route)).Should().BeFalse($"the GET refused {who}, so {route} must refuse too");
            }

            return;
        }

        var flags = await FlagsAsync(host);

        foreach (var (route, flag) in RuleSetEndpoints.FlagOfWriteRoute)
        {
            (await RouteAllowsAsync(host, route)).Should().Be(flags[flag], $"{flag} stands for {route}, for {who}");
        }
    }

    [Fact(DisplayName = "ISS-076: the GET keeps its existing members and adds permissions (additive)")]
    public async Task TheGet_KeepsItsMembers_AndAddsPermissions()
    {
        await using var host = await StartForPermissionsAsync(null);
        host.GrantAdmin();

        var response = await host.Client.SendAsync(Req("GET", $"{Base}/{SetId}"));
        var json = await Json(response);

        json.Select(p => p.Key).Should().BeEquivalentTo(new[] { "ruleSet", "notConverted", "proposals", "permissions" });
        json["ruleSet"]!["id"]!.GetValue<Guid>().Should().Be(SetId);
        json["proposals"]!.AsArray().Should().HaveCount(1);
    }

    [Fact(DisplayName = "ISS-076 must-fire: a fault reading the set's Procedure for the Write check gives the edit and decision flags false; the GET still answers 200")]
    public async Task AProcedureReadFault_ForTheWriteCheck_GivesTheEditAndDecisionFlagsFalse()
    {
        await using var host = await StartForPermissionsAsync(null);
        host.GrantAdmin();
        var procedureId = Guid.NewGuid();
        host.Access.Grant("sprk_procedures", procedureId, AccessRights.Read | AccessRights.Write);
        // The GET's own Read filter reads the Procedure first; the flags' Write check reads it again, and that read faults.
        host.Service.SetupSequence(s => s.ProcedureOfRuleSetAsync(SetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(procedureId)
            .ThrowsAsync(new TaskCanceledException("simulated HttpClient timeout"));

        var flags = await FlagsAsync(host);

        flags.Where(f => f.Value).Select(f => f.Key).Should().BeEquivalentTo(new[] { "CanPublish", "CanAssign", "CanSetVisibility" });
    }

    [Fact(DisplayName = "ISS-076 review F2 must-fire: a client abort while reading the set's Procedure propagates (no 403 answered, nothing logged as an error)")]
    public async Task AClientAbort_ReadingTheSetsProcedure_Propagates_AndIsNotLoggedAsAnError()
    {
        await using var host = await Host.StartAsync();
        using var aborted = new CancellationTokenSource();
        aborted.Cancel();
        host.Service.Setup(s => s.ProcedureOfRuleSetAsync(SetId, It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException(aborted.Token));
        var logger = new Mock<Microsoft.Extensions.Logging.ILogger>();

        var act = () => BillingAdminAuthorization.CallerRightsOnTheRuleSetsProcedureRefusalAsync(
            new DefaultHttpContext(), SetId, "write", host.Service.Object, null!, logger.Object, aborted.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        VerifyErrorsLogged(logger, Times.Never());
    }

    [Fact(DisplayName = "ISS-076 review F2 must-not-fire: a timeout (a cancellation the request did not ask for) still fails closed with 403 system_failure, logged as an error")]
    public async Task ATimeout_ReadingTheSetsProcedure_StillFailsClosed_AndIsLoggedAsAnError()
    {
        await using var host = await Host.StartAsync();
        host.Service.Setup(s => s.ProcedureOfRuleSetAsync(SetId, It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException("simulated HttpClient timeout"));
        var logger = new Mock<Microsoft.Extensions.Logging.ILogger>();

        var refusal = await BillingAdminAuthorization.CallerRightsOnTheRuleSetsProcedureRefusalAsync(
            new DefaultHttpContext(), SetId, "write", host.Service.Object, null!, logger.Object, CancellationToken.None);

        refusal.Should().NotBeNull("the read did not answer: denied, as before");
        VerifyErrorsLogged(logger, Times.Once());
    }

    private static void VerifyErrorsLogged(Mock<Microsoft.Extensions.Logging.ILogger> logger, Times times) =>
        logger.Verify(
            l => l.Log(
                Microsoft.Extensions.Logging.LogLevel.Error, It.IsAny<Microsoft.Extensions.Logging.EventId>(), It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    // ═══════════════════════════════════════════════════════════════════════════
    // The outer catch of WithCallerPermissionsAsync: a fault gives every flag false; a cancelled request propagates
    // ═══════════════════════════════════════════════════════════════════════════

    private sealed class ThrowingServiceProvider(Exception toThrow) : IServiceProvider
    {
        public object? GetService(Type serviceType) => throw toThrow;
    }

    private static void VerifyWarningsLogged(Mock<Microsoft.Extensions.Logging.ILogger> logger, Times times) =>
        logger.Verify(
            l => l.Log(
                Microsoft.Extensions.Logging.LogLevel.Warning, It.IsAny<Microsoft.Extensions.Logging.EventId>(), It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    [Theory(DisplayName = "ISS-076 must-fire: a fault computing the flags (the first dependency resolved throws, or an OperationCanceledException the request did not ask for) gives every flag false and the detail back unchanged (the GET answers 200), logged at Warning")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFaultComputingTheFlags_GivesEveryFlagFalse_ReturnsTheDetail_AndLogsAWarning(bool cancellation)
    {
        await using var host = await Host.StartAsync();
        var detail = new RuleSetDetail(Summary(), null, new[] { Proposal() });
        Exception fault = cancellation ? new OperationCanceledException("simulated HttpClient timeout") : new InvalidOperationException("simulated");
        var http = new DefaultHttpContext { RequestServices = new ThrowingServiceProvider(fault) };
        var logger = new Mock<Microsoft.Extensions.Logging.ILogger>();

        var result = await RuleSetEndpoints.WithCallerPermissionsAsync(detail, SetId, host.Service.Object, null!, http, logger.Object, CancellationToken.None);

        result.Permissions.Should().Be(RuleSetPermissions.None);
        result.Should().BeEquivalentTo(detail with { Permissions = RuleSetPermissions.None }, "only the flags change; the set is returned as read");
        VerifyWarningsLogged(logger, Times.Once());
    }

    [Fact(DisplayName = "ISS-076 must-fire: a cancelled request propagates out of the flags (no detail answered, no Warning logged)")]
    public async Task ACancelledRequest_PropagatesOutOfTheFlags_AndIsNotLogged()
    {
        await using var host = await Host.StartAsync();
        using var aborted = new CancellationTokenSource();
        aborted.Cancel();
        var http = new DefaultHttpContext { RequestServices = new ThrowingServiceProvider(new OperationCanceledException(aborted.Token)) };
        var logger = new Mock<Microsoft.Extensions.Logging.ILogger>();

        var act = () => RuleSetEndpoints.WithCallerPermissionsAsync(
            new RuleSetDetail(Summary(), null, new[] { Proposal() }), SetId, host.Service.Object, null!, http, logger.Object, aborted.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        VerifyWarningsLogged(logger, Times.Never());
    }

    [Fact(DisplayName = "ISS-076 must-not-fire: the Procedure Write check is not asked when no flag needs it (no edit or decision privilege)")]
    public async Task TheProcedureWriteCheck_IsNotAsked_WhenNoFlagNeedsIt()
    {
        await using var host = await StartForPermissionsAsync(AccessRights.Read | AccessRights.Write);
        Holds(host, BillingAdminAuthorization.WriteRuleSetPrivilege);

        await FlagsAsync(host);

        host.Access.Calls.Where(c => c.Set == "sprk_procedures").Should().HaveCount(1, "only the GET's own Read filter asked the Procedure");
    }

    [Theory(DisplayName = "ISS-076 must-fire: a refused GET carries no flags (a non-admin is 403; an unknown set is 404)")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedRuleSetGet_CarriesNoFlags(bool unknown)
    {
        await using var host = await StartForPermissionsAsync(null);
        if (unknown)
        {
            host.GrantAdmin();
            host.Service.Setup(s => s.GetAsync(SetId, It.IsAny<CancellationToken>())).ReturnsAsync(RuleSetService.RuleSetNotFound<RuleSetDetail>());
        }

        var response = await host.Client.SendAsync(Req("GET", $"{Base}/{SetId}"));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(unknown ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden);
        body.Should().NotContainAny("permissions", "canEditRule", "canDecideRule", "canPublish", "canAssign", "canSetVisibility");
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // One flag per write route
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>The write routes the host maps under the rule sets prefix: every endpoint that is not a GET.</summary>
    private static IReadOnlyList<string> MappedRuleSetWriteRoutes(Host host) =>
        host.Routes
            .Where(e => (e.RoutePattern.RawText ?? string.Empty).StartsWith(Base, StringComparison.OrdinalIgnoreCase))
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Any(m => m != "GET") == true)
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? $"(unnamed) {e.RoutePattern.RawText}")
            .ToList();

    private static IReadOnlyList<string> RuleSetFlagTableViolations(IReadOnlyList<string> mapped, IReadOnlyDictionary<string, string> table) =>
        mapped.Where(r => !table.ContainsKey(r) || string.IsNullOrWhiteSpace(table[r])).Select(r => $"{r}: a write route with no flag")
            .Concat(table.Keys.Where(k => !mapped.Contains(k)).Select(k => $"{k}: a flag for a route that is not mapped"))
            .Concat(mapped.GroupBy(r => r).Where(g => g.Count() > 1).Select(g => $"{g.Key}: mapped {g.Count()} times"))
            .ToList();

    [Fact(DisplayName = "ISS-076 guard: every rule sets write route the host maps has exactly one flag, and every flag's route is mapped")]
    public async Task EveryRuleSetWriteRoute_HasExactlyOneFlag()
    {
        await using var host = await Host.StartAsync();

        var mapped = MappedRuleSetWriteRoutes(host);

        mapped.Should().HaveCountGreaterThanOrEqualTo(6, "not vacuous: the rule set routes were mapped");
        RuleSetFlagTableViolations(mapped, RuleSetEndpoints.FlagOfWriteRoute).Should().BeEmpty();
        WriteRoutes.Keys.Should().BeEquivalentTo(RuleSetEndpoints.FlagOfWriteRoute.Keys, "the matrix calls every flagged route");
        RuleSetEndpoints.FlagOfWriteRoute.Values.Should().OnlyContain(f => AllFlags.Contains(f), "every flag is one the GET returns");
        AllFlags.Should().OnlyContain(f => RuleSetEndpoints.FlagOfWriteRoute.Values.Contains(f), "every flag the GET returns stands for a route");
    }

    [Fact(DisplayName = "ISS-076 guard must-fire: a planted write route with no flag, and a flag whose route is gone, are each reported")]
    public void TheRuleSetGuard_Fires_OnAWriteRouteWithoutAFlag()
    {
        var mapped = RuleSetEndpoints.FlagOfWriteRoute.Keys.Where(k => k != "PublishRuleSet").Append("PlantedWrite").ToList();

        var violations = RuleSetFlagTableViolations(mapped, RuleSetEndpoints.FlagOfWriteRoute);

        violations.Should().HaveCount(2);
        violations.Should().Contain(v => v.StartsWith("PlantedWrite: a write route with no flag", StringComparison.Ordinal));
        violations.Should().Contain(v => v.StartsWith("PublishRuleSet: a flag for a route that is not mapped", StringComparison.Ordinal));
    }
}
