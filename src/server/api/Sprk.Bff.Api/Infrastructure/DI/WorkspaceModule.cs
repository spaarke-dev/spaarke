using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Workspace;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI registration module for the Legal Operations Workspace feature.
/// </summary>
/// <remarks>
/// Follows ADR-010: DI minimalism — concrete type registrations only except where a single-impl + test seam justifies an interface (see IGuidProvider below).
/// Registration count: 11 (TimeProvider, IGuidProvider, WorkspaceLayoutService, PortfolioService, PriorityScoringService, EffortScoringService, WorkspaceAiService, BriefingService, MatterPreFillService, ProjectPreFillService, TodoGenerationOptions, TodoGenerationService).
/// MatterPreFillService now uses IPlaybookOrchestrationService (registered in AiModule) instead of IOpenAiClient.
/// TimeProvider + IGuidProvider added by Phase 4 Track C TestClock PoC (FR-13 / task 042) — TryAdd semantics so production code is not displaced by tests' alternate registrations.
///
/// Prerequisites (must already be registered before calling AddWorkspaceServices):
/// - <c>IDistributedCache</c> — registered via <c>AddStackExchangeRedisCache</c> in Program.cs
/// - <c>ILogger&lt;T&gt;</c> — registered via <c>AddLogging</c> (implicit in WebApplication.CreateBuilder)
///
/// Usage in Program.cs:
/// <code>
/// builder.Services.AddWorkspaceServices();
/// </code>
///
/// And to register endpoint routes:
/// <code>
/// app.MapWorkspaceEndpoints();
/// app.MapWorkspaceAiEndpoints();
/// </code>
/// </remarks>
public static class WorkspaceModule
{
    /// <summary>
    /// Registers workspace services with the DI container.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Application configuration (used to bind TodoGeneration options). Optional.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddWorkspaceServices(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        // ── Phase 4 Track C determinism PoC (FR-13 / task 042) ──────────────────
        // TimeProvider: BCL .NET 8 clock abstraction. Registered as Singleton with
        // TryAdd semantics so that callers that already register it (or a custom
        // implementation) elsewhere are not displaced. Production resolves to
        // TimeProvider.System; tests inject a deterministic implementation
        // (e.g., FixedTimeProvider) for time-based assertions on services such as
        // PortfolioService (Phase 4 PoC consumer). See projects/sdap.bff.api-
        // test-suite-repair-r2/design.md §5.5 Track C.
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);

        // IGuidProvider: bespoke seam (ADR-010 allowed-seam: single-impl + test
        // seam justifies the interface). Greenfield as of task 042; consumer
        // migration (e.g., MatterPreFillService.requestId) is the r3
        // generalization step. Production impl is stateless + thread-safe.
        services.TryAddSingleton<IGuidProvider, DefaultGuidProvider>();

        // WorkspaceLayoutService: Scoped because it depends on per-request Dataverse query context.
        // Handles CRUD for sprk_workspacelayout entity with user-scoped queries.
        // Concrete registration per ADR-010 (no interface seam needed).
        services.AddScoped<WorkspaceLayoutService>();

        // PortfolioService: Scoped because it accesses IDistributedCache per-request
        // and will eventually hold per-request Dataverse query context.
        // Concrete registration per ADR-010 (no interface seam needed).
        // Task 152 (UAC-r2, verifier round 1 item 5): the matters come from the PEOPLE-TARGETING surface
        // (IMembershipResolverService, Singleton) and are read AS THE CALLER through the existing
        // IImpersonatedCommunicationQuery (CommunicationModule, unconditional) — ctor arguments, no new registration.
        services.AddScoped<PortfolioService>();

        // PriorityScoringService: Singleton — stateless, table-driven, thread-safe.
        // Same inputs always produce identical outputs; no per-request state needed.
        // Concrete registration per ADR-010 (no interface seam needed).
        services.AddSingleton<PriorityScoringService>();

        // EffortScoringService: Singleton — stateless, table-driven, thread-safe.
        // Uses a readonly base-effort dictionary and applies multipliers deterministically.
        // Concrete registration per ADR-010 (no interface seam needed).
        services.AddSingleton<EffortScoringService>();

        // WorkspaceAiService: Scoped because it depends on IPlaybookOrchestrationService (scoped)
        // and will hold per-request Dataverse query context.
        // Concrete registration per ADR-010 (no interface seam needed).
        services.AddScoped<WorkspaceAiService>();

        // BriefingService: Scoped because it depends on PortfolioService (also scoped) and
        // IDataverseService (Scoped — used for the AAD-oid → systemuserid cross-reference per
        // ADR-028). The top-priority matter's candidates and detail rows come from
        // PortfolioService.ReadMattersForSystemUserAsync (task 152 verifier round 1). The IBriefingAi
        // facade is resolved as optional (null-safe) — when not registered
        // (DocumentIntelligence:Enabled = false), the service falls back to template narrative.
        // Concrete registration per ADR-010 (no interface seam needed).
        //
        // Top-priority-matter wiring (Wave 28 / GitHub #229 closeout, 2026-06-22):
        //   The prior STUB in BriefingService.GetTopPriorityMatterAsync now routes through
        //   IMembershipResolverService per ADR-034 (canonical user-record membership). The
        //   resolver and IDataverseService are pre-existing BFF registrations — no new DI
        //   binding is required here. See docs/architecture/membership-resolution-pattern.md
        //   "Wiring + Consumer Inventory (AS-BUILT)" for the updated consumer list.
        //   Task 152 (UAC-r2): the candidates come from the PEOPLE-TARGETING surface and the detail rows are read AS
        //   THE CALLER — both through PortfolioService (see above); no new registration.
        services.AddScoped<BriefingService>();

        // MatterPreFillService: Scoped to match HttpContext lifetime used for OBO file uploads.
        // Depends on SpeFileStore (singleton), ITextExtractor (singleton),
        // IPlaybookOrchestrationService (scoped) for AI extraction via playbook system (ADR-013).
        // Concrete registration per ADR-010 (no interface seam needed for single implementation).
        services.AddScoped<MatterPreFillService>();

        // ProjectPreFillService: Scoped to match HttpContext lifetime used for OBO file uploads.
        // Same dependency pattern as MatterPreFillService but returns project-specific field names.
        // Concrete registration per ADR-010 (no interface seam needed for single implementation).
        services.AddScoped<ProjectPreFillService>();

        // RecordDraftStore (spaarkeai-mcp-bff-api-r3 task 011, spec FR-15): the Redis-backed (ITenantCache) store of Copilot create drafts
        // and update proposals with their staged files and pre-fill state, keyed tenant + caller oid + draft id, 4 h TTL (owner D-004).
        // Singleton to match ITenantCache's lifetime; concrete per ADR-010 (the cache is the test seam). The tools (tasks 023, 024, 026,
        // 042, 043) and the pre-fill job inject it. Stores no authorization decision (ADR-009).
        services.AddSingleton<Sprk.Bff.Api.Services.Records.RecordDraftStore>();

        // IEventsCapability (spaarkeai-mcp-bff-api-r2 task 006, spec FR-07 part 1): the ONE owner of the event list, get, create
        // and complete rules and their authorization, which the REST routes (EventEndpoints) and the MCP tools (tasks 025, 036)
        // share. Scoped: it takes the request's HttpContext per call. Interface seam per ADR-010: the MCP tools are tested
        // against it (the IDecisionCapability precedent, SignalsModule).
        services.AddScoped<Sprk.Bff.Api.Services.Events.IEventsCapability, Sprk.Bff.Api.Services.Events.EventsCapability>();

        // TodoGenerationOptions: bind from "TodoGeneration" appsettings section.
        // Defaults apply when the section is absent (IntervalHours=24, StartHourUtc=2).
        if (configuration != null)
        {
            services.Configure<TodoGenerationOptions>(
                configuration.GetSection(TodoGenerationOptions.SectionName));
        }
        else
        {
            services.AddOptions<TodoGenerationOptions>();
        }

        // TodoGenerationService: an IScheduledJob on ScheduledJobHost (ADR-036) — migrated from a hand-rolled
        // PeriodicTimer BackgroundService by unified-access-control-r2 task 152, which changed its behaviour
        // (sprk_assignedto), and ADR-052 §1 migrates a timer service when it is next touched. Runs once per schedule
        // across instances (distributed lease). Cron compiled from TodoGeneration:StartHourUtc / IntervalHours at
        // startup. It still resolves IDataverseService lazily on its first run (avoids 500.30 on a Dataverse cold start).
        var todoGeneration = configuration?.GetSection(TodoGenerationOptions.SectionName).Get<TodoGenerationOptions>()
            ?? new TodoGenerationOptions();
        services.AddScheduledJob<TodoGenerationService>(TodoGenerationService.BuildCronSchedule(todoGeneration));

        return services;
    }
}
