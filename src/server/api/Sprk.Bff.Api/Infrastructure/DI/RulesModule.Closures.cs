using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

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
        // Task 408b B1: the ONE place that sets a right source (RightSourceWiringGuardTests); the interactive commit still has none.
        services.AddScoped(sp =>
        {
            var dataverse = sp.GetRequiredService<IGenericEntityService>();
            return new ClosureService(
                dataverse, sp.GetRequiredService<EngineEventWriter>(), sp.GetRequiredService<CompletionActionEnqueuer>(), sp.GetRequiredService<RunRecorder>(), sp,
                sp.GetRequiredService<ILogger<ClosureService>>())
            {
                RightSource = ClosureRight.Over(dataverse, sp.GetRequiredService<ILogger<ClosureService>>()),
            };
        });
    }
}
