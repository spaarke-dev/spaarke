using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Stages.Validate;

namespace Sprk.Onboarding.Job.Stages.Map;

/// <summary>
/// Registers the stages between the extract and the load (ADR-010: one feature-module extension, called once from
/// <see cref="OnboardingJobModule.AddOnboardingJob"/>). Nothing here is built for another stage.
/// </summary>
public static class ValidationServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingValidation(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOnboardingStage<MapStage>(StageNames.Map);

        services.AddSingleton<IValidateOptions<ValidationOptions>, ValidationOptionsValidator>();
        services.AddOptions<ValidationOptions>().Bind(configuration.GetSection(ValidationOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<MappedRowReader>();
        services.AddSingleton<DecisionLists>();
        services.AddSingleton<AcceptedRows>();
        services.AddSingleton<ValidationReportWriter>();

        return services;
    }
}
