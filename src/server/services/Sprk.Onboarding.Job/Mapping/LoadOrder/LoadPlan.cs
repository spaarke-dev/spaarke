namespace Sprk.Onboarding.Job.Mapping.LoadOrder;

/// <summary>The steps of a load, in the order they run (spec FR-08).</summary>
/// <param name="Steps">Every first-pass step, then every second-pass step.</param>
public sealed record LoadPlan(IReadOnlyList<LoadStep> Steps);

/// <summary>The rows of one mapping entity, in one pass.</summary>
/// <param name="Table">The target table.</param>
/// <param name="MappingEntity">The entity's name in the definition.</param>
/// <param name="Pass">1 writes the rows; 2 fills the lookups that had to wait.</param>
/// <param name="DeferredColumns">The lookups that the first pass leaves out and the second fills.</param>
public sealed record LoadStep(string Table, string MappingEntity, int Pass, IReadOnlyList<string> DeferredColumns);
