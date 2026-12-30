// -----------------------------------------------------------------------------
// Program.cs — Sprk.Provisioning.ControlPlane.Worker
//
// L2 CONTROL-PLANE BACKGROUND-PROCESSING HOST.
//
// CREATED BY (task 100, DS-3 § 3 Option 2 owner-lock, 2026-08-19):
//   New composition root. Hosts the 20-handler fleet DI + reconciler +
//   crash-recovery + customer-run guard + rollback module + Cosmos +
//   Service Bus + OTel. The session-serialized Service Bus dispatcher
//   itself (ServiceBusSessionProcessor that drains the fleet-scoped queue
//   and invokes handlers by HandlerId) is authored by task 102 — this file
//   registers the surface the dispatcher will resolve against.
//
// SURFACE (minimal per POML step 3 constraint):
//   - GET /healthz — anonymous, returns 200 "ok" for App Service warm-up
//                    + operator availability probe.
//   - GET /ping    — anonymous, returns 200 "ok" (parity with .Api's
//                    smoke-test endpoint so operator runbooks work against
//                    both hosts).
//   NO Auth, NO Swagger, NO REST endpoints, NO audit middleware. The
//   Worker never receives operator-authored HTTP requests — it drains the
//   Service Bus fleet queue.
//
// HANDLER REGISTRATIONS PRESERVED (task 100 folder-move / DS-3 § 7 timing):
//   All 25 IProvisioningHandler registrations (HandlerIds.Dispatchable: H0,
//   H0.5, H1, H2a, H2b, H3, H4, H4b, H5, H6, H7, H7b, H7c, H8, H9, H9b, H10, H11,
//   H11b, H11c, H12a, H12b, H12c, H13, H14) + their
//   collaborator seams + the reconciler + crash-recovery + customer-run
//   guard + rollback module registrations moved verbatim from the pre-split
//   Sprk.Provisioning.ControlPlane/Program.cs. Every ADR-tension citation +
//   Placement Justification + § 4C rollback classification per handler was
//   preserved in-line; do NOT elide or shorten these blocks — they are the
//   code-review evidence trail for CLAUDE.md § 6.5 / § 10 / § 11 compliance.
//
// PLACEMENT: L2 is a PEER service to Sprk.Bff.Api, not a BFF extension
// (ADR-010 DI minimalism; project MUST NOT rule — no reference to
// Sprk.Bff.Api assemblies from here).
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Concurrency;
using Sprk.Provisioning.ControlPlane.Dispatch;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Modules;
using Sprk.Provisioning.ControlPlane.Reconciler;
using Sprk.Provisioning.ControlPlane.Rollback;
using Sprk.Provisioning.ControlPlane.Worker.Dispatch;

var builder = WebApplication.CreateBuilder(args);

// ---- Shared infrastructure (parity with .Api host) ----
// Cosmos client + IProvisioningRunRepository. Reconciler + crash-recovery
// + customer-run guard + every handler consumes this repository; without it
// the Worker composition graph is unresolvable. Same UAMI-pinned
// DefaultAzureCredential + disableLocalAuth: true wiring as .Api.
builder.Services.AddCosmosModule(builder.Configuration);

// Service Bus client + IHandlerEnqueuer over the fleet-scoped queue. The
// dispatcher (task 102) will register a ServiceBusSessionProcessor against
// this same queue; the reconciler + crash-recovery use IHandlerEnqueuer for
// re-enqueue; every handler that spawns downstream work does so through
// IHandlerEnqueuer. SessionId = CustomerId + MessageId dedup (level-1
// idempotency FR-22) are configured inside ServiceBusModule.
builder.Services.AddServiceBusModule(builder.Configuration);

// OpenTelemetry -> Azure Monitor exporter. The Worker's ILogger calls flow
// through the OTel Logs pipeline into App Insights `traces` alongside the
// .Api host's audit records (both hosts share one App Insights workspace;
// distinct `cloud_RoleName` distinguishes them). Wired behind
// AzureMonitorGuard so a deployed Worker App Service missing
// APPLICATIONINSIGHTS_CONNECTION_STRING throws at startup (NFR-05) while
// Development / Testing envs skip silently.
builder.Services.AddTelemetryModule(builder.Configuration, builder.Environment.EnvironmentName);

