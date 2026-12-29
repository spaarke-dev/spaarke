using Microsoft.Extensions.DependencyInjection;

namespace Sprk.Onboarding.Job.Stages.Map;

/// <summary>
/// Registers the stages between the extract and the load (ADR-010: one feature-module extension, called once from
/// <see cref="OnboardingJobModule.AddOnboardingJob"/>). Nothing here is built for another stage.
/// </summary>
public static class ValidationServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingValidation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOnboardingStage<MapStage>(StageNames.Map);

        return services;
    }
}
