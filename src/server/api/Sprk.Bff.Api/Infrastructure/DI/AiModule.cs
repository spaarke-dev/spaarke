using Azure.AI.OpenAI;
using Azure.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI registration module for AI Platform Foundation services (ADR-010: feature module pattern).
/// </summary>
/// <remarks>
/// Baseline DI count before this module: 89 (per ADR-010 tracking comment in CLAUDE.md).
/// This module adds non-framework singleton/scoped registrations (ADR-010: ≤15 unconditional):
///
/// UNCONDITIONAL (always registered when AddAiModule is invoked) — 15 total
/// (task 035 / FR-P2-06 deleted the keyed "raw" IChatClient, the FR-12 validation gate,
/// the FR-13 hash calculator + nightly drift-detection job, and the playbook-embeddings
/// hosted indexer with the dispatcher stack):
///   1. AddChatClient&lt;IChatClient&gt;                       — ADR-010 (AIPL-050) — Azure OpenAI IChatClient bridge (UseFunctionInvocation pipeline)
///   2. AddSingleton&lt;LlamaParseClient&gt;                  — ADR-010 (AIPL-012)
///   3. AddSingleton&lt;DocumentIntelligenceService&gt;        — ADR-010 (AIPL-012)
///   4. AddSingleton&lt;DocumentParserRouter&gt;               — ADR-010 (AIPL-012)
///   5. AddSingleton&lt;SemanticDocumentChunker&gt;            — ADR-010 (AIPL-011)
///   6. AddSingleton&lt;RagQueryBuilder&gt;                    — ADR-010 (AIPL-010)
///   7. AddSingleton&lt;SprkChatAgentFactory&gt;               — ADR-010 (AIPL-051) — Agent factory (singleton: IChatClient is thread-safe)
///   8. AddScoped&lt;IChatContextProvider, PlaybookChatContextProvider&gt; — ADR-010 (AIPL-051) — Scoped: resolves Dataverse context per request
///   9. AddScoped&lt;ChatContextMappingService&gt;             — ADR-010 (AIPL-053) — Scoped: context mapping resolution (Redis + Dataverse)
///  10. AddScoped&lt;PendingPlanManager&gt;                    — ADR-010 (task 071; generalized to THE unified gate store in task 031)
///  11. AddSingleton&lt;IRecentlyDiscussedTracker, RecentlyDiscussedTracker&gt; — ADR-010 (chat-routing-redesign-r1 task 091 MVP) — Redis-backed per-session recent-files cue (architecture §6.3 / §11.1)
///  12. AddSingleton&lt;AgentProfileCompiler&gt;                — ADR-010 (specialist-legal-agents-contracts-r2 task 003) — pure profile layer compiler with the ratchet
///  13. AddSingleton&lt;AgentProfileStore&gt;                — ADR-010 (specialist-legal-agents-contracts-r2 task 011) — caller-scoped read of the profile layer rows (concrete; tests fake IDataverseService)
///  14. AddScoped&lt;AgentProfileResolver&gt;                 — ADR-010 (specialist-legal-agents-contracts-r2 task 011) — the signed-in caller's compiled profile or a fail-closed refusal (Scoped: ICallerSystemUserResolver is)
///  15. AddScoped&lt;IAgentProfileToolAccess&gt;              — ADR-010 (specialist-legal-agents-contracts-r2 task 011) — PublicContracts facade over line 14 for the MCP per-caller pre-filter (ADR-013)
///  15a. AddScoped&lt;AgentProfileWriter&gt;                — ADR-010 (specialist-legal-agents-contracts-r2 task 030) — the profile page write path: person/matter put, rollback, import (ratchet-checked)
///  16. AddSingleton&lt;HeaderHasher&gt;                     — ADR-010 (specialist-legal-agents-contracts-r2 task 012) — hashes of the X-Microsoft-AI-* headers for run rows (NFR-02)
///  17. AddScoped&lt;ReviewIdentityService&gt;              — ADR-010 (specialist-legal-agents-contracts-r2 task 012) — review id + route code issue/check; gated side effect only after its run row (Scoped: PlaybookRunRecordStore is)
///  18. AddScoped&lt;IContractReviewAi, ContractReviewService&gt; — ADR-010 (specialist-legal-agents-contracts-r2 task 020) — PublicContracts seam: start + read a general contract review for the MCP tools (ADR-013)
///
/// PROMOTED TO UNCONDITIONAL (registered by AnalysisServicesModule.AddUnconditionalChatAndNotificationServices —
/// task 011 Phase 1b Tier 1, D-09 §2 B4/B5/L5, 2026-06-01):
///   - AddScoped&lt;IChatDataverseRepository, ChatDataverseRepository&gt; — chat persistence (Dataverse-CRUD)
///   - AddScoped&lt;ChatSessionManager&gt;                     — session lifecycle (Redis + Dataverse, no AI deps)
///   - AddScoped&lt;ChatHistoryManager&gt;                     — message history (no AI deps)
///   - AddScoped&lt;AnalysisChatContextResolver&gt;            — analysis context (Dataverse + Redis)
///   - AddScoped&lt;StandaloneChatContextProvider&gt;          — standalone chat context (Redis-only)
///
/// CONDITIONAL (DocumentIntelligence:Enabled = true) — 2 additional feature-gated registrations:
///  12. AddSingleton&lt;RagIndexingPipeline&gt;               — ADR-010 (AIPL-013) — conditional: requires SearchIndexClient + IOpenAiClient
///  13. (ReferenceIndexingService — removed by unified-access-control-r2 task 163 with its only consumer)
///  14. AddSingleton&lt;ReferenceRetrievalService&gt;         — ADR-010 (AIRA-013) — conditional: reference knowledge retrieval
///
/// Plus 1 framework registration: AddHttpClient&lt;LlamaParseClient&gt; (not counted per ADR-010)
///
/// Phase 2 services (AgentServiceClient, AgentServiceNodeExecutor, CodeInterpreterBridge, options)
/// are registered in AnalysisServicesModule and ConfigurationModule per the feature module pattern
/// (ADR-010) — they are NOT duplicated here (AIPU-075 audit: 2026-05-16).
///
/// DI count: 12 unconditional / 15 limit (ADR-010 compliant). See bottom of file for full registration list.
///
/// Prerequisites (must already be registered before calling AddAiModule):
/// - <c>ITextExtractor</c> — registered in Program.cs when <c>DocumentIntelligence:Enabled = true</c>
/// - <c>IConfiguration</c> — registered by the host
/// - <c>ILogger&lt;T&gt;</c> — registered via <c>AddLogging</c> (implicit in WebApplication.CreateBuilder)
/// - <c>IOptions&lt;LlamaParseOptions&gt;</c> — registered via <c>Configure&lt;LlamaParseOptions&gt;</c>
///   in Program.cs (added by task AIPL-004)
/// - <c>IOptions&lt;AiSearchOptions&gt;</c> — registered via <c>Configure&lt;AiSearchOptions&gt;</c>
///   in Program.cs (added by task AIPL-004)
/// - <c>SearchIndexClient</c> — registered in Program.cs when DocumentIntelligence is enabled
/// - <c>IRagService</c> — registered in Program.cs when DocumentIntelligence is enabled
/// - <c>IOpenAiClient</c> — registered in Program.cs when DocumentIntelligence is enabled
/// - <c>ITextChunkingService</c> — registered in Program.cs
///
/// Usage in Program.cs:
/// <code>
/// builder.Services.AddAiModule(builder.Configuration);
/// </code>
/// </remarks>
public static class AiModule
{
    /// <summary>
    /// Registers AI Platform Foundation services with the DI container.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Application configuration (used to read LlamaParse:BaseUrl and AzureOpenAI settings).</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddAiModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // IChatClient — Agent Framework bridge to Azure OpenAI (AIPL-050, ADR-013, ADR-010).
        // Uses Microsoft.Extensions.AI.OpenAI adapter (OpenAIChatClient) over Azure.AI.OpenAI SDK.
        // Configuration keys: AzureOpenAI:Endpoint (required), AzureOpenAI:ChatModelName (required).
        // Authentication: DefaultAzureCredential (Managed Identity in Azure, dev credentials locally).
        // The IChatClient is consumed by SprkChatAgentFactory, which passes it DIRECTLY into the
        // hand-written SprkChatAgent (SprkChatAgentFactory.cs ~:1092) and then wraps that in Spaarke's
        // own middleware pipeline (ContentSafety -> CostControl -> Telemetry -> Routing -> PromptShield).
        //
        // 🔴 It is NOT wrapped via `chatClient.AsAIAgent()`. That is the Microsoft Agent Framework
        // extension (Microsoft.Agents.AI), which brings its own agent/thread/run + tool-calling loop —
        // a design AIPL-050/051 planned and the shipped implementation replaced with the middleware
        // pipeline above. This comment asserted the call for months after it stopped being true and was
        // the only evidence that the package was used at all; the package is now removed (#1027,
        // unified-access-control-r2 task 125). Premise rot — a comment outliving its mechanism.
        // Registered as singleton: AzureOpenAIClient is thread-safe; ChatClient is lightweight.
        var azureOpenAiEndpoint = configuration["AzureOpenAI:Endpoint"];
        var azureOpenAiChatModel = configuration["AzureOpenAI:ChatModelName"];
        if (!string.IsNullOrEmpty(azureOpenAiEndpoint) && !string.IsNullOrEmpty(azureOpenAiChatModel))
        {
            // Local helper that constructs the inner IChatClient.
            //
            // Auth mode is chosen by configuration:
            //  - If AzureOpenAI:ApiKey is set (typically a Key Vault reference), use API key auth.
            //    This is the documented ADR-028 exception (2026-05-28) for AIServices-kind
            //    accounts where MI auth returned persistent 401 PermissionDenied despite full
            //    Cognitive Services User wildcard + Cognitive Services OpenAI User grants.
            //    Documented Microsoft escape hatch (see learn.microsoft.com Q&A 2168038).
            //  - Otherwise (and as the long-term target), use the DI-injected TokenCredential
            //    (UAMI-pinned via ManagedIdentityCredentialFactory). Restore-to-MI is a single
            //    config change (clear the AzureOpenAI:ApiKey setting).
            //
            // Both code paths remain live so per-env choice is a config toggle, not a redeploy.
            static IChatClient BuildInnerClient(IServiceProvider sp, string endpoint, string model)
            {
                var config = sp.GetRequiredService<IConfiguration>();
                var apiKey = config["AzureOpenAI:ApiKey"];
                var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Sprk.Bff.Api.AiModule");

                AzureOpenAIClient client;
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    logger.LogInformation("AzureOpenAI auth: KV-backed ApiKey (ADR-028 scoped exception for AIServices-kind MI 401).");
                    client = new AzureOpenAIClient(new Uri(endpoint), new System.ClientModel.ApiKeyCredential(apiKey));
                }
                else
                {
                    logger.LogInformation("AzureOpenAI auth: Managed Identity (canonical, ADR-028).");
                    var credential = sp.GetRequiredService<TokenCredential>();
                    client = new AzureOpenAIClient(new Uri(endpoint), credential);
                }

                return client.GetChatClient(model).AsIChatClient();
            }

