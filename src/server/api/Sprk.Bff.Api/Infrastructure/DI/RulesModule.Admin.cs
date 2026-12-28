using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Execution.Core;

namespace Sprk.Bff.Api.Infrastructure.DI;

// The Admin area of the docketing rules engine (spaarke-rules-engine-r1 task 418, FR-26): the docketing settings store, service and audit,
// and the per-run settings (version and gate snapshot) the evaluation job and the executor use (ADR-010: concrete types, one file).
public static partial class RulesModule
{
    static partial void AddAdmin(IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<AdminAuditWriter>();
        services.AddScoped<DocketingSettingsStore>();
        services.AddScoped<DocketingSettingsService>();
        services.AddScoped<DocketingRunSettingsLoader>();
        services.AddScoped<DocketingAdminRoleGrant>();

        // The gate snapshot of the settings the scope loaded (task 402's slot). Registered AFTER RulesModule.Executor.cs's
        // TryAddSingleton(GateSettings.None) (AddExecutor runs before AddAdmin in RulesModule.cs), so this registration is the one resolved.
        services.AddScoped(sp => sp.GetRequiredService<DocketingRunSettingsLoader>().Gates);
    }
}
