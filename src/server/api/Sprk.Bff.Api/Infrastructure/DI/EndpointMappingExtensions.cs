using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.Admin;
using Sprk.Bff.Api.Api.AgentProfiles;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Events;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Api.Ontology;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Api.Insights;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Api.Ip;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Membership;
using Sprk.Bff.Api.Api.Monitoring;
using Sprk.Bff.Api.Api.Platform;
using Sprk.Bff.Api.Api.Records;
using Sprk.Bff.Api.Api.Notifications;
using Sprk.Bff.Api.Api.Office;
using Sprk.Bff.Api.Api.Onboarding;
using Sprk.Bff.Api.Api.Reporting;
using Sprk.Bff.Api.Api.SpeAdmin;
using Sprk.Bff.Api.Api.Workspace;
using Sprk.Bff.Api.Endpoints.Onboarding;   // task 042 — H0.5 consent-callback (customer-provisioning-r1)
using Sprk.Bff.Api.Infrastructure.HealthChecks; // CatalogHealthChecks.Tag (UAC-r2 task 167, round 34 item 7)

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// Extension methods for mapping all API endpoint groups (post-Build phase).
/// Extracts health, domain, and fallback endpoint registrations from Program.cs.
/// </summary>
public static class EndpointMappingExtensions
{
    /// <summary>
    /// Maps all endpoint groups: health, domain endpoints, and SPA fallback.
    /// </summary>
    /// <remarks>
    /// Debug endpoints (/debug/*) were removed per Spaarke Auth v2 hardening (task 043 / audit C-2).
    /// Do not add new /debug/* routes; use structured logging + Application Insights for diagnostics.
    /// </remarks>
    public static void MapSpaarkeEndpoints(this WebApplication app)
    {
        MapHealthEndpoints(app);
        MapDomainEndpoints(app);
        // MapSpaFallback removed 2026-07-08 — the /playbook-builder SPA the BFF used to
        // serve (legacy canvas builder) is deleted; PlaybookBuilder ships as the
        // sprk_playbookbuilder Dataverse web resource.
    }

    private static void MapHealthEndpoints(WebApplication app)
    {
        // Anonymous client config endpoint — MSAL bootstrap fallback for direct URL access (AIPU-091)
        app.MapMsalConfigEndpoints();

        // Anonymous public runtime config endpoint (FR-36 — customer-provisioning-orchestration-r1
        // task 087). Returns { bffUrl, msalClientId, tenantId, featureFlags } short-cached (60s + ETag)
        // for external-spa + code-pages, closing the bake-at-build-time pattern.
        app.MapPublicConfigEndpoint();

        // /healthz is the App Service LIVENESS probe — it must not fail on catalog
        // drift (an unseeded catalog would recycle instances forever). The FR-P0-04
        // reconciliation check (tag "catalog") is exposed on its own endpoint below;
        // drift additionally logs at Error on startup via the hosted service.
        //
        // Rate-limited like every other anonymous route (owner round 12 item 1, unified-access-control-r2
        // task 167): an anonymous route's control must be MANDATORY, and each call runs every non-catalog
        // health check (Redis, the Service Bus processor, the Compose identity key). The three liveness
        // probes (/healthz, /healthz/catalog, /ping) use the DEDICATED "health-probe" policy — 120/min per
        // client IP, sliding window, no queue (owner round 14 item 1) — not the shared 10/min "anonymous"
        // one, so the App Service health check, the slot-swap warm-up ping and the 5-second deploy pollers
        // never see a 429. See RateLimitingModule "health-probe".
        app.MapHealthChecks("/healthz", new HealthCheckOptions
        {
            Predicate = registration => !registration.Tags.Contains(CatalogHealthChecks.Tag)
        }).AllowAnonymous()
            .RequireRateLimiting("health-probe");

        // FR-P0-04 catalog-reconciliation probe: Unhealthy on constants↔rows drift or
        // tool↔handler bijection violation. Verified green at gate task 014 after seeding.
        // Every check on it is registered with CatalogHealthChecks.AddCatalogCheck, which memoizes
        // its result for 30 s — one evaluation shared by every caller, a fault included — so this
        // anonymous route costs at most one Dataverse read set per check per 30 s per instance,
        // whatever the request rate (main-session round 34 item 7). A result can therefore be up
        // to 30 s old: re-probe after the window when verifying a catalog seed.
        app.MapHealthChecks("/healthz/catalog", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains(CatalogHealthChecks.Tag)
        }).AllowAnonymous()
            .RequireRateLimiting("health-probe");   // owner rounds 12 item 1 + 14 item 1 (see /healthz above)

        // Anonymous smoke probes that hit Dataverse live — rate-limited to prevent abuse. Task 023 (B-2): added
        // RequireRateLimiting and stopped echoing ex.Message (see handler methods below).
        app.MapGet("/healthz/dataverse", TestDataverseConnectionAsync)
            .AllowAnonymous()
            .RequireRateLimiting("anonymous");
        app.MapGet("/healthz/dataverse/crud", TestDataverseCrudOperationsAsync)
            .AllowAnonymous()
            .RequireRateLimiting("anonymous");

