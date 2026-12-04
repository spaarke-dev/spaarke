# 03 — AI execution core: playbook runtime, Actions, run records, facades, context

Reviewer 3 of 4. Read from master `b222fcc4e3` (2026-12-04) at `C:\code_files\spaarke-wt-ai-assess`. Paths below are relative to `src/server/api/Sprk.Bff.Api/` unless they start with another root.

**Limits of this review.** Code was read, not run: no tests, builds or Dataverse calls. The text of issues #3614 and #3615 was not read (no network), so the links to them below are by matching symptoms. Live Dataverse rows (which playbooks and nodes exist on DEV) are not verified; "seed" means the files in the repo.

## 1. Top 5 findings

1. **There are three run records, and the "one run record" decision is two-thirds built.** `PlaybookRunRecordStore` says it is "the one writer for every AI run kind" (`Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs:14-15`). In code only two kinds are written: Engine, for person-started runs only (`Services/Ai/PlaybookOrchestrationService.cs:735`, `:830`), and Coded, for the MCP matter-summary run (`Services/Ai/PlaybookRuns/DetachedPlaybookRunner.cs:754`). Nothing writes `Prompted`. Intake keeps its own run on `sprk_processingjob` job type 7 (`Services/Intake/IntakeRunStore.cs:47-49`) and never mentions `sprk_playbookrun`. Assistant dispatch records only in the session ledger.
2. **The stated profile reaches a model only on Assistant chat paths.** `IContextBinder.BindAsync` has three callers, all chat (`Services/Ai/Chat/SessionDispatchOrchestrator.cs:536`, `:928`; `Services/Ai/Chat/PlaybookChatContextProvider.cs:771`). Every facade that runs an Action builds an empty envelope instead, including the NDA edit plan (`Services/Ai/PublicContracts/AgreementAi.cs:395`). The node engine does not use the binder at all.
3. **The node engine is declared frozen, yet it is the Copilot run surface.** The architecture doc says "no new capability lands on it" (`docs/architecture/SPAARKE-AI-ARCHITECTURE-AND-COMPONENT-DESIGN.md:2260-2274`). mcp-r2's `spaarke_run_playbook` starts engine runs through `IPlaybookRunAi.StartAsCallerAsync`. The sanctioned alternative, a coded Binding run, exists but takes no arguments (`DetachedPlaybookRunner.cs:628`, `ArgumentsJson = "{}"`).
4. **Run status has three defects.** A failure code is written to `sprk_errorcode` but never read back, so a status read from the durable record returns `ReasonCode: null` (`DetachedPlaybookRunner.cs:821`; `PlaybookRunRecordStore.cs:706-715` has no error-code member). The REST cancel route can never cancel a run. Nothing validates a playbook before a run starts. Detail in §4.
5. **`MemoryCompositionService` is still not called**, but pinned memory now reaches the model by another route (`Services/Ai/Context/ContextBinder.cs:577-599`), for matter hosts on chat paths only. The docs lag: the main architecture doc has no mention of the Context Binder, the run record, the stated profile, `IPlaybookRunAi` or `IAgreementAi`.

## 2. Components

