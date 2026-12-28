namespace Spaarke.ArchTests;

/// <summary>
/// The MCP tool ledger, Rules area (spaarke-rules-engine-r1 task 604, FR-38): the rows of <c>McpTools</c> for the read-only docketing rules tools.
/// The rules, the guard and the concatenation of every area's rows live in <c>RouteAuthorizationGuardTests.Mcp.cs</c>.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    private static readonly IReadOnlyList<McpTool> McpToolsRules = new[]
    {
        // --- task 604 (spaarke_compute_deadlines, spaarke_list_applicable_rules, spaarke_explain_deadline) ---
        new McpTool("ComputeDeadlinesTool", "", "PreviewAsCallerAsync",
            "FR-38, model-visible, read-only, no widget: the plan of one Action on one right through InteractiveRulesService.PreviewAsync, behind "
            + "the preview route's own decisions in its order (RulesToolSupport.PreviewAsCallerAsync: RulesEndpoints.DecideInternalCallerAsync, the "
            + "internal-caller filter's decision, then RecordRouteAccessAuthorizationFilter.DecideRouteRecordAsync for Write on sprk_events(actionId) "
            + "as the caller); the right's facts are read as the caller. Writes nothing; carries the constant caller-scoped caveat. Bare [Authorize]."),
        new McpTool("ListApplicableRulesTool", "", "PreviewAsCallerAsync",
            "FR-38, model-visible, read-only, no widget: the rules one Action triggers on one right, grouped from the same preview "
            + "(RulesToolSupport.PreviewAsCallerAsync: internal callers only, then Write on the Action as the caller, facts as the caller). "
            + "No second rule read; writes nothing; carries the constant caller-scoped caveat. Bare [Authorize]."),
        new McpTool("ExplainDeadlineTool", "", "AuthorizeAsync",
            "FR-38, model-visible, read-only, no widget: one Task's provenance through ProvenanceService.GetAsync (an app-only read), "
            + "behind the provenance route's "
            + "own decisions in its order (RulesToolSupport.AuthorizeAsync: internal callers only, then Read on sprk_events(taskId) as the caller; "
            + "no Read and an absent Task are one not-found). Writes nothing. Bare [Authorize]."),
        // --- end task 604 ---
    };
}