// ---- 20-handler fleet DI (moved from pre-split Program.cs by task 100) ----

// The fleet's registrations live in Core (HandlerFleetRegistrationModule, #2866); this is where they always ran.
builder.Services.AddProvisioningHandlerFleet(builder.Configuration);

// ---- Reconciler + crash-recovery + concurrency + rollback (Wave C5) ----

// Task 058 (Wave C5): state-reconciler BackgroundService — polls Cosmos every
// 5s (configurable via ReconcilerOptions.PollInterval) for runs with status ∈
// {Running, WaitingOnGate}, computes DAG advancement per design.md §4.1
// handler dependencies via IDagAdvancer, and enqueues each ready-to-dispatch
// handler via IHandlerEnqueuer (task 038 Service Bus wire). Registers:
//   - ReconcilerOptions (bound + validated; PollInterval >= 1s enforced)
//   - TimeProvider.System (once, via TryAddSingleton — production clock)
//   - IDagAdvancer -> DagAdvancer (Singleton, pure function)
//   - IActiveRunScanner -> CosmosActiveRunScanner (Scoped)
//   - IHandlerOutcomeApplier -> HandlerOutcomeApplier (Scoped — task 104,
//     Phase C'' Wave G-1: extracted from StateReconcilerService's own
//     ApplyHandlerOutcomeAsync per DS-2 §5 / gap C2.1. This is the SAME
//     registration task 102's ProvisioningHandlerDispatcher resolves
//     IHandlerOutcomeApplier from — no separate Worker-level DI line needed;
//     AddReconcilerModule below is this composition root's single source for
//     the seam per ADR-010 DI minimalism.)
//   - StateReconcilerService (HostedService)
//
// ADR-004 (Path A at L2 scope per spec.md ADR Tensions row 1): the state-
// reconciler is orchestration infrastructure, NOT itself an IJobHandler.
// Custom state machine + Cosmos-backed run doc + Service Bus enqueue is
// the documented L2 execution model per design.md §4.2 (Fable M-9 resolution).
//
// §4D I3 waiver: CosmosActiveRunScanner.QueryActiveRunsAsync is annotated
// with [AllowCrossPartitionScan] — the ONE deliberate cross-partition read
// in L2, per design intent.
builder.Services.AddReconcilerModule(builder.Configuration);

// Task 059 (Wave C5): I5 same-customer concurrency guard — optimistic upsert
// of sprk_dataverseenvironment.sprk_currentrunid (null -> newRunId). Registered
// via extension method (parity with ReconcilerModule so Program.cs stays
// god-class-ratchet-clean per ADR-010). All registrations UNCONDITIONAL per
// ADR-032; the kill-switch lives on CustomerRunGuardOptions.Enabled.
//
// spec.md §4D I5 / FR-23 / FR-32: same-customer serialization via
// optimistic upsert; cross-customer runs unaffected.
builder.Services.AddCustomerRunGuard(builder.Configuration);

// Task 060 (Wave C5): I6 crash-recovery startup scan — CrashRecoveryStartupService
// is an IHostedService that on Worker boot scans Cosmos (via task 058's shared
// IActiveRunScanner) for status ∈ {Running, WaitingOnGate} runs whose last-
// activity age exceeds MAX(2× CrashRecovery:MedianHandlerDuration,
// CrashRecovery:FloorAge) and re-enqueues run.CurrentPhase via the SAME
// IHandlerEnqueuer (task 038) the reconciler uses. Reuses TimeProvider.System
// already registered by AddReconcilerModule (TryAddSingleton) so this does
// NOT double-register the production clock.
builder.Services.Configure<CrashRecoveryOptions>(
    builder.Configuration.GetSection(CrashRecoveryOptions.SectionName));
builder.Services.PostConfigure<CrashRecoveryOptions>(o => o.Validate());
builder.Services.AddHostedService<CrashRecoveryStartupService>();