            // FR-P2-06 (task 035): the keyed "raw" (pre-function-invocation) IChatClient
            // registration was DELETED with the compound-intent pre-inspection stack —
            // its sole consumer was SprkChatAgentFactory's detection path (ADR-039).

            // UseFunctionInvocation enables automatic tool-call execution:
            // when the LLM requests a tool call, the pipeline executes the AIFunction,
            // feeds the result back into the conversation, and continues until the LLM
            // produces a text response.  Without this, tool calls go unexecuted and
            // the streaming response contains only FunctionCallContent (no text tokens).
            // Task 254: the stamp's optional OpenAI spend limit — added AFTER UseFunctionInvocation so it sits inside
            // it (the first Use is outermost) and checks / counts every model round-trip of a tool-calling turn.
            services.AddChatClient(sp => BuildInnerClient(sp, azureOpenAiEndpoint, azureOpenAiChatModel))
                .UseFunctionInvocation()
                .Use((inner, sp) => new Services.Ai.Metering.AiSpendLimitChatClient(
                    inner, sp.GetRequiredService<Services.Ai.Metering.AiSpendLimit>()));

            // IEmailDraftAi — compose "sparkle" facade (email-communication-solution-r5 Wave E, ADR-013/§10).
            // Real impl wraps the IChatClient just registered; the Null-Object mirror below covers the gate-off
            // case so the facade is ALWAYS resolvable for the /api/communications/draft endpoint (ADR-032, §10 § F.1).
            services.AddScoped<Services.Ai.PublicContracts.IEmailDraftAi, Services.Ai.PublicContracts.EmailDraftAi>();
        }
        else
        {
            services.AddScoped<Services.Ai.PublicContracts.IEmailDraftAi, Services.Ai.PublicContracts.NullEmailDraftAi>();
        }

        // LlamaParseClient — registered via IHttpClientFactory (ADR-010).
        // The base address is read from LlamaParseOptions.BaseUrl at registration time.
        // The API key is resolved at runtime from IConfiguration (Key Vault reference).
        var baseUrl = configuration["LlamaParse:BaseUrl"] ?? "https://api.cloud.llamaindex.ai";
        services.AddHttpClient(LlamaParseClient.HttpClientName, client =>
        {
            client.BaseAddress = new Uri(baseUrl);
            client.DefaultRequestHeaders.Add("Accept", "application/json");
            // Timeout is handled internally by the polling loop (ParseTimeoutSeconds);
            // the HttpClient timeout is set generously to avoid double-timeout conflicts.
            client.Timeout = TimeSpan.FromSeconds(300);
        });

        // Register LlamaParseClient so it can be resolved from DI.
        // Uses the named HttpClient above via IHttpClientFactory.
        services.AddSingleton<LlamaParseClient>();

        // DocumentIntelligenceService — thin wrapper around ITextExtractor.
        // Singleton: ITextExtractor is singleton; all state is injected.
        services.AddSingleton<DocumentIntelligenceService>();

        // DocumentParserRouter — concrete singleton per ADR-010.
        // Routes between DocumentIntelligenceService and LlamaParseClient based on
        // document characteristics and LlamaParseOptions.Enabled feature flag.
        services.AddSingleton<DocumentParserRouter>();

        // SemanticDocumentChunker — concrete singleton per ADR-010 (AIPL-011).
        // Clause-aware chunker for the RAG indexing pipeline; operates on AnalyzeResult
        // from the Layout model.  Stateless and thread-safe.  No interface registered —
        // single implementation (ADR-010: no unnecessary interfaces).
        services.AddSingleton<SemanticDocumentChunker>();

        // RagQueryBuilder — concrete singleton per ADR-010 (AIPL-010).
        // Builds metadata-aware RAG queries from DocumentAnalysisResult (entities,
        // key phrases, document type, summary).  Replaces the first-500-chars approach
        // in AnalysisOrchestrationService.  Stateless and thread-safe.
        services.AddSingleton<RagQueryBuilder>();

        // RagIndexingPipeline and ReferenceRetrievalService both depend
        // on IOpenAiClient + SearchIndexClient — both gated on DocumentIntelligence:Enabled.
        // Register conditionally so DI does not fail when AI is disabled.
        var documentIntelligenceEnabled = configuration.GetValue<bool>("DocumentIntelligence:Enabled");
        if (documentIntelligenceEnabled)
        {
            // RagIndexingPipeline — concrete singleton per ADR-010 (AIPL-013).
            // Orchestrates the full indexing pipeline: chunk → embed → index into both
            // the knowledge index (512-token) and discovery index (1024-token).
            // Called by RagIndexingJobHandler (task AIPL-014) via Service Bus.
            // Requires: ITextChunkingService, IRagService, SearchIndexClient,
            //           IOpenAiClient, IOptions<AiSearchOptions>.
            services.AddSingleton<RagIndexingPipeline>();

            // ReferenceIndexingService REMOVED (unified-access-control-r2 task 163): its only consumer was
            // AdminKnowledgeEndpoints (/api/admin/knowledge/*), deleted under owner round 10 item 1 (no
            // caller in the repo, in no published API description). The reference index is populated by the
            // operator scripts scripts/ai-search/Add-ReferenceToIndex.ps1 / Index-AllReferences.ps1.

            // ReferenceRetrievalService — concrete singleton per ADR-010 (AIRA-013).
            // Queries spaarke-rag-references index for golden reference knowledge using
            // hybrid search (keyword + vector + semantic reranking).
            // Parallel retrieval path to RagService (which queries customer documents).
            // Requires: SearchIndexClient, IOpenAiClient, IEmbeddingCache, IOptions<AiSearchOptions>.
            services.AddSingleton<ReferenceRetrievalService>();
        }

        // SprkChatAgentFactory — singleton per ADR-010 (AIPL-051).
        // Creates SprkChatAgent instances per session.  Singleton is safe because
        // IChatClient is thread-safe and IChatContextProvider is resolved from a
        // new DI scope inside CreateAgentAsync (avoids captive dependency).
        // Consumed by ChatSessionManager (AIPL-052) and ChatEndpoints (AIPL-054).
        services.AddSingleton<SprkChatAgentFactory>();

        // IChatContextProvider — scoped per ADR-010 (AIPL-051).
        // Seam required: production impl calls Dataverse/ScopeResolverService;
        // tests inject a stub.  Scoped lifetime matches request lifetime so that
        // per-request state (auth credentials, cancellation) is naturally bounded.
        services.AddScoped<IChatContextProvider, PlaybookChatContextProvider>();

        // ── Chat-CRUD bundle promoted to UNCONDITIONAL registration ────────────────────
        // (task 011 Phase 1b Tier 1 + Tier 1.5, D-09 §2 B4/B5/L5 + residual — 2026-06-01)
        // The following services were previously registered here but have ZERO AI deps:
        //   - IChatDataverseRepository / ChatDataverseRepository  (B4)
        //   - ChatSessionManager                                  (B4)
        //   - ChatHistoryManager                                  (B5)
        //   - AnalysisChatContextResolver                         (L5)
        //   - StandaloneChatContextProvider                       (L5)
        //   - ChatContextMappingService                           (Tier 1.5 residual — RB-T028-04)
        // They now live in AnalysisServicesModule.AddUnconditionalChatAndNotificationServices,
        // which runs outside the compound Analysis+DocIntel gate. ChatContextMappingService
        // was originally classified as compound-gated but ChatEndpoints.GetContextMappingsAsync
        // + EvictContextMappingsCacheAsync inject it unconditionally — Phase 1c triage 2026-06-01
        // surfaced this metadata-gen abort. Promoted as Tier 1.5 residual under D-02 cluster
        // exception. See projects/sdap.bff.api-test-suite-repair-r2/decisions/D-09-nullobject-design.md.

        // PendingPlanManager — scoped per ADR-010 (task 071, Phase 2F; generalized to THE
        // unified pending store by D12 / FR-P2-02, ai-architecture-redesign-r1 task 031).
        // The ONE Confirmation Gate: pending plans (session-keyed) AND generalized
        // suspended side-effecting invocations (gate-id-keyed) in Redis with 30-min TTL,
        // plus SessionGate ledger markers via ChatSessionManager (ADR-040 — storage
        // precedes gate rendering). Gating decisions are metadata-driven
        // (RequiresConfirmation: sprk_sideeffectclass + Binding sprk_risk, ADR-039).
        // ADR-009: Redis via IDistributedCache; no in-memory fallback.
        // ADR-010: Concrete type, no interface (single implementation).
        services.AddScoped<PendingPlanManager>();

        // IRecentlyDiscussedTracker — chat-routing-redesign-r1 task 091 (MVP-cut).
        // Redis-backed (via IDistributedCache) per-session recent-files cue layer; read by
        // future T2 manifest builder + prompt assembly to surface "you were just discussing X"
        // cues. Written unconditionally by RecallSessionFileHandler on every successful recall
        // (architecture §6.3 / §11.1). Singleton: stateless, IDistributedCache is singleton,
        // TimeProvider injected.
        // ADR-010: concrete class, interface kept as the consumer (RecallSessionFileHandler)
        // injects optionally so unit tests can mock. Both registered for ergonomic DI.
        // ADR-032: UNCONDITIONAL — memory is always on in MVP; no Null-Object kill switch.
        // If a future kill switch is needed, apply ADR-032 Null-Object pattern rather than
        // wrapping this registration in a feature flag (per CLAUDE.md §10 F.1).
        services.AddSingleton<IRecentlyDiscussedTracker, RecentlyDiscussedTracker>();

        // AgentProfileCompiler — specialist-legal-agents-contracts-r2 task 003 (FR-15/FR-04/FR-16).
        // Pure, deterministic layer compiler with the escalate-only ratchet; stateless, so singleton.
        // ADR-010: concrete type, no interface (no seam needed — tests call it directly).
        services.AddSingleton<Services.Ai.AgentProfiles.AgentProfileCompiler>();

        // AgentProfileStore / AgentProfileResolver / IAgentProfileToolAccess — specialist-legal-agents-contracts-r2 task 011
        // (FR-09/FR-16/NFR-01). The store reads the caller's profile layer rows (holds only the singleton IDataverseService, so
        // singleton); the resolver joins ICallerSystemUserResolver + store + compiler into the caller's compiled profile or a
        // fail-closed refusal (SCOPED: ICallerSystemUserResolver is). ADR-010: both concrete — the Dataverse boundary is faked in
        // tests, so neither needs an interface. IAgentProfileToolAccess is the one interface, the ADR-013 PublicContracts facade
        // the MCP host (Api/Mcp, which may name no other Services/Ai type) resolves per request for its per-caller tool pre-filter.
        // It forwards to the SAME scoped resolver instance. Registered inside the compound AI gate with the rest of the AI
        // module (ADR-032): the MCP host reads it with GetService and treats an absent service as "no profile" (profile-governed
        // tools are hidden), so the gate-off path fails closed with no Null-Object peer.
        services.AddSingleton<Services.Ai.AgentProfiles.AgentProfileStore>();
        services.AddScoped<Services.Ai.AgentProfiles.AgentProfileResolver>();
        // AgentProfileWriter - task 030: the one write path of the profile page (scoped: ICallerSystemUserResolver is). Concrete (ADR-010).
        services.AddScoped<Services.Ai.AgentProfiles.AgentProfileWriter>();
        services.AddScoped<Services.Ai.PublicContracts.IAgentProfileToolAccess>(
            sp => sp.GetRequiredService<Services.Ai.AgentProfiles.AgentProfileResolver>());

        // HeaderHasher / ReviewIdentityService — specialist-legal-agents-contracts-r2 task 012 (FR-05/FR-06/FR-10/FR-13, NFR-02).
        // HeaderHasher is stateless (a plain SHA-256, no key or configuration), so singleton. ReviewIdentityService
        // writes and reads review runs through the SCOPED PlaybookRunRecordStore (the one writer of sprk_playbookrun), so scoped.
        // ADR-010: both concrete — the Dataverse boundary is faked in tests.
        services.AddSingleton<Services.Ai.PlaybookRuns.HeaderHasher>();
        services.AddScoped<Services.Ai.PlaybookRuns.ReviewIdentityService>();

        // IContractReviewAi — specialist-legal-agents-contracts-r2 task 020 (FR-02/FR-03/FR-09/FR-15). The PublicContracts seam the contracts MCP tools
        // call to start a general contract review and read it back (ADR-013: Api/Mcp names no other Services/Ai type). Scoped: it joins the scoped
        // profile resolver, review identity, run store and engine dispatcher. The ONE implementation is concrete (ADR-010: the seam exists for ADR-013,
        // not for a second implementation). Registered inside the compound AI gate with the rest of this module (ADR-032): the MCP host asks for it with
        // GetService and a stamp without it refuses the tools as unavailable, so there is no Null peer.
        services.AddScoped<Services.Ai.PublicContracts.IContractReviewAi, Services.Ai.ContractEngine.ContractReviewService>();

        return services;
    }
}

