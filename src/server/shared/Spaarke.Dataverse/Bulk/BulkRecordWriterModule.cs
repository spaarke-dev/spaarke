using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Spaarke.Dataverse.Bulk;

/// <summary>
/// DI for the bulk writer (ADR-010: one feature-module extension, concrete registration, options validated at start).
/// </summary>
public static class BulkRecordWriterModule
{
    /// <summary>
    /// Registers <see cref="BulkRecordWriter"/> (and <see cref="IBulkRecordWriter"/> as the same type) with
    /// <see cref="BulkWriterOptions"/> bound from <c>Dataverse:BulkWriter</c> and validated at start.
    /// </summary>
    /// <remarks>
    /// The caller registers what the writer needs and this module does not choose: an <see cref="IGenericEntityService"/> (the
    /// bulk caller's OWN <see cref="DataverseServiceClientImpl"/>, built with <c>Dataverse:EnableAffinityCookie=false</c>), an
    /// <see cref="Invariants.IRecordInvariantRegistry"/> and an <see cref="IBulkWriteLedger"/>. Nothing here registers a
    /// pass-through registry. The BFF does not call this module (task 014).
    /// </remarks>
    public static IServiceCollection AddBulkRecordWriter(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<IValidateOptions<BulkWriterOptions>, BulkWriterOptionsValidator>();
        services.AddOptions<BulkWriterOptions>()
            .Configure(o => configuration.GetSection(BulkWriterOptions.SectionName).Bind(o))
            .ValidateOnStart();

        // Transient: the writer keeps no state between calls, so it never captures a shorter-lived dependency.
        services.AddTransient<BulkRecordWriter>();
        services.AddTransient<IBulkRecordWriter>(sp => sp.GetRequiredService<BulkRecordWriter>());
        return services;
    }
}
