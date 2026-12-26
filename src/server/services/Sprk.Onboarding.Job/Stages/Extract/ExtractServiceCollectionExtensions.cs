using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Profile;

namespace Sprk.Onboarding.Job.Stages.Extract;

/// <summary>
/// Registers the extract and profile stages and what they share (ADR-010: concretes, one feature-module extension, called once from
/// <see cref="OnboardingJobModule.AddOnboardingJob"/>). Nothing here is built for another stage.
/// </summary>
public static class ExtractServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingExtract(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddTransient<ImportBatchStageRuns>(); // the batch store beside it: AddOnboardingSignals
        services.AddTransient<SdkColumnReadPermissionSource>();
        services.AddTransient<StageRunner>();
        services.AddSingleton<ExtractReader>();
        services.AddSingleton<IProfileContributor, GenericProfileContributor>();
        services.AddOnboardingStage<ExtractStage>(StageNames.Extract);
        services.AddOnboardingStage<ProfileStage>(StageNames.Profile);

        return services;
    }
}
