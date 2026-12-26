using Microsoft.Extensions.DependencyInjection;
using Sprk.Onboarding.Job.Mapping.LoadOrder;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.CodeLists;

/// <summary>
/// Registers the code-list translation, its function and check, and the load order planner (ADR-010: concrete singletons, one
/// feature-module extension, called once from <see cref="OnboardingJobModule.AddOnboardingJob"/>). Nothing here reads until a stage asks.
/// </summary>
public static class CodeListServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingCodeListsAndLoadOrder(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<CodeListTranslator>();
        services.AddSingleton<CodeListCounts>();
        services.AddSingleton<ITransformFunction, CodeListFunction>();
        services.AddSingleton<IValidationCheck, UnmappedCodeValuesCheck>();
        services.AddSingleton<LoadOrderPlanner>();

        return services;
    }
}
