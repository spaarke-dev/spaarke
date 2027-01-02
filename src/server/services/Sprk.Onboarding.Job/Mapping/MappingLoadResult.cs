namespace Sprk.Onboarding.Job.Mapping;

/// <summary>One reason a definition does not load.</summary>
/// <param name="Line">The 1-based line of the file.</param>
/// <param name="Reason">The reason in words. It may name a table, a column, a function or an entity, never a customer's value.</param>
/// <param name="Code">The code of a rule of the load that the definition breaks (<see cref="Spaarke.Dataverse.Bulk.BulkWriteCodes"/>); null for every
/// other reason.</param>
public sealed record MappingLoadError(int Line, string Reason, string? Code = null)
{
    /// <inheritdoc />
    public override string ToString() => Code is null ? $"line {Line}: {Reason}" : $"line {Line}: {Code}: {Reason}";
}

/// <summary>The outcome of a load: the definition, or every reason there is none, in line order.</summary>
public sealed record MappingLoadResult(MappingDefinition? Definition, IReadOnlyList<MappingLoadError> Errors);
