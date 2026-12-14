using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Sweeps.Miss;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The MissSweep area of the docketing rules engine (spaarke-rules-engine-r1 task 411; FR-21, NFR-05): the miss sweep, an ADR-036 IScheduledJob
// (never a hand-rolled timer, ADR-052), every 15 minutes UTC under the host's lease. Registered here only (ADR-010).
//
// FLAG (ADR-018). Rules:MissSweep:Enabled, default false: a run reads and writes nothing. The tenant kill switches (killSwitches.engine and
// killSwitches.missSweep in the docketing settings) must ALSO allow it; either off stops the run.
//
// Placement (CLAUDE.md section 10, design 16.3): the BFF; the write is the engine writer's Miss route (task 411a) and the scheduler, lease and
// Dataverse identity live here. The per-row decision is pure (MissDecision) but reads a Dataverse row, so it stays beside its caller.
public static partial class RulesModule
{
    static partial void AddMissSweep(IServiceCollection services)
    {
        services.AddOptions<MissSweepOptions>()
            .BindConfiguration(MissSweepOptions.SectionName);

        services.TryAddSingleton(TimeProvider.System);

        services.AddScoped<MissSweepService>();
        services.AddScheduledJob<MissSweepJob>(MissSweepJob.DefaultCronSchedule);
    }
}
