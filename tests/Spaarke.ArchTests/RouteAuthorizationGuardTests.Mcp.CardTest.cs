namespace Spaarke.ArchTests;

/// <summary>THROWAWAY (branch spike/mcp-card-marker): the two card test tools.</summary>
public partial class RouteAuthorizationGuardTests
{
    private static readonly IReadOnlyList<McpTool> McpToolsCardTest = new[]
    {
        new McpTool("ShowCardTestTool", "", "PlanAndLookupToolSupport",
            "Dev test only, read-only: returns two made-up codes to a signed-in caller. It reads no record and writes nothing. Bare [Authorize]."),
        new McpTool("GetCardTestReplyTool", "", "PlanAndLookupToolSupport",
            "Dev test only, app-only and read-only: takes one made-up code and returns another. It reads no record and writes nothing. Bare [Authorize]."),
    };
}