| Component | What it does | Entry points | Status and callers | Tests |
|---|---|---|---|---|
| `PlaybookOrchestrationService` (node engine) | Runs a playbook's node graph; streams events; writes the run record for person runs | `Services/Ai/PlaybookOrchestrationService.cs:108` (`ExecuteAsync`), `:185` (`ExecuteAppOnlyAsync`), `:992` (node mode), `:1252` (one node) | **Live.** `Api/Ai/PlaybookRunEndpoints.cs:197`, `Api/Ai/AnalysisEndpoints.cs:604`, `InsightsOrchestrator.cs:474`/`:698`, `AppOnlyAnalysisService.cs:921`, `PlaybookSchedulerJob.cs:523`, `WorkspacePrefillAi.cs:40`, `DetachedPlaybookRunner` | `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/PlaybookOrchestrationService*Tests.cs`, `tests/integration/data-mutation/PlaybookRuns/` |
| `AnalysisOrchestrationService` (legacy) | Runs zero-node playbooks through tool handlers; reads an analysis | `Services/Ai/AnalysisOrchestrationService.cs:88`, `:128` | **Live, reduced** to two methods. The two orchestrators call each other: engine → legacy for zero-node playbooks (`PlaybookOrchestrationService.cs:935`), legacy → engine for node playbooks (`AnalysisOrchestrationService.cs:259-274`) | `tests/unit/.../AnalysisOrchestrationServiceTests.cs` |
| `DetachedPlaybookRunner` (`IPlaybookRunAi`) | Starts a run that outlives the request, as the caller; holds live state in process memory for 1 hour | `Services/Ai/PlaybookRuns/DetachedPlaybookRunner.cs:150` (`StartAsCallerAsync`), `:378` (`StartBindingRunAsCallerAsync`), `:775`, `:828` | **Live.** Singleton (`Infrastructure/DI/AnalysisServicesModule.cs:202`). Callers: `RunPlaybookTool`, `GetPlaybookRunTool`, `GetPlaybookRunResultsTool`, `GetMatterSummaryTool` (all under `Api/Mcp/LegalOperations/`) | `tests/integration/auth/Ai/DetachedPlaybookRunnerTests.cs`, `tests/integration/auth/Mcp/Playbooks/` |
| `PlaybookRunRecordStore` | Maps a run to `sprk_playbookrun` and `sprk_playbooknoderun`; app-only writes; identifiers, counts and timings only (ADR-015) | `PlaybookRunRecordStore.cs:112`, `:198`, `:256`, `:386` | **Live for two of three kinds** (finding 1) | `tests/integration/data-mutation/PlaybookRuns/PlaybookRunPersistenceTests.cs`; no file named for the store |
| `PlaybookRunResultsReader` | Reads a run's results: the analysis working document, or for a Binding run the record's insight topic | `Services/Ai/PlaybookRuns/PlaybookRunResultsReader.cs:53`, `:102` | **Live** (`GetPlaybookRunResultsTool`). Two result shapes, one per run kind | `tests/integration/contract/Api/Mcp/Playbooks/PlaybookRunResultsToolTests.cs` |
| `ActionResolver` + `ActionRunner` | Consumer type → Binding row → Action row; renders the prompt; one structured-output call | `Services/Ai/LinearConsumers/ActionResolver.cs:44`, `ActionRunner.cs:118` | **Live, the main path.** 10 facades plus `SessionDispatchOrchestrator`, `EventRulesService`, `AssistantSuggestionService`, `MatterSummaryWorkflow`, `AnalysisEndpoints.cs:401` | `tests/integration/seam/Ai/ActionRunnerChoicesResolutionSeamTests.cs`, `ContextBinderActionRunnerSeamTests.cs`; none found for `ActionResolver` |
| Coded workflows (`ICodedWorkflow`) | A registered C# class behind a Binding of kind Coded | `Services/Ai/ICodedWorkflow.cs:58`; four classes: `MatterSummaryWorkflow`, `SendUploadNotificationWorkflow`, `DailyBriefingNarrator`, `DailyBriefingCollector` | **Live.** Run by chat dispatch (`SessionDispatchOrchestrator.cs:387-411`) and by `DetachedPlaybookRunner` | `tests/integration/seam/Ai/CodedWorkflowDispatchSeamTests.cs` |
| `ConsumerRoutingService` | Reads Binding rows (`sprk_playbookconsumer`): playbook or Action, kind, disposition, model tier | `Services/Ai/PublicContracts/ConsumerRoutingService.cs:149`, `:181` | **Live**, referenced in 30 files. Seed: `infra/dataverse/sprk_playbookconsumer-rows.json` (43 rows) | four test files under `tests/unit/.../PublicContracts/` |
| `ContextBinder` | Resolves context (user, business, workspace, memory) and the Action's operand into `BoundInputs` | `Services/Ai/Context/ContextBinder.cs:195`, `:525`, `:645` | **Live on chat only** (finding 2) | seven files, e.g. `tests/integration/seam/Ai/ContextBinder*` |
| `CallerSystemUserResolver` | Claims → Dataverse `systemuserid`, server-side | `Services/Ai/Context/CallerSystemUserResolver.cs:98` | **Live and widely used** beyond AI (events, communication, finance and Office endpoints) | `tests/unit/.../Context/CallerSystemUserResolverTests.cs` |
| `StatedProfileReader` | Reads `sprk_userprofile`: role, practice areas, focus areas, office, free-text assistant preferences | `Services/Ai/Context/StatedProfileReader.cs:130`; columns `:84-95` | **Live**, one consumer: `ContextBinder.cs:718` | `tests/unit/.../Context/StatedProfileReaderTests.cs` |
| `MemoryCompositionService` | Four-layer memory composition | `Services/Ai/Memory/MemoryCompositionService.cs:107` | **Built, not wired.** Registered (`AnalysisServicesModule.cs:1318`); "no production caller" is stated in code (`PlaybookChatContextProvider.cs:156-157`) and confirmed by grep | `tests/unit/.../Memory/MemoryCompositionServiceTests.cs` |
| Model tier | Action or Binding tier → deployment name from options | `Services/Ai/LinearConsumers/ModelTierDeploymentResolver.cs` (called at `ActionRunner.cs:144`) | **Live.** `.claude/catalogs/scope-model-index.json` was generated 2026-07-10 and no file under `src/` reads it: it is an authoring aid, not runtime | not checked |

