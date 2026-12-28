// specialist-legal-agents-contracts-r2 — Task 011 (2026-12-06): probe tools for the per-caller tool list (McpProfileNarrowingTests).
// They live in their own namespace, which McpProbeTools.Served leaves out of every shared MCP test host's scan set: whether a governed
// tool is listed depends on the host's agent-profile service, so only the host that registers one (or deliberately none) serves them.

using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp;

namespace Sprk.Bff.Api.Tests.Auth.Mcp.ProfileNarrowing;

/// <summary>Counts how often each probe tool's handler actually ran (a hidden or refused tool must leave it at 0).</summary>
internal sealed class ProfileProbeCalls
{
    private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);

    public void Record(string tool) => _calls.AddOrUpdate(tool, 1, (_, n) => n + 1);

    public int Count(string tool) => _calls.TryGetValue(tool, out var n) ? n : 0;
}

/// <summary>A profile-governed tool in the legal-operations area (the shape of a contracts review function).</summary>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
[McpProfileGoverned]
internal sealed class GovernedNdaProbeTool : McpToolDefinition
{
    public const string ToolName = "probe_profile_nda";

    public override McpServerTool Create(IServiceProvider services) =>
        McpServerTool.Create(
            Run,
            new McpServerToolCreateOptions { Services = services, Name = ToolName, Title = "Probe governed NDA", ReadOnly = true });

    private static CallToolResult Run(IServiceProvider services)
    {
        services.GetService<ProfileProbeCalls>()?.Record(ToolName);
        return new CallToolResult { Content = [new TextContentBlock { Text = "nda" }] };
    }
}

/// <summary>A second profile-governed tool in the legal-operations area.</summary>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
[McpProfileGoverned]
internal sealed class GovernedContractProbeTool : McpToolDefinition
{
    public const string ToolName = "probe_profile_contract";

    public override McpServerTool Create(IServiceProvider services) =>
        McpServerTool.Create(
            Run,
            new McpServerToolCreateOptions { Services = services, Name = ToolName, Title = "Probe governed contract", ReadOnly = true });

    private static CallToolResult Run(IServiceProvider services)
    {
        services.GetService<ProfileProbeCalls>()?.Record(ToolName);
        return new CallToolResult { Content = [new TextContentBlock { Text = "contract" }] };
    }
}

/// <summary>A tool no profile governs: listed to every signed-in caller, whatever any profile says.</summary>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class UngovernedProbeTool : McpToolDefinition
{
    public const string ToolName = "probe_profile_ungoverned";

    public override McpServerTool Create(IServiceProvider services) =>
        McpServerTool.Create(
            Run,
            new McpServerToolCreateOptions { Services = services, Name = ToolName, Title = "Probe ungoverned", ReadOnly = true });

    private static CallToolResult Run(IServiceProvider services)
    {
        services.GetService<ProfileProbeCalls>()?.Record(ToolName);
        return new CallToolResult { Content = [new TextContentBlock { Text = "ungoverned" }] };
    }
}

/// <summary>A governed tool of an area whose route is not mapped: a profile that names it must not put it on another area's list.</summary>
[McpArea(OtherAreaGovernedProbeTool.OtherArea)]
[Authorize]
[McpProfileGoverned]
internal sealed class OtherAreaGovernedProbeTool : McpToolDefinition
{
    public const string OtherArea = "probe-other-area";
    public const string ToolName = "probe_profile_other_area";

    public override McpServerTool Create(IServiceProvider services) =>
        McpServerTool.Create(
            Run,
            new McpServerToolCreateOptions { Services = services, Name = ToolName, Title = "Probe other area", ReadOnly = true });

    private static CallToolResult Run(IServiceProvider services)
    {
        services.GetService<ProfileProbeCalls>()?.Record(ToolName);
        return new CallToolResult { Content = [new TextContentBlock { Text = "other-area" }] };
    }
}
