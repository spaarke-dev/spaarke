namespace Spaarke.ArchTests;

/// <summary>
/// The MCP tool ledger, Intake area (spaarke-intake-pipeline-r1 task 044): the rows of <c>McpTools</c> for this area's tools. The task
/// that adds a tool adds its row here, in the same diff. The rules, the guard and the concatenation of every area's rows live in
/// <c>RouteAuthorizationGuardTests.Mcp.cs</c>, so parallel tool tasks never edit one list.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    // Task 044 (FR-21, status half): spaarke_get_request_status, read-only and model-visible.
    private static readonly IReadOnlyList<McpTool> McpToolsIntake = new[]
    {
        new McpTool("GetRequestStatusTool", "", "IntakeRunStatusService",
            "FR-21, read-only: one intake request's status. A request number is resolved to an id through IDataverseUserClient, AS THE "
            + "CALLER; then IntakeRunStatusService.CanCallerReadAsync (the caller's Read on the request, with their own token, the REST "
            + "route's decision) must allow before IntakeRunStatusService.GetAsync is asked, with CallerReadableOutputs for the same token. "
            + "No Read, an unknown number or id and a row that is not an intake request are one not-found; no caller reads nothing. "
            + "Bare [Authorize]."),
    };
}
