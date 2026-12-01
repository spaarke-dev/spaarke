namespace Spaarke.ArchTests;

/// <summary>
/// SPIKE BRANCH ONLY (specialist-legal-agents-r1 task 011, spike/specialist-agents-phase0, never merged): the MCP tool ledger rows for
/// the four spike tools, in the per-area partial layout of spaarkeai-mcp-bff-api-r2 task 020. The rules, the guard and the
/// concatenation of every area's rows live in <c>RouteAuthorizationGuardTests.Mcp.cs</c>.
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    private static readonly IReadOnlyList<McpTool> McpToolsSpike = new[]
    {
        new McpTool("SpikeGetProfileTool", "", "ISpecialistProfileSpikeAi",
            "spike_get_profile (FR-02, model-visible, read-only): resolves IHttpContextAccessor.HttpContext's User to a systemuserid through "
            + "ISpecialistProfileSpikeAi (ICallerSystemUserResolver) and returns only that caller's embedded test profile; fails closed "
            + "CALLER_UNRESOLVED / NO_PROFILE, never a default or another user's profile."),
        new McpTool("SpikeReviewNdaTool", "", "ISpecialistProfileSpikeAi",
            "spike_review_nda (FR-02, model-visible, read-only): the caller's own NDA test profile (same fail-closed lookup) bound as the "
            + "declared inputs of the DEV-only agreement-review-spike Action, run through ISpecialistProfileSpikeAi (IContextBinder + "
            + "IActionRunner) with the profile's tier applied; writes nothing."),
        new McpTool("SpikeReviewAgreementStubTool", "", "ISpecialistProfileSpikeAi",
            "spike_review_agreement (G5 routing stub, model-visible, read-only): resolves IHttpContextAccessor.HttpContext's User through "
            + "ISpecialistProfileSpikeAi (fail closed, as the other spike tools) and returns a fixed acknowledgement; no Action, model or write."),
        new McpTool("SpikeReviewLegalHoldStubTool", "", "ISpecialistProfileSpikeAi",
            "spike_review_legal_hold (G5 routing stub, model-visible, read-only): resolves IHttpContextAccessor.HttpContext's User through "
            + "ISpecialistProfileSpikeAi (fail closed, as the other spike tools) and returns a fixed acknowledgement; no Action, model or write."),
    };
}
