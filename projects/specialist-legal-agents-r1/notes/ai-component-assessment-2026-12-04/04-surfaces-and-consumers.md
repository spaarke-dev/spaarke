# 04 — Surfaces and consumers of Spaarke AI

> Reviewer 4 of 4. Read-only review of master `b222fcc4e3` (2026-12-04) at `C:\code_files\spaarke-wt-ai-assess`.
> Paths are relative to that root. `BFF/` = `src/server/api/Sprk.Bff.Api/`. `UIC/` = `src/client/shared/Spaarke.UI.Components/src/`.
> "Not verified" = I could not confirm it in code (usually because it is Dataverse data or a deployed setting).

## Top 5 findings

1. **NDA review exists three times, against two different standards, and Copilot reaches none of them.**
   - Console: `agreement-classify` then `nda-review` Bindings, dispatched by id (`src/solutions/SpaarkeAi/src/components/conversation/ConversationPane.tsx:574,638`; `localActionChips.ts:202`) to Action `agreement-review`, as the user. Its standard is KNW-011 baseline v0.1, clauses B1–B16, hard-coded (`BFF/Services/Ai/NdaStandard/NdaStandardClauseProvider.cs:37-39`).
   - Front Door intake: `NdaIntakeHarness` calls `IAgreementAi.BuildEditPlanAsync` (`BFF/Services/Intake/Harnesses/Nda/NdaIntakeHarness.cs:545,787`), Action `agreement-edit-plan`, app-only, against "Spaarke NDA – Mutual v1.2" (`BFF/Services/Ai/PublicContracts/PinnedNdaStandard.cs:24-26`). The facade states the Console Action "is not involved" (`IAgreementAi.cs:3-13`).
   - Cowork accelerator (`src/accelerators/practices/nda/`): a standalone plugin that runs Python in the Cowork sandbox; its skill and agent text name no `spaarke_*` tool.
2. **The Copilot MCP surface sits outside the Binding catalog.** The wiring guide says the Binding table is "THE only routing surface" (`docs/guides/ai-guide-consumer-wiring.md:36`). MCP tools route by playbook id, analysis record or direct service call; only `spaarke_get_matter_summary` starts a Binding. The Binding surface vocabulary has no Copilot token (`BFF/Services/Ai/PublicContracts/Binding.cs:88`). No tool returns document text (`GetDocumentTool.cs:97-101`), `spaarke_start_analysis` "does not run the analysis or return results" (`StartAnalysisTool.cs:98-105`), and `spaarke_run_playbook` says it is not for contract-review playbooks (`RunPlaybookTool.cs:102-111`).
3. **Intake has one door on master.** Only `FrontDoor` exists (`BFF/Services/Intake/FrontDoorIntake.cs:43`) and it ships off (`BFF/Configuration/IntakePipelineOptions.cs:94`). No email, Console or Copilot door starts an intake run. The Front Door assistant is a disabled placeholder (`src/client/external-spa/src/components/shell/AssistantPane.tsx:9-15`).
4. **Four capabilities reach different components depending on surface**: search documents, find records, briefing and email drafting (matrix below). MCP and the Console widgets usually share one implementation; the Console Assistant's tool handlers are the outlier.
5. **Stale and dormant wiring.** The Console still posts to `/api/ai/playbook-dispatch/execute`, which was never implemented (`usePlaybookOptions.ts:12-17,110`). The customer deployment guide still instructs a per-customer "Spaarke AI" Copilot agent (`docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md:2325-2327`), retired 2026-11-25. Three of the four docs I was asked to check never mention MCP or intake.

## 1. Copilot surface

### 1.1 MCP host — live in code, off by default

- **Entry point:** `POST /mcp/legal-operations`, stateless (`BFF/Api/Mcp/McpEndpoints.cs:35,70-78`). Kill switch `Mcp:Enabled` defaults to false (`McpOptions.cs:15`; `appsettings.template.json:168`). The project notes say it is live on dev (`projects/spaarkeai-mcp-bff-api-r2/current-task.md`); not verified.
- **Identity:** the caller only. Delegated `user_impersonation` token, Spaarke tenant, BFF audience; app-only, CIAM and the retired agent audience are refused (`McpToolAuthorization.cs:40`, filter `:336-357`). Each tool passes the request's `HttpContext` to the service.
- **Tools:** 25, of which 19 are model-visible and 6 app-only, plus 5 widget resources. All 19 tools named in the r2 spec exist in code.

