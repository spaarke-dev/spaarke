using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.SystemAlerts;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI home of the system alerts (admin-monitoring-list-r1; ADR-010). <see cref="SystemAlertService"/> is registered without a condition
/// and reads <c>SystemAlerts:Enabled</c> itself (FR-20, ADR-032), so what uses it resolves on every environment. The same holds for
/// <see cref="SystemAlertSweepJob"/> (FR-21).
/// </summary>
/// <remarks>Placement: in the BFF, because the scheduler, the queue readers and the Dataverse connection run here (the project's design.md §9).</remarks>
public static class SystemAlertsModule
{
    public static IServiceCollection AddSystemAlertsModule(this IServiceCollection services)
    {
        // Validated at start: a value that cannot be read stops the host then, not at the first alert. No setting is required.
        services.AddOptions<SystemAlertOptions>().BindConfiguration(SystemAlertOptions.SectionName).ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<SystemAlertRecipients>();
        services.AddSingleton<SystemAlertService>();
        services.AddScheduledJob<SystemAlertSweepJob>(SystemAlertSweepJob.DefaultCronSchedule);
        return services;
    }
}
