using Azure.Monitor.OpenTelemetry.AspNetCore;      // R7-S7: UseAzureMonitor() extension
using Sprk.Bff.Api.Api.Membership;                 // R3 task 035 — AddMembershipApi() pairing
using Sprk.Bff.Api.Api.Reporting;
using Sprk.Bff.Api.Api.Rules;                      // spaarke-rules-engine-r1 task 210 — MapRulesEndpoints()
using Sprk.Bff.Api.Api.Dataverse;                  // Dataverse passthrough endpoints (Phase B)
using Sprk.Bff.Api.Endpoints.Onboarding;           // task 042 — H0.5 consent-callback (customer-provisioning-r1)
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Startup;         // R2 FR-06: AzureMonitorGuard
using Sprk.Bff.Api.Services.Ai.LinearConsumers;    // R7 Wave 12 — Linear AI Consumer library
using Sprk.Bff.Api.Services.Dataverse.Extensions;  // Dataverse DI extension methods (Phase B)
using Sprk.Bff.Api.Workers.Office;

var builder = WebApplication.CreateBuilder(args);

// #3801: quiet SDK log categories that duplicate dependency telemetry; lowest-precedence config source.
builder.Configuration.AddTelemetryLogLevelDefaults();

// ---- Configuration Validation ----
builder.Services.AddConfigurationModule(builder.Configuration);

// ---- Services Registration ----

// OpenTelemetry → Azure Monitor (replaces classic Application Insights SDK).
// Per spaarke-redis-cache-remediation-r1 R7-S7 (2026-06-26): the classic SDK
// didn't auto-instrument StackExchange.Redis and the OTel pipeline had no
// exporter — neither Redis dependency telemetry nor the 12 Sprk.Bff.Api.* Meters
// reached App Insights. UseAzureMonitor() wires both pipelines to the same
// App Insights resource pointed at by APPLICATIONINSIGHTS_CONNECTION_STRING.
//
// Guard (R2 FR-06 — spaarke-redis-cache-remediation-r2 task 006):
// Non-Development env + missing APPLICATIONINSIGHTS_CONNECTION_STRING → throw at
// startup via AzureMonitorGuard (mirrors CacheModule 4-branch fail-fast pattern,
// R1 FR-03). Development env preserves dev-convenience pass-through. Without this
// guard, missing conn string in Production silently skipped UseAzureMonitor() and
// no telemetry reached App Insights — invisible failure.
var aiConnString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]
    ?? Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING");
if (AzureMonitorGuard.ShouldWireExporter(builder.Environment.EnvironmentName, aiConnString))
{
    // Keep this BEFORE AddTelemetryModule: that module's request-first sampler (#2158) must be registered after
    // the distro's so it replaces it (Telemetry:Sampling; proven by Issue2158_RequestFirstSamplerTests).
    builder.Services.AddOpenTelemetry().UseAzureMonitor();
}

// Core module (AuthorizationService, RequestCache)
builder.Services.AddSpaarkeCore();

// Managed identity credential — singleton, pinned to the UAMI ClientId from
// Graph:ManagedIdentity:ClientId (or ManagedIdentity:ClientId) when configured. All services that
// need to authenticate outbound to Dataverse / Cosmos / OpenAI / AI Foundry inject this via
// constructor instead of constructing their own DefaultAzureCredential. See
// ManagedIdentityCredentialFactory + ADR-028 + the 2026-05-24 multi-identity-ambiguity fix.
builder.Services.AddSingleton<Azure.Core.TokenCredential>(sp =>
    Sprk.Bff.Api.Infrastructure.Auth.ManagedIdentityCredentialFactory.Create(
        sp.GetRequiredService<IConfiguration>()));

// Data Access Layer - Document storage resolution
builder.Services.AddScoped<Sprk.Bff.Api.Infrastructure.Dataverse.IDocumentStorageResolver, Sprk.Bff.Api.Infrastructure.Dataverse.DocumentStorageResolver>();

// Record-aware SPE container resolution — unified-access-control-r2 task 075.
// The ONE mapping between a record and the container its content belongs in, in both directions:
// forward for storage placement (a secure record resolves to its OWN sprk_containerid or FAILS CLOSED),
// reverse for authorizing container-keyed routes (tasks 073/078).
// UNCONDITIONAL on purpose: a feature-gated isolation seam is absent exactly when the gate is off, and an
// absent resolver means callers silently fall back to a shared container. There is no acceptable null
// object here, so no ADR-032 kill-switch applies.
builder.Services.AddScoped<Sprk.Bff.Api.Infrastructure.Dataverse.ISecurableEntityRegistry, Sprk.Bff.Api.Infrastructure.Dataverse.SecurableEntityRegistry>();
builder.Services.AddScoped<Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver>();

