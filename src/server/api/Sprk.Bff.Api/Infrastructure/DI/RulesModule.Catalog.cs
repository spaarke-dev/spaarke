using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Catalog area of the docketing rules engine (spaarke-rules-engine-r1 task 301, FR-06): the event type catalog sync. One
// registration: the sync is the release importer's post-import handler (task 210's seam), so it is registered as the interface the
// importer resolves and nothing else needs the concrete type. Scoped, as the importer that runs it and the Dataverse service it
// writes through are (per request). Registered unconditionally: the import route that triggers it maps unconditionally (ADR-032).
public static partial class RulesModule
{
    static partial void AddCatalog(IServiceCollection services)
    {
        services.AddScoped<IReleaseImportedHandler, EventTypeCatalogSync>();
    }
}
