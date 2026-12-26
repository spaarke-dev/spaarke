using System.Text.Json.Serialization;

namespace Sprk.Onboarding.Job.Mapping.Versioning;

/// <summary>What happened to one entry between two versions.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MappingChangeKind>))]
public enum MappingChangeKind
{
    Added,
    Removed,
    Changed,
}

/// <summary>One entry that two versions do not share: a field rule, a code-list value, a quality rule, a setting.</summary>
/// <param name="Kind">Added, removed or changed.</param>
/// <param name="Path">Where it stands, for example <c>entities.matters.fields.sprk_mattername</c>.</param>
/// <param name="OldValue">What the older version says, or null when it has no such entry.</param>
/// <param name="NewValue">What the newer version says, or null when it has no such entry.</param>
/// <remarks>Path and values may hold customer values: a change goes to staging or an operator's screen, never into a log.</remarks>
public sealed record MappingChange(MappingChangeKind Kind, string Path, string? OldValue, string? NewValue)
{
    /// <summary>The change as one line for a reader.</summary>
    public override string ToString() => Kind switch
    {
        MappingChangeKind.Added => $"+ {Path}: {NewValue}",
        MappingChangeKind.Removed => $"- {Path}: {OldValue}",
        _ => $"~ {Path}: {OldValue} -> {NewValue}",
    };
}

/// <summary>
/// The difference between two versions of a mapping (spec FR-06), by what they say: comments, white space and the order of keys give no
/// change. The changes stand in ordinal path order.
/// </summary>
public static class MappingDiff
{
    /// <summary>What <paramref name="newer"/> changes in <paramref name="older"/>.</summary>
    public static IReadOnlyList<MappingChange> Between(MappingVersion older, MappingVersion newer)
    {
        ArgumentNullException.ThrowIfNull(older);
        ArgumentNullException.ThrowIfNull(newer);
        return Between(older.Content, newer.Content);
    }

    internal static IReadOnlyList<MappingChange> Between(IReadOnlyDictionary<string, string> older, IReadOnlyDictionary<string, string> newer) =>
        [.. older.Keys.Union(newer.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(path => (Path: path, Old: older.GetValueOrDefault(path), New: newer.GetValueOrDefault(path)))
            .Where(entry => !string.Equals(entry.Old, entry.New, StringComparison.Ordinal))
            .Select(entry => new MappingChange(
                entry.Old is null ? MappingChangeKind.Added : entry.New is null ? MappingChangeKind.Removed : MappingChangeKind.Changed,
                entry.Path, entry.Old, entry.New))];
}