// Authentication & Authorization (Azure AD JWT + authorization policies)
builder.Services.AddAuthorizationModule(builder.Configuration);

// External access (Power Pages portal token validation, Contact participation service)
builder.Services.AddExternalAccess();

// Scorecard Calculator Service
builder.Services.AddScoped<Sprk.Bff.Api.Services.ScorecardCalculatorService>();

// Documents module (endpoints + filters)
builder.Services.AddDocumentsModule();

// Dataverse passthrough — Spaarke DataGrid Framework R1, Phase B
// (savedquery x2, metadata and gridconfigurations on the internal /api/dataverse group, sharing the
//  entity-level authorization filter).
// The internal POST /api/dataverse/fetch and GET /api/dataverse/record/{entity}/{id} were DELETED
// (unified-access-control-r2 task 160, owner round 10 item 1: no caller, not published). FetchService,
// RecordService and FetchXmlEntityExtractor stay registered: the external module seam
// (Api/ExternalAccess/ExternalModuleDataEndpoints.cs, /api/v1/external/api/dataverse/*) is their only consumer.
builder.Services.AddDataverseSavedQueryServices();   // task 011: shared infra (filter + privilege checker) + savedquery pair
builder.Services.AddDataverseMetadataServices();     // task 012: metadata endpoint (6h cache)
builder.Services.AddDataverseFetchServices();        // task 013: FetchService + FetchXmlEntityExtractor (external module seam)
builder.Services.AddDataverseRecordServices();       // task 014: RecordService ($select projection; external module seam)
builder.Services.AddDataverseGridConfigurationServices(); // spaarke-dataset-grid-framework-r2 DEF-002: sprk_gridconfiguration picker list

// Workers module (Service Bus + BackgroundService)
builder.Services.AddWorkersModule(builder.Configuration);

// Office Add-in module
builder.Services.AddOfficeModule();

// Reporting module (Power BI Embedded — ReportingEmbedService + ReportingProfileManager)
builder.Services.AddReportingModule(builder.Configuration);

// Legal Operations Workspace module
builder.Services.AddWorkspaceServices(builder.Configuration);

// Finance Intelligence module
builder.Services.AddFinanceModule(builder.Configuration);

// spaarke-ip-module-r1 task 021: the IP module (its rules are static; the IP creates use RecordCreationService).
builder.Services.AddIpModule();

// Communication module (email sending via Graph API)
builder.Services.AddCommunicationModule(builder.Configuration);

// Signal/Policy domain module (spaarke-ontology-platform-r1 task 023, spec FR-09/FR-10). Policy-scope
// resolution building block; no endpoints, no background work — pure domain code consumed by future
// in-BFF callers (the predicate compiler / Signal writer / evaluator, tasks 021/030/031/032).
builder.Services.AddSignalsModule();

// Docketing rules engine module (spaarke-rules-engine-r1 task 210, FR-13): one registration slot per area, each filled in its own
// RulesModule.{Area}.cs by the task that owns the area (ADR-010). This line never changes again.
builder.Services.AddRulesModule();

// MCP host (spaarkeai-mcp-bff-api-r1 task 020, FR-01, ADR-010): the stateless ModelContextProtocol.AspNetCore transport, the
// attribute-discovered tool catalog and the Mcp:Enabled kill switch (ADR-032 null object, default off). Registered
// UNCONDITIONALLY: the /mcp/legal-operations route is mapped in both states. No background work (ADR-052).
builder.Services.AddMcpModule(builder.Configuration);

// Notification spine Layer-C (spaarke-notification-spine-r1 task 020) — SignalR delivery service +
// negotiate endpoint. Registered UNCONDITIONALLY (ADR-032): real Serverless impl when Azure SignalR
// is configured, Null-Object no-op otherwise. Placement Justification (CLAUDE.md §10): the spine is
// the sole real-time policy/token point per spec §8 — negotiate + delivery MUST stay in the BFF.
builder.Services.AddNotificationsModule(builder.Configuration);

// Membership module (R3 Part 1, task 012) — binds MembershipOptions from the
// "Membership" appsettings section. Service registrations (discovery + resolver
// + endpoints) arrive in later P4 tasks. ADR-010 + bff-extensions.md §A.
builder.Services.AddMembership(builder.Configuration);

// R3 task 035 — user-facing membership endpoint surface (FR-1A.9). Currently a
// no-op pairing for the canonical Add+Map convention; reserved for future
// endpoint-specific service registrations (e.g., a CurrentUserResolver extracted
// from MembershipEndpoints.cs when a second consumer surfaces). Endpoint mapping
// itself happens in EndpointMappingExtensions.MapDomainEndpoints via MapMembershipApi().
builder.Services.AddMembershipApi();

