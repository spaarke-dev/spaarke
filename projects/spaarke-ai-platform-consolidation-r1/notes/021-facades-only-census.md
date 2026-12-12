# Task 021 census: MCP tools and Assistant handlers vs non-facade `Services.Ai.*` dependencies

> Produced 2026-12-08 by running the draft guard (`notes/drafts/021-McpAndAssistantFacadesOnlyRatchetTests.cs.draft`) against the branch assembly with an empty baseline. All names are relative to `Sprk.Bff.Api.Services.Ai`.

## Result: the POML escalation trigger fires

The POML says to STOP and escalate if the baseline exceeds about 30 entries, or the allow-list would need a whole `Services.Ai` sub-namespace. Both hold.

| Step | Pairs ("consumer -> dependency") |
|---|---|
| Raw: every non-facade `Services.Ai.*` dependency of the two type sets | **567** |
| After allowing the handler framework's own types (18 types listed below) | **153** |
| After also exempting a handler's sibling types in its own namespace (its config and result DTOs) | **116** (55 distinct dependency types, 28 consumers) |
| Same, grouped to the dependency's namespace (`Foundry.*`, `Memory.*`, ... one entry each) | **89** |

**MCP tools (`Api/Mcp/**`): 0 violations.** Every non-framework pair is an Assistant handler. mcp-r2's branch cannot go red from this guard.

The scope is 33 types implementing `IToolHandler` (all under `Services/Ai/Handlers/**` and `Services/Ai/Tools/**`) and the `Api.Mcp` namespace.

## Framework types (allow-list candidates, 18)

`IToolHandler`, `IStreamingAnalysisToolHandler`, `ToolStreamEvent`, `ToolExecutionContext`, `ChatInvocationContext`, `ToolInvocationContextBase`, `ToolExecutionMetadata`, `DocumentContext`, `AnalysisTool`, `ToolType`, `ToolResult`, `ToolResultCitation`, `ToolResultWidget`, `ToolCreatedRecord`, `ToolHandlerMetadata`, `ToolParameterDefinition`, `ToolParameterType`, `ToolValidationResult`, `InvocationContextKind`. They are in the root `Services.Ai` namespace next to hundreds of services, so the allow-list has to name them one by one.

## Why the literal rule does not fit

The handlers ARE the AI layer's tool implementations. They live under `Services/Ai/Handlers` and `Services/Ai/Tools` and use `IOpenAiClient` (8 handlers), `ModelSelectorOptions` (7), the prompt renderer (4), Foundry (2), Memory (3), Safety.Citations (1), Sessions, Telemetry, `Context.*`, `IRagService` and its result types (4). ADR-013's facade rule is written for CRUD-side consumers (Finance, Workspace, Jobs). Applied literally to a handler it makes the whole handler family a violation. The pairs #3664 and tasks 050 to 052 care about are a small part:

