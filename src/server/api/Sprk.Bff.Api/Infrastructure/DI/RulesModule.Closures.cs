using Sprk.Bff.Api.Services.Rules.Closures;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Closures area of the docketing rules engine (spaarke-rules-engine-r1 task 210 skeleton; task 409a fills it). Registered here only
// (ADR-010). Placement (CLAUDE.md section 10, design 16.3): the BFF, in the request that closes the Task; the engine writer, the completion
// enqueuer and the rule store it composes are already registered by their own areas (Executor, EventOutcomes, Store).
public static partial class RulesModule
{
    static partial void AddClosures(IServiceCollection services)
    {
        // The bulk cap (Rules:Closures:BulkCap, default 200; 1 to 1000, validated at start). An empty section is the default.
        services.AddOptions<ClosureOptions>()
            .BindConfiguration(ClosureOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Concrete (ADR-010): one request's close. Scoped: it holds the request's scoped entity service and engine writer.
        services.AddScoped<ClosureService>();
    }
}