// Todo Graph sync scaffolding (smart-todo-decoupling-r3 Phase 6, task 018) — registers
// ITodoGraphSyncHandler / ISpaarkeListProvisioner / ITodoSubscriptionManager / ITodoSyncBackfiller
// UNCONDITIONALLY with Null-Object fallbacks per ADR-032 P2. Feature-gated by
// Spaarke:Graph:TodoSync:Enabled (default false). Real impls arrive in Phase 7
// (tasks 061/062/063/065); placeholders throw until then.
builder.Services.AddTodoSync(builder.Configuration);

// Demo Registration module (self-service demo access provisioning)
builder.Services.AddRegistrationModule(builder.Configuration);

// SPE Admin module (environments, container type configs, Graph service, audit logging, dashboard sync)
builder.Services.AddSpeAdminModule(builder.Configuration);

// Office Service Bus client and workers
builder.Services.AddOfficeServiceBus(builder.Configuration);
builder.Services.AddOfficeWorkers(builder.Configuration);

// Distributed cache (Redis or in-memory)
builder.Services.AddCacheModule(builder.Configuration, builder.Logging, builder.Environment);

// Graph API resilience, client factory, and Dataverse service
builder.Services.AddGraphModule(builder.Configuration);

// Document Intelligence, Analysis, Playbook, Builder, RAG, and Record Matching services
builder.Services.AddAnalysisServicesModule(builder.Configuration);

// R7 Wave 12 Linear AI Consumer library: registration MOVED into AnalysisServicesModule's
// compound AI gate (Analysis:Enabled && DocumentIntelligence:Enabled) by
// ai-architecture-redesign-r1 task 006 (FR-P0-05, 2026-07-05) so the whole prompted-executor
// stack toggles as one unit. Null executor-primitive peers cover the unconditional
// WorkspaceFileEndpoints consumer on the compound-OFF path (ADR-032).

// Consumer→playbook routing (Phase 1R per chat-routing-redesign-r1 spec FR-1R-02).
// The Dataverse-backed `sprk_playbookconsumer` routing table is the ONLY playbook-resolution
// source (FR-P3-01 hard cutover — the legacy per-consumer config fallback was deleted per
// NFR-08). Registered UNCONDITIONALLY: routing is always-on (no kill-switch); on Dataverse
// error the impl returns null and callers surface a clean routing-missing error (or a
// graceful-degrade template response). See Infrastructure/DI/RoutingModule.cs.
builder.Services.AddRoutingModule();

// Spaarke Insights Engine — Zone A extraction post-processing primitives per SPEC §3.5.
// Phase 1: D-P10 confidence-threshold gating + per-field Observation emission
// (admin-tunable per D-63 via IOptionsMonitor on ConfidenceThresholdOptions).
// Future Wave-3 additions: D-P9 GroundingVerifier wiring, D-P12 node executors.
builder.Services.AddInsightsExtractionModule(builder.Configuration);

// Spaarke Insights Engine — Zone A universal ingest pipeline per SPEC §3 (D-P7, task 040).
// Post Wave C-G4 (task 022): the legacy code-defined IIngestOrchestrator path has been
// retired; universal-ingest now runs entirely through the universal-ingest@v1 JPS playbook
// (sanitize → layer1Classify → checkLayer2Gate → layer2Extract → groundingVerify →
// emitObservations). This module registers the supporting services consumed by the
// playbook node executors (SanitizerNodeExecutor, ObservationEmitterNodeExecutor,
// IIngestDocumentSource, IObservationIndexUpserter, IObservationMirror).
// Must precede AddInsightsFacadeModule which ctor-injects IIngestDocumentSource.
builder.Services.AddInsightsIngestModule();

// Spaarke Insights Engine — Zone A public facade per SPEC §3.5 (task 042).
// IInsightsAi → InsightsOrchestrator: the ONLY Zone-A surface Zone B code may import.
// Wraps IPlaybookOrchestrationService + IInsightsPlaybookExecutionCache (D-P13) + IOpenAiClient
// + IPlaybookOrchestrationService behind a 3-method facade (AnswerQuestionAsync /
// RunIngestAsync / EmbedTextAsync). RunIngestAsync invokes universal-ingest@v1 via the
// orchestration service; the per-env playbook Guid is resolved through the insights-ask
// sprk_playbookconsumer Binding rows via IConsumerRoutingService (FR-P3-01 / task 040,
// ADR-039 single routing surface — replaced the deleted config name map).
// Must follow AnalysisServicesModule which registers the engine + D-P13 cache, AND
// AddInsightsIngestModule which registers IIngestDocumentSource.
builder.Services.AddInsightsFacadeModule();

// AI Platform R2: safety perimeter (content safety, prompt shield, groundedness)
builder.Services.AddAiSafetyModule(builder.Configuration, builder.Environment);

// AI Platform R2: Cosmos DB persistence (sessions, prompts, audit, memory, feedback)
builder.Services.AddAiPersistenceModule(builder.Configuration);

