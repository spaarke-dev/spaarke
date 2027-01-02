using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The RenewalCheck area of the docketing rules engine (spaarke-rules-engine-r1 task 405l): the daily renewal check, an ADR-036 IScheduledJob (never a hand-rolled timer, ADR-052),
// every 15 minutes UTC under the host's lease. Registered here only (ADR-010).
//
// MODE (ADR-018). Rules:RenewalCheck:Mode is Off (the default: a tick reads and writes nothing), ReportOnly or Raise. ReportOnly writes sprk_renewalcheck and nothing else. Raise,
// with Rules:IpRenewals:Enabled, also keeps one Task for each right that lists what to check and raises the system alerts about a complete pass (task 405m), and starts the evaluations of
// periods that are missing, at most Rules:RenewalCheck:MaxStartsPerTick in a tick (task 405o). The settings are validated at startup.
//
// The attempts of a period that is planned again are task 405s's: until then the source is the one that knows none.
//
// Placement (CLAUDE.md section 10): the BFF. The scheduler, its lease, the Dataverse identity whose rows the check recognises, the planner and the rule store live here.
public static partial class RulesModule
{
    static partial void AddRenewalCheck(IServiceCollection services)
    {
        services.AddOptions<RenewalCheckOptions>()
            .BindConfiguration(RenewalCheckOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<RenewalCheckOptions>, RenewalCheckOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new RenewalAttemptSource());

        services.AddScoped<RenewalCheckStore>();
        services.AddScoped<RenewalCheckIdentity>();
        services.AddScoped<RenewalCheckReader>();
        services.AddScoped<RenewalCheckService>();
        services.AddScoped<RenewalStartActions>();
        services.AddScoped<RenewalCheckStarter>();
        services.AddScoped<RenewalFindingAssignee>();
        services.AddScoped<RenewalFindingTasks>();
        services.AddScoped<RenewalCheckSweep>();

        // Task 405m: whether the check is late, asked by the system-alert-sweep. Registered without a condition; it reads nothing while the renewals are off.
        services.TryAddSingleton(new RenewalCheckAppStart(TimeProvider.System.GetUtcNow()));
        services.AddScoped<RenewalCheckLateness>();
        services.AddScheduledJob<RenewalCheckJob>(RenewalCheckJob.DefaultCronSchedule);
    }
}