### How a node calls an Action

The engine dispatches on the node's `sprk_executortype` only (`PlaybookOrchestrationService.cs:1407-1411`). The Action row is payload: if `sprk_actionid` is set it is loaded (`:1453-1472`); if not, the node gets an empty shell (`:1474-1491`). The node engine never calls `ActionRunner`. `AiCompletionNodeExecutor` calls `IOpenAiClient` itself (`Services/Ai/Nodes/AiCompletionNodeExecutor.cs:387`); `AiAnalysisNodeExecutor` calls a tool handler. ADR-043 requires the two completion engines to converge on one input model (`.claude/adr/ADR-043-ai-capability-execution-spine.md:18-21`); only prompt rendering is shared today.

### Inputs a run accepts

| Path | Server-resolved identity | Caller inputs | Context |
|---|---|---|---|
| Engine run | `RunUserId` set by the route, never by the caller (`PlaybookOrchestrationService.cs:120-153`) | `Parameters`, a closed allow-list (`Services/Ai/PlaybookParameterPolicy.cs:5-36`); free-text `UserContext` | No binder. No profile, no memory |
| Action run | Whatever the facade passes | Typed operand (`## Input`) | `BoundInputs.Context`; `ActionRunner` renders the user and business fragments into the prompt (`ActionRunner.cs:239-247`) |
| Coded Binding run from MCP | Caller's token on a detached context | None: `ArgumentsJson = "{}"`, one host record | Set by the workflow; `MatterSummaryWorkflow.cs:216` uses an empty envelope |

## 3. PublicContracts facades

27 interfaces in `Services/Ai/PublicContracts/`.

| Group | Facades | Callers |
|---|---|---|
| Runs | `IPlaybookRunAi`, `IAnalysisStartAi` | MCP playbook and analysis tools; `DetachedPlaybookRunner` |
| Action-backed | `IAgreementAi`, `IInvoiceAi`, `ICommunicationTriageAi`, `ICommunicationProposeAi`, `ICommunicationCreateTaskAi`, `IDocumentProfileAi`, `IFileSummarizeAi`, `IWorkspacePrefillAi`, `IEmailDraftAi`, `IBriefingAi`, `ICommunicationClassificationAi`, `IRecordMatchingAi` | Intake (`NdaIntakeHarness`, `IntakeSubjectClassifier`), Finance, `CommunicationEnrichmentService`, Compose, Office, Workspace |
| Engine-backed | `IInsightsAi` | Insight endpoints, `GetMatterSummaryTool` |
| Routing | `IConsumerRoutingService` | 30 files |
| Record actions | `IActionSeam` | Communication, signals, node executors |
| Context and memory | `IComposeMemoryCapture`, `IPreferenceMemoryCapture`, `IOrganizationalContextProvider`, `IRetrievalAccessTrim`, `ISessionTraceReader`, `IObservationMirror` | Compose, feedback, search, chat |
| Other | `IUiActionAckCoordinator`, `IRelocatedFileIndexing`, `IAiKeylessProbe` | Chat, document relocation, provisioning proof |

**Bypasses.** `tests/Spaarke.ArchTests/ADR013_AiBoundaryTests.cs:30-37` bans `IOpenAiClient`, `IPlaybookService` and the Content Understanding client outside `Services.Ai` and DI. Three grandfathered exceptions: `PlaybookAuthorizationFilter`, `ChatEndpoints`, `PlaybookEndpoints` (`:53-64`). A grep for seven AI-internal interfaces outside `Services/Ai`, `Api/Ai` and DI found real code references only in `Api/Filters/PlaybookAuthorizationFilter.cs` (grandfathered). `Api/Ai` endpoints inject the engine and `IActionRunner` directly (`PlaybookRunEndpoints.cs:125`, `AnalysisEndpoints.cs:401`), which the ArchTest does not ban. There is no generic "invoke a Binding with arguments" facade: ADR-013's canonical verb `invoke(bindingId, args)` exists only inside chat dispatch.

## 4. Known issues and defects found

