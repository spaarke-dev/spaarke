using Microsoft.Extensions.DependencyInjection;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources.Canonical;
using Sprk.Onboarding.Job.Sources.Csv;
using Sprk.Onboarding.Job.Sources.Excel;
using Sprk.Onboarding.Job.Sources.Json;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Sources;

/// <summary>
/// Registers the file source adapters and the files they read (ADR-010: concrete singletons, one feature-module extension, called once
/// from <see cref="OnboardingJobModule.AddOnboardingJob"/>).
/// </summary>
public static class SourceAdapterServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingSourceAdapters(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The source files lie in the staging container. Its client is built when a file is first listed.
        services.AddSingleton<ISourceFiles>(sp => new BlobSourceFiles(() => sp.GetRequiredService<BlobStagingStore>().Container));

        services.AddSingleton<ISourceAdapter, CsvSourceAdapter>();
        services.AddSingleton<ISourceAdapter, ExcelSourceAdapter>();
        services.AddSingleton<ISourceAdapter, JsonSourceAdapter>();
        services.AddSingleton<ISourceAdapter, CanonicalFormatSourceAdapter>();

        return services;
    }
}
