namespace Spaarke.ArchTests;

/// <summary>
/// THROWAWAY SPIKE (#3257, gap 1; branch spike/spe-file-probe, never merged to master): the MCP tool ledger row for
/// SpaarkeMCP_spike_return_file, in the per-area partial layout of spaarkeai-mcp-bff-api-r2 task 020. The rules, the guard and the
/// concatenation of every area's rows live in <c>RouteAuthorizationGuardTests.Mcp.cs</c>.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    private static readonly IReadOnlyList<McpTool> McpToolsSpikeFileProbe = new[]
    {
        new McpTool("SpikeReturnFileTool", "", "DecisionCapability",
            "Spike, file-delivery test (#3257), throwaway branch spike/spe-file-probe, never merged: read-only, no data access; returns one of two "
            + "fixed embedded sample .docx files (variants a, b, c). The only gate is the caller's, DecisionCapability.HasSignedInCaller: none is UserContextRequired."),
    };
}