| # | Issue | Evidence |
|---|---|---|
| 1 | Failure code lost on durable read. Matches #3615. The live read carries it (`DetachedPlaybookRunner.cs:1256`); it is lost after the 1-hour retention (`:107`) or on another instance | `PlaybookOrchestrationService.cs:835` writes it; `PlaybookRunRecordStore.cs:706-715` never reads it; `DetachedPlaybookRunner.cs:821` |
| 2 | REST cancel cannot work. The engine is Scoped and its run map is an instance field, so a cancel request never finds the run. `IPlaybookRunAi` has no cancel | `PlaybookOrchestrationService.cs:61-63`, `:477-492`; `AnalysisServicesModule.cs:1401`; `PlaybookRunEndpoints.cs:88` |
| 3 | No validation at start. `ValidateAsync` is called only by the `/validate` route. An AI Completion node without an Action fails at run time; an AI Analysis node without one is not rejected and runs with a fallback prompt. Matches the #3614 class | `PlaybookRunEndpoints.cs:133`; `AiCompletionNodeExecutor.cs:178-182`; `AiAnalysisNodeExecutor.cs:114-150`, `:422-423` |
| 4 | Validator and runtime disagree. `ValidateAsync` reports every node without an Action as an error; the runtime treats Start and Deliver nodes without one as normal. By reading, not run | `PlaybookOrchestrationService.cs:397-405` vs `:1474-1491` |
| 5 | System and scheduled runs leave no run record | `PlaybookOrchestrationService.cs:721-737` |
| 6 | Two playbook seed sets disagree. `scripts/seed-data/playbooks.json` has 5 playbooks, including PB-001 "Quick Document Review" with scopes and no nodes. `scripts/seed-data/ai-content/sprk_analysisplaybook.json` has 12 playbooks and 25 nodes, no "Quick Document Review", and reuses PB-002, PB-010 and PB-012 for different playbooks. Five of the 12 have no nodes (PB-003, 004, 007, 009, 014) and would run on the legacy path | the two files; `PlaybookOrchestrationService.cs:320-336` |
| 7 | `LoadKnowledgeNodeExecutor` is still a pass-through placeholder | `Services/Ai/Nodes/LoadKnowledgeNodeExecutor.cs:20-30` |

No TODO or FIXME markers in the in-scope folders.

## 5. Change since the July inventory

| July | Now |
|---|---|
| `PlaybookExecutionEngine`, `IInvokePlaybookAi`, `SessionSummarizeOrchestrator`, `PlaybookInvocationService`, `AiPlaybookBuilderService`, `ScopeGapDetector`, `FallbackScopeCatalog`, `LinearConsumersOptions` | All deleted (`IInvokePlaybookAi` in commit `8c48d0145a`, 2026-07-06) |
| `DocumentProfileService`, `FileSummarizeService` | Now facades `IDocumentProfileAi`, `IFileSummarizeAi` |
| No durable run record | `sprk_playbookrun` and `sprk_playbooknoderun` (mcp-r2 task 005) |
| Runs died with the request | `DetachedPlaybookRunner`, 50-minute cap, 3 runs per caller (`Services/Ai/PublicContracts/IPlaybookRunAi.cs:30`, `:37`) |
| No binder, no stated profile | `ContextBinder`, `StatedProfileReader`, org context, preference directive |
| Pinned memory never reached a prompt | Recalled by `ContextBinder` for matter hosts; `MemoryCompositionService` unchanged |
| Caller-supplied playbook parameters unchecked | `PlaybookParameterPolicy` allow-list; run identity set server-side |
| `PlaybookLookupService` and LinearConsumers outside the AI gate | Inside it, with Null peers (`AnalysisServicesModule.cs:312`, `:717`, `:1375`) |
| 7 facades | 27 |

**Docs against code.** `.claude/adr/ADR-013-ai-architecture.md:8`, `:45` and `docs/architecture/SPAARKE-PLAYBOOK-LLM-OUTPUT-PATTERN.md:222` still name `IInvokePlaybookAi`. `docs/guides/ai-guide-consumer-wiring.md` was last changed 2026-07-07. `src/server/api/Sprk.Bff.Api/CLAUDE.md` names no AI runtime component.

## 6. Two things doing one job

