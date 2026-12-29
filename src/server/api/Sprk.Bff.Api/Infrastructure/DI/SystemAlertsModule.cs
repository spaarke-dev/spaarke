using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.SystemAlerts;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>
/// DI home of the system alerts (admin-monitoring-list-r1; ADR-010). <see cref="SystemAlertService"/> is registered without a condition
/// and reads <c>SystemAlerts:Enabled</c> itself (FR-20, ADR-032), so what uses it resolves on every environment. The same holds for
/// <see cref="SystemAlertSweepJob"/> (FR-21).
/// </summary>
/// <remarks>Placement: in the BFF, because the scheduler, the queue readers and the Dataverse connection run here (the project's design.md §9).
/// The read of Azure alerts is one more check of the same job, with the BFF's existing credential.</remarks>
public static class SystemAlertsModule
{
    public static IServiceCollection AddSystemAlertsModule(this IServiceCollection services)
    {
        // Validated at start: a value that cannot be read stops the host then, not at the first alert. No setting is required.
        services.AddOptions<SystemAlertOptions>().BindConfiguration(SystemAlertOptions.SectionName).ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<SystemAlertRecipients>();
        services.AddSingleton<SystemAlertService>();

        // FR-26: registered without a condition; the sweep asks for it only where SystemAlerts:AzureResourceGroupId is set. No redirect
        // is followed, so the managed identity's token goes to the address it was made for.
        services.AddHttpClient(AzureAlertReader.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<AzureAlertReader>();
        services.AddScheduledJob<SystemAlertSweepJob>(SystemAlertSweepJob.DefaultCronSchedule);
        return services;
    }
}
