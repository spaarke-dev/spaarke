using System.ComponentModel.DataAnnotations;

namespace Sprk.Bff.Api.Configuration;

/// <summary>
/// Configuration options for the Analysis feature including AI-driven document analysis,
/// Prompt Flow orchestration, and hybrid RAG deployment.
/// Supports multi-tenant deployment via Dataverse Environment Variables.
/// </summary>
public class AnalysisOptions
{
    public const string SectionName = "Analysis";

    // === Feature Flags ===

    /// <summary>
    /// Master switch to enable/disable the Analysis feature.
    /// When false, all analysis endpoints return 503 Service Unavailable.
    /// Maps to Dataverse Environment Variable: sprk_EnableAiFeatures
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Enable multi-document analysis (Phase 2 feature).
    /// When false, analysis is limited to single documents.
    /// Maps to Dataverse Environment Variable: sprk_EnableMultiDocumentAnalysis
    /// </summary>
    public bool MultiDocumentEnabled { get; set; } = false;

    /// <summary>
    /// FR-14 / NFR-02 (spaarke-ai-platform-consolidation-r1 task 030, #3660): the System-run switch. When true, AI runs no person started
    /// (scheduled, app-only document analysis, background jobs) write their <c>sprk_playbookrun</c> row through
    /// <c>PlaybookRunRecordStore</c>, as a person's run always does. Off by default until run-record retention is decided (owner item A11,
    /// #3179) and the bulk-upload load is measured on dev (task 034); turning it on needs a reason stated in the PR (mcp-r2's condition,
    /// 2026-12-08). Read once per request scope.
    /// </summary>
    public bool SystemRunRecordsEnabled { get; set; } = false;

    // === Azure AI Foundry / Prompt Flow ===
    //
    // REMOVED 2026-08-21 by spaarke-auth-v4-dataverse-MI task 055 (FR-E6): PromptFlowEndpoint and
    // PromptFlowKey. Both were bound from configuration and read by NOTHING — verified by grep across
    // src/: zero readers, no Prompt Flow HTTP client, and no reader of the sprk_PromptFlowEndpoint
    // Dataverse environment variable the doc comment claimed to map to. Neither key was deployed
    // (Analysis__PromptFlowKey is absent from spaarke-bff-dev's app settings) and both Key Vault
    // entries were seeded as PLACEHOLDERS that were never updated.
    //
    // An unexplained credential in configuration is the pattern this project exists to eliminate: it
    // costs a Key Vault entry, a deployment setting, a line in two provisioning scripts, and — most
    // expensively — it tells every future reader that Prompt Flow is wired when it is not.
    //
    // ExecuteFlowName / ContinueFlowName below are equally unread, but they are NOT credentials and
    // carry safe defaults, so they are left in place rather than widening a credential task into a
    // general dead-configuration sweep. Noted for task 090.

    /// <summary>
    /// Prompt Flow deployment name for analysis-execute flow.
    /// </summary>
    public string ExecuteFlowName { get; set; } = "analysis-execute";

    /// <summary>
    /// Prompt Flow deployment name for analysis-continue (chat) flow.
    /// </summary>
    public string ContinueFlowName { get; set; } = "analysis-continue";

    // === RAG Configuration ===

    /// <summary>
    /// Default RAG deployment model. "Shared" (the default, used by every stamp): the configured
    /// AiSearch:KnowledgeIndexName. "Dedicated": "{tenantId}-knowledge", which nothing creates (#1432).
    /// Maps to configuration for sprk_knowledgedeployment entity.
    /// </summary>
    public RagDeploymentModel DefaultRagModel { get; set; } = RagDeploymentModel.Shared;

    /// <summary>
    /// DEPRECATED (FR-26 / FAILURE-MODES G-9, 2026-07-15): index name for shared RAG deployment
    /// (Model 1). This was the WRITE-side index setting, split-brained against the READ-side
    /// <see cref="AiSearchOptions.KnowledgeIndexName"/> — flipping one but not the other silently
    /// indexed to one place and searched another.
    /// <para><b>Consolidated:</b> the canonical single read/write index setting is now
    /// <see cref="AiSearchOptions.KnowledgeIndexName"/>, resolved everywhere through
    /// <see cref="Sprk.Bff.Api.Services.Ai.ISearchIndexNameResolver.GetDefaultIndexName"/>. The
    /// write path (indexing job handler, RAG endpoints, <c>KnowledgeDeploymentService</c> default
    /// deployment) no longer reads this property when <c>AiSearchOptions</c> is registered.</para>
    /// <para><b>Migration:</b> set <c>AiSearch:KnowledgeIndexName</c> only; a lone
    /// <c>Analysis:SharedIndexName</c> is retained solely as a backward-compat fallback for legacy
    /// test fixtures that construct services without <c>AiSearchOptions</c>. Remove this property
    /// once no such fixture remains.</para>
    /// </summary>
    public string SharedIndexName { get; set; } = "spaarke-files-index";

    /// <summary>
    /// Tenant filter field in shared index.
    /// Used to isolate customer data in shared index.
    /// </summary>
    public string TenantFilterField { get; set; } = "customerId";

