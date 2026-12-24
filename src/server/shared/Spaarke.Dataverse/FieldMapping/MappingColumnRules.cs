using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>
/// The mapped source columns that may be read and copied: <see cref="Copyable"/>, or <c>null</c> when the metadata does not say
/// whether <see cref="UnknownColumn"/> is field-secured (map nothing). <see cref="Secured"/> are left out.
/// </summary>
public sealed record MappingCopyableSourceColumns(IReadOnlyList<string>? Copyable, IReadOnlyList<string> Secured, string? UnknownColumn);

/// <summary>
/// The column rules around one mapping, on data the caller read: which source columns may be copied, the engine's view of the source
/// row, the target's Money columns, and a rule's normal form. Moved from the BFF (<c>MappingColumnMetadata</c>,
/// <c>RecordCreationService</c>), which calls them. Pure.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> Existing: the same members in the BFF, which the shared mapping member cannot
/// reference. Extension: they move here unchanged. Cost of doing nothing: <see cref="FilingParentMapping"/> would need its own copies.
/// </remarks>
public static class MappingColumnRules
{
    /// <summary>
    /// The mapped source columns a system-principal mapping may read and copy (owner decision 2026-10-21, field security option 1):
    /// with no caller to mask the source against (#2188), every column the source's metadata states is field-secured is left out,
    /// and so is a column the table does not have. <see cref="MappingCopyableSourceColumns.Copyable"/> is <c>null</c> when the
    /// metadata does not say whether a mapped column is secured (fail closed).
    /// </summary>
    public static MappingCopyableSourceColumns CopyableSourceColumns(
        IReadOnlyDictionary<string, ColumnMetadata> columns, IEnumerable<string> mappedSourceColumns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(mappedSourceColumns);
        var copyable = new List<string>();
        var secured = new List<string>();
        foreach (var column in mappedSourceColumns)
        {
            if (!columns.TryGetValue(column, out var metadata))
                continue;

            if (metadata.IsSecured is not { } isSecured)
                return new MappingCopyableSourceColumns(null, secured, column);

            (isSecured ? secured : copyable).Add(column);
        }

        return new MappingCopyableSourceColumns(copyable, secured, null);
    }

    /// <summary>The engine's source: the read row's <paramref name="copyable"/> columns only, with their labels.</summary>
    public static Entity CopyableSource(Entity read, IReadOnlyCollection<string> copyable)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(copyable);
        var source = new Entity(read.LogicalName, read.Id);
        foreach (var column in copyable)
        {
            if (read.Attributes.TryGetValue(column, out var value))
                source[column] = value;
            if (read.FormattedValues.TryGetValue(column, out var label))
                source.FormattedValues[column] = label;
        }

        return source;
    }

    /// <summary>The Money columns of a table (#2124: a Default or an expression into one is written as a <see cref="Money"/>).</summary>
    public static IReadOnlySet<string> MoneyColumns(IReadOnlyDictionary<string, ColumnMetadata> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return columns.Values
            .Where(c => string.Equals(c.AttributeType, nameof(AttributeTypeCode.Money), StringComparison.OrdinalIgnoreCase))
            .Select(c => c.LogicalName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A rule with its target and its source as logical names (trimmed, lower-case): the caller's columns are logical names, so
    /// a rule spelled <c>"  SPRK_Name "</c> sees the caller's <c>sprk_name</c> as supplied (fill-only), and one aimed at a
    /// protected column is refused whatever its spelling. Task 064d: Dataverse names every column in lower case, so the
    /// source's column is found, and asked about for field security, by the same name. A copy: the profile reader's rules are
    /// never changed.
    /// </summary>
    public static FieldMappingRuleEntity NormalizedRule(FieldMappingRuleEntity rule) => new()
    {
        Id = rule.Id,
        Name = rule.Name,
        ProfileId = rule.ProfileId,
        SourceField = rule.SourceField?.Trim().ToLowerInvariant()!,
        SourceFieldType = rule.SourceFieldType,
        TargetField = rule.TargetField?.Trim().ToLowerInvariant()!,
        TargetFieldType = rule.TargetFieldType,
        MappingType = rule.MappingType,
        CompatibilityMode = rule.CompatibilityMode,
        IsRequired = rule.IsRequired,
        DefaultValue = rule.DefaultValue,
        Expression = rule.Expression,
        IsCascadingSource = rule.IsCascadingSource,
        ExecutionOrder = rule.ExecutionOrder,
        IsActive = rule.IsActive,
        SyncMode = rule.SyncMode,
    };
}
