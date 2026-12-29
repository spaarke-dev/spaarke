using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>One parent that a row names: the lookup, and the column of the parent's table and the key in it that name the parent.</summary>
internal readonly record struct NamedParent(ParentLookup Lookup, KeyColumn Column, string Key);

/// <summary>
/// Which parents a mapped row names: one for each lookup with a value that points at a table the job loads. A parent is named by table and
/// key, whichever entity of the mapping made it.
/// </summary>
/// <remarks>
/// <para>Left out are the ids: a lookup to a reference table and a person who is a contact's id. Both came out of Dataverse in the map stage.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="ParentLookup"/> and the mapping's relationships. Extension: each
/// has one half of it. Cost of doing nothing: the check of the parents and the rejection of children read a row in two ways.</para>
/// </remarks>
internal sealed class ParentKeys
{
    private readonly Dictionary<string, List<ParentLookup>> _lookups;
    private readonly Dictionary<(string Entity, string Lookup), string> _matchOn;

    public ParentKeys(ValidationContext context, TableDescriptorRegistry descriptors)
    {
        var definition = context.Definition;
        _lookups = context.Tables.ToDictionary(table => table, table =>
        {
            HashSet<string> entities = [.. definition.Entities.Where(entity => entity.Table == table).Select(entity => entity.Name)];
            HashSet<string> filled =
            [
                .. definition.Entities.Where(entity => entity.Table == table).SelectMany(entity => entity.Fields).Select(field => field.Column),
                .. definition.Relationships.Where(relationship => entities.Contains(relationship.Entity)).Select(relationship => relationship.Lookup),
            ];
            return descriptors.Find(table)!.ParentLookups.Where(lookup => !lookup.Reference && filled.Contains(lookup.Column)).ToList();
        }, StringComparer.Ordinal);
        _matchOn = definition.Relationships.Where(relationship => relationship.MatchOn is not null)
            .ToDictionary(relationship => (relationship.Entity, relationship.Lookup), relationship => relationship.MatchOn!);
    }

    /// <summary>The tables whose rows can name a parent, in load order when <paramref name="tables"/> is.</summary>
    public IEnumerable<string> TablesOf(IEnumerable<string> tables) => tables.Where(table => _lookups[table].Count > 0);

    /// <summary>The parents that <paramref name="row"/> of <paramref name="table"/> names.</summary>
    public IEnumerable<NamedParent> Of(string table, IReadOnlyDictionary<string, object?> row)
    {
        foreach (var lookup in _lookups[table])
        {
            if (TransformValues.Trimmed(row.GetValueOrDefault(lookup.Column)) is not { } value
                || (row.GetValueOrDefault(MappedRowMembers.UserKind(lookup.Column)) is string kind && kind == MappedRowMembers.ContactKind))
            {
                continue;
            }

            yield return _matchOn.TryGetValue(((string)row[MappedRowMembers.Entity]!, lookup.Column), out var column)
                ? new NamedParent(lookup, new KeyColumn(lookup.TargetTable, column), value)
                : new NamedParent(lookup, KeyColumn.SourceIdOf(lookup.TargetTable), TransformValues.Text(row[lookup.Column])!);
        }
    }
}
