// specialist-legal-agents-contracts-r2 — Task 011 (2026-12-06): the per-caller tool list on the MCP route (spec FR-16, FR-09, NFR-01; ADR-039).
//
// WHAT THIS PROVES, on the PRODUCTION AddMcpModule / MapMcpEndpoints / A10 token filter over a real Kestrel listener (the McpCallerPathHost
// shape): a tool marked [McpProfileGoverned] is listed, and callable, only for a caller whose compiled agent profile names it, and the
// profile is the SIGNED-IN caller's (the token's oid), never another caller's:
//   * the REAL AgentProfileResolver (real CallerSystemUserResolver, store, compiler) over an in-memory Dataverse: two attorneys of one firm
//     see their own lists, also when their requests are in flight at once; a caller with no Dataverse user (CALLER_UNRESOLVED), a caller
//     flagged sprk_isexternal (CALLER_EXTERNAL, uac-r2 F1), a caller whose externality cannot be read (PROFILE_UNAVAILABLE) and a
//     firm with no profile (NO_PROFILE) see no governed tool, cannot call one, and the handler never runs;
//   * a profile never adds a tool: a name the catalogue does not list, or that belongs to another area, lists nothing;
//   * a tool not marked governed is listed to every signed-in caller; with no governed tool the profile service is never consulted;
//   * a profile service that throws, or is not registered, hides the governed tools and nothing else (fail closed, no widening).
// The probe tools are in the ProfileNarrowing namespace, which McpProbeTools.Served leaves out of the shared hosts.

using System.Collections.Concurrent;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Api.Mcp;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Sprk.Bff.Api.Tests.Auth.Mcp.ProfileNarrowing;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles.AgentProfileTestData;

namespace Sprk.Bff.Api.Tests.Auth.Mcp;

public sealed class McpProfileNarrowingTests
{
    private static readonly Type[] AllProbes =
    [
        typeof(GovernedNdaProbeTool),
        typeof(GovernedContractProbeTool),
        typeof(UngovernedProbeTool),
        typeof(OtherAreaGovernedProbeTool),
    ];

    private const string Nda = GovernedNdaProbeTool.ToolName;
    private const string Contract = GovernedContractProbeTool.ToolName;
    private const string Open = UngovernedProbeTool.ToolName;

    // ---- the real resolver behind the route ---------------------------------------------------------------------------------

