namespace Spaarke.ArchTests;

/// <summary>
/// The MCP tool ledger, MatterSummary area (spaarkeai-mcp-bff-api-r2 task 020): the rows of <c>McpTools</c> for this area's tools. The task
/// that adds a tool adds its row here, in the same diff. The rules, the guard and the concatenation of every area's rows live in
/// <c>RouteAuthorizationGuardTests.Mcp.cs</c>, so parallel tool tasks never edit one list.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    private static readonly IReadOnlyList<McpTool> McpToolsMatterSummary = new[]
    {
        // --- task 032a (spaarke_get_matter_summary, the read half) ---
        new McpTool("GetMatterSummaryTool", "", "IInsightsAi",
            "FR-10, model-visible, no widget: one matter's persisted AI summary through IInsightsAi.ReadRecordTopicAsCallerAsync (the "
            + "matter-summary Insights topic, sprk_matter.sprk_recordsummary, read AS THE CALLER through IDataverseUserClient; the TTL and the "
            + "envelope parse stay in Services/Ai, ADR-013). A matter that does not exist and one the caller may not read give one not-found "
            + "answer. Part a starts nothing (032c adds the detached start); bare [Authorize]."),
        // --- end task 032a ---
    };
}
