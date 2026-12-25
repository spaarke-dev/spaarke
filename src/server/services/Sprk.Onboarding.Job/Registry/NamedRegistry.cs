namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// A closed set of plug-ins, found by name (spec FR-11). The set is what the container holds: a plug-in is added with one registration,
/// <c>services.AddSingleton&lt;TPlugIn, TImplementation&gt;()</c>, and no change of the code that uses the set. Two plug-ins under one
/// name are refused when the set is built. Names are compared exactly.
/// </summary>
public abstract class NamedRegistry<TPlugIn>
    where TPlugIn : class
{
    private readonly SortedDictionary<string, TPlugIn> _byName = new(StringComparer.Ordinal);

    private protected NamedRegistry(string what, IEnumerable<TPlugIn> plugIns, Func<TPlugIn, string> nameOf)
    {
        foreach (var plugIn in plugIns)
        {
            var name = nameOf(plugIn);
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new InvalidOperationException($"The {what} {plugIn.GetType().Name} has no name.");
            }

            if (!_byName.TryAdd(name, plugIn))
            {
                throw new InvalidOperationException(
                    $"Duplicate {what} '{name}': {_byName[name].GetType().Name} and {plugIn.GetType().Name} use it. Names must be unique.");
            }
        }

        Names = [.. _byName.Keys];
        All = [.. _byName.Values];
    }

    /// <summary>The registered names, in ordinal order.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>The registered plug-ins, in the order of <see cref="Names"/>, so a report has the same order on every run.</summary>
    public IReadOnlyList<TPlugIn> All { get; }

    /// <summary>The plug-in registered under <paramref name="name"/>, or null when there is none.</summary>
    public TPlugIn? Find(string name) => _byName.GetValueOrDefault(name);
}
