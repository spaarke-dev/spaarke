using Microsoft.Extensions.DependencyInjection;

namespace Sprk.Onboarding.Job.Stages;

/// <summary>
/// Resolves the stage to run by name. Construction reads only the registered stage NAMES (<see cref="StageRegistration"/>),
/// never a stage, so it cannot fail because a stage's dependencies are not configured (for example a stage that needs
/// Dataverse, run with the stamp configuration missing). <see cref="Resolve"/> builds ONLY the named stage, after the host has
/// started and its options have validated. Construction fails when two registrations share a name, naming the duplicate,
/// so a bad registration stops the job at start rather than running the wrong code.
/// </summary>
public sealed class StageDispatcher
{
    private readonly IServiceProvider _services;
    private readonly Dictionary<string, string> _keys = new(StringComparer.OrdinalIgnoreCase);

    public StageDispatcher(IEnumerable<StageRegistration> registrations, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        ArgumentNullException.ThrowIfNull(services);
        _services = services;

        foreach (var registration in registrations)
        {
            if (!_keys.TryAdd(registration.Name, registration.Name))
            {
                throw new InvalidOperationException(
                    $"Duplicate onboarding stage name '{registration.Name}': two stage registrations use it. Stage names must be unique.");
            }
        }
    }

    /// <summary>The registered stage names, sorted, for usage messages.</summary>
    public IReadOnlyList<string> Names => _keys.Keys.Order(StringComparer.Ordinal).ToList();

    /// <summary>True when a stage is registered under <paramref name="name"/> (case-insensitive). Builds nothing.</summary>
    public bool Contains(string name) => _keys.ContainsKey(name);

    /// <summary>
    /// Builds and returns the stage registered under <paramref name="name"/>. Any exception from building it (its dependencies,
    /// its configuration) propagates to the caller, which owns the exit code and the log line.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No stage is registered under the name (check <see cref="Contains"/> first).</exception>
    public IOnboardingStage Resolve(string name)
    {
        if (!_keys.TryGetValue(name, out var key))
        {
            throw new KeyNotFoundException($"No onboarding stage is registered under '{name}'.");
        }

        return _services.GetRequiredKeyedService<IOnboardingStage>(key);
    }
}
