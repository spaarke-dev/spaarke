using Sprk.Bff.Api.Services.Rules.Interactive;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Interactive area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 408 fills it). Registered here only
// (ADR-010). Placement (CLAUDE.md section 10, design 16.3): the BFF, in the request that asks for the plan; the executor it commits through
// (task 402), the fact resolver and the rule store are already registered by their own areas.
public static partial class RulesModule
{
    static partial void AddInteractive(IServiceCollection services)
    {
        // Concrete (ADR-010): the preview and commit path of one request. Scoped: it holds the request's scoped executor and entity service.
        services.AddScoped<InteractiveRulesService>();
    }
}
