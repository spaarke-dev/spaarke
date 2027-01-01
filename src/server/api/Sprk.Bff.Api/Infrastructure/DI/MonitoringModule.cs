using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Services.Monitoring;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Infrastructure.DI;

/// <summary>DI for the Don't Monitor route (spaarke-data-onboarding-r1 tasks 043 and 046; ADR-010: one feature module, concrete registrations).</summary>
/// <remarks>
/// <para><b>Placement</b> (bff-extensions): in the BFF, because the record's rights are asked with the caller's own token. No background work, no
/// new package.</para>
/// <para><b>Unconditional</b> (ADR-032): an unset team is a runtime state (403 for everyone), never a DI state.</para>
/// </remarks>
public static class MonitoringModule
{
    public static IServiceCollection AddMonitoringModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<MonitoringAdminOptions>()
            .Bind(configuration.GetSection(MonitoringAdminOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MonitoringAdminOptions>, MonitoringAdminOptionsValidator>();

        // Scoped: per request, like the CallerRecordAccessProbe they use.
        services.AddScoped<MonitoringAdministrators>();
        services.AddScoped<DontMonitorAccess>();
        services.AddScoped<DontMonitorService>();
        services.AddScoped<SignalBaseline>();
        services.AddScoped<RecordBaseline>(sp => sp.GetRequiredService<SignalBaseline>().BaselineRecordAsync);
        return services;
    }
}
