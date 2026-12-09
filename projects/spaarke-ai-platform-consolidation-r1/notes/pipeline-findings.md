# Pipeline findings (task-create, 2026-12-07/08)

Facts found while writing the POMLs that change the plan, the spec or a task's scope. Each is already reflected in the named task; the owner items are marked.

## From the Phase 5 / engine tasks (050–053, 065, 066)

1. **PR #1507 deletes `PlaybookSchedulerJob.cs` and its tests** (open, mergeable, last updated 2026-10-09). It also edits `AnalysisServicesModule.cs` and `Narrators/DailyBriefingCollector.cs`. Hits 064 (scheduled runs on the runner) and the node-engine caller list in design §4. 064 checks #1507 first and escalates. **Owner item:** is #1507 still going to merge? If yes, FR-27 needs a different first non-intake user.
2. **spaarke-daily-update-service-r5 is Complete** (2026-07-10): no session to coordinate the briefing narrators with (052).
3. **Pre-fill already runs on a prompted Action** when its Binding names one; both seed sets bind ACT-023/ACT-024. 065 deletes the engine fallback (`ExtractFieldsViaPlaybookAsync` in `MatterPreFillService.cs` and `ProjectPreFillService.cs`). `WorkspaceAiService.cs:405` (AI summary) also calls `WorkspacePrefillAi.ExecutePlaybookAsync`, out of r1 scope, so 020's baseline entry for `WorkspacePrefillAi.cs` can only be narrowed in r1. **Spec mismatch:** FR-28 says the baseline entries are removed; for pre-fill only the reason narrows.
4. **The 066 seed set feeds customer provisioning**: `scripts/seed-data/ai-content/sprk_analysisplaybook.json` is exported by `Export-AiContent.ps1` and embedded in `Sprk.Provisioning.ControlPlane.Core`. Changes need customer-provisioning-orchestration-r1's agreement. `manifest.yaml` names `playbooks.json` as authoritative.
5. **The profile fallback has more paths** than the engine branch (~:921): the default "Document Profile" path (~:641-650), the AI-services-absent path, and a no-nodes path from ~:682. 066 removes all of them.
6. **The briefing pair may not be one capability**: `BriefingService` returns portfolio counts, the composite returns a notification digest, and `BriefingService` also serves `GET /api/workspace/briefing`. 052 escalates if parity shows different questions.
7. **The record-lookup "duplicate" is a generic tool**: `dataverse.search_data` has a frozen name (`DataverseToolNameFreezeTests`) and carries uac-r2's and ebilling's external-caller hiding. 051 routes only records-index tables to the Copilot path and escalates if no narrower Assistant lookup exists.
8. **`DocumentSearchHandler` has two methods**: only `SearchDiscovery` duplicates Copilot's search; `SearchDocuments` searches the knowledge index, and the handler also runs in app-only playbook context where as-caller fails closed. 050 has stop triggers for both.

## Peer facts (2026-12-08)

- `practices/nda/evals/expected/nda-01-golden-plan.json` is read as-is by intake's EngineJob tests and `generate_fixtures.py`; kept literal by `LiteralGoldenPlanContractTests` (acclerator-r1). Relevant to D7 tasks 025/026.

## From the ratchet / D7 tasks (020–027, 070)

- Design §4's `DetachedPlaybookRunner` engine call is at `:989`, not `:980` (line drift only).
- "Assistant handlers" (FR-08) = classes implementing `IToolHandler` or `IStreamingAnalysisToolHandler` under `Services/Ai/Handlers/**` and `Services/Ai/Tools/**` (021 uses this definition).
- Intake's runner also re-queues from `Services/Intake/Engine/IntakeEngineCompletionJobHandler.cs:225`; 022's allowed list covers the `Engine/` handlers too.
- 026 proposes the single review-rule list at `src/accelerators/core/shared-references/nda-review-rules.md`, to be agreed with acclerator-r1.
- 027: the specialist positions schema does not exist yet; the task records its path when it merges.

## From the run-record / D6 tasks (030–044)