    /// <summary>One firm profile that allows every governed probe (and a name no tool carries); attorney A narrows to NDA review, B to contract review, C states nothing.</summary>
    private static AgentProfileTestRig FirmWithTwoNarrowedAttorneys()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm(body: FirmBody() with
        {
            AllowedTools = [Nda, Contract, OtherAreaGovernedProbeTool.ToolName, "probe_profile_not_a_tool"],
        });
        rig.AddPerson(CallerAUser, new() { Kind = ProfileLayerKind.Person, AllowedTools = [Nda] });
        rig.AddPerson(CallerBUser, new() { Kind = ProfileLayerKind.Person, AllowedTools = [Contract] });
        return rig;
    }

    private static Task<McpCallerPathHost> StartWithResolver(AgentProfileTestRig rig, ProfileProbeCalls calls) =>
        McpCallerPathHost.StartAsync(AllProbes, services =>
        {
            services.AddSingleton(calls);
            services.AddSingleton<IAgentProfileToolAccess>(rig.Resolver);
        });

    /// <summary>The listed names are exactly <paramref name="expected"/> (ordinal order).</summary>
    private static void Listed(string[] actual, string because, params string[] expected) =>
        actual.Should().Equal(expected, because);

    private static string[] ToolNames(System.Text.Json.JsonElement list) =>
        list.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static Task<System.Text.Json.JsonElement> ListAsync(McpCallerPathHost host, Guid oid) =>
        host.RpcAsync("tools/list", new { }, McpTestHost.MintToken(oid));

    [Fact]
    public async Task ToolsList_TwoAttorneysWithDifferentProfiles_EachSeesOnlyTheirOwnGovernedTools()
    {
        var rig = FirmWithTwoNarrowedAttorneys();
        await using var host = await StartWithResolver(rig, new ProfileProbeCalls());

        var forA = ToolNames(await ListAsync(host, CallerAOid));
        var forB = ToolNames(await ListAsync(host, CallerBOid));
        var forC = ToolNames(await ListAsync(host, CallerCOid));

        Listed(forA, "A's person layer narrows the firm's list to NDA review; B's list never leaks in", Nda, Open);
        Listed(forB, "B's person layer narrows to contract review", Contract, Open);
        Listed(forC, "C states nothing: the firm's list, limited to the tools this area's catalogue has", Contract, Nda, Open);
    }

    [Fact]
    public async Task ToolsList_TwoAttorneysInFlightAtOnce_EachRequestSeesItsOwnCallersList()
    {
        var rig = FirmWithTwoNarrowedAttorneys();
        await using var host = await StartWithResolver(rig, new ProfileProbeCalls());

        for (var round = 0; round < 8; round++)
        {
            var lists = await Task.WhenAll(ListAsync(host, CallerAOid), ListAsync(host, CallerBOid), ListAsync(host, CallerAOid), ListAsync(host, CallerBOid));

            ToolNames(lists[0]).Should().Equal(Nda, Open);
            ToolNames(lists[1]).Should().Equal(Contract, Open);
            ToolNames(lists[2]).Should().Equal(Nda, Open);
            ToolNames(lists[3]).Should().Equal(Contract, Open);
        }
    }

    [Fact]
    public async Task ToolsListAndCall_CallerWithNoDataverseUser_SeesAndCanCallNoGovernedTool_AndTheHandlerNeverRuns()
    {
        var rig = FirmWithTwoNarrowedAttorneys();
        var calls = new ProfileProbeCalls();
        await using var host = await StartWithResolver(rig, calls);
        var token = McpTestHost.MintToken(UnknownOid);

        var list = ToolNames(await host.RpcAsync("tools/list", new { }, token));
        var call = async () => await host.CallToolAsync(Nda, new { }, token);

        Listed(list, "CALLER_UNRESOLVED: no identity, no profile, so every governed tool is hidden", Open);
        (await call.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*JSON-RPC error*");
        calls.Count(Nda).Should().Be(0);
    }

    [Fact]
    public async Task ToolsListAndCall_CallerFlaggedExternal_SeesAndCanCallNoGovernedTool_WhileAnInternalCallerStillDoes()
    {
        // uac-r2 F1: CALLER_EXTERNAL. A's profile would list NDA review; A is flagged sprk_isexternal, so A sees no governed tool and cannot call
        // one. B (not flagged) on the same host keeps their list: the flag is per caller.
        var rig = FirmWithTwoNarrowedAttorneys();
        rig.Identity.External.Add(CallerAUser);
        var calls = new ProfileProbeCalls();
        await using var host = await StartWithResolver(rig, calls);
        var tokenA = McpTestHost.MintToken(CallerAOid);

        var forA = ToolNames(await host.RpcAsync("tools/list", new { }, tokenA));
        var forB = ToolNames(await ListAsync(host, CallerBOid));
        var call = async () => await host.CallToolAsync(Nda, new { }, tokenA);
        var open = await host.CallToolAsync(Open, new { }, tokenA);

        Listed(forA, "CALLER_EXTERNAL: every governed tool is hidden from a flagged external caller", Open);
        Listed(forB, "B is internal: their own list, as before", Contract, Open);
        (await call.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*JSON-RPC error*");
        calls.Count(Nda).Should().Be(0);
        (open.TryGetProperty("isError", out var openError) && openError.GetBoolean()).Should().BeFalse("an ungoverned tool is not this guard's to hide");
    }

    [Fact]
    public async Task ToolsListAndCall_TheCallersExternalityCannotBeRead_SeesAndCanCallNoGovernedTool()
    {
        var rig = FirmWithTwoNarrowedAttorneys();
        rig.Identity.ExternalityFault = new InvalidOperationException("Dataverse unavailable (test).");
        var calls = new ProfileProbeCalls();
        await using var host = await StartWithResolver(rig, calls);
        var token = McpTestHost.MintToken(CallerAOid);

        var list = ToolNames(await host.RpcAsync("tools/list", new { }, token));
        var call = async () => await host.CallToolAsync(Nda, new { }, token);

        Listed(list, "PROFILE_UNAVAILABLE: could not tell is never internal", Open);
        (await call.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*JSON-RPC error*");
        calls.Count(Nda).Should().Be(0);
    }

    [Fact]
    public async Task ToolsListAndCall_FirmWithNoProfile_SeesAndCanCallNoGovernedTool_AndTheHandlerNeverRuns()
    {
        var rig = new AgentProfileTestRig();
        rig.AddPerson(CallerAUser, new() { Kind = ProfileLayerKind.Person, AllowedTools = [Nda] }); // a person layer alone is not a profile
        var calls = new ProfileProbeCalls();
        await using var host = await StartWithResolver(rig, calls);
        var token = McpTestHost.MintToken(CallerAOid);

        var list = ToolNames(await host.RpcAsync("tools/list", new { }, token));
        var call = async () => await host.CallToolAsync(Nda, new { }, token);

        Listed(list, "NO_PROFILE: no firm layer, no default", Open);
        (await call.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*JSON-RPC error*");
        calls.Count(Nda).Should().Be(0);
    }

    [Fact]
    public async Task ToolsCall_AToolTheCallersProfileExcludes_IsRefused_WhileAPermittedToolRuns()
    {
        var rig = FirmWithTwoNarrowedAttorneys();
        var calls = new ProfileProbeCalls();
        await using var host = await StartWithResolver(rig, calls);
        var tokenA = McpTestHost.MintToken(CallerAOid);

        var excluded = async () => await host.CallToolAsync(Contract, new { }, tokenA);
        var permitted = await host.CallToolAsync(Nda, new { }, tokenA);
        var open = await host.CallToolAsync(Open, new { }, tokenA);

        (await excluded.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*JSON-RPC error*");
        calls.Count(Contract).Should().Be(0, "the tool A's profile excludes is not callable by A, and is not a call B's list changes");
        (permitted.TryGetProperty("isError", out var permittedError) && permittedError.GetBoolean()).Should().BeFalse(permitted.GetRawText());
        calls.Count(Nda).Should().Be(1);
        (open.TryGetProperty("isError", out var openError) && openError.GetBoolean()).Should().BeFalse(open.GetRawText());
        calls.Count(Open).Should().Be(1);
    }

    [Fact]
    public async Task ToolsList_AProfileNamingAToolOfAnotherAreaOrNoToolAtAll_AddsNothing()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm(body: FirmBody() with
        {
            AllowedTools = [OtherAreaGovernedProbeTool.ToolName, "probe_profile_not_a_tool", "delete_everything"],
        });
        await using var host = await StartWithResolver(rig, new ProfileProbeCalls());

        var list = ToolNames(await ListAsync(host, CallerAOid));

        Listed(list, "a profile removes tools from the area's list; it never adds one the area does not list", Open);
        host.Services.GetRequiredService<McpToolCatalog>().ToolsFor(OtherAreaGovernedProbeTool.OtherArea)
            .Select(t => t.ProtocolTool.Name).Should().ContainSingle().Which.Should().Be(OtherAreaGovernedProbeTool.ToolName, "the catalogue does hold it, under its own area");
    }

    // ---- the service's own failure modes, and what is never governed -------------------------------------------------------

    [Fact]
    public async Task ToolsList_TheProfileServiceThrows_HidesGovernedToolsAndNothingElse_AndLogsNoMessage()
    {
        var service = new ScriptedProfileAccess(_ => throw new InvalidOperationException("boom-secret-detail"));
        await using var host = await McpCallerPathHost.StartAsync(AllProbes, s => s.AddSingleton<IAgentProfileToolAccess>(service));

        var list = ToolNames(await ListAsync(host, CallerAOid));

        list.Should().Equal(Open);
        service.Calls.Should().BeGreaterThan(0);
        host.Logs.Entries.SelectMany(e => new[] { e.Message }.Concat(e.State.Select(s => s.Key + "=" + s.Value)))
            .Should().NotContain(t => t.Contains("boom-secret-detail", StringComparison.Ordinal), "the exception's message is not logged, only its type");
    }

    [Fact]
    public async Task ToolsList_NoProfileServiceIsRegistered_HidesGovernedTools()
    {
        await using var host = await McpCallerPathHost.StartAsync(AllProbes);

        var list = ToolNames(await ListAsync(host, CallerAOid));

        list.Should().Equal(Open);
    }

    [Fact]
    public async Task ToolsList_NoToolIsGoverned_TheProfileServiceIsNeverConsulted_AndEveryToolIsListed()
    {
        var service = new ScriptedProfileAccess(_ => throw new InvalidOperationException("must not be consulted"));
        await using var host = await McpCallerPathHost.StartAsync([typeof(UngovernedProbeTool)], s => s.AddSingleton<IAgentProfileToolAccess>(service));

        var list = ToolNames(await ListAsync(host, CallerAOid));

        list.Should().Equal(Open);
        service.Calls.Should().Be(0, "with nothing to govern, a request resolves no profile (no cost, no new failure on an ungoverned area)");
    }

    [Fact]
    public async Task ToolsList_TheServiceIsAskedAboutTheRequestsOwnSignedInCaller()
    {
        var service = new ScriptedProfileAccess(caller =>
        {
            var oid = CallerResolution.ResolveObjectId(caller);
            return oid == CallerAOid.ToString("D")
                ? AgentProfileToolAccessResult.Resolved([Nda])
                : oid == CallerBOid.ToString("D")
                    ? AgentProfileToolAccessResult.Resolved([Contract])
                    : AgentProfileToolAccessResult.Refused(AgentProfileResolutionCodes.CallerUnresolved);
        });
        await using var host = await McpCallerPathHost.StartAsync(AllProbes, s => s.AddSingleton<IAgentProfileToolAccess>(service));

        var lists = await Task.WhenAll(ListAsync(host, CallerAOid), ListAsync(host, CallerBOid), ListAsync(host, UnknownOid));

        ToolNames(lists[0]).Should().Equal(Nda, Open);
        ToolNames(lists[1]).Should().Equal(Contract, Open);
        ToolNames(lists[2]).Should().Equal(Open);
        service.AskedAbout.Should().BeEquivalentTo(
            [CallerAOid.ToString("D"), CallerBOid.ToString("D"), UnknownOid.ToString("D")],
            "the profile service is asked about the principal of each request (the token's oid), nothing else");
    }

    [Fact]
    public async Task Catalog_IsProfileGoverned_IsTrueOnlyForToolsMarkedGoverned()
    {
        await using var host = await McpCallerPathHost.StartAsync(AllProbes);
        var catalog = host.Services.GetRequiredService<McpToolCatalog>();

        var governed = catalog.ToolsFor(McpEndpoints.LegalOperationsArea).Where(catalog.IsProfileGoverned).Select(t => t.ProtocolTool.Name).Order().ToArray();
        var other = catalog.ToolsFor(OtherAreaGovernedProbeTool.OtherArea).Select(catalog.IsProfileGoverned).ToArray();

        governed.Should().Equal(Contract, Nda);
        other.Should().Equal(true);
        catalog.IsProfileGoverned(catalog.ToolsFor(McpEndpoints.LegalOperationsArea).Single(t => t.ProtocolTool.Name == Open)).Should().BeFalse();
        new NullMcpToolCatalog().IsProfileGoverned(catalog.ToolsFor(McpEndpoints.LegalOperationsArea).First()).Should().BeFalse("the disabled catalogue governs nothing");
    }

    /// <summary>A hand-written boundary double for <see cref="IAgentProfileToolAccess"/>: answers by a function of the request's principal and records whom it was asked about.</summary>
    private sealed class ScriptedProfileAccess(Func<ClaimsPrincipal?, AgentProfileToolAccessResult> answer) : IAgentProfileToolAccess
    {
        private readonly ConcurrentQueue<string?> _askedAbout = new();
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public IReadOnlyCollection<string?> AskedAbout => _askedAbout.Distinct().ToArray();

        public Task<AgentProfileToolAccessResult> ResolveToolAccessAsync(ClaimsPrincipal? caller, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            _askedAbout.Enqueue(CallerResolution.ResolveObjectId(caller));
            return Task.FromResult(answer(caller));
        }
    }
}