// Keyless proof (customer-provisioning task 230b): one managed-identity call per stamp service, for H13.
builder.Services.AddKeylessProofModule();

// AI Platform R2: chat extensions (prompt builder, latency telemetry, playbook candidate selection)
builder.Services.AddAiChatModule(builder.Configuration);

// Spaarke Insights Engine — Zone B domain services per SPEC §3.5 facade boundary.
// Phase 1: IInsightGraph + StubInsightGraph (D-P17 swap-path preservation;
// CosmosNoSqlInsightGraph deferred to Phase 1.5 per SPEC §3.3).
builder.Services.AddInsightsModule();

// Email-to-Document conversion services
builder.Services.AddEmailServicesModule(builder.Configuration);

// Job processing (handlers, Service Bus, background services, AI platform options)
builder.Services.AddJobProcessingModule(builder.Configuration, builder.Logging);

// System alerts (admin-monitoring-list-r1 task 012): the service behind the administrators' list of problems. Unconditional (ADR-032):
// SystemAlerts:Enabled (default false) is read inside the service. No endpoint; one scheduled job (system-alert-sweep, task 020).
builder.Services.AddSystemAlertsModule();

// R3 task 020 (FR-2.6) — in-process Spaarke.Scheduling registry + run-history store
// for the /api/admin/jobs/* admin surface. Unconditional per bff-extensions.md §F.1
// (the endpoints map unconditionally; their dependencies must too).
builder.Services.AddSchedulingModule();

// Compose drafting workspace module (spaarkeai-compose-r1) — registers the three Compose
// orchestration services (IComposeService, IComposeDocumentService, ComposeSessionService)
// UNCONDITIONALLY per bff-extensions.md §F.1. The /api/compose/* endpoint group maps
// unconditionally in EndpointMappingExtensions.MapDomainEndpoints, so the DI side MUST
// match to avoid the RB-T028-03/04/05/06 asymmetric-registration anti-pattern. R1 has
// no feature gates per project CLAUDE.md.
builder.Services.AddComposeModule();

// Onboarding surface (customer-provisioning-orchestration-r1, task 042) —
// H0.5 consent-callback endpoint (Anonymous+HMAC) + Service Bus enqueuer
// to the L2 provisioning queue. Placement Justification per CLAUDE.md §10:
// the callback IS the extension point (design.md D18) — cannot live elsewhere;
// scoped to a single new Endpoints/Onboarding/ folder (bounded per spec
// ADR-010 tension row); NO AI-internal injection (ADR-013 forcing-function).
builder.Services.AddOnboardingModule(builder.Configuration, builder.Environment);

// Onboarding admin routes (spaarke-data-onboarding-r1 task 036c): batch approval, its options, the import batch state model and the
// staged-report reader. Unconditional (ADR-032): an unset approver team or staging endpoint refuses at runtime (403 / 503).
builder.Services.AddOnboardingAdminModule(builder.Configuration);

// Don't Monitor (spaarke-data-onboarding-r1 tasks 043, 046): the route's checks and service, and the baseline pass it is the first caller of.
builder.Services.AddMonitoringModule(builder.Configuration);

// (The I4 tenant-container-resolver diagnostic was retired by customer-provisioning-orchestration-r1 task 227f:
// SpeContainerOwnershipGuard is the BFF's one definition of this stamp's containers.)

// CORS (secure, fail-closed configuration)
builder.Services.AddCorsModule(builder.Configuration, builder.Environment);

// Rate limiting (per-user/per-IP traffic control)
builder.Services.AddRateLimitingModule();

// OpenTelemetry, health checks, and circuit breaker
builder.Services.AddTelemetryModule(builder.Configuration);

var app = builder.Build();

// ---- Startup Diagnostics ----
app.RunStartupDiagnostics();

// ---- Middleware Pipeline ----
app.UseSpaarkeMiddleware();

// ---- Endpoint Groups ----
app.MapSpaarkeEndpoints();

// Docketing rules engine routes (spaarke-rules-engine-r1 task 210, FR-13): /api/rules, one slot per area in Api/Rules/Rules{Area}Endpoints.cs.
app.MapRulesEndpoints();

// Dataverse passthrough endpoints (Spaarke DataGrid Framework R1, Phase B)
app.MapSavedQueryEndpoints();   // task 011: GET /api/dataverse/savedquery/{id} + GET /api/dataverse/savedqueries/{entity}
app.MapMetadataEndpoints();     // task 012: GET /api/dataverse/metadata/{entity}
app.MapGridConfigurationEndpoints(); // spaarke-dataset-grid-framework-r2 DEF-002: GET /api/dataverse/gridconfigurations/{entity}

app.Run();

// Expose Program for WebApplicationFactory in tests
public partial class Program
{
}
