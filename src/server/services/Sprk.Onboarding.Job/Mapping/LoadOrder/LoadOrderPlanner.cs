using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.LoadOrder;

/// <summary>
/// The order in which a definition's entities load, so that a parent is there before its child (spec FR-08). It follows from the table
/// descriptors alone: a lookup that <see cref="ParentLookup.OrdersTheLoad"/> puts its target table first, and a lookup the descriptor
/// marks <see cref="ParentLookup.Deferred"/> waits for a second pass.
/// </summary>
public sealed class LoadOrderPlanner(TableDescriptorRegistry tables)
{
    /// <summary>
    /// The plan for <paramref name="definition"/>. A lookup to a table the definition does not fill orders nothing: its rows must be
    /// there already.
    /// </summary>
    public LoadPlan Plan(MappingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        // In the order of their first entity, which decides between tables that are both ready.
        var waiting = definition.Entities.Select(entity => entity.Table).Distinct(StringComparer.Ordinal).ToList();
        var ordered = new List<string>();
        while (waiting.Count > 0)
        {
            var next = waiting.FirstOrDefault(table => !tables.Find(table)!.ParentLookups
                    .Any(lookup => lookup.OrdersTheLoad && waiting.Contains(lookup.TargetTable, StringComparer.Ordinal)))
                ?? throw new InvalidOperationException($"The lookups among the tables {string.Join(", ", waiting)} form a cycle.");
            waiting.Remove(next);
            ordered.Add(next);
        }

        var first = ordered
            .SelectMany(table => definition.Entities.Where(entity => entity.Table == table))
            .Select(entity => new LoadStep(entity.Table, entity.Name, 1, Deferred(definition, entity)))
            .ToList();
        return new LoadPlan([.. first, .. first.Where(step => step.DeferredColumns.Count > 0).Select(step => step with { Pass = 2 })]);
    }

    /// <summary>The deferred lookups that the entity fills: by a field, by a relationship, or as its table's default person field.</summary>
    private List<string> Deferred(MappingDefinition definition, MappingEntity entity)
    {
        var filled = entity.Fields.Select(field => field.Column)
            .Concat(definition.Relationships.Where(relationship => relationship.Entity == entity.Name).Select(relationship => relationship.Lookup))
            .ToHashSet(StringComparer.Ordinal);
        if (definition.Users?.DefaultPersonFields.TryGetValue(entity.Table, out var person) == true)
        {
            filled.Add(person);
        }

        return [.. tables.Find(entity.Table)!.ParentLookups
            .Where(lookup => lookup.Deferred && filled.Contains(lookup.Column))
            .Select(lookup => lookup.Column)
            .Order(StringComparer.Ordinal)];
    }
}
