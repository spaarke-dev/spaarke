using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// What a loader is told to do about a column a source row may not name (<see cref="ServerOwnedColumnsCheck"/>,
/// <see cref="AccessColumnsCheck"/>, <see cref="ColumnSupplyCheck"/>). Usually: omit it. Where the value says that fewer people may
/// see the record, omitting it would load the record for more people than the source meant, so the row stays out (uac-r2 ruling,
/// 2026-12-23).
/// </summary>
internal static class RefusedColumnAdvice
{
    private const string Omit = "omit it from the source row";

    /// <summary>The advice for <paramref name="column"/> (a logical name) of <paramref name="table"/>. It holds no row value.</summary>
    internal static string For(string table, string column, InvariantRow row)
    {
        // Asked of the whole row: whichever column is refused first, a private message stays out.
        if (PrivateContextReference.IsPrivate(row.Row))
            return "this row is a private message, which a load cannot carry; leave this row out of the file";

        if (string.Equals(column, RecordColumnSets.AccessPermissionColumn, StringComparison.OrdinalIgnoreCase))
        {
            return RecordFilingLookups.ByTable.ContainsKey(table)
                ? "omit it: the row takes the level of the records it is filed under"
                : "without it the record is Standard; leave this row out of the file if it must be stricter, else omit the column";
        }

        var says = string.Equals(column, "sprk_isinternalonly", StringComparison.OrdinalIgnoreCase)
            ? "internal"
            : string.Equals(column, "sprk_issecure", StringComparison.OrdinalIgnoreCase) ? "Secure" : null;
        return says is not null && IsSet(row, column)
            ? $"it says this record is {says}, which a load cannot carry; leave this row out of the file"
            : Omit;
    }

    /// <summary>Whether the row holds a value for the column other than an explicit no.</summary>
    private static bool IsSet(InvariantRow row, string column) =>
        row.Row.Attributes.TryGetValue(column, out var value) && RowSupply.IsSupplied(value) && value is not false;
}
