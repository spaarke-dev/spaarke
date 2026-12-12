using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Execution;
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
        // executor holds UpdateField intents as HeldNoHandler and creates no row. The task that gives it a writable target registers it with
        // TryAddEnumerable(ServiceDescriptor.Scoped<IOutcomeHandler, UpdateFieldHandler>()).
        services.TryAddScoped<UpdateFieldHandler>();
        services.TryAddScoped<HeldFieldChange>();
        services.TryAddScoped<AcceptHeldChangeService>();
    }
}
