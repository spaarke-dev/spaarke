# 02 — Retrieval and matching: current state

> Reviewed 2026-12-04 against master `b222fcc4e3` (read-only worktree `spaarke-wt-ai-assess`). Code only: no Azure, Dataverse or GitHub calls, so index contents, app settings on DEV and issue open/closed state are **not verified**. Issue numbers are those cited in code or project notes.
> Path shorthand: `B/` = `src/server/api/Sprk.Bff.Api/`.

## 1. Summary

| Capability | Status | Runs as | Reusable server-side today? |
|---|---|---|---|
| Semantic document search | Live, heavily hardened since August | Index query app-only; access decided as the caller (OBO), fail closed | Yes, through `SearchDocumentsAsCallerAsync`, but only inside a request that carries the user's bearer token |
| Record search (matter, project, invoice) | Live; depends on `RecordSync` being enabled | Same model, per-row check as caller | Yes (`SearchRecordsAsCallerAsync`); app-only variant `IRecordMatchingAi` for background work |
| Similar / related documents | Live for UI clients | Source and every row checked as caller | **No**: no shared caller seam, no MCP tool |
| Indexing (files index) | Live, best-effort | OBO inline on upload, or app-only job | n/a |
| Email association engine (incl. thread continuity) | Live for email only | App-only background | Only for an email envelope (`NormalizedMessage`) |
| Set-regarding, core-ancestor stamp, field mapping | Live, server-owned since Sept–Nov | Caller-authorized create; app-only stamp derivation | Yes, through `RecordCreationService` routes |

## 2. Components

### 2.1 Semantic document search

