using Azure.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources.Canonical;
using Sprk.Onboarding.Job.Sources.Csv;
using Sprk.Onboarding.Job.Sources.Excel;
using Sprk.Onboarding.Job.Sources.Json;
using Sprk.Onboarding.Job.Sources.Sql;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Sources;

/// <summary>
/// Registers the source adapters and the files the file adapters read (ADR-010: concrete singletons, one feature-module extension, called once
/// from <see cref="OnboardingJobModule.AddOnboardingJob"/>).
/// </summary>
public static class SourceAdapterServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingSourceAdapters(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // The source files lie in the staging container. Its client is built when a file is first listed.
        services.AddSingleton<ISourceFiles>(sp => new BlobSourceFiles(() => sp.GetRequiredService<BlobStagingStore>().Container));

        services.AddSingleton<ISourceAdapter, CsvSourceAdapter>();
        services.AddSingleton<ISourceAdapter, ExcelSourceAdapter>();
        services.AddSingleton<ISourceAdapter, JsonSourceAdapter>();
        services.AddSingleton<ISourceAdapter, CanonicalFormatSourceAdapter>();

        // The sql source. No ValidateOnStart: its server, and the job's credential, are asked for when the adapter is used.
        services.AddOptions<SqlSourceOptions>().Bind(configuration.GetSection(SqlSourceOptions.SectionName));
        services.AddSingleton<ISourceAdapter>(sp => new SqlDatabaseSourceAdapter(
            () => sp.GetRequiredService<IOptions<SqlSourceOptions>>().Value,
            SqlSourceConnections.Entra(() => sp.GetRequiredService<TokenCredential>()),
            sp.GetRequiredService<ILogger<SqlDatabaseSourceAdapter>>()));

        return services;
    }
}