| Tool (`spaarke_…`) | Visibility | Wraps | PublicContracts? |
|---|---|---|---|
| `start_analysis` | model, write | `IAnalysisStartAi` (`Analysis/StartAnalysisTool.cs:203`) | Yes |
| `get_analysis` | model | `AnalysisEndpoints.ReadAnalysisAsCallerAsync` (`GetAnalysisTool.cs:152`) | Route's own rule |
| `run_playbook` | model, write | `IPlaybookRunAi.StartAsCallerAsync` (`Playbooks/RunPlaybookTool.cs:230`) | Yes |
| `get_playbook_run` | model + widget | `IPlaybookRunAi.ReadAsCallerAsync` (`GetPlaybookRunTool.cs:152`) | Yes |
| `get_playbook_run_results` | **app-only** | `IPlaybookRunAi.ReadResultsAsCallerAsync` (`GetPlaybookRunResultsTool.cs:132,177`) | Yes |
| `list_playbooks` | model | `PlaybookEndpoints.ListPlaybooksForCallerAsync` (`ListPlaybooksTool.cs:165`) | Route's own rule |
| `get_matter_summary` | model, write | `IInsightsAi` + `IPlaybookRunAi.StartBindingRunAsCallerAsync` (`MatterSummary/GetMatterSummaryTool.cs:266,320`) | Yes |
| `get_briefing` | model + widget | `DailyBriefingEndpoints.RenderForCallerAsync` (`Briefing/GetBriefingTool.cs:206`) | Route's own rule |
| `search_documents` | model + widget | `SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync` → `ISemanticSearchService` (`Search/SearchDocumentsTool.cs:213`) | Route's own rule |
| `find_records` | model | `RecordSearchAuthorizationFilter.SearchRecordsAsCallerAsync` → `IRecordSearchService` (`Search/FindRecordsTool.cs:186`) | Route's own rule |
| `list_documents`, `get_document` | model | `IDocumentDataverseService` (`Documents/ListDocumentsTool.cs:120`, `GetDocumentTool.cs:117`) | Not AI |
| `compose_email` | model + widget | Matter document read only; no server AI (`Email/ComposeEmailTool.cs:172`) | Not AI |
| `send_email` | **app-only** | `CommunicationService`, authorized as caller, sent from the shared mailbox (`Email/SendEmailTool.cs:40,168,335`) | Not AI |
| `show_decisions` | model + widget | `IDecisionCapability` (`Decisions/ShowDecisionsTool.cs:121`) | Not AI |
| `list_decision_page`, `get_decision_plan`, `complete_decision`, `search_decision_lookup` | **app-only** | `IDecisionCapability`, `IDecisionLookupSearch` (`Decisions/*.cs`; `PlanAndLookupToolSupport.cs:34-35`) | Not AI |
| `list_tasks`, `get_task`, `create_task`, `complete_task` | model (2 writes) | `IEventsCapability` (`Tasks/*.cs`) | Not AI |
| `get_portfolio`, `get_matter_finance` | model | `PortfolioService`, `IFinanceSummaryService` | Not AI |

- **Model-callable writes** are a closed list of five (`McpToolAuthorization.cs:73-80`).
- **Tests:** `tests/unit/domain/Mcp/`, `tests/integration/{auth,contract,data-mutation,regression}/…/Mcp/`, `tests/integration/Mcp.Conformance.Host/`; widget tests under `src/client/widgets/*`.
- **Known issues** (from `current-task.md`, not re-verified): #3533, #3534, #3535, #3206, #3496, #3510, #3320. No TODO or FIXME in `BFF/Api/Mcp/`.

### 1.2 Plugin package — live, narrow

