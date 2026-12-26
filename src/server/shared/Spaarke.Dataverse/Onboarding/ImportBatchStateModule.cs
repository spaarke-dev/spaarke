using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// DI for the onboarding batch state model (ADR-010: one feature extension, concrete registrations).
/// </summary>
public static class ImportBatchStateModule
{
    /// <summary>
    /// Registers <see cref="ImportBatchStore"/> and <see cref="ImportBatchStageRuns"/>, and <see cref="TimeProvider.System"/> when the
    /// caller registered no <see cref="TimeProvider"/>.
    /// </summary>
    /// <remarks>
    /// The caller registers the <see cref="IGenericEntityService"/> the store writes through; this module does not choose it. The
    /// state machine is a static pure function and needs no registration. The BFF does not call this module until task 036c wires it.
    /// </remarks>
    public static IServiceCollection AddImportBatchState(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);

        // Transient: neither class keeps state between calls, so neither captures a shorter-lived dependency.
        services.AddTransient<ImportBatchStore>();
        services.AddTransient<ImportBatchStageRuns>();
        return services;
    }
}
