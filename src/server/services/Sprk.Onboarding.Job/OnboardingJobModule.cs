using Azure.Core;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry.Trace;
using Spaarke.Dataverse;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.CodeLists;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Signals;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Extract;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job;

/// <summary>
/// The job's single DI entry point (ADR-010: concretes, one feature-module extension). Each later task adds
/// its own registration extension and ONE call line to <see cref="AddOnboardingJob"/> below, so tasks never
/// edit the same lines.
/// </summary>
public static class OnboardingJobModule
{
    /// <summary>Connection-string key shared with the BFF and the control plane (ADR-015 telemetry).</summary>
    public const string ConnectionStringConfigKey = "APPLICATIONINSIGHTS_CONNECTION_STRING";

    /// <summary>True when Application Insights telemetry will be exported for this run.</summary>
    public static bool IsTelemetryConfigured(IConfiguration configuration)
        => !string.IsNullOrWhiteSpace(configuration[ConnectionStringConfigKey]);

    /// <summary>
    /// The configuration the job's Dataverse client reads: the process configuration plus the job's own overrides, added LAST so they
    /// win over any environment value. <c>Dataverse:MaxRetryCount</c> is 0 because the bulk writer (task 014) owns retries and
    /// Retry-After pacing: an SDK resend of an already-applied CreateMultiple comes back as a duplicate-key fault and would leave
    /// written rows reported as Failed for good.
    /// </summary>
    internal static IConfiguration BuildDataverseConfiguration(IConfiguration configuration)
        => new ConfigurationBuilder()
            .AddConfiguration(configuration)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Graph:ManagedIdentity:Enabled"] = "true",
                [DataverseServiceClientImpl.MaxRetryCountConfigKey] = "0",
            })
            .Build();

    public static IServiceCollection AddOnboardingJob(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Options: bound from the environment, validated at start, before any stage runs.
        services.AddSingleton<IValidateOptions<OnboardingJobOptions>, OnboardingJobOptionsValidator>();
        services.AddOptions<OnboardingJobOptions>()
            .Bind(configuration.GetSection(OnboardingJobOptions.SectionName))
            .Configure(o =>
            {
                o.DataverseServiceUrl = configuration["Dataverse:ServiceUrl"];
                o.ManagedIdentityClientId = configuration["AZURE_CLIENT_ID"];
            })
            .ValidateOnStart();

        // Identity (ADR-028): the job's user-assigned managed identity, app-only. Resolved lazily, so `noop`
        // and a bad-configuration start never build it. There is no fallback chain and no secret.
        services.AddSingleton<TokenCredential>(sp =>
        {
            var clientId = sp.GetRequiredService<IOptions<OnboardingJobOptions>>().Value.ManagedIdentityClientId;
            return new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId));
        });

        // Dataverse (ADR-028 A4: the credential is passed in). The client connects on first use. It reads
        // Dataverse:ServiceUrl and selects the managed-identity path from Graph:ManagedIdentity:Enabled.
        services.AddSingleton(sp =>
        {
            return new DataverseServiceClientImpl(
                BuildDataverseConfiguration(configuration),
                sp.GetRequiredService<ILogger<DataverseServiceClientImpl>>(),
                confidentialClients: null,
                managedIdentityCredential: sp.GetRequiredService<TokenCredential>());
        });

        // Telemetry (ADR-015): ids, stage names, counts, durations and codes only. Exported only when a
        // connection string is present; the run's start line states which.
        if (IsTelemetryConfigured(configuration))
        {
            services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddProcessor(new SourceFileRedaction())) // before the exporter: a source file's name is a customer's
                .UseAzureMonitor();
        }

        // Stages. One registration line per stage extension (each calls AddOnboardingStage<T>(name), which registers the stage as a
        // KEYED service so only the selected stage is ever built); later tasks add theirs below this marker.
        services.AddOnboardingStage<NoopStage>(StageNames.Noop);
        services.AddStagingStore(configuration); // task 019: IStagingStore, selected by Staging:Kind
        services.AddSingleton<StageDispatcher>();
        services.AddOnboardingSignals(configuration); // task 063: the batch signal sender (Loaded, RolledBack); built lazily
        services.AddOnboardingRegistries(); // task 030: the table descriptors and the plug-in registries
        services.AddOnboardingMapping(); // task 032: the mapping definition, its versions, and the transform functions
        services.AddOnboardingSourceAdapters(configuration); // task 031: the csv, excel, json, canonical and sql source adapters
        services.AddOnboardingExtract(); // task 031: the extract and profile stages, and the reader of what they stage
        services.AddOnboardingCodeListsAndLoadOrder(); // task 033: code lists (function and report section) and the load order
        services.AddOnboardingUsers(configuration); // task 035: the users map (user_ref and report section) and the owner-answers client
        services.AddOnboardingValidation(configuration); // task 034: the map stage, and what the validation stage reads and writes with

        return services;
    }
}
