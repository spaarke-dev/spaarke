using Microsoft.Extensions.DependencyInjection;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// Registers the registries (ADR-010: concrete singletons, one feature-module extension, called once from
/// <see cref="OnboardingJobModule.AddOnboardingJob"/>). The interfaces are the plug-in seams only: an adapter, a function, a rule, a check
/// or a contributor is registered as a singleton of its interface by the task that adds it, and its registry finds it.
/// </summary>
public static class RegistryServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingRegistries(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(_ => new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries));
        services.AddSingleton<ITriggerPolicyColumnCatalog, TriggerPolicyColumnCatalog>();

        // Built when a stage first asks for one, so a plug-in's own dependencies are never built for a stage that does not use it.
        services.AddSingleton<SourceAdapterRegistry>();
        services.AddSingleton<TransformFunctionRegistry>();
        services.AddSingleton<QualityRuleRegistry>();
        services.AddSingleton<ValidationCheckRegistry>();
        services.AddSingleton<ProfileContributorRegistry>();

        return services;
    }
}