- **030's real cause:** the early return at `PlaybookOrchestrationService.cs:756` skips every run not started by a person; `PlaybookSchedulerJob` runs through `ExecuteAppOnlyAsync` (:523) and hits it. 030 targets the gate.
- **030 and 032 overlap** on `AppOnlyAnalysisService.cs`: 030 now depends on 032.
- **031:** three reads apply "starter only": `GetOwnedRunAsync` :258, `GetOwnedRunLinkAsync` (~:350), `GetOwnedCodedRunAsync` (~:393). The last two back mcp-r2's tools: tell mcp-r2 before changing them.
- **032:** `AttachmentClassificationJobHandler` registers at `FinanceModule.cs:421`, only when `DocumentIntelligence:RecordMatchingEnabled` is on; `TryCreateOwnedAnalysisAsync` is also called at :1451 inside `AnalyzeEmailAsync`; extra references in `EndpointMappingExtensions.cs` and `AnalysisWriterAnchorTests.cs`.
- **033:** no code reads either setting; four more docs name them; no repo deploy script sets them, so **owner item:** check the live App Service settings for each customer stamp.
- **043:** PR #3860 (open) edits `PostUploadIndexingEnqueuer.cs`; the new sweep job registers in `AnalysisServicesModule.cs` (PR #1507). Escalates if the app-only indexer gets 403 on user-uploaded files again.

## From the durable tasks (061–068)

- 061 puts the contract under `Services/Ai/DurableWorkflows/` and the FR-26 routing guard at `tests/Spaarke.ArchTests/DurableWorkflowRoutingGuardTests.cs`; it does not touch `Services/Intake/**`.
- 063: intake has 26 files (11,495 lines). Besides `IntakeRunStore` (`RunIdFor` :171; `sprk_servicerequest` ~:244), `IntakeRunJobHandler.cs` rejects a payload with no or a different requestId (:126, :143). Parity also covers `tests/integration/contract/Api/Intake` and `tests/Spaarke.ArchTests/Intake*Tests.cs`. 063 moves 022's allowed entries to the runner core; the CAPABILITY-INDEX row change is the main session's.
- 064: the scheduler (`notification-playbook-scheduler`) already runs due playbooks in parallel across separate runs (`Parallel.ForEachAsync`, max 5). That is dispatch across runs, not fan-out inside a workflow, so it stays within the routing rule.
- 067: the owner approves a measurement plan first (including the AI cost of about 1,000 runs); no product code is added to drive load.

## From the Phase 1 tasks (010–016)

1. **010: the console picker is unreachable today.** No server code emits `playbook_options`, so no candidates ever appear. **Owner item:** wire the click through chat dispatch as decided (send the choice as a chat turn through `ConversationPane.tsx`'s `pendingOutboundMessage` seam, which posts to `/messages`), or delete the dormant leg (the other fix #3650 offers). Record the answer in `notes/decisions.md` before 010 starts.
2. **010 route detail:** `SessionDispatchOrchestrator` serves `POST /sessions/{id}/dispatch` (takes a Binding id); `/messages` has no playbook field. `ConversationPane.playbook-options.test.tsx:275` asserts the old URL. Only `SprkChatAgentFactory.cs:1217` names the old URL in server comments.
3. **011: an index-only route already exists**: `POST /api/ai/rag/send-to-index` (`RagEndpoints.cs:134`), used by Office `FindView.tsx`. 011 switches the hook to it; the BFF probably needs no change. (`DocumentOperationsEndpoints.cs:348` is a private helper, not a route.)
4. **012:** `SearchIndexDocument` stays (read model for `RecordSearchService`/`RecordMatchService`); only the second writer goes. Its DI registration is in `AnalysisServicesModule.cs` (shared with PR #1507).
5. **013 is worse than described:** `CancelAsync` (`:485`) uses a map on a per-request service, so a cancel fails even on the same instance unless it comes from the starting request. Detached runs are tracked in-process by the singleton `DetachedPlaybookRunner`.
6. **015:** §7.12 is in `docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` (line ~2425), not `AI-DEPLOYMENT-GUIDE.md`; the 033 overlap probably does not apply.
7. **016:** also deploys the SemanticSearch page (`sprk_semanticsearch`, built with its own `build-webresource.ps1`), since 011 changes the shared UI library it uses.