// Task 061 (Wave C5): §4C rollback surface — IFailureClassifier + IQuarantineClearService.
// Provides the exhaustive FailureClass -> RunStatus mapping (RollbackTransitions)
// + the Quarantined -> Failed transition invoked by the .Api's
// POST /api/runs/{id}/clear-quarantine endpoint (spec FR-24). Even though
// the CLEAR endpoint lives on .Api, the service that mutates Cosmos on
// clear-quarantine lives in Core and is resolved via the .Api's DI container
// per-request. Registering the rollback module in the Worker mirrors the
// pre-split composition (Wave-C5 assumed one process); if a future task
// separates the clear-quarantine cosmos-write path into the Worker only,
// the .Api can drop this registration. All registrations UNCONDITIONAL per
// ADR-032 — no feature-gate branches; §4C is domain-authoritative (not a
// feature flag).
builder.Services.AddRollbackModule();

// Task 102 (Phase C'' Wave G-1): THE load-bearing execution engine --
// ProvisioningHandlerDispatcher BackgroundService (ServiceBusSessionProcessor
// against sprk-provisioning-jobs). Mirror-and-diverge of the BFF's
// ServiceBusJobProcessor per DS-2 §1.5 (session-aware; keyed-DI resolution;
// 65-min lock renewal; §4C retry authority via IHandlerOutcomeApplier instead
// of SB Abandon-loop). Resolves handlers via GetKeyedService<IProvisioningHandler>
// (task 103), applies outcomes via IHandlerOutcomeApplier (task 104), and
// gates the dequeue path via IDispatchIdempotencyService (Level 2 -- NoOp
// placeholder today, Redis-backed impl in task 105). The
// AddHostedService<ProvisioningHandlerDispatcher> line is registered
// DIRECTLY here (not inside AddDispatchModule) because the dispatcher lives
// in the .Worker project and .Core's DispatchModule extension cannot
// reference a .Worker type -- exact parity with CrashRecoveryStartupService's
// two-line registration above.
//
// spec.md MUST rule (DS-2b R3 forcing function):
// ServiceBusSessionProcessorOptions.MaxConcurrentCallsPerSession is HARD-CODED
// to 1 inside the dispatcher (not surfaced on DispatcherOptions), and
// ProvisioningHandlerDispatcherInvariantTests protects the invariant from
// config drift + a static contract test asserts .Core + .Worker have ZERO
// compile references to Sprk.Bff.Api's IJobHandler.
//
// Placement Justification (CLAUDE.md §10 / §11):
//   Existing -- BFF's ServiceBusJobProcessor is BFF-scoped (ADR-010 forbids
//     L2 handlers registering in BFF) and NOT session-aware.
//   Extension -- cannot extend a non-session processor into a session
//     processor without rewriting the core loop; DS-2 §1.5 documents every
//     divergence explicitly.
//   Cost-of-doing-nothing -- without this class, zero handlers execute
//     end-to-end (THE load-bearing gap FR-18/SC#5 identifies + the current-
//     state finding of the 2026-08-18 Fable gap analysis).
//   Owner sign-off (DS-2 §7.1 + DS-2b §9): session-serialized execution
//     adopted as designed.
builder.Services.AddDispatchModule(builder.Configuration, builder.Environment);
builder.Services.AddHostedService<ProvisioningHandlerDispatcher>();

var app = builder.Build();

// ---- Middleware pipeline (Worker: no auth, no swagger, no audit) ----
// The Worker never receives operator-authored HTTP requests. Its only HTTP
// surface is the /healthz + /ping smoke tests below. Adding Authentication /
// Authorization / Audit middleware here would be surface expansion without
// justification (CLAUDE.md §11); explicitly omitted.

// ---- Endpoints ----
// Only anonymous /healthz + /ping per POML step 3 constraint. NO Map*Endpoints
// call — HealthEndpoints.MapHealthEndpoints in .Api is the API host's
// smoke-test route; the Worker inlines minimal probes to keep this host free
// of any dependency on .Api-side extension methods.
app.MapGet("/healthz", () => Results.Text("ok", contentType: "text/plain"))
    .AllowAnonymous()
    .WithName("WorkerHealthz")
    .WithTags("Health");

app.MapGet("/ping", () => Results.Text("ok", contentType: "text/plain"))
    .AllowAnonymous()
    .WithName("WorkerPing")
    .WithTags("Health");

app.Run();

// Expose Program for WebApplicationFactory-based tests if a Worker-side
// integration test is added in a future task (parity with .Api's Program
// exposure). No test in the current 41-file suite consumes this yet.
public partial class Program
{
}
