using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Store area of the docketing rules engine (spaarke-rules-engine-r1 task 210, FR-13): the release importer, the rules store and the
// compiled index cache. Registered unconditionally: the Store routes map unconditionally (bff-extensions.md section F.1, ADR-032).
// Lifetimes: the cache is a singleton (the compiled index is shared by every request); the store and the importer are scoped, as the
// StoredFileService they use is (per request). IReleaseImportedHandler implementations are registered by the area that owns them.
public static partial class RulesModule
{
    static partial void AddStore(IServiceCollection services)
    {
        services.AddSingleton<CompiledIndexCache>();
        services.AddScoped<RuleStore>();
        services.AddScoped<ReleaseImporter>();

        // Task 606a (FR-39): the rules browser reads and the release-content resolution the provenance lookup shares. Scoped: over the scoped
        // RuleStore and the Provenance area's singleton VerifiedReleaseCache. Concrete, no interface (ADR-010): one implementation.
        services.AddScoped<ReleaseRulesReader>();
        services.TryAddSingleton(TimeProvider.System);
    }
}
