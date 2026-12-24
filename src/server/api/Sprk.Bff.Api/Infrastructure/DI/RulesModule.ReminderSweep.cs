using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The ReminderSweep area of the docketing rules engine (spaarke-rules-engine-r1 task 412; FR-22, NFR-05): the sweep, an ADR-036 IScheduledJob
// under the host's lease (never a hand-rolled timer, ADR-052), and the ADR-004 job that delivers one reminder. Registered here only (ADR-010).
//
// FLAG (ADR-018). Rules:ReminderSweep:Enabled, default false. The tenant kill switches (killSwitches.engine and killSwitches.reminderSweep) must
// ALSO allow it. The sweep and the delivery job both check. Turning it on is an owner decision, and needs the live table (task 700).
//
// Placement (CLAUDE.md section 10): the BFF; the scheduler, the job queue, the notification outbox and the Dataverse identity live here. The
// reminder arithmetic is pure (ReminderResolver) but reads stored rows and settings, so it stays beside its callers.
public static partial class RulesModule
{
    static partial void AddReminderSweep(IServiceCollection services)
    {
        services.AddOptions<ReminderSweepOptions>()
            .BindConfiguration(ReminderSweepOptions.SectionName);

        services.TryAddSingleton(TimeProvider.System);

        services.AddScoped(sp => new ReminderSettingsSource(sp.GetRequiredService<DocketingSettingsStore>().ReadCurrentAsync));
        services.AddScoped<ReminderStore>();
        services.AddScoped<ReminderPlanner>();
        services.AddScoped<ReminderNotifier>();
        services.AddScoped<ReminderSweepService>();
        services.AddScoped<ReminderRequestService>();
        services.AddScoped<IJobHandler, ReminderDeliveryJobHandler>();
        services.AddScheduledJob<ReminderSweepJob>(ReminderSweepJob.DefaultCronSchedule);
    }
}
