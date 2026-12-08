using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Sprk.Onboarding.Job.Stages;

/// <summary>The name a stage is registered under: what <c>--stage</c> selects and the usage message lists.</summary>
public sealed record StageRegistration(string Name);

/// <summary>
/// The one way to register an onboarding stage. A stage is registered as a KEYED service under its name, so the job builds
/// only the stage it was asked to run (see <see cref="StageDispatcher"/>); a plain <c>AddSingleton&lt;IOnboardingStage, T&gt;()</c>
/// is not discovered.
/// </summary>
public static class StageRegistrationExtensions
{
    /// <summary>Registers <typeparamref name="TStage"/> under <paramref name="name"/> (transient: built once per run, only when selected).</summary>
    public static IServiceCollection AddOnboardingStage<TStage>(this IServiceCollection services, string name)
        where TStage : class, IOnboardingStage
    {
        Validate(services, name);
        services.AddKeyedTransient<IOnboardingStage, TStage>(name);
        services.AddSingleton(new StageRegistration(name));
        return services;
    }

    /// <summary>Registers a stage built by <paramref name="factory"/> under <paramref name="name"/> (a test seam or a stage with custom construction).</summary>
    public static IServiceCollection AddOnboardingStage(
        this IServiceCollection services, string name, Func<IServiceProvider, IOnboardingStage> factory)
    {
        Validate(services, name);
        ArgumentNullException.ThrowIfNull(factory);
        services.AddKeyedTransient<IOnboardingStage>(name, (sp, _) => factory(sp));
        services.AddSingleton(new StageRegistration(name));
        return services;
    }

    private static void Validate(IServiceCollection services, string name)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
    }
}