- `src/solutions/CopilotPlugins/spaarke/appPackage/manifest.json:25-32`: version 1.1.0, **two skills only** (`spaarke-decisions`, `spaarke-email`). Skills only; the connector is registered per tenant by an admin and is not in the repo (`docs/guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md`).
- The skills name four tools: `show_decisions`, `find_records`, `list_documents`, `compose_email`. The other 15 model-visible tools have no skill; routing rests on tool descriptions.
- Tests: `scripts/validate-plugin.test.mjs`; guard `scripts/quality/check-copilot-packages.py`.

### 1.3 Other Copilot artifacts

| Artifact | Status |
|---|---|
| `src/solutions/CopilotAgent/`, `/api/agent/*` | **Removed** (last deletion commit `fd85b67ce0`, 2026-11-25). The agent audience is no longer accepted (`tests/integration/auth/ExternalAccess/AuthorizationModuleCopilotAudienceTests.cs:3-7`). |
| `src/accelerators/` (NDA and legal-hold Cowork plugins) | Built; "NDA MVP spike", positions are test positions (`src/accelerators/README.md`). Calls no BFF. |
| `provisioning-runs/acme-…/copilot-auth-config/m365agents.yml`, `CopilotAgentClientPreAuthorizationTests.cs`, deployment guide §7.12 | **Stale**: describe the retired per-customer agent. Whether the control-plane handler still runs: not verified. |
| `scripts/Configure-CopilotKnowledge.ps1`, `Update-CopilotEntityDescriptions.ps1` | Dataverse-in-Copilot glossary scripts; current use not verified. |

## 2. Console (SpaarkeAi code page) — live

### 2.1 Assistant / chat

- **Entry points:** `<SprkChat>` mounted once (`ConversationPane.tsx:3434`). Server: `POST /api/ai/chat/sessions/{id}/messages` (`BFF/Api/Ai/ChatEndpoints.cs:99,484`), `/dispatch` (`DispatchSessionEndpoint.cs:99`), `/summarize` (`SummarizeSessionEndpoint.cs:123`).
- **Tools the chat model can call** come from two data-driven sources (`BFF/Services/Ai/Chat/SprkChatAgentFactory.cs`):
  1. typed handlers projected from the tool catalog, filtered by capability (`:770`), classes in `BFF/Services/Ai/Handlers/` and `Services/Ai/Tools/`;
  2. one capability tool per enabled Binding that has a tool description (`:836,882`), plus the refusal tool (`:873`). These run through `SessionDispatchOrchestrator`, the same stack as a chip click.
  The actual tool list per tenant is Dataverse data: not verified.
- **Facades:** handlers use facades where one exists (`EmailDraftToolHandler` → `IEmailDraftAi`; search handlers → `IRetrievalAccessTrim`). The chat stack itself is inside `Services/Ai`.
- **Identity:** the signed-in user, per request (`DispatchSessionEndpoint.cs` header). Dataverse tool handlers query as the user (OBO); the app-only reader supplies only a hide decision for external narrowing (`BFF/Services/Ai/Handlers/DataverseSearchDataHandler.cs:81-91` and its header).
- **Tests:** about 70 `*Chat*Tests.cs` under `tests/`; 141 client test files under `src/solutions/SpaarkeAi/src`.
- **Defects:** `usePlaybookOptions.ts:110` posts to an endpoint that does not exist; the file's own header says so (`:12-17`). Dead leg, kept for a prop contract.

### 2.2 Workspace widgets that call AI

| Widget | Endpoint | Component |
|---|---|---|
| Daily Briefing | `/api/ai/daily-briefing/render` (`Spaarke.DailyBriefing.Components/src/services/briefingService.ts:519`) | `DailyBriefingCompositeService`, the same core the MCP tool runs (`DailyBriefingEndpoints.cs:113,136`) |
| Worklist / Decisions | `/api/v1/signals/worklist` (`UIC/components/Worklist/worklistService.ts:236`) | `IDecisionCapability` (`BFF/Api/Signals/SignalReadEndpoints.cs:79`) |
| Summarize Files | `/api/workspace/files/summarize` (`UIC/components/SummarizeFilesWizard/summarizeService.ts:66`) | `IFileSummarizeAi` |
| Create analysis / Analysis Hub | `/api/ai/analysis/create` (`UIC/components/Playbook/analysisService.ts:97`), `/execute` | `AnalysisEndpoints` |
| Email compose | `/api/communications/draft` (`UIC/components/EmailComposer/createXrmEmailComposeHandlers.ts:461`) | `IEmailDraftAi` |
| Find Similar | `/api/ai/visualization/related*` (`UIC/components/DocumentRelationshipGraph/VisualizationApiService.ts:68`) | `VisualizationEndpoints` |
| Insight summary card | `/api/insights/ask` | `IInsightsAi` |
| Matter/Project pre-fill | `/api/workspace/matters/pre-fill`, `/ai-summary` | `IWorkspacePrefillAi`, `IBriefingAi` |

