using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Timeline;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Timeline area of the docketing rules engine (spaarke-rules-engine-r1 task 420, FR-20, FR-37): the timeline of a right and of a family.
// Registered unconditionally: the routes map unconditionally (bff-extensions.md section F.1, ADR-032). Scoped, like the Provenance area: both read
// per request, the events through the caller's own Dataverse security context. Concrete classes, no interface of their own (ADR-010: one
// implementation each). The one seam is IFamilyMemberSource, which the IP module implements once its family read ships; until then the
// unavailable source answers 503 for every family (TryAdd, so the IP module's registration wins whatever the order).
public static partial class RulesModule
{
    static partial void AddTimeline(IServiceCollection services)
    {
        services.TryAddSingleton<IFamilyMemberSource, UnavailableFamilyMemberSource>();
        services.AddScoped<ActualEventReader>();
        services.AddScoped<LeftOutTaskVisibility>();
        services.AddScoped<TimelineService>();
    }
}
