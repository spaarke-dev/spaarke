using System.Collections.Frozen;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>
/// The columns <see cref="FilingParentMapping"/> never fills, whoever calls it: no input takes one out. For the onboarding tables
/// (<see cref="RecordInvariants"/>) it is everything their create protects from mapping, the access, regarding-pair, resolver,
/// display-copy and search-index columns, and what the app-only refusal refuses. On any other table it holds the part that depends on
/// no table, and the caller adds the table's own.
/// </summary>
/// <remarks>
/// <para><b>Two parts, so a caller's warnings stay what they are.</b> <see cref="ProtectedReason"/> are the columns the engine is told
/// are protected (it names each rule onto one in a warning); <see cref="Refusal"/> is the app-only refusal, asked per rule target after
/// the engine, as the field-mapping push asks it. An email document's record links depend on the row
/// (<see cref="EmailDocumentMappingRule"/>), so they are not here.</para>
/// <para><b>No list of its own.</b> The server-owned and the app-only answers come from the registered checks
/// (<see cref="ServerOwnedColumnsCheck"/>, <see cref="AccessColumnsCheck"/>), which only refuse; the other sets are
/// <see cref="RecordColumnSets"/>'. Pure.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>RecordCreationService.ProtectedFromMapping</c> and
/// <c>ColumnsRepairNeverMaps</c>, per caller and in the BFF. Extension: they stay, and are what Repair adds. Cost of doing nothing: each
/// caller of the shared member would have to remember the protected columns itself.</para>
/// </remarks>
internal static class MappingFloor
{
    private static readonly FrozenDictionary<string, ServerOwnedColumnsCheck> ServerOwned = ChecksOf<ServerOwnedColumnsCheck>();

    private static readonly FrozenDictionary<string, AccessColumnsCheck> AppOnly = ChecksOf<AccessColumnsCheck>();

    /// <summary>Whether a mapping rule never fills <paramref name="column"/> of <paramref name="table"/>, on any row.</summary>
    internal static bool Holds(string table, string column) =>
        ProtectedReason(table, column) is not null || Refusal(table, column) is not null;

    /// <summary>Why the engine must treat <paramref name="column"/> as protected, or <c>null</c>.</summary>
    internal static string? ProtectedReason(string table, string column)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);
        if (RecordColumnSets.SecureRootColumns.Contains(column))
            return FieldMappingReason.ValueConfersAccess;
        if (Is(column, RecordColumnSets.RegardingPairIdColumn) || Is(column, RecordColumnSets.RegardingPairTypeColumn))
            return FieldMappingReason.ValueWouldRefilePair;
        if (RecordColumnSets.DisplayCopyColumns.TryGetValue(table, out var displayCopies) && displayCopies.Contains(column))
            return FieldMappingReason.ValueIsDisplayCopy;

        return CreateTimeFieldMapping.RegardingPairAndResolverColumns.Contains(column)
               || RecordColumnSets.OwnerColumns.Contains(column)
               || RecordColumnSets.CreatorColumns.Contains(column)
               || (Is(table, "sprk_event") && Is(column, RecordColumnSets.EventSourceColumn))
               || (RecordColumnSets.R1SearchIndexedTables.Contains(table) && RecordColumnSets.SearchIndexColumns.Contains(column))
               || IsServerOwned(table, column)
            ? FieldMappingReason.NoValue
            : null;
    }

    /// <summary>The code of the app-only refusal of <paramref name="column"/>, or <c>null</c>.</summary>
    internal static string? Refusal(string table, string column)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);
        var hit = AppOnly.TryGetValue(table, out var check)
            ? check.FirstRefusal([column])
            : AppOnlyColumnRule.FirstRefusal(
                table, [column], appOnly: true, isSecureRoot: false, accessColumns: FrozenSet<string>.Empty,
                writerOnlyColumns: FrozenSet<string>.Empty);
        return hit?.Code;
    }

    /// <summary>
    /// Whether the server owns the column on the table. A BFF-owned communication column is <see cref="Refusal"/>'s, and a key in
    /// another form than its column's name (a bind key, a <c>_x_value</c> form) names no column of a mapping's target.
    /// </summary>
    private static bool IsServerOwned(string table, string column)
    {
        var hit = ServerOwned.TryGetValue(table, out var check)
            ? check.FirstRefusal(column)
            : ServerOwnedColumnRule.FirstServerOwnedColumn(table, TableColumnPolicy.None, [column], numberAllowed: false);
        return hit is { Reason: not ServerOwnedColumnReason.BffOwnedCommunication }
               && Is(ServerOwnedColumnRule.NormalizeColumn(column).Trim(), column);
    }

    private static bool Is(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static FrozenDictionary<string, TCheck> ChecksOf<TCheck>() where TCheck : class =>
        RecordInvariants.Entries
            .Where(entry => entry.Invariant is TCheck)
            .ToFrozenDictionary(entry => entry.TableLogicalName, entry => (entry.Invariant as TCheck)!, StringComparer.OrdinalIgnoreCase);
}