    /// <summary>
    /// Maximum number of knowledge results to retrieve per query.
    /// </summary>
    [Range(1, 20, ErrorMessage = "Analysis:MaxKnowledgeResults must be between 1 and 20")]
    public int MaxKnowledgeResults { get; set; } = 5;

    /// <summary>
    /// Minimum relevance score (0.0-1.0) for knowledge results.
    /// Results below this threshold are filtered out.
    /// </summary>
    [Range(0.0, 1.0, ErrorMessage = "Analysis:MinRelevanceScore must be between 0.0 and 1.0")]
    public float MinRelevanceScore { get; set; } = 0.7f;

    // === Working Document Management ===

    /// <summary>
    /// Maximum number of working versions to keep per analysis session.
    /// Older versions are automatically deleted.
    /// </summary>
    [Range(1, 50, ErrorMessage = "Analysis:MaxWorkingVersions must be between 1 and 50")]
    public int MaxWorkingVersions { get; set; } = 10;

    /// <summary>
    /// Session timeout in minutes.
    /// Working documents older than this are eligible for cleanup.
    /// </summary>
    [Range(5, 1440, ErrorMessage = "Analysis:SessionTimeoutMinutes must be between 5 and 1440")]
    public int SessionTimeoutMinutes { get; set; } = 60;

    /// <summary>
    /// SPE folder path for storing working documents.
    /// Pattern: analysis/{userId}/{analysisId}/
    /// </summary>
    public string WorkingDocumentFolder { get; set; } = "analysis";

    // === Chat Settings ===

    /// <summary>
    /// Maximum chat history messages to include in context.
    /// Older messages are truncated to fit token limits.
    /// </summary>
    [Range(1, 50, ErrorMessage = "Analysis:MaxChatHistoryMessages must be between 1 and 50")]
    public int MaxChatHistoryMessages { get; set; } = 20;

    /// <summary>
    /// Maximum input tokens for chat refinement requests.
    /// Includes working document + history + user message.
    /// </summary>
    public int MaxChatInputTokens { get; set; } = 50_000;

    /// <summary>
    /// Maximum document text length (characters) to include in continuation prompts.
    /// Very large documents are truncated to fit within token limits.
    /// </summary>
    [Range(1000, 200_000, ErrorMessage = "Analysis:MaxDocumentContextLength must be between 1000 and 200000")]
    public int MaxDocumentContextLength { get; set; } = 100_000;

    // === Export Settings ===
    // unified-access-control-r2 task 162 (owner round 10 item 1): EnableDocxExport, EnablePdfExport,
    // EnableEmailExport and EnableTeamsExport were DELETED with their only consumers — POST
    // /api/ai/analysis/{analysisId}/export and the PDF/Email export services it alone used.

    // === Performance Settings ===

    /// <summary>
    /// Maximum concurrent analysis streams per user.
    /// Prevents resource exhaustion.
    /// </summary>
    [Range(1, 10, ErrorMessage = "Analysis:MaxConcurrentStreams must be between 1 and 10")]
    public int MaxConcurrentStreams { get; set; } = 3;

    /// <summary>
    /// Streaming chunk delay in milliseconds.
    /// Adds slight delay between SSE chunks for smoother UX.
    /// </summary>
    [Range(0, 100, ErrorMessage = "Analysis:StreamChunkDelayMs must be between 0 and 100")]
    public int StreamChunkDelayMs { get; set; } = 10;

    // === Multi-Tenant Settings ===

    /// <summary>
    /// Deployment environment name.
    /// Used for logging, telemetry, and environment-specific behavior.
    /// Maps to Dataverse Environment Variable: sprk_DeploymentEnvironment
    /// </summary>
    public string DeploymentEnvironment { get; set; } = "Development";

    /// <summary>
    /// Customer tenant ID for cross-tenant scenarios.
    /// Maps to Dataverse Environment Variable: sprk_CustomerTenantId
    /// </summary>
    public string? CustomerTenantId { get; set; }

    /// <summary>
    /// Key Vault URL for secret resolution.
    /// Used by BFF API to retrieve secrets at runtime.
    /// Maps to Dataverse Environment Variable: sprk_KeyVaultUrl
    /// </summary>
    public string? KeyVaultUrl { get; set; }
}

/// <summary>
/// RAG deployment models for knowledge retrieval.
/// </summary>
public enum RagDeploymentModel
{
    /// <summary>
    /// The configured knowledge index (AiSearch:KnowledgeIndexName) with tenant filtering. Every customer
    /// stamp runs this (the default): its index is the stamp's own canonical index, created by H2b. The name
    /// predates D-12, when Model 1 shared one index across customers.
    /// </summary>
    Shared,

    /// <summary>
    /// An index named "{tenantId}-knowledge" in the stamp's AI Search. No provisioning step creates it — do not
    /// configure this value (#1432). Isolation comes from the stamp's own AI Search service, not the index name.
    /// </summary>
    Dedicated,

    // CustomerOwned (an index in another subscription, reached with an API key) was removed by customer-provisioning-orchestration-r1 task 230b.
}
