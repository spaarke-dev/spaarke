using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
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

        // #4428: the release in force as a close reads it, for the check every other path asks before it completes an event (RenewalTaskCloseGuard). Concrete
        // (ADR-010); scoped, as the rule store it reads. Justification (section 11) in the type's remarks.
        services.AddScoped<ClosureReleaseInForce>();

        // Concrete (ADR-010): one request's close. Scoped: it holds the request's scoped entity service and engine writer.
        // Task 408b B1: the ONE place that sets a right source (RightSourceWiringGuardTests).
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

        // Task 408b-2: finishes a close whose completion Action is not submitted yet. One finisher, a source per kind of record; the schedule is registered DISABLED (ADR-018, ADR-036).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITaskCloseSource, ListedCloseSource>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITaskCloseSource, TaskRowCloseSource>()); // task 405as: the closes without a record, by their Tasks
        services.AddScoped<TaskCloseFinisher>();
        services.AddScheduledJob<TaskCloseFinishJob>(TaskCloseFinishJob.DefaultCronSchedule, enabled: false);
    }
}
