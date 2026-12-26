namespace Sprk.Onboarding.Job.Mapping;

/// <summary>One reason a definition does not load.</summary>
/// <param name="Line">The 1-based line of the file.</param>
/// <param name="Reason">The reason in words. It may name a table, a column, a function or an entity, never a customer's value.</param>
public sealed record MappingLoadError(int Line, string Reason)
{
    /// <inheritdoc />
    public override string ToString() => $"line {Line}: {Reason}";
}

/// <summary>The outcome of a load: the definition, or every reason there is none, in line order.</summary>
public sealed record MappingLoadResult(MappingDefinition? Definition, IReadOnlyList<MappingLoadError> Errors);
