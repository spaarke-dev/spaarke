using Microsoft.Extensions.DependencyInjection;
using Sprk.Onboarding.Job.Mapping.SourceTemplates;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Mapping.Versioning;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping;

/// <summary>
/// Registers the mapping definition's loader, version store and template loader, and the transform functions (ADR-010: concrete
/// singletons, one feature-module extension, called once from <see cref="OnboardingJobModule.AddOnboardingJob"/>).
/// </summary>
public static class MappingServiceCollectionExtensions
{
    public static IServiceCollection AddOnboardingMapping(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ITransformFunction, CopyFunction>();
        services.AddSingleton<ITransformFunction, ConstantFunction>();
        services.AddSingleton<ITransformFunction, ConcatFunction>();
        services.AddSingleton<ITransformFunction, SplitFunction>();
        services.AddSingleton<ITransformFunction, TrimFunction>();
        services.AddSingleton<ITransformFunction, UpperFunction>();
        services.AddSingleton<ITransformFunction, LowerFunction>();
        services.AddSingleton<ITransformFunction, ParseDateFunction>();
        services.AddSingleton<ITransformFunction, ParseNumberFunction>();
        services.AddSingleton<ITransformFunction, ParseBoolFunction>();
        services.AddSingleton<ITransformFunction, NormaliseIdentifierFunction>();
        services.AddSingleton<ITransformFunction, SourceKeyFunction>();
        services.AddSingleton<ITransformFunction, ParentKeyFunction>();

        services.AddSingleton<MappingDefinitionLoader>();
        services.AddSingleton<MappingVersionStore>();
        services.AddSingleton(sp => new SourceTemplateLoader(
            sp.GetRequiredService<MappingDefinitionLoader>(), Path.Combine(AppContext.BaseDirectory, SourceTemplateLoader.FolderName)));

        return services;
    }
}
