using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The FieldOutcomes area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 404 fills it). Registered here only
// (ADR-010). Placement (CLAUDE.md section 10, design 16.3): the BFF, beside the executor whose registry resolves the handler and the engine
// route (EngineEventWriter) it writes through.
public static partial class RulesModule
{
    static partial void AddFieldOutcomes(IServiceCollection services)
    {
        // The administrator's per-field mode (Rules:FieldWrites; empty = the owner's trust order for every field). No ValidateOnStart: an
        // empty section is the default (later home: the DocketingSettings policy, task 418).
        services.AddOptions<FieldWriteOptions>().BindConfiguration(FieldWriteOptions.SectionName);

        // Task 305's manual-value hook, now the trust order over sprk_fieldprovenance. REPLACES the Executor area's fail-closed placeholder
        // (registered there with TryAdd, before this area runs), so EngineEventWriter resolves this guard.
        services.Replace(ServiceDescriptor.Singleton<IEngineManualValueGuard, TrustOrderManualValueGuard>());

        // The field-write path (UpdateFieldHandler, concrete), the held change and the acceptance, which writes through that path.
        // UpdateFieldHandler is NOT registered as an IOutcomeHandler yet (task 404 D-404-1): every field a rule names is an IP-right field with no
        // write path until task 405 / 413, so it would refuse every intent and leave confirmation items nobody can act on. Unregistered, the
        // executor holds UpdateField intents as HeldNoHandler and creates no row. The task that gives it a writable target calls
        // AddUpdateFieldOutcomeHandler (below), which also turns on the held-change accept route.
        services.TryAddScoped<UpdateFieldHandler>();
        services.TryAddScoped<HeldFieldChange>();
        services.TryAddScoped<AcceptHeldChangeService>();
    }

    /// <summary>
    /// The ONE registration of <see cref="UpdateFieldHandler"/> as an <see cref="IOutcomeHandler"/>, and with it the marker the held-change accept
    /// route is mapped behind (task 422, uac-r2 second pass): no environment serves the accept route before the engine can raise held changes
    /// through this handler. Nothing calls it in R1 (D-404-1, above), so the route is not mapped today.
    /// </summary>
    internal static IServiceCollection AddUpdateFieldOutcomeHandler(this IServiceCollection services)
    {
        // UNLOCK CONDITION (uac-r2 pre-master ruling, 2026-12-13): field security on the engine columns (Q-305-2) or the 413c token must exist
        // before this is registered in production; the other preconditions are in AcceptHeldChangeUnreachableGuardTests.Preconditions.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IOutcomeHandler, UpdateFieldHandler>());
        services.TryAddSingleton<UpdateFieldOutcomeHandlerRegistered>();
        return services;
    }

    /// <summary>Present only when <see cref="AddUpdateFieldOutcomeHandler"/> ran: the held-change accept route is mapped only then.</summary>
    internal sealed class UpdateFieldOutcomeHandlerRegistered;
}