- `IRagService` (+ `RagSearchOptions`, `RagSearchResponse`, `RagSearchResult`, `ReadableRagSearch`): `DocumentSearchHandler`, `KnowledgeRetrievalHandler`, `RecallSessionFileHandler`, `Tools.DocumentClassifierHandler` (the four named in #3664).
- Briefing: `DailyBriefingOverviewHandler` and `GridOverviewHandler` depend on NO briefing service. Each reaches only the static helper `Handlers.Dataverse.DataverseRecordCitations`. The POML's "briefing" baseline guess does not exist as a type dependency today; the briefing duplicate (task 052) is not visible to this guard.
- Record lookup (task 051): the `Dataverse*` handlers depend on `Context.*`, `Handlers.Dataverse.*` and `Handoff`/`Membership`; none is a record-lookup component per se.

## Options for the owner

1. **Deny-list of components with a facade counterpart** (the shape of `ADR013_ComposeFacadeTests`): scope stays the two type sets; the guard forbids a named list (`IRagService` and its result types, and whatever 051/052 identify as the duplicate components), baseline = today's hits (about 4 handlers, ~5 pairs). Shrink-only holds. A new component is added to the list when its facade lands. Smallest, matches #3664's actual pairs. Needs the list agreed with 050-052's owners.
2. **Literal rule, coarse baseline grain** (89 entries): honest to the ADR text, but a baseline of 89 reasons is noise and the guard blocks handlers from using `IOpenAiClient`, which is their job.
3. **Literal rule, handlers exempt from AI-layer types, MCP only**: the rule would then guard 0 violations today and only the future. Cheap, but does not touch the #3664 handler pairs.

Recommendation: option 1, with the deny-list starting at `IRagService` + its search result types, extended by 051 and 052 as they name the duplicate components.

## Remaining pairs after the framework allow-list and the sibling-namespace exemption (116)

- `Handlers.AnalysisExecutionHandler`: `EngineRunOutput`, `IAnalysisOrchestrationService`, `IEngineOutputLedgerAdapter`, `PlaybookExecuteRequest`
- `Handlers.ClauseAnalyzerHandler`: `IOpenAiClient`, `ModelSelectorOptions`
- `Handlers.CodeInterpreterHandler`: `Foundry.CodeInterpreterBridge`, `Foundry.CodeInterpreterOptions`, `Foundry.CodeInterpreterResult`, `Foundry.ConcurrencyLimitExceededException`, `Foundry.FeatureDisabledException`
- `Handlers.DailyBriefingOverviewHandler`: `Handlers.Dataverse.DataverseRecordCitations`
- `Handlers.DataverseCreateRecordHandler`: `Handlers.Dataverse.DataverseRecordCitations`, `Handoff.HandoffUrlBuilder`, `Membership.IIdentityNormalizationService`, `Membership.Models.PersonIdentity`
- `Handlers.DataverseDescribeHandler`: `Context.CallerExternality`, `Context.CallerExternalityVerdict`, `Context.ICallerSystemUserResolver`, `Handlers.Dataverse.DataverseRecordCitations`, `Handlers.Dataverse.ExternalCallerCommunicationGuard`
- `Handlers.DataverseReadQueryHandler`: `Context.CallerExternality`, `Context.CallerExternalityVerdict`, `Context.ICallerSystemUserResolver`, `Handlers.Dataverse.DataverseRecordCitations`, `Handlers.Dataverse.DataverseSqlQueryTranslator`, `Handlers.Dataverse.ExternalCallerCommunicationGuard`
- `Handlers.DataverseSearchDataHandler`: `Context.CallerExternality`, `Context.CallerExternalityVerdict`, `Context.ICallerSystemUserResolver`, `Handlers.Dataverse.DataverseRecordCitations`, `Handlers.Dataverse.ExternalCallerCommunicationGuard`
- `Handlers.DataverseUpdateRecordHandler`: `Handlers.Dataverse.DataverseRecordCitations`
- `Handlers.DocumentSearchHandler`: `IRagService`, `RagSearchOptions`, `RagSearchResponse`, `RagSearchResult`, `ReadableRagSearch`
- `Handlers.EmailDraftToolHandler`: `Handlers.Dataverse.DataverseRecordCitations`
- `Handlers.EntityExtractorHandler`: `IOpenAiClient`, `ModelSelectorOptions`
- `Handlers.GenericAnalysisHandler`: `DownstreamNodeInfo`, `IOpenAiClient`, `IScopeResolverService`, `ModelSelectorOptions`, `PromptSchemaRenderer`, `ResolvedKnowledgeRef`, `ResolvedSkillRef`, `Schemas.PromptFormat`, `Schemas.RenderedPrompt`, `Tools.PromptContextHelper`
- `Handlers.GridOverviewHandler`: `Handlers.Dataverse.DataverseRecordCitations`
- `Handlers.InvoiceExtractionToolHandler`: `IOpenAiClient`, `ModelSelectorOptions`
- `Handlers.KnowledgeRetrievalHandler`: `IRagService`, `RagSearchOptions`, `RagSearchResponse`, `RagSearchResult`, `ReadableRagSearch`
- `Handlers.LegalResearchHandler`: `Foundry.AgentServiceClient`, `Foundry.BingGroundingOptions`
- `Handlers.ManagePinnedContextHandler`: `Memory.IPinnedContextRepository`
- `Handlers.MemoryWriteHandler`: `Memory.IMemoryItemStore`, `Memory.MemoryFact`, `Memory.MemoryFactType`
- `Handlers.RecallSessionFileHandler`: `Chat.ChatSessionManager`, `IRagService`, `Memory.IRecentlyDiscussedTracker`, `RagSearchOptions`, `RagSearchResponse`, `RagSearchResult`, `Sessions.SessionFileRehydrationOutcome`, `Sessions.SessionFileRehydrationResult`, `Sessions.SessionFileRehydrationService`, `Telemetry.IContextEventEmitter`
- `Handlers.RiskDetectorHandler`: `IOpenAiClient`, `ModelSelectorOptions`
- `Handlers.SendWorkspaceArtifactHandler`: `Chat.ChatSessionManager`, `Telemetry.ContextSseEventDto`
- `Handlers.VerifyCitationsHandler`: `Safety.Citations.Citation`, `Safety.Citations.CitationType`, `Safety.Citations.CitationVerificationReport`, `Safety.Citations.CitationVerificationResult`, `Safety.Citations.ICitationVerificationService`
- `Tools.DocumentClassifierHandler`: `DownstreamNodeInfo`, `IOpenAiClient`, `IRagService`, `ModelSelectorOptions`, `PromptSchemaRenderer`, `RagSearchOptions`, `RagSearchResponse`, `RagSearchResult`, `ReadableRagSearch`, `ResolvedKnowledgeRef`, `ResolvedSkillRef`, `Schemas.PromptFormat`, `Schemas.RenderedPrompt`
- `Tools.SemanticSearchToolHandler`: `DownstreamNodeInfo`, `IOpenAiClient`, `PromptSchemaRenderer`, `ResolvedKnowledgeRef`, `ResolvedSkillRef`, `Schemas.PromptFormat`, `Schemas.RenderedPrompt`, `SemanticSearch.ISemanticSearchService`
- `Tools.SummaryHandler`: `ChunkingOptions`, `DownstreamNodeInfo`, `IOpenAiClient`, `ITextChunkingService`, `ModelSelectorOptions`, `PromptSchemaRenderer`, `ResolvedKnowledgeRef`, `ResolvedSkillRef`, `Schemas.PromptFormat`, `Schemas.RenderedPrompt`, `TextChunk`