// =============================================================================
// DI REGISTRATION COUNT AUDIT — AiModule.cs (AIPU-075, 2026-05-16;
//                                            updated task 011 Phase 1b Tier 1, 2026-06-01;
//                                            updated chat-routing-redesign-r1 task 034, 2026-06-22;
//                                            updated chat-routing-redesign-r1 task 091 MVP, 2026-06-23)
// ADR-010 Limit: 15 non-framework registrations per module
// =============================================================================
// UNCONDITIONAL REGISTRATIONS — 15 / 15 (5 promoted out — see Promoted block below;
//   4 deleted by spaarke-ai-architecture-redesign-r1 task 035 / FR-P2-06 with the
//   dispatcher stack: the keyed "raw" IChatClient, the FR-12 validation gate, the
//   FR-13 hash calculator, and the FR-13 IJobHandler drift-detection job)
// -----------------------------------------------------------------------------
//  1. AddChatClient<IChatClient>                           — OpenAI pipeline client (AIPL-050)
//  2. AddSingleton<LlamaParseClient>                       — document parser client (AIPL-012)
//  3. AddSingleton<DocumentIntelligenceService>            — Doc Intel wrapper (AIPL-012)
//  4. AddSingleton<DocumentParserRouter>                   — parser router (AIPL-012)
//  5. AddSingleton<SemanticDocumentChunker>                — clause-aware chunker (AIPL-011)
//  6. AddSingleton<RagQueryBuilder>                        — metadata-aware RAG query builder (AIPL-010)
//  7. AddSingleton<SprkChatAgentFactory>                   — chat agent factory (AIPL-051)
//  8. AddScoped<IChatContextProvider, PlaybookChatContextProvider> — playbook context (AIPL-051)
//  9. AddScoped<ChatContextMappingService>                 — context mapping (AIPL-053)
// 10. AddScoped<PendingPlanManager>                        — THE unified gate store (task 071; generalized task 031)
// 11. AddSingleton<IRecentlyDiscussedTracker, RecentlyDiscussedTracker> — per-session recent-files cue layer (chat-routing-redesign-r1 task 091 MVP)
// 12. AddSingleton<AgentProfileCompiler>                   — profile layer compiler + ratchet (specialist-legal-agents-contracts-r2 task 003)
// 13. AddSingleton<AgentProfileStore>                      — caller-scoped profile layer reads (specialist-legal-agents-contracts-r2 task 011)
// 14. AddScoped<AgentProfileResolver>                      — the caller's compiled profile or a fail-closed refusal (task 011)
// 15. AddScoped<IAgentProfileToolAccess>                   — PublicContracts facade over 14 for the MCP per-caller pre-filter (task 011)
// -----------------------------------------------------------------------------
// PROMOTED TO UNCONDITIONAL (in AnalysisServicesModule.AddUnconditionalChatAndNotificationServices)
//   — D-09 §2 B4/B5/L5, task 011 Phase 1b Tier 1, 2026-06-01
// -----------------------------------------------------------------------------
//  -. AddScoped<IChatDataverseRepository, ChatDataverseRepository> — was line 230 (AIPL-052)
//  -. AddScoped<ChatSessionManager>                                — was lines 238-242 (AIPL-052)
//  -. AddScoped<ChatHistoryManager>                                — was line 247 (AIPL-052)
//  -. AddScoped<AnalysisChatContextResolver>                       — was line 261 (task 020)
//  -. AddScoped<StandaloneChatContextProvider>                     — was line 266 (AIPU R1)
// -----------------------------------------------------------------------------
// CONDITIONAL (DocumentIntelligence:Enabled=true) — feature-gated, excluded from ADR-010 limit
// -----------------------------------------------------------------------------
// 12. AddSingleton<RagIndexingPipeline>                    — RAG indexing pipeline (AIPL-013)
// 13. (ReferenceIndexingService — removed by unified-access-control-r2 task 163 with AdminKnowledgeEndpoints)
// 14. AddSingleton<ReferenceRetrievalService>              — reference knowledge retrieval (AIRA-013)
// -----------------------------------------------------------------------------
// PHASE 2 SERVICES — registered in appropriate feature modules, not here (AIPU-075 audit)
// -----------------------------------------------------------------------------
// AgentServiceClient          → AnalysisServicesModule.AddNodeExecutors (AIPU-061)
// AgentServiceNodeExecutor    → AnalysisServicesModule.AddNodeExecutors as INodeExecutor (AIPU-061)
// CodeInterpreterBridge       → AnalysisServicesModule.AddNodeExecutors (AIPU-070)
// AgentServiceOptions         → ConfigurationModule (AIPU-061, deferred validation — kill-switch option)
// CodeInterpreterOptions      → ConfigurationModule (AIPU-070, deferred validation — kill-switch option)
// BingGroundingOptions        → ConfigurationModule (AIPU-071, deferred validation — kill-switch option)
// AgentServiceRoutingMiddleware → SprkChatAgentFactory.WrapWithMiddleware, factory-instantiated (AIPU-072)
// =============================================================================