### 2.3 Compose AI

- `ComposeAiToolbar.tsx:363,1013` and the chat pane dispatch Compose Bindings (`compose-summarize`, `compose-revise-document`, `compose-compare-to-playbook`, …) through the one helper `UIC/services/dispatchConsumer.ts:416` → `/dispatch`.
- Clause standard text comes from `/api/ai/nda-standard/clauses` (`BFF/Api/Ai/NdaStandardEndpoints.cs:31,41`).

## 3. Office, Front Door, PCF, background

| Surface | Entry points | AI components | Status | Identity |
|---|---|---|---|---|
| Word / Outlook add-in | `src/client/office-addins/shared/taskpane/components/views/FindView.tsx:479`; `hooks/useFindRecordMatches.ts:203`; `hooks/useDocumentProfile.ts` | `/api/ai/visualization/related/{id}`, `/api/ai/search/records`, `/api/office/documents/{id}/generate-profile` → `IDocumentProfileAi` (`BFF/Services/Office/OfficeProfileQueue.cs:46`) | Live. **No chat, no review, no playbook run.** | User |
| Front Door (external SPA) | `src/client/external-spa/src/intake/NdaAssessmentWizard.tsx`; `api/intake-client.ts:78,180` | Classification → `IntakeSubjectClassifier` → `IAgreementAi.ClassifyAsync`; submit (`ExternalIntakeClassificationEndpoints.cs:90`) → `FrontDoorIntake` → job → `NdaIntakeHarness` | Built, door off by default. Assistant pane is a placeholder. | External user submits; the run is app-only; outputs filed Restricted until approval |
| PCF `SemanticSearchControl` | `…/services/SemanticSearchApiService.ts:240` | `/api/ai/search` | Live | User |
| Code page `SemanticSearch` | `src/client/code-pages/SemanticSearch/src/services/*ApiService.ts:27-28` | `/api/ai/search`, `/api/ai/search/records` | Live | User |
| Inbound email | `IncomingCommunicationJobHandler` | `ICommunicationClassificationAi`, `IRecordMatchingAi` (association rungs); `ICommunicationTriageAi`, `…ProposeAi`, `…CreateTaskAi` (`CommunicationEnrichmentService.cs:488`) | Live; all through facades | App-only |
| Scheduled | `PlaybookSchedulerJob` → `IPlaybookOrchestrationService`; document profile job | Playbook engine; `IDocumentProfileAi` | Live | App-only |

Tests: 189 add-in test files, 84 external-SPA test files, 43 `*Intake*Tests.cs`, `tests/integration/seam/Intake/AgreementAi*` and `NdaIntakeHarness*`.

## 4. Consistency matrix

**Bold** = two surfaces reach the capability through different components.

