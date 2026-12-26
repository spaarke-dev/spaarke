using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Sprk.Onboarding.Job.Staging;

/// <summary>
/// Registers the staging store (ADR-010: a concrete store, one feature-module extension, called once from
/// <see cref="OnboardingJobModule.AddOnboardingJob"/>). <see cref="IStagingStore"/> is a real seam (two implementations), so the
/// interface is justified. <c>Staging:Kind</c> selects the implementation when <see cref="IStagingStore"/> is first resolved;
/// the options validator has already refused <c>Sql</c> (not available until task 020) at start.
/// </summary>
public static class StagingModule
{
    /// <summary>Where task 018's Container Apps Job puts the endpoint and container (<c>Onboarding__Staging*</c>).</summary>
    private const string FallbackEndpointKey = "Onboarding:StagingBlobEndpoint";
    private const string FallbackContainerKey = "Onboarding:StagingContainer";

    public static IServiceCollection AddStagingStore(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<IValidateOptions<StagingOptions>, StagingOptionsValidator>();
        services.AddOptions<StagingOptions>()
            .Bind(configuration.GetSection(StagingOptions.SectionName))
            .PostConfigure(o =>
            {
                if (string.IsNullOrWhiteSpace(o.BlobEndpoint)) o.BlobEndpoint = configuration[FallbackEndpointKey];
                if (string.IsNullOrWhiteSpace(o.Container)) o.Container = configuration[FallbackContainerKey];
            })
            .ValidateOnStart();

        // The Blob store resolves the job's managed-identity credential (registered by OnboardingJobModule) and builds its
        // container client on first use, so a stage that never touches staging, and `noop`, build nothing.
        services.AddSingleton<BlobStagingStore>();
        services.AddSingleton<IStagingStore>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<StagingOptions>>().Value;
            if (options.IsBlob)
            {
                return sp.GetRequiredService<BlobStagingStore>();
            }

            throw new InvalidOperationException(
                $"The staging store '{options.Kind}' is not available (Blob is the only store until task 020).");
        });

        return services;
    }
}