1. **What**: hybrid (keyword + vector + semantic rerank, RRF) search over document chunks in Azure AI Search index `spaarke-files-index` (`B/Configuration/AiSearchOptions.cs:14`), with a Dataverse-only `associatedOnly` mode that skips the index (`B/Services/Ai/SemanticSearch/SemanticSearchService.cs:128-133`).
2. **Entry points**: `POST /api/ai/search`, `POST /api/ai/search/count` (`B/Api/Ai/SemanticSearchEndpoints.cs:39,52`); service `SemanticSearchService.SearchAsync` (`:109`); shared seam `SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync` (`B/Api/Filters/SemanticSearchAuthorizationFilter.cs:387,433`).
3. **Status**: live and used.
4. **Consumers**: SemanticSearch code page (`src/client/code-pages/SemanticSearch/src/services/SemanticSearchApiService.ts`), SemanticSearchControl PCF v1.1.96, Console (`src/solutions/SpaarkeAi/src/components/context/SemanticSearchCriteriaTool.tsx`, `SearchCriteriaResultWidget.tsx`), MCP `spaarke_search_documents` (`B/Api/Mcp/LegalOperations/Search/SearchDocumentsTool.cs:57,213`), chat tool `SemanticSearchToolHandler` (`B/Services/Ai/Tools/SemanticSearchToolHandler.cs:45`).
5. **Authorization**: tenant from the `tid` claim; caller `oid` and bearer token both required, "Refusing rather than evaluating app-only" (`...Filter.cs:507-518`). `scope=entity` checks Read on the parent (`:707`); `scope=documentIds` checks each document (`:791`); `scope=all` checks every returned row's parent, max 25 distinct parents per page (`:947,1296`); unknown scope refused (`:673-697`). Every surviving row is then trimmed to documents the caller can read (`:1026,1074`). The handler refuses if the filter did not run (`SemanticSearchEndpoints.cs:114-125`). Documents parented to `account` or `contact` are dropped from cross-record results because those types are not in the authorizable map (`...Filter.cs:273-284,314-319`).
6. **Tests**: `tests/integration/Spe.Integration.Tests/SemanticSearch/*` (7 files), `tests/integration/auth/Ai/SearchAuthorizationSharedMethodTests.cs`, `tests/integration/auth/Mcp/Search/SearchToolsMustNotLeakTests.cs`, `tests/integration/contract/Api/Mcp/Search/SearchToolsContractTests.cs`, `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/SemanticSearch/*`, ArchTests `SearchAuthorizationPhaseCallerGuardTests.cs`.
7. **Known issues**: #3528 clients read `metadata.warnings` but render none, so a withheld page looks like "no results" (`projects/spaarkeai-mcp-bff-api-r2/notes/defer-issues.md`, D-3496-1). #3215 `parentEntityName` null in `associatedOnly` results (same file, D-023-3; still unfixed: `src/server/shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs:1599-1615` sets ids only). The index has no counterparty or organization field (`B/Models/Ai/KnowledgeDocument.cs` field list), and `privilege_group_ids` is never stamped (`B/Services/Ai/PublicContracts/IRetrievalAccessTrim.cs` remarks).
8. **Change since July**: the July inventory listed only the PCF. Until uac-r2 task 070 (August) every scope returned allow and any tenant user could read every document via `scope=all` (`...Filter.cs:222-232`). Since then: per-scope authorization, opaque cursor paging (#3422), one row per document (#3306, #3462), caller cancellation (#3488), `ACCESS_CHECK_UNAVAILABLE` warning (#3496), and the shared seam for MCP (mcp-r2 tasks 022, 027; tool added 2026-11-25).

### 2.2 Record search

1. **What**: search over Dataverse records in `spaarke-records-index` (`B/Services/Ai/RecordSearch/RecordSearchService.cs:88`).
2. **Entry points**: `POST /api/ai/search/records` (`B/Api/Ai/RecordSearchEndpoints.cs:37`); `RecordSearchAuthorizationFilter.SearchRecordsAsCallerAsync` (`B/Api/Filters/RecordSearchAuthorizationFilter.cs:265,305`); app-only facade `IRecordMatchingAi` (`B/Services/Ai/PublicContracts/IRecordMatchingAi.cs`).
3. **Status**: live in code; **partial** in effect. The index is filled by `RecordSyncJob`, which defaults to disabled (`B/Services/Jobs/RecordSyncJob.cs:46`; `B/Infrastructure/DI/JobProcessingModule.cs:173-176`; `docs/guides/MI-CONFIGURATION-PATTERNS.md:73` shows `RecordSync__Enabled=false`). DEV setting not verified.
4. **Consumers**: SemanticSearch code page (`RecordSearchApiService.ts`), Office add-in Find tab (`src/client/office-addins/shared/taskpane/hooks/useFindRecordMatches.ts:203`), MCP `spaarke_find_records` (`FindRecordsTool.cs:53,186`), playbook entity context (`B/Services/Ai/Nodes/AiAnalysisNodeExecutor.cs:1165-1166`), email rungs `SemanticMatchRung` and `RecordNameMatchRung` through the facade.
5. **Authorization**: no up-front scope; every returned row is checked as the caller, fail closed, never app-only (`RecordSearchAuthorizationFilter.cs:245-256`). The facade does **no** caller check and filters only by a configured tenant when no user is present (`RecordSearchService.cs:77-86`); it is for background use.
6. **Tests**: `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/RecordSearch/RecordSearchServiceTests.cs`, `.../Api/Ai/RecordSearchEndpointsTests.cs`, `.../Services/Jobs/RecordSyncJobTests.cs`, `tests/integration/contract/Api/Ai/RecordSearchRowAuthorizationContractTests.cs`, `tests/integration/regression/RecordSearch/*`, `Issue3218_*`, `Issue3307_*`.
7. **Known issues (found here)**:
   - `organizations` and `people` are never populated (`RecordSyncJob.cs:886`, "TODO: expand lookup joins"), yet the route offers filters on both (`RecordSearchService.cs:429,438`); those filters can match nothing.
   - No vectors are written, so "hybrid" is keyword plus reranker (`RecordSearchService.cs:37`).
   - The job indexes `contact` and `account` (`RecordSyncJob.cs:242,255`) but the route and tool accept only matter, project, invoice (`B/Models/Ai/RecordSearch/RecordSearchRequest.cs:67-76`; `FindRecordsTool.cs:64-66`).
   - `IRecordMatchingAi` remarks still say "Current consumers: none"; two rungs use it.
8. **Change since July**: `RecordSyncJob` became an ADR-036 scheduled job and now removes deleted records (#3321); invoice, contact, account added (2026-07-18); matter-type field (#3165); MCP tool.

### 2.3 Similar and related documents

1. **What**: for a source document, returns a graph of related documents: Dataverse relations (same email, same matter, same thread) plus nearest neighbours by whole-document vector `documentVector3072` (`B/Services/Ai/Visualization/VisualizationService.cs:46,428-477,1045-1102`). An uploaded file can be compared without being indexed; its embedding is held for one hour for the uploader (#3405).
2. **Entry points**: `GET /api/ai/visualization/related/{documentId}`, `POST /api/ai/visualization/related-from-content` (`B/Api/Ai/VisualizationEndpoints.cs:48,62`).
3. **Status**: live and used by UI clients only.
4. **Consumers**: shared `VisualizationApiService.ts:68` (`@spaarke/ui-components`), used by the DocumentRelationshipViewer code page and PCF v1.0.41; RelatedDocumentCount PCF v1.21.10; Find Similar code page (`src/solutions/FindSimilarCodePage/src/App.tsx:393`); DocumentUploadWizard Find Similar step (`findSimilarIndexing.ts`); Office add-in Find tab (`useLazyResults.ts`). **No MCP tool and no server-side caller** (`IVisualizationService` is referenced only by its endpoints, filter and DI).
5. **Authorization**: source document checked as the caller, no token means refusal (`B/Api/Filters/VisualizationAuthorizationFilter.cs:201-209`); every result row checked against its own document, budget 100, rows past the budget dropped (`VisualizationEndpoints.cs:447,493`); tenant from the token only (`:130`). The row check is a private method of the endpoint class, so nothing else can reuse it.
6. **Tests**: `tests/unit/.../Visualization/VisualizationServiceTests.cs`, `tests/integration/Spe.Integration.Tests/VisualizationIntegrationTests.cs`, `tests/integration/contract/Api/Ai/VisualizationRowAuthorizationContractTests.cs`, `VisualizationBudgetWarningContractTests.cs`.
7. **Known issues**: #3215 (open on master): hub label shows the literal "Matter"/"Project" (`VisualizationService.cs:914,927`) and the index parent stamp falls back to "Unknown ..." because `MatterName`/`ProjectName` are never filled. #233: result rows carry no parent entity (`:1231-1234`). If the source document is not in the index, the semantic pass is skipped without an error (`:133-136,171`).
8. **Change since July**: not in the July inventory. Tenant from token (task 059), row authorization, upload held in cache instead of the index (#3405).

### 2.4 Index ingestion and freshness

| Path | Trigger | Identity | Evidence |
|---|---|---|---|
| Upload wizard and Create* wizards | Client posts `POST /api/ai/rag/index-file` after upload, fire-and-forget | OBO | `src/solutions/DocumentUploadWizard/src/services/uploadOrchestrator.ts:9,640`; `EntityCreationService.ts:196`; `B/Api/Ai/RagEndpoints.cs:111` |
| Email, Office save, Compose, analysis output | Server calls `IPostUploadIndexingEnqueuer` inline (about 5–10 s) | OBO, or app-only job | `B/Services/Ai/PostUploadIndexingEnqueuer.cs:13-37,100,271`; callers `IncomingCommunicationProcessor.cs:1739`, `UploadFinalizationWorker.cs:1747`, `ComposeService.cs:2290` |
| Ribbon "Send to index", check-in | `POST /api/ai/rag/send-to-index` | OBO | `RagEndpoints.cs:134`; `sprk_DocumentOperations.js:2162` |
| Catch-up for unindexed documents | `ScheduledRagIndexingService`, hourly | App-only | **Off by default** (`B/Services/Jobs/ScheduledRagIndexingService.cs:22`; `appsettings.template.json:296-298`) |
| Deleted documents, matter-type changes | `DeletedDocumentIndexSweepJob` (#3351), `MatterTypeIndexSyncJob` (#3165, on by default) | App-only | `B/Infrastructure/DI/AnalysisServicesModule.cs:132-144` |

Freshness: a document is searchable seconds after upload when the index call succeeds. Failures are logged and swallowed (`PostUploadIndexingEnqueuer.cs:255-266`), and with the catch-up job off nothing retries. Index name follows the content type, never a record or business unit (#2502, `B/Services/Ai/SearchIndexNameResolver.cs`). Tests: `PostUploadIndexingEnqueuerTests.cs`, `FileIndexingServiceTests.cs`, `RagIndexingPipelineTests.cs`, `RagIndexingJobHandlerTests.cs`, `tests/unit/domain/Ai/*Index*`.

### 2.5 Related-record matching

**Email association engine** (`B/Services/Communication/IncomingAssociationResolver.cs`, registered at `B/Infrastructure/DI/CommunicationModule.cs:485-585`). Live. Runs all deterministic rungs, then AI rungs only if nothing auto-filed; auto-file threshold 0.85 (`appsettings.template.json:461-464`).

| Rung | What it matches | File |
|---|---|---|
| 0 Explicit reference, identifier lookup, recipient alias, tracking token | Reference numbers, intake addresses, signed tokens | `Engine/Rungs/ExplicitReferenceRung.cs` etc. |
| 1 **Thread continuity** | In-Reply-To / References ancestor that is already a `sprk_communication`; copies its regarding at 1.0 if the parent is Resolved, 0.65 otherwise | `Engine/Rungs/ThreadContinuityRung.cs:28,91,118` |
| 2 Participant correlation | Sender/recipient to contact, organization | `ParticipantCorrelationRung.cs` |
| 3–3.7 Structural, record name/number, contact name, attachment-to-document, affinity | Name, contact and attachment rungs are suggest-only (`RungKind.cs` remarks); eligibility is decided in `AssociationStatusMapper.IsAutoFileEligible` | `RecordNameMatchRung.cs:49`, `AttachmentDocumentAssociationRung.cs:36` |
| 4 Semantic match | Records index via `IRecordMatchingAi`; never auto-files | `SemanticMatchRung.cs:50,99` |
| 5 AI classification | Category and obligations only, no target | `AiClassificationRung.cs` |

Entry points: `ResolveAsync`, `EvaluateAsync` (`IncomingAssociationResolver.cs:115,279,310`); `POST /api/communications/{id}/suggest-associations` (`B/Api/CommunicationEndpoints.cs:356`, also the Office add-in route). Authorization: the engine is app-only; the suggest route is gated by `CommunicationRecordAuthorizationFilter` (`:308`). Tests: `IncomingAssociationResolverTests.cs`, `ThreadContinuityRungTests.cs`, `SemanticMatchRungTests.cs`, `RecordNameMatchRungTests.cs`, `AssociationStatusMapperTests.cs`. Limits: input is an email envelope (`NormalizedMessage`); conversation-id threading is deferred because `sprk_communication` stores no conversation id (`ThreadContinuityRung.cs:20-24`). Not in the July inventory (rungs added 2026-07-15 onward).

**Set-regarding (client)**: RegardingResolver PCF v1.6.9 (`src/client/pcf/RegardingResolver/`). **The AssociationResolver PCF no longer exists**; it was merged into RegardingResolver in commit `e61550fe8a`. Live on child forms (to-do, event, invoice, communication, KPI assessment per its manifest).

**Core-ancestor stamp (server)**: `CoreAncestorResolver` (`B/Services/Dataverse/CoreAncestorResolver.cs`) does not search; given a chosen regarding target it derives the core record (project, matter, work assignment, **service request**, `:67-72`) to stamp on the child. Called by `RecordCreationService` (`B/Services/RecordCreation/RecordCreationService.cs:1006,1038`) and the association engine. Tests: `CoreAncestorResolverTests.cs`, `tests/integration/data-mutation/CoreAncestorStamping/*` (10 files). Added 2026-09-03.

**Field mapping**: server-only since 2026-11-25. Engine `CreateTimeFieldMapping` and `MappingSourceResolver` (`B/Services/Dataverse/FieldMapping/`), applied inside `RecordCreationService`; update-time `POST /api/v1/field-mappings/push` (`B/Api/FieldMappings/FieldMappingEndpoints.cs:72`). The mapping source is read only after the caller holds Read (`MappingSourceReadProbe.cs`). Tests: `tests/unit/domain/Dataverse/FieldMapping/*`, `FieldMappingEndpointsTests.cs`. `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md` is current, with one stale cell ("Caller today: Office `RecordCreationService`"; the class is `Services/RecordCreation/`).

## 3. Fit for the three projects

**specialist-legal-agents-r1 (NDA review from Copilot)**
- *Precedent NDAs with the same counterparty*: not available as built. Related-documents has no caller seam and no MCP tool (2.3), and ranks by whole-document similarity, not by party. Document search has no counterparty field, and record search cannot find the counterparty: organizations are unpopulated and `account` is not a searchable type (2.2). Needed: (a) a `...AsCallerAsync` seam for related documents, mirroring search; (b) a party source, either a stamp on the files index or a Dataverse query over the document profile's party fields (other reviewer's area); (c) a decision on `account`/`contact` parents, which cross-record search drops today.
- *Retrieval inside a playbook run*: every document retrieval path trims through `IRetrievalAccessTrim`, which requires the declared caller to be the principal on the current request (`B/Services/Ai/PublicContracts/RetrievalAccessTrim.cs:220-238`). A run started from Copilot through `DetachedPlaybookRunner` keeps a caller context (`B/Services/Ai/PlaybookRuns/DetachedPlaybookRunner.cs:24-37`), so this works; confirm with the playbook reviewer.
- *Filing the review against the right matter*: `spaarke_find_records` finds the matter by name or number; `RecordCreationService` stamps the core ancestor and applies field mapping. No automatic "which matter is this NDA about" exists outside email.

**spaarke-intake-pipeline-r1**
- Email: the association engine is the working matcher; reuse it.
- Front Door, Console, Copilot: the engine needs an email envelope. Reusable parts are `IRecordMatchingAi` (app-only, works with no user), the name-verification logic inside `RecordNameMatchRung` (not extracted), and `CoreAncestorResolver`, which already treats `sprk_servicerequest` as a core record.
- **A request with no signed-in user cannot search documents at all**: the trim returns no rows (fail closed). An email-triggered intake step that wants precedent or similar documents needs an owner decision on an app-only, scope-limited retrieval path.
- Record matching quality depends on enabling `RecordSync` and on populating organizations and people.

**spaarkeai-mcp-bff-api-r2**
- Both search tools sit on the single REST decision; good base. Gaps: no similar-documents tool; `spaarke_find_records` cannot return contacts or accounts; #3215 names; #3528 warnings; #3533 (related-matter documents, owner decision pending).

## 4. Top 5 findings

1. **No server-side "similar documents"**. The capability is live for UI clients but its row authorization is private to the endpoint and nothing else calls the service. An NDA review cannot use it without a new caller seam.
2. **Counterparty matching does not exist**. The records index never fills organizations or people, writes no vectors, indexes contacts and accounts that no route can search, and its sync job is off by default; the files index has no party field.
3. **Document retrieval needs a signed-in user, by design**. Only record matching runs app-only. Intake from email has no document retrieval path today.
4. **Indexing is best-effort with no retry**. The main upload path depends on a client fire-and-forget call, failures are swallowed, and the catch-up job is off by default. An unindexed source document makes Find Similar skip its semantic pass without saying so.
5. **Docs and the July inventory lag badly here**. The AssociationResolver PCF is gone; field mapping is server-only; `ai-semantic-relationship-graph.md` (2026-02-23) and `rag-architecture.md` (2026-04-05) mention none of the authorization work; `AI-ARCHITECTURE.md:352` maps the records index to `POST /api/ai/search (scope=entity)`, which is the documents route. The July inventory did not record that semantic search was open to any tenant user until August.

## 5. Duplicated or competing implementations

| Capability | Implementations | Note |
|---|---|---|
| Query the files index | `SemanticSearchService` (`B/Services/Ai/SemanticSearch/`), `RagService` (`B/Services/Ai/RagService.cs`, behind `/api/ai/rag/search`, chat handlers, playbook nodes, Insights), `VisualizationService` (own KNN query) | Three query builders, one index; they share the access trim but not filters or paging |
| Write the records index | `RecordSyncJob` (`B/Services/Jobs/RecordSyncJob.cs`), `DataverseIndexSyncService` (`B/Services/RecordMatching/`, behind `/api/admin/record-matching/sync`) | Field names disagree: matter description `sprk_matterdescription` (`RecordSyncJob.cs:216`) vs `sprk_description` (`DataverseIndexSyncService.cs:37`); invoice name `sprk_name` vs `sprk_invoicename` (`:52`). Data-model docs use `sprk_matterdescription`, so the admin sync is likely broken; not verified live. It also omits contact and account |
| Search records | `RecordSearchService`; legacy `RecordMatchService` (`B/Services/RecordMatching/RecordMatchService.cs`, used by `AttachmentClassificationJobHandler.cs:35`, no tenant filter, `:79-88`); `OfficeSearchService` (Dataverse query for the add-in picker) | Three lookups with different ranking and scoping |
| Entity-type vocabularies | Search filter types (`matter, project, invoice, account, contact`), authorizable parents (`...Filter.cs:273-284`), record types (`RecordEntityType`), core records (`CoreAncestorResolver.cs:67`) | The code itself notes "three disagreeing entity-type vocabularies" (`...Filter.cs:266-271`) |
| Search UI | SemanticSearch code page, SemanticSearchControl PCF, Console criteria tool and widget, MCP `spaarke-search-results` widget | Four clients of one route; each has its own API service |
| Relationship viewer | DocumentRelationshipViewer code page and PCF | Share `DocumentRelationshipGraph` from `@spaarke/ui-components`; hosts differ |
| Trigger indexing from the client | `uploadOrchestrator.triggerRagIndexing`, `EntityCreationService`, `IndexFileOperation.ts`, `findSimilarIndexing.ts` | Four callers of `rag/index-file`; server enqueuer covers other paths |