| Capability | Copilot MCP | Console Assistant | Console widgets | Word add-in | Front Door | Email / background |
|---|---|---|---|---|---|---|
| **Document review** | `start_analysis` (creates the record only) or `run_playbook` | Binding tool → `SessionDispatchOrchestrator`; `AnalysisExecutionHandler` | `/api/ai/analysis/create`, `/execute` | — | — | Document profile job |
| **NDA review** | — | `agreement-classify` + `nda-review` Bindings → Action `agreement-review`; standard KNW-011 | Compose `compare-to-playbook`; `/nda-standard/clauses` | — | `IAgreementAi` → `agreement-edit-plan` + redline engine; standard Mutual v1.2 | Same harness, as a job |
| **Summarize** | Matter only: `IInsightsAi` | `/summarize`, `compose-summarize` Binding | `IFileSummarizeAi`; `/api/ai/analysis/execute` (`UIC/hooks/useAiSummary.ts:351`) | `IDocumentProfileAi` | — | `IDocumentProfileAi` |
| **Search documents** | `ISemanticSearchService` | `DocumentSearchHandler`, `KnowledgeRetrievalHandler` → `IRagService`; `SemanticSearchToolHandler` → `ISemanticSearchService` | `/api/ai/search` → `ISemanticSearchService` | — | — | — |
| **Find records** | `IRecordSearchService` (index) | `DataverseSearchDataHandler` → Dataverse search | `/api/ai/search/records` | `/api/ai/search/records` | — | `IRecordMatchingAi` |
| Similar documents | — | — (not verified) | `/api/ai/visualization/related*` | Same route | — | — |
| **Run a playbook** | `IPlaybookRunAi` (detached caller run, durable run record) | Binding tools (Actions); the invoke-playbook handler was deleted | `/api/ai/analysis/execute`; `/api/ai/playbooks/{id}/execute` → `IPlaybookOrchestrationService` (client caller not verified) | — | — | `PlaybookSchedulerJob` |
| **Compose email** | Copilot's model writes the body; `send_email` → `CommunicationService` | `EmailDraftToolHandler` → `IEmailDraftAi` | `/api/communications/draft` → `IEmailDraftAi` | `/api/communications/send`, no AI | — | — |
| **Briefing** | `DailyBriefingCompositeService` | `DailyBriefingOverviewHandler` → `BriefingService` (`:52`) | `DailyBriefingCompositeService` | — | — | — |
| Decisions | `IDecisionCapability` | — (not verified) | `IDecisionCapability` | — | — | — |

Consistent today: decisions, briefing render, similar documents, and the search rules shared by MCP and the REST routes.

## 5. Change since the July inventory

| July claim | Now |
|---|---|
| "MCP server: ABSENT in repo" | 25-tool MCP host, 5 widgets, plugin package |
| Legacy `CopilotAgent` + `/api/agent` | Removed 2026-11-25 |
| Nine chat dispatch mechanisms | Collapsed to the Binding model: loop tools + `/dispatch`. No class files remain for `PlaybookDispatcher`, `CompoundIntentDetector`, `IntentRerankerService`, `PlaybookCandidateSelector`, `SessionSummarizeOrchestrator`, `InvokePlaybookHandler`, `DirectOpenAiAgent`. `AgentServiceRoutingMiddleware` remains. |
| `Spaarke.AI.Context`, `Spaarke.AI.Outputs` (stale) | Packages deleted |
| Insights renderer cluster (dead), dead PCF folders, `AnalysisWorkspace` code page | Deleted |
| External SPA `AiToolbar`, `usePlaybookExecution`, `/api/v1/external/ai/playbook` | Gone; replaced by intake wizards and a placeholder assistant |
| "Office add-ins: no client-side AI" | Find view now calls similar-documents and record search |
| `ExecutionTraceWidget` renders empty | `/sessions/{id}/trace` route exists (`ChatEndpoints.cs:310`); end-to-end not verified |
| `GET /api/ai/playbooks/by-name` | Removed (`BFF/Api/Ai/PlaybookEndpoints.cs:67`) |
| No intake pipeline, no `IAgreementAi` | Both present |

## 6. Docs versus code

| Doc | Finding |
|---|---|
| `docs/guides/ai-guide-consumer-wiring.md` (last change 2026-07-07) | Line 36 is no longer true for MCP. No mention of MCP, intake or `IAgreementAi`. |
| `docs/architecture/ASSISTANT-SURFACE-LAUNCH-MECHANISM.md` | No mention of MCP or Copilot. |
| `docs/architecture/SPAARKEAI-DASHBOARD-AND-WIDGET-MODEL.md` | Line 336 cites `src/solutions/LegalWorkspace/src/sections/matter-snapshot.registration.ts`, which does not exist. No mention of the MCP widgets that reuse Console components. |
| `projects/spaarkeai-mcp-bff-api-r2/spec.md` | Matches code: all 19 named tools exist; legacy agent code is gone. |
| `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md:2325` | Still instructs the retired per-customer agent. |
