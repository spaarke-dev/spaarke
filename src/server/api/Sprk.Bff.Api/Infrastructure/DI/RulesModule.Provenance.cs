using Sprk.Bff.Api.Services.Rules.Provenance;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Provenance area of the docketing rules engine (spaarke-rules-engine-r1 task 419, FR-27, FR-39): the Task provenance lookup and the
// by-version report. Registered unconditionally: the routes map unconditionally (bff-extensions.md section F.1, ADR-032). Both are scoped (they
// read per request: the lookup over the Store area's scoped RuleStore and the app-only entity service, the report over the caller's own
// Dataverse security context). Concrete classes, no interface (ADR-010): there is one implementation of each.
public static partial class RulesModule
{
    static partial void AddProvenance(IServiceCollection services)
    {
        services.AddScoped<ProvenanceService>();

        // Review F3: verified bundles of releases that are not the applied one, by (release id, content hash), bounded. Singleton: shared by
        // every request (the applied release is answered from the Store area's CompiledIndexCache instead).
        services.AddSingleton<VerifiedReleaseCache>();
        services.AddScoped<ReportByVersionService>();
    }
}