| Job | Implementations |
|---|---|
| Run a multi-step AI capability | Node engine (`PlaybookOrchestrationService.cs`); legacy orchestrator (`AnalysisOrchestrationService.cs`); coded workflows (`ICodedWorkflow.cs`); intake harness and its own stage runner (`Services/Intake/Harnesses/IIntakeHarness.cs`, `Services/Intake/IntakeRunJobHandler.cs`) |
| One structured completion from an Action row | `ActionRunner.cs:199`; `AiCompletionNodeExecutor.cs:387` |
| Record of a run | `sprk_playbookrun` (`PlaybookRunRecordStore.cs`); `sprk_processingjob` type 7 (`IntakeRunStore.cs`); `sprk_analysis` holding the output; chat session ledger; two in-process maps (`PlaybookOrchestrationService.cs:63`, `DetachedPlaybookRunner` run table) |
| Start a run that outlives its request | `DetachedPlaybookRunner` (in process, as the caller); intake's Service Bus job (app-only, claimed by row version); `ComposeProfileDispatcher` (named as a precedent with a known defect, #3224, `DetachedPlaybookRunner.cs:29-34`) |
| Read run results | Analysis working document and record insight topic (`PlaybookRunResultsReader.cs:53`, `:102`); intake's `IntakeRunStatusService` |
| Context for a completion | `ContextBinder.BindAsync`; hand-built empty envelopes at eight call sites (`AgreementAi.cs:395`, `InvoiceAi.cs:338`, `CommunicationTriageAi.cs:96`, `CommunicationProposeAi.cs:77`, `CommunicationCreateTaskAi.cs:73`, `MatterSummaryWorkflow.cs:216`, `AssistantSuggestionService.cs:368`, `ActionRunner.cs:107`) |
| Playbook seed data | `scripts/seed-data/playbooks.json`; `scripts/seed-data/ai-content/`; `infra/dataverse/playbooks/` (one file) |
| NDA standard | Compiled-in `PinnedNdaStandard` v1.2 (`Services/Ai/PublicContracts/PinnedNdaStandard.cs`); `Services/Ai/NdaStandard/NdaStandardClauseProvider.cs` (not read; another reviewer's area) |

## 7. Fit for the three projects

**Can a server-resolved attorney profile be a playbook or Action input?**

- **Action input: yes, with two changes.** The mechanism exists: `ContextBinder` resolves the caller from claims or an explicit `CallerSystemUserId` (`ContextBinder.cs:811-829`) and `ActionRunner` renders the result. `AgreementAi` would have to call the binder instead of building an empty envelope, and its request types carry no caller identity today (`Services/Ai/PublicContracts/AgreementAiContracts.cs:85-113`). Intake runs in a background job with no `HttpContext`, so the id must be passed explicitly.
- **What the current profile is.** `sprk_userprofile` holds assistant preferences, not negotiating positions, and its reader is declared preference-only: it may bias a prompt and must not reach grounding (`StatedProfileReader.cs:22-23`). Positions that change the redline belong in the operand, beside the standard (`AgreementAi.cs:165-171`), declared in the Action's input schema (ADR-043 line 19). That is a new reader and a schema change, not a reuse of the User fragment.
- **Playbook input: not as built.** The engine has no binder. A profile could enter only as an allow-listed parameter or as free-text `UserContext`, both caller-supplied, or through a new server-owned key.

**Can intake's NDA harness run as a playbook?**

Not on the node engine without new work, and the architecture rule is against it. The harness is staged, waits on an external redline engine and an approval, and is claimed by row version across job deliveries (`IntakeRunStore.cs:22-38`); the engine is a single in-request or detached pass with no wait state. The fit that exists is the coded route: wrap the harness's AI steps as an `ICodedWorkflow` behind a Binding. Today that route is limited to work-product Bindings on one record the caller can read and write, with no arguments (`DetachedPlaybookRunner.cs:412`, `:628`), and it runs in process with a 50-minute cap, so an approval wait cannot live inside it. The two runtimes coexist for now; the shared pieces are `IAgreementAi`, the Action rows and the Binding registry.

**Is one run record practical for both?**

For visibility, yes; for control, no. `PlaybookRunRecord` already carries kind, Action, Binding, parent run and a regarding record (`PlaybookRunRecordStore.cs:598-635`), so an intake run could write a `Coded` row, with its stages as node-run rows. It cannot replace intake's own row: `sprk_playbookrun` writes are fail-safe upserts with no claim, no row-version fence and no stored stage state, and they are read back only for the starting user by object id (`PlaybookRunRecordStore.cs:256`, `:435`). A system-started intake run has no such reader. Practical shape: intake keeps `sprk_processingjob` as its state machine and also writes a `sprk_playbookrun` row as the cross-surface record. Before that, fix the error-code read (§4 item 1) and decide who may read a run that no person started.
