namespace Spaarke.ArchTests;

/// <summary>
/// The MCP tool ledger, Agreements area (specialist-legal-agents-contracts-r2 task 020): the rows of <c>McpTools</c> for the contracts agent's review
/// tools. The task that adds a tool adds its row here, in the same diff. The rules, the guard and the concatenation of every area's rows live in
/// <c>RouteAuthorizationGuardTests.Mcp.cs</c>, so parallel tool tasks never edit one list.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    // Task 020 (FR-02, FR-07, FR-16): spaarke_review_agreement (a model-callable reversible write: it starts a run, the document is untouched) and
    // spaarke_get_agreement_review (read-only), both through the PublicContracts seam IContractReviewAi (ADR-013: the tools name no Services/Ai type
    // outside PublicContracts). Both carry [McpProfileGoverned] (a guard in McpProfileGovernedGuardTests fails a contracts tool without it).
    private static readonly IReadOnlyList<McpTool> McpToolsAgreements = new[]
    {
        new McpTool("ReviewAgreementTool", "", "IContractReviewAi",
            "FR-02, reversible write: IContractReviewAi.StartAsCallerAsync with exactly IHttpContextAccessor.HttpContext resolves the caller's own "
            + "compiled profile (CALLER_UNRESOLVED / NO_PROFILE refuse), checks the side (SIDE_MISMATCH) and the caller's Read on the document "
            + "(IRetrievalAccessTrim), then issues the run and dispatches ONE engine operation, all before any model call. The tool adds no check; "
            + "its idempotencyKey is per caller. [McpProfileGoverned]. Bare [Authorize]."),
        new McpTool("GetAgreementReviewTool", "", "IContractReviewAi",
            "FR-02/FR-07, read-only: IContractReviewAi.ReadAsCallerAsync with exactly IHttpContextAccessor.HttpContext reads the run through the run "
            + "store's owner-checked review query (the starter only; another caller's run, an unknown id and a non-review run are one not-found). "
            + "[McpProfileGoverned]. Bare [Authorize]. Task 021 (FR-18) extends it additively: a Completed redline-summary run also returns its redline section, "
            + "through the same owner-checked read (the starter only)."),
        new McpTool("SummarizeRedlineTool", "", "IContractReviewAi",
            "FR-18, reversible write: IContractReviewAi.StartRedlineAsCallerAsync with exactly IHttpContextAccessor.HttpContext runs the SAME start as "
            + "spaarke_review_agreement (the caller's own compiled profile, SIDE_MISMATCH / NO_POSITIONS_FOR_TYPE, the caller's Read on the document via "
            + "IRetrievalAccessTrim), then issues the run and dispatches ONE engine operation (markup), all before any model call. The tool adds no check; "
            + "its idempotencyKey is per caller. [McpProfileGoverned]. Bare [Authorize]."),
    };
}