        // GET /healthz/dataverse/doc/{id} REMOVED 2026-10-03 — unified-access-control-r2 task 166 (sweep amendment (a),
        // owner round 12 item 8). It was an ANONYMOUS read of any sprk_document by id — name, file name, parent,
        // matter, project and invoice ids — app-only, behind a rate limit only. No code called it; its one consumer was
        // the post-deploy smoke check (bff-deploy skill §9c and two dotnet-10 runbooks), which proved "MI → Dataverse".
        // GET /healthz/dataverse above proves the same managed-identity → Dataverse path without naming a record, so
        // the smoke check moves there (the .claude skill edit is recorded in the task 166 note for the main session).
        // Absence: tests/integration/regression/RouteAuthorization/DeadRouteRetirementTests.cs.

        app.MapGet("/ping", () => Results.Text("pong"))
            .AllowAnonymous()
            .RequireRateLimiting("health-probe") // owner rounds 12 item 1 + 14 item 1 (UAC-r2 task 167) — 120/min per IP
            .WithTags("Health")
            .WithDescription("Lightweight health check for warm-up agents. Returns 'pong' without authentication.");

        app.MapGet("/status", () =>
        {
            return TypedResults.Json(new
            {
                service = "Sprk.Bff.Api",
                version = "1.0.2",
                timestamp = DateTimeOffset.UtcNow
            });
        })
            .AllowAnonymous()
            .RequireRateLimiting("anonymous") // Task AUTHV2-049 — anonymous, prevent spam scraping; 10/min per IP
            .WithTags("Health")
            .WithDescription("Service status with metadata (no sensitive info).");
    }

    private static void MapDomainEndpoints(WebApplication app)
    {
        app.MapUserEndpoints();
        app.MapPermissionsEndpoints();
        app.MapNavMapEndpoints();
        app.MapDataverseDocumentsEndpoints();
        app.MapFileAccessEndpoints();
        app.MapDocumentsBulkEndpoints();

        // MapDocumentsEndpoints() REMOVED — unified-access-control-r2 task 083 (Phase 0c Wave 2).
        // Api/DocumentsEndpoints.cs is DELETED. Task 090 had already removed six of its eight routes;
        // these were the last two, and they were the last two ClientSupplied rows in
        // SpeWriteSinkContainerProvenanceGuardTests:
        //
        //   PUT    /api/drives/{driveId}/upload            (rows 4 / S1)
        //   DELETE /api/drives/{driveId}/items/{itemId}     (rows 5 / S2)
        //
        // Both took an SPE drive id straight off the ROUTE and wrote as the MANAGED IDENTITY, so SPE
        // applied no caller-side check, behind RequireAuthorization("canwritefiles") ->
        // ResourceAccessRequirement("upload_file") -> ResourceAccessHandler, which resolves DOCUMENT
        // rights from a DRIVE id (ExtractResourceId treats containerId / driveId / documentId
        // interchangeably). Same real-mechanism-wrong-resource-domain shape 073 retired above.
        //
        // ⚠️ The comment this replaces claimed they were "deliberately retained: they use canwritefiles
        // on routes that DO carry a {driveId} resource, so their per-resource check is satisfiable."
        // CARRYING a resource is not the same as carrying the resource the policy EVALUATES. The policy
        // looks the driveId up as sprk_documents({id}); a real drive id (b!…) is not a GUID, so the
        // lookup 400s and denies. The route was never satisfiable — it was accidentally safe, and the
        // sentence recorded the accident as a design. That is FAILURE-MODES AP-12.
        //
        // RETIRED, NOT GATED, and the two rows are dead for DIFFERENT reasons — both verified
        // first-hand rather than inherited, per the task-076 lesson:
        //   · Row 4 is dead UPSTREAM. Its only caller (spaarke_documents/DocumentOperations.js
        //     processFileUpload) first calls GET /api/containers/{containerId}/drive — deleted by task
        //     090 — and throws "Failed to get container drive information." before the PUT is built.
        //   · Row 5's caller path is reachable (driveId/itemId come off form attributes) but CANNOT
        //     AUTHENTICATE: that file's getAuthToken returns null and its apiCall sends only
        //     credentials:'include'. The BFF's schemes are JwtBearer + ApiKey + Ciam — there is no
        //     cookie scheme — so every call 401s before any policy runs.
        // Gating instead would have minted a SECOND record-keyed upload surface and a SECOND
        // record-keyed delete surface, a root §11 reuse failure on its face. The sanctioned
        // replacements already ship: creation via the task-076 record-keyed route, deletion via
        // Api/DocumentOperationsEndpoints.cs -> DocumentCheckoutService, which reads DriveId/ItemId off
        // the AUTHORIZED sprk_document row instead of off the request.
        //
        // Absence is asserted by tests/integration/regression/
        // DriveKeyedWriteRouteRetirementTests.cs. Do not re-add these routes.

        // MapUploadEndpoints() REMOVED — unified-access-control-r2 task 073 (Phase 0c Wave 1).
        // Api/UploadEndpoints.cs is deleted; its three app-only (managed-identity) routes were
        // retired rather than gated:
        //
        //   PUT  /api/containers/{containerId}/files/{*path}
        //   POST /api/containers/{containerId}/upload
        //   PUT  /api/upload-session/chunk
        //
        // All three took an SPE key straight off the route and wrote as the MANAGED IDENTITY, so
        // SPE performed no caller-side check, and their only gate was RequireAuthorization(
        // "canwritefiles") -> ResourceAccessRequirement -> ResourceAccessHandler, which resolves
        // DOCUMENT rights from a CONTAINER id (ExtractResourceId treats containerId / driveId /
        // documentId / id interchangeably). Real mechanism, wrong resource domain.
        //
        // RETIRED, NOT GATED, because a repo-wide caller sweep found ZERO callers: every live upload
        // flow then used the OBO sibling PUT /api/obo/containers/{id}/files/{*path} (11 call sites).
        // ⚠️ That sibling was ITSELF deleted on 2026-09-03 by task 076, for the same class of reason —
        // it wrote bytes to a CALLER-NAMED container. Live uploads now go to the record-keyed routes
        // or PUT /api/obo/me/files/{*path}, none of which takes a container parameter.
        // Gating instead would have required a container->owning-record
        // mapping that tasks 075/076 own, i.e. a second copy of that mapping — which task 075's
        // constraints forbid. Deletion is remedy #2 in RouteAuthorizationGuardTests' own remedy list
        // and follows task 071's precedent for the OBO drive-keyed routes.
        //
        // Absence is asserted by tests/integration/regression/
        // MiContainerKeyedWriteRouteRetirementTests.cs. Do not re-add these routes: the supported
        // user-context path is /api/obo/**, and the supported app-only path is the in-process
        // SpeFileStore facade (Workers/, Services/Email, Services/Communication all call it directly).
        app.MapOBOEndpoints();

        // OBO (user-context) document version-history: list + open-prior-version, READ-ONLY —
        // spaarkeai-compose-r6 task 050 (FR-07 / Success Criterion 4). UNCONDITIONAL mapping per
        // bff-extensions.md §F.1; the backing ISpeFileOperations facade is registered
        // unconditionally in DocumentsModule (no new service, no flag). NOT the app-only admin
        // version surface (MapContainerItemEndpoints) — different auth path by design (ADR-028).
        app.MapDocumentVersionEndpoints();

        app.MapDocumentOperationsEndpoints();

        // Compose drafting workspace endpoints (/api/compose/*) — spaarkeai-compose-r1.
        // Seven endpoints: upload (R2-reserved 501), GET/{id}, save, promote, checkout/checkin
        // (Phase 5 stubs), and action/{consumerType} (AI dispatch via PublicContracts facade).
        // UNCONDITIONAL mapping per bff-extensions.md §F.1; matching unconditional DI is in
        // ComposeModule.AddComposeModule (called from Program.cs). R1 has no feature gates.
        app.MapComposeEndpoints();

        // MapEmailEndpoints removed (email-communication-solution-r4 task 007, DEC-2/FR-07):
        // the legacy OOB-`email`-activity subsystem (`/api/v1/emails/*`, the Dataverse
        // `PrimaryEntityName=="email"` webhook, and the self-built ConfidentialClientApplication
        // in EmailAssociationService) is retired. Inbound email is 100% Graph via
        // Services/Communication/IncomingCommunicationProcessor. See ADR-045.
        app.MapOfficeEndpoints();
        // smart-todo-decoupling-r3 task 070a — Office-scoped sprk_communication lookups
        // for Outlook taskpane (Create To Do ribbon + linked-todos banner).
        app.MapOfficeCommunicationsEndpoints();
        app.MapFieldMappingEndpoints();
        // field-mapping-server-write-path-r1 task 072 (FR-31): GET /api/v1/records/{table}/{id}/family — a record's Filing
        // family, read as the caller. Its own file and group instance; the gate is an equalised Read probe in the handler.
        // UNCONDITIONAL (bff-extensions.md §F.1): RecordFamilyReader is registered unconditionally (AddDataverseMetadataServices).
        app.MapRecordFamilyEndpoints();
        app.MapEventEndpoints();
        // Ontology platform R1 task 036: a Signal's decision plan resolved against the closed action catalog.
        app.MapDecisionPlanEndpoints();
        // Ontology platform R1 task 043: the decision commit route (one review, record last, idempotent per review id).
        app.MapDecisionCommitEndpoints();
        // Ontology platform R1 task 038: the worklist's Signal read route (core-record check and Do-lane scope as the caller).
        app.MapSignalReadEndpoints();
        // spaarke-intake-pipeline-r1 task 025: the generic claim of a Decide-lane Work Item (the Signal as the caller, then the core table's
        // claim handler). UNCONDITIONAL (bff-extensions.md §F.1): IDecisionCapability and the claim handlers are registered unconditionally.
        app.MapSignalClaimEndpoints();
        // spaarkeai-mcp-bff-api-r1 task 020 (FR-01, ADR-010): POST /mcp/legal-operations, the stateless MCP endpoint (v1 maps this one area).
        // UNCONDITIONAL (bff-extensions.md §F.1): AddMcpModule registers the SDK services in both states; Mcp:Enabled false answers 503.
        app.MapMcpEndpoints();
        // Ontology platform R1 task 104 (D-22): the Ontology admin capability probe (shows the tab; never authorizes a write).
        app.MapOntologyAdminEndpoints();
        // MapWorkAssignmentEndpoints() REMOVED 2026-10-03 — unified-access-control-r2 task 166 (sweep finding S-76,
        // owner round 10 item 1). Api/WorkAssignmentEndpoints.cs is DELETED. Its one route, POST
        // /api/v1/work-assignments, created a sprk_workassignment APP-ONLY with ownerid = a caller-chosen user (records
        // are team-owned — owner rounds 3b/5), checked no Create or AppendTo privilege, and sent an app-authored
        // notification with caller-controlled text to any user. It was also broken (#1035: sprk_matterid /
        // sprk_duedate do not exist). NO caller anywhere in the repository and in no published API description, so it
        // was deleted rather than gated. Work assignments are created through the MDA / the Create Work Assignment
        // wizard. Absence: tests/integration/regression/RouteAuthorization/DeadRouteRetirementTests.cs.
        // unified-access-control-r2 task 147 r1 (owner round 28 item 1): the BFF write path for child records created or
        // re-filed in the browser (G5). UNCONDITIONAL (bff-extensions.md §F.1): IDataverseUserClient, IRecordOwnershipResolver,
        // IFieldMappingDataverseService and CoreAncestorRestamper are all registered unconditionally.
        app.MapChildRecordEndpoints();
        // spaarke-ip-module-r1 task 021: /api/ip (the typed key-field change). UNCONDITIONAL: IDataverseUserClient and
        // IGenericEntityService are registered unconditionally; the IP module registers nothing it maps.
        app.MapIpEndpoints();
        // Ontology task 071 (D-111): a person records how a budget inquiry turned out (write as the caller, record-level filter).
        app.MapInquiryEndpoints();
        // spaarke-intake-pipeline-r1 task 025: MapIntakeApprovalEndpoints() REMOVED; the intake claim is POST /api/v1/signals/{signalId}/claim
        // (MapSignalClaimEndpoints above). Absence: tests/integration/regression/RouteAuthorization/IntakeClaimRouteRetirementTests.cs.
        // spaarke-intake-pipeline-r1 task 024 (FR-16): the internal run status of a request (Read on the request, as the caller).
        // Unconditional: IntakeRunStatusService is registered unconditionally (JobProcessingModule).
        app.MapIntakeRunStatusEndpoints();
        // spaarke-intake-pipeline-r1 task 022 (FR-14): the Console door, POST /api/intake/requests. Unconditional: IntakeRequestSubmitService is
        // registered unconditionally (JobProcessingModule); the door switch is IntakePipeline:Doors:Console (ADR-032).
        app.MapIntakeSubmitEndpoints();
        app.MapScorecardCalculatorEndpoints();

        if (app.Configuration.GetValue<bool>("DocumentIntelligence:Enabled") &&
            app.Configuration.GetValue<bool>("Analysis:Enabled", true))
        {
            app.MapAnalysisEndpoints();
            // FR-13 (ai-advanced-capabilities-agreements-r1 task 050) — Review Summary Memo
            // assembly + persistence. Mapped INSIDE this SAME compound gate (bff-extensions.md
            // §F.1 asymmetric-registration rule): AnalysisResultPersistence (this endpoint's
            // dependency) is registered only when this gate is ON (AnalysisServicesModule.cs).
            app.MapReviewMemoEndpoints();
            // specialist-legal-agents-contracts-r2 task 030: the profile page. Inside the SAME compound gate: AgentProfileWriter is registered by AiModule.
            app.MapAgentProfileEndpoints();
            app.MapPlaybookEndpoints();
            // MapAiPlaybookBuilderEndpoints removed 2026-07-07 (redesign-r1 task 050, FR-P4-04 server
            // leg): /api/ai/playbook-builder/* had zero client callers after task 053 deleted the
            // canvas estate; the BA catalog editor saves via Dataverse Web API directly.
            app.MapScopeEndpoints();
            app.MapNodeEndpoints();
            app.MapPlaybookRunEndpoints();
            app.MapModelEndpoints();
            app.MapHandlerEndpoints();
        }

        app.MapRagEndpoints();
        app.MapKnowledgeBaseEndpoints();
        // UAT round-3 D3: NDA-standard clause text by ref (KNW-011 Part B) for the review comment hover.
        app.MapNdaStandardEndpoints();
        // AIPU2-035's Prompt Library (/api/ai/prompts, six routes) was REMOVED by unified-access-control-r2
        // task 164 (owner round 10 item 1): no caller in the repo and not in any published API description.
        // AIPU2-036: Feedback — per-response thumbs up/down submit + aggregation by playbook/capability
        app.MapFeedbackEndpoints();
        app.MapChatEndpoints();
        // D-F3 UI-action truthfulness (FR-A1-08 / task AIR2-037): client-ack endpoint for
        // UI-affecting tool results. UNCONDITIONAL mapping — IUiActionAckCoordinator is
        // registered unconditionally in AiChatModule (no compound-gate dependency).
        app.MapChatAckEndpoints();

        // FR-P1-01 (ai-architecture-redesign-r1 task 020) — catalog-driven chat-summarize.
        // Maps POST /api/ai/chat/sessions/{sessionId}/summarize and delegates to
        // the ONE dispatch seam (task 044), which resolves the chat-summarize Binding row and
        // executes the SUM-CHAT@v1 prompted Action via ActionRunner + PromptSchemaRenderer.
        // UNCONDITIONAL mapping — the orchestrator has a Null-Object mirror registered on
        // the compound-OFF branch (asymmetric-registration rule §10 F.1 satisfied).
        app.MapSummarizeSessionEndpoint();

        // FR-P1-04 (ai-architecture-redesign-r1 task 023b) — the Click entry path.
        // Maps POST /api/ai/chat/sessions/{sessionId}/dispatch and delegates to
        // SessionDispatchOrchestrator, which resolves the chip's binding_id against the
        // Binding table (ADR-039 — the id IS the routing decision) and executes the
        // prompted Action with the ADR-040 ledger write before render.
        // UNCONDITIONAL mapping — NullSessionDispatchOrchestrator mirror registered on
        // the compound-OFF branch (asymmetric-registration rule §10 F.1 satisfied).
        app.MapDispatchSessionEndpoint();

        // FR-A1-12 (spaarke-ai-architecture-redesign-r2 task 041) — capability-discovery
        // READ endpoint for deterministic soft-slash launchers (gate-038 deferral).
        // Maps GET /api/ai/capabilities. Depends ONLY on IConsumerRoutingService, which
        // RoutingModule registers UNCONDITIONALLY (always-on routing facade, no feature
        // flag) — so this mapping is symmetric with its dependency (§10 F.1) and does NOT
        // need to sit inside the DocumentIntelligence/Analysis compound-flag block below.
        app.MapCapabilityDiscoveryEndpoints();

        try { app.MapChatDocumentEndpoints(); }
        catch (Exception ex)
        {
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("EndpointMapping");
            logger.LogError(ex, "MapChatDocumentEndpoints FAILED — document upload endpoints will be unavailable");
        }
        app.MapChatWordExportEndpoints();
        app.MapAnalysisChatContextEndpoints();
        app.MapStandaloneChatContextEndpoints();

        if (app.Configuration.GetValue<bool>("DocumentIntelligence:Enabled") &&
            app.Configuration.GetValue<bool>("Analysis:Enabled", true))
        {
            app.MapSemanticSearchEndpoints();
            app.MapRecordSearchEndpoints();
        }

        app.MapVisualizationEndpoints();
        app.MapResilienceEndpoints();
        // Keyless proof for provisioning's acceptance gate (task 230b) — app role held only by the L2 Worker identity.
        app.MapKeylessProofEndpoints();

        // POST /api/ai/document-intelligence/match-records and /associate-record (RecordMatchEndpoints) were
        // REMOVED by unified-access-control-r2 task 164 (owner round 10 item 1): no caller in the repo and not
        // in any published API description (sweep findings #31 and #32). RecordMatchService stayed for the background
        // attachment-classification job, which spaarke-ai-platform-consolidation-r1 task 032 (#3653) then deleted; the
        // service now has no caller, and its removal is a follow-up.
        if (app.Configuration.GetValue<bool>("DocumentIntelligence:RecordMatchingEnabled"))
        {
            app.MapRecordMatchingAdminEndpoints();
        }

        // MapAdminKnowledgeEndpoints (/api/admin/knowledge/*) REMOVED 2026-10-03 by unified-access-control-r2
        // task 163 with AdminKnowledgeEndpoints.cs and its only service, ReferenceIndexingService: owner round
        // 10 item 1 (no caller in the repo, in no published API description). The three routes let any
        // signed-in user write into, re-embed or wipe the SHARED reference grounding index (sweep findings
        // #20, #21, #49). MapBuilderScopeAdminEndpoints was removed earlier (redesign-r1 task 050).

        app.MapWorkspaceEndpoints();
        app.MapWorkspaceLayoutEndpoints();
        app.MapWorkspaceAiEndpoints();
        app.MapWorkspaceMatterEndpoints();
        app.MapWorkspaceProjectEndpoints();
        app.MapWorkspaceFileEndpoints();
        // MapWorkspaceStateEndpoints() REMOVED 2026-10-03 — unified-access-control-r2 task 166 (sweep finding S-82,
        // owner round 10 item 1). Its one route, GET /api/workspace/state?sessionId=, read the workspace tabs of ANY
        // chat session id in the caller's tenant with no session-owner check. It had NO caller in the repository (only
        // JSDoc in WorkspaceTab.ts described a planned restore) and is in no published API description, so it was
        // deleted rather than gated — round 10 supersedes the earlier redesign-r2 O-2 keep-list entry. IWorkspaceStateService
        // stays: SprkChatAgentFactory reads it for the caller's OWN session prompt block. Absence:
        // tests/integration/regression/RouteAuthorization/DeadRouteRetirementTests.cs.

        // R6 Pillar 7 / Q7 SCOPE EXPANSION / task 070 PART A — /api/memory/pins CRUD pair.
        // Consumes IPinnedContextRepository registered in AnalysisServicesModule (task 065).
        // ai-context rate-limit + tid/oid-claim tenant+user scope. Ownership invariant
        // enforced at handler level (UserId match between caller's oid and pin's UserId).
        Sprk.Bff.Api.Api.Memory.PinnedMemoryEndpoints.MapPinnedMemoryEndpoints(app);

        // AIR2-052 — /api/memory/{user,records} minimal governance surface (FR-B-03): user review/delete,
        // GDPR erase, and record-authorization-aligned record-memory read over IMemoryItemStore (task 050).
        // Unconditional registration (bff-extensions §F); consumes memory plumbing + existing authorization.
        Sprk.Bff.Api.Api.Memory.MemoryGovernanceEndpoints.MapMemoryGovernanceEndpoints(app);

        app.MapDailyBriefingEndpoints();

        app.MapFinanceEndpoints();
        app.MapFinanceRollupEndpoints();
        app.MapRateCardImportEndpoints(); // ebilling-r1 task 078 (FR-29)
        app.MapRuleSetEndpoints(); // ebilling-r1 task 076 (FR-28)
        app.MapProcedureEndpoints(); // ebilling-r1 task 081 (EB-D-148)
        app.MapProcedureAssignmentEndpoints(); // ebilling-r1 task 089b (assignments and record overrides)
        app.MapInvoiceContextEndpoints(); // ebilling-r1 task 106 (FR-33)
        app.MapInvoiceRelatedWorkEndpoints(); // ebilling-r1 task 107 (FR-34)
        app.MapInvoiceLineReviewEndpoints(); // ebilling-r1 task 100 (FR-31)
        app.MapInvoiceAdjustmentEndpoints(); // ebilling-r1 task 102 (FR-32)
        app.MapInvoiceCorrectionEndpoints(); // ebilling-r1 task 101 (FR-31)
        app.MapInvoiceSubmissionEndpoints(); // ebilling-r1 task 044 (FR-17 internal channel)
        app.MapCodeSetMappingEndpoints(); // ebilling-r1 task 048 (FR-22)
        app.MapSubmissionOverrideEndpoints(); // ebilling-r1 task 105 (FR-19, FR-37)
        app.MapInvoiceApprovalEndpoints(); // ebilling-r1 task 103 (FR-35, FR-11)
        app.MapCoreRecordFirmEndpoints(); // ebilling-r1 task 095g (EB-D-224: assign a firm from the Outlook pane)
        app.MapInvoiceRejectReturnEndpoints(); // ebilling-r1 task 104 (FR-36)
        app.MapFirmNoticeEndpoints(); // ebilling-r1 task 131 (FR-50: the reviewer's firm-notice draft)
        app.MapApExportEndpoints(); // ebilling-r1 task 150 (FR-41, EB-D-178)
        app.MapRecordProcedureEndpoints(); // ebilling-r1 task 084 (EB-D-218)
        app.MapStoredFileEndpoints(); // ebilling-r1 task 090 (Stored File download, EB-D-148)
        app.MapCommunicationEndpoints();

        // Email composer "insert template" render surface (email-communication-solution-r5). Thin,
        // additive endpoint that reuses IEmailTemplateService for fetch + {!entity.field} merge; app-only
        // Dataverse read (IGenericEntityService) + central TokenCredential — no new Dataverse client.
        app.MapCommunicationTemplateEndpoints();

        // Email composer AI "sparkle" drafting surface (email-communication-solution-r5 Wave E). Thin,
        // additive endpoint that consumes the IEmailDraftAi PublicContracts facade (ADR-013/§10) — always
        // resolvable via the ADR-032 Null-Object mirror, so mapping is unconditional.
        app.MapCommunicationDraftEndpoints();

        // Notification spine Layer-C negotiate endpoint (spaarke-notification-spine-r1 task 020 /
        // FR-04). Mapped UNCONDITIONALLY — its handler resolves SignalRDeliveryService, which is
        // registered unconditionally (real or Null-Object) by AddNotificationsModule, so metadata
        // generation succeeds at startup with SignalR OFF (ADR-032 — no asymmetric registration).
        app.MapNotificationsEndpoints();

        // Insights Engine admin endpoints (/api/insights/admin/*) — manual SME authoring
        // of Precedents (D-P3 Phase 1 mode of D-61). Zone B per SPEC §3.5 — consumes
        // IPrecedentBoard which calls IDataverseService directly, no AI internals.
        app.MapPrecedentAdminEndpoints();

        // Insights Engine public endpoint (/api/insights/ask) — D-P15 task 061 —
        // synthesizes an Inference InsightArtifact or returns a structured DeclineResponse
        // via the IInsightsAi facade (only Zone-A surface Zone B may import per SPEC §3.5).
        // Auth: any authenticated tenant user (no admin role). Rate limit: ai-context
        // policy (60/min sliding window per caller). Errors: ADR-019 ProblemDetails.
        app.MapInsightsAskEndpoint();

        // Insights Engine hybrid retrieval endpoint (/api/insights/search) — Wave E task 040
        // (D-P15-06 / FR-04 / SC-04) — open-ended NL query + RAG retrieval over
        // spaarke-insights-index + LLM-synthesized grounded summary. Same Zone B placement,
        // auth model, and rate-limit policy as /api/insights/ask. Kill-switch (ADR-032 P3):
        // when AI is disabled, NullRagService throws FeatureDisabledException → 503.
        app.MapInsightsSearchEndpoint();

        // Insights Engine unified Assistant tool-call endpoint (/api/insights/assistant/query)
        // — Wave E3 task 042 / FR-05. Single tool surface for the Spaarke Assistant; routes
        // internally to playbook OR RAG via the Wave E2 classifier (or caller forceMode
        // override). Zone B placement, same auth + rate-limit as /ask + /search. Kill-switch
        // (ADR-032 P3): FeatureDisabledException → 503 with stable errorCode
        // (ai.insights.disabled | ai.rag.disabled | ai.intent-classification.disabled).
        // Contract anchor: projects/ai-spaarke-insights-engine-r2/design-e3-tool-call-contract.md.
        app.MapInsightsAssistantEndpoint();

        // SPE Admin endpoints (/api/spe/*) — environments, configs, business units, containers, audit log, dashboard
        app.MapSpeAdminEndpoints();

        // SPE container item endpoints (SPE-017..021) are NOT registered here. They now register on
        // the /api/spe group inside MapSpeAdminEndpoints() above, so they inherit
        // SpeAdminAuthorizationFilter + SpeAdminTenantScopeFilter like every other admin route.
        //
        // ⚠️ Do not restore a root-app registration for them. This site used to read:
        //     "Registered separately because ContainerItemEndpoints maps absolute paths (not relative
        //      to the /api/spe group). Inherits auth via RequireAuthorization() called inside
        //      MapContainerItemEndpoints."
        // Both sentences were true and the conclusion was still wrong: absolute paths were a reason
        // to make them group-relative, not a reason to bypass the group, and RequireAuthorization()
        // supplies authentication — not the admin-role check or the tenant scope. The result was nine
        // routes (enumerate, versions, thumbnails, share-link, download, preview, delete, folder,
        // upload) at /api/spe/... URLs reachable by any authenticated caller, with the client-supplied
        // configId unchecked across tenants. Fixed by unified-access-control-r2 task 091; guarded by
        // tests/integration/auth/SpeAdmin/SpeAdminContainerItemRouteGateTests.cs.

        // External access endpoints:
        //   /api/v1/external/*        — Power Pages portal users (portal JWT auth)
        //   /api/v1/external-access/* — Internal management (Azure AD auth)
        app.MapExternalAccessEndpoints();

        // Reporting module endpoints (/api/reporting/*) — Power BI Embedded (App Owns Data)
        app.MapReportingEndpoints();

        // Registration endpoints (/api/registration/*) — demo request submission, approval, rejection.
        // Task 261: mapped only where the demo registration feature is registered (Spaarke's platform/demo BFF) —
        // never on a customer stamp, which must not hold the directory write roles approval needs.
        if (RegistrationModule.IsDemoProvisioningEnabled(app.Configuration))
        {
            app.MapRegistrationEndpoints();
        }

        // Onboarding — H0.5 consent-callback (customer-provisioning-orchestration-r1, task 042).
        // POST /api/onboarding/consent-callback — Anonymous + HMAC-SHA256 signature verified.
        // Captures the customer admin tid from the Microsoft admin-consent redirect and enqueues
        // the L2 provisioning pipeline via Service Bus. See Endpoints/Onboarding/OnboardingModule.cs
        // and design.md D18 + §4.3a.2 for the Anonymous+HMAC exception rationale.
        // Task 258: mapped only when Onboarding:Enabled (the same gate as AddOnboardingModule) — off on
        // every customer stamp, which cannot serve the Model 2 consent callback (OnboardingOptions.Enabled).
        if (OnboardingModule.IsEnabled(app.Configuration))
        {
            app.MapConsentCallbackEndpoint();
        }

        // R3 task 020 (FR-2.6) — Admin background-job inspection endpoints.
        // GET /api/admin/jobs               — list registered jobs + status summary
        // GET /api/admin/jobs/{jobId}/status — per-job detail + last 10 runs
        // Behind RequireAuthorization("SystemAdmin") per Q6 owner clarification.
        // Tasks 021 + 022 append their handlers to JobsEndpoints.cs in pre-reserved comment blocks.
        app.MapAdminJobsEndpoints();

        // spaarke-intake-pipeline-r1 task 023 (FR-15) — intake runs and their dead-lettered messages.
        // GET  /api/admin/intake/runs, /runs/{runId} — runs by stage and status; one run with its admin-attention text
        // GET  /api/admin/intake/dlq                 — dead-lettered intake messages (jobs, engine request, engine completion queues)
        // POST /api/admin/intake/dlq/redrive         — re-drive selected ones through DeadLetterQueueService (never a terminal run)
        // Behind RequireAuthorization("SystemAdmin"), as the jobs group above. UNCONDITIONAL: IntakeRunStore and
        // DeadLetterQueueService are registered unconditionally (JobProcessingModule, WorkersModule).
        app.MapAdminIntakeRunsEndpoints();

        // admin-monitoring-list-r1 task 023b (FR-22): /api/admin/communications/held, the held inbound e-mails: list, send again, remove.
        // Behind RequireAuthorization("SystemAdmin"). UNCONDITIONAL: DeadLetterQueueService is registered unconditionally.
        app.MapHeldEmailAdminEndpoints();

        // spaarke-data-onboarding-r1 task 036c (FR-03) — POST /api/admin/onboarding/batches/{batchId}/approve. Authenticated group;
        // the route's ImportBatchAuthorizationFilter admits only members of the configured batch approver team (ADR-008).
        app.MapOnboardingAdminEndpoints();

        // spaarke-data-onboarding-r1 task 015 slice 4e-2 — POST /api/onboarding/batches/{batchId}/owner-answers. For the import job only:
        // an app-only token with the route's own app role (OwnerAnswersAuthorizationFilter, ADR-008).
        app.MapOwnerAnswersEndpoints();

        // spaarke-data-onboarding-r1 task 035 — POST /api/onboarding/batches/{batchId}/person-answers. Same caller and same gate.
        app.MapPersonAnswersEndpoints();

        // spaarke-data-onboarding-r1 task 046 (D-ON-23): POST /api/monitoring/records/{table}/{id}/dont-monitor. The caller's own Write on the
        // record and membership of Monitoring administrators (DontMonitorAuthorizationFilter, ADR-008).
        app.MapDontMonitorEndpoints();

        // R3 task 035 (FR-1A.9) — User-facing membership endpoint.
        // GET /api/users/me/memberships/{entityType} — resolves caller's memberships per
        // entity, grouped by role; supports filtering by roles/identityTypes + pagination.
        // Standard Spaarke Auth v2 OBO (ADR-028). Unconditional registration per
        // bff-extensions.md §F.1 (dependencies in MembershipModule.AddMembership are also
        // unconditional). Phase 1D includeRelated accepted-but-ignored until task 054.
        app.MapMembershipApi();

        // R3 task 036 (FR-1A.10 + FR-1A.11) — Admin membership-discovery audit + cache refresh.
        // GET  /api/admin/membership/discovered/{entityType} — operator audit (AC-1A.2)
        // POST /api/admin/membership/refresh-metadata        — cache invalidation (AC-1A.7)
        // Behind RequireAuthorization("SystemAdmin") per Q6 owner clarification.
        // Unconditional registration per bff-extensions.md §F.1 — IMembershipFieldDiscoveryService
        // is unconditionally registered in MembershipModule.AddMembership.
        app.MapAdminMembershipEndpoints();
    }

    private static async Task<IResult> TestDataverseConnectionAsync(IDataverseHealthService dataverseService, ILogger<Program> logger)
    {
        try
        {
            var isConnected = await dataverseService.TestConnectionAsync();
            if (isConnected)
                return TypedResults.Ok(new { status = "healthy", message = "Dataverse connection successful" });
            else
                return TypedResults.Problem(detail: "Dataverse connection test failed", statusCode: 503, title: "Service Unavailable");
        }
        catch (Exception ex)
        {
            // Task 023 (B-2): do NOT echo ex.Message to the anonymous caller (information
            // disclosure). Log server-side and return a generic detail.
            logger.LogError(ex, "Dataverse connection health probe failed");
            return TypedResults.Problem(detail: "Dataverse connection test failed. See server logs.", statusCode: 503, title: "Dataverse Connection Error");
        }
    }

    private static async Task<IResult> TestDataverseCrudOperationsAsync(IDataverseHealthService dataverseService, ILogger<Program> logger)
    {
        try
        {
            var testPassed = await dataverseService.TestDocumentOperationsAsync();
            if (testPassed)
                return TypedResults.Ok(new { status = "healthy", message = "Dataverse CRUD operations successful" });
            else
                return TypedResults.Problem(detail: "Dataverse CRUD operations test failed", statusCode: 503, title: "Service Unavailable");
        }
        catch (Exception ex)
        {
            // Task 023 (B-2): do NOT echo ex.Message to the anonymous caller (information
            // disclosure). Log server-side and return a generic detail.
            logger.LogError(ex, "Dataverse CRUD health probe failed");
            return TypedResults.Problem(detail: "Dataverse CRUD operations test failed. See server logs.", statusCode: 503, title: "Dataverse CRUD Test Error");
        }
    }
}
