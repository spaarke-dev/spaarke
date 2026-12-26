using System.Collections.Frozen;

namespace Spaarke.Dataverse.Invariants;

/// <summary>Who may supply one column on the bulk path (<see cref="RecordColumnSupply"/>).</summary>
/// <param name="FromSource">Whether the source row may name it.</param>
/// <param name="Derivations">The names (<see cref="IRowInvariant.Name"/>) of the derivations that may set it.</param>
public sealed record ColumnSuppliers(bool FromSource, FrozenSet<string> Derivations);

/// <summary>
/// Who may supply each column that decides who sees a record: the source row, a named derivation, or nobody
/// (spaarke-data-onboarding-r1 task 015 slice 4d-3; asked for by uac-r2 before any derivation of them is registered). It covers the
/// Access Permission and its record, the container id, the assigned people and firms, the filing lookups and core ancestor columns,
/// and the regarding pair, on every R1 table that has them. A column it does not name is not governed by it.
/// </summary>
/// <remarks>
/// <para><b>Enforced in two places.</b> <see cref="ColumnSupplyCheck"/> refuses a source row that names a column the source may not
/// supply. <see cref="RecordInvariantRegistry"/> refuses a value from a derivation not named here, whatever that derivation
/// declares.</para>
/// <para><b>Adds to rows 1 and 2, never loosens them.</b> A column either refuses is refused with that row's code first.
/// <c>RecordColumnSupplyTests</c> holds the table to the schema and to those rows: a column they refuse is not the source's here.</para>
/// <para><b>Known limit.</b> That test knows a governed column of the schema by its name. A new column that decides who sees a
/// record, under a name of another pattern, is not found: whoever adds one lists it here.</para>
/// </remarks>
public static class RecordColumnSupply
{
    /// <summary>The container id column, set when Spaarke provisions the record's storage.</summary>
    public const string ContainerColumn = "sprk_containerid";

    private static readonly ColumnSuppliers Nobody = new(false, FrozenSet<string>.Empty);

    private static readonly ColumnSuppliers Source = new(true, FrozenSet<string>.Empty);

    private static readonly ColumnSuppliers SourceOrStamp = new(true, Named(CoreAncestorStampCheck.InvariantName));

    /// <summary>An assigned person or firm: the source's, else what the field-mapping rules copy from the filing parent.</summary>
    private static readonly ColumnSuppliers SourceOrMapped = new(true, Named(FieldMappingFromFilingParentCheck.InvariantName));

    private static readonly ColumnSuppliers Inherited = new(false, Named(InheritedAccessPermissionCheck.InvariantName));

    /// <summary>The people and firms assigned to a matter, a project and an event alike.</summary>
    private static readonly string[] Assigned =
    [
        "sprk_assignedattorney1", "sprk_assignedattorney2", "sprk_assignedlawfirm1", "sprk_assignedlawfirm2",
        "sprk_assignedparalegal1", "sprk_assignedparalegal2", "sprk_assignedtoexternal", "sprk_assignedtointernal",
    ];

    /// <summary>Per table, then per column, both in any case.</summary>
    public static FrozenDictionary<string, FrozenDictionary<string, ColumnSuppliers>> ByTable { get; } =
        new Dictionary<string, FrozenDictionary<string, ColumnSuppliers>>(StringComparer.OrdinalIgnoreCase)
        {
            ["contact"] = Of((Nobody, [ContainerColumn])),
            ["sprk_matter"] = Of(
                (Nobody, [RecordColumnSets.AccessPermissionColumn, RecordColumnSets.DocumentAccessRecordColumn, ContainerColumn]),
                (Source, Assigned)),
            ["sprk_project"] = Of(
                (Nobody, [RecordColumnSets.AccessPermissionColumn, RecordColumnSets.DocumentAccessRecordColumn, ContainerColumn]),
                (Source, [.. Assigned, .. Pair])),
            ["sprk_event"] = Of(
                (Nobody, [ContainerColumn]),
                (Inherited, [RecordColumnSets.AccessPermissionColumn]),
                (SourceOrMapped, [.. Assigned, "sprk_assignedto", "sprk_assignedto1", "sprk_assignedto2"]),
                (Source, [.. Pair, .. FilingOnly("sprk_event")]),
                (SourceOrStamp, [.. RecordColumnSets.EventCoreAncestorColumns])),
            ["sprk_communication"] = Of(
                (Nobody, [ContainerColumn, .. FilingOnly("sprk_communication").Intersect(OwnedCommunicationColumns, StringComparer.OrdinalIgnoreCase)]),
                (Inherited, [RecordColumnSets.AccessPermissionColumn, RecordColumnSets.CommunicationAccessRecordColumn]),
                (SourceOrMapped, ["sprk_assignedtoexternal", "sprk_assignedtointernal"]),
                (Source,
                [
                    .. Pair,
                    .. FilingOnly("sprk_communication").Except(OwnedCommunicationColumns, StringComparer.OrdinalIgnoreCase),
                ]),
                (SourceOrStamp, [.. RecordColumnSets.CommunicationCoreAncestorColumns])),
            [RecordColumnSets.DocumentTable] = Of(
                (Nobody, [ContainerColumn, .. RecordColumnSets.DocumentLinkColumns, .. IpLinksNotLoaded]),
                (Inherited, [RecordColumnSets.AccessPermissionColumn, RecordColumnSets.DocumentAccessRecordColumn]),
                (SourceOrMapped, ["sprk_assignedtoexternal", "sprk_assignedtointernal"]),
                (Source,
                [
                    .. DocumentLinkFields.LogicalNames.Union(FilingOnly(RecordColumnSets.DocumentTable), StringComparer.OrdinalIgnoreCase)
                        .Except(RecordColumnSets.DocumentLinkColumns, StringComparer.OrdinalIgnoreCase)
                        .Except(IpLinksNotLoaded, StringComparer.OrdinalIgnoreCase),
                ])),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Who may supply <paramref name="column"/> of <paramref name="table"/>, or null when this table does not govern it.</summary>
    public static ColumnSuppliers? For(string table, string column)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);
        return ByTable.TryGetValue(table, out var columns) && columns.TryGetValue(column, out var suppliers) ? suppliers : null;
    }

    /// <summary>The document's links to an IP right and an IP family. Spaarke's own writers file a document under both; what a loaded
    /// document gets from one is a decision still to be made, so a load refuses them, as on an event and a communication
    /// (<see cref="RecordColumnSets.R1UnsupportedRegardingLookups"/>). Taking them out of this list opens them.</summary>
    internal static IReadOnlyList<string> IpLinksNotLoaded => ["sprk_relatedipright", "sprk_relatedipfamily"];

    /// <summary>The communication columns only Spaarke sets, its thread among them (row 1 refuses them from a source).</summary>
    private static IReadOnlySet<string> OwnedCommunicationColumns =>
        RecordColumnSets.BffOwnedCommunicationColumns["sprk_communication"];

    private static string[] Pair => [RecordColumnSets.RegardingPairTypeColumn, RecordColumnSets.RegardingPairIdColumn];

    /// <summary>The filing lookups of <paramref name="table"/> that are not core ancestor columns, without those a load does not take
    /// (<see cref="RecordColumnSets.R1UnsupportedRegardingLookups"/>): the stamp rule refuses a row that holds one.</summary>
    private static IEnumerable<string> FilingOnly(string table) =>
        RecordFilingLookups.ByTable[table].Select(l => l.Column).Where(column =>
            !(RecordColumnSets.R1CoreAncestorColumns.TryGetValue(table, out var core) && core.Contains(column))
            && !(RecordColumnSets.R1UnsupportedRegardingLookups.TryGetValue(table, out var unsupported) && unsupported.Contains(column)));

    private static FrozenSet<string> Named(string name) => new[] { name }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>One table's rows. A column listed twice throws, so no column has two answers.</summary>
    private static FrozenDictionary<string, ColumnSuppliers> Of(params (ColumnSuppliers Who, string[] Columns)[] rows)
    {
        var table = new Dictionary<string, ColumnSuppliers>(StringComparer.OrdinalIgnoreCase);
        foreach (var (who, columns) in rows)
        {
            foreach (var column in columns)
            {
                table.Add(column, who);
            }
        }

        return table.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The source half of <see cref="RecordColumnSupply"/> on the bulk path: a row whose source names a column the source may not supply
/// is refused. It judges the columns rows 1 and 2 judge (<see cref="ServerOwnedColumnsCheck.JudgedColumnsOf"/>), so a value a
/// derivation filled is never taken for the source's.
/// </summary>
/// <remarks>
/// <para><b>Stated difference from the BFF.</b> On an event the BFF replaces a supplied Access Permission with the inherited one; a
/// load refuses it, equal or not.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: rows 1 and 2, whose sets are the BFF's own and do not hold these
/// columns on every table. Extension: adding them there would change what the BFF accepts. Cost of doing nothing: a source file
/// could set an event's Access Permission, or point a record at another record's container.</para>
/// </remarks>
public sealed class ColumnSupplyCheck : IRowCheck
{
    /// <summary>The invariant's name.</summary>
    public const string InvariantName = "ColumnSupply";

    /// <summary>Its position among a table's checks: after row 2 (<see cref="AccessColumnsCheck.Order"/>), so rows 1 and 2 keep
    /// their codes.</summary>
    public const int Order = 215;

    /// <summary>The source names a column only Spaarke fills.</summary>
    public const string NotFromSourceCode = "invariant.column_supply.not_from_source";

    /// <summary>A derivation proposed a column it is not named for (<see cref="RecordInvariantRegistry"/>).</summary>
    public const string NotFromDerivationCode = "invariant.column_supply.not_from_derivation";

    private readonly string _table;

    /// <summary>The check for <paramref name="table"/>, a key of <see cref="RecordColumnSupply.ByTable"/>.</summary>
    /// <exception cref="ArgumentException">The supply table has no entry for it.</exception>
    public ColumnSupplyCheck(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        if (!RecordColumnSupply.ByTable.ContainsKey(table))
        {
            throw new ArgumentException($"'{table}' has no column-supply entry.", nameof(table));
        }

        _table = table;
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        var judged = row.JudgedColumns ?? ServerOwnedColumnsCheck.JudgedColumnsOf(row);
        var refused = judged
            .Select(ServerOwnedColumnRule.NormalizeColumn)
            .Select(column => column.Trim())
            .Order(StringComparer.Ordinal)
            .FirstOrDefault(column => RecordColumnSupply.For(_table, column) is { FromSource: false });
        return refused is null
            ? CheckResult.Accept
            : CheckResult.Reject(NotFromSourceCode, refused,
                _table.Equals(RecordColumnSets.DocumentTable, StringComparison.OrdinalIgnoreCase)
                && RecordColumnSupply.IpLinksNotLoaded.Contains(refused, StringComparer.OrdinalIgnoreCase)
                    ? $"A load does not take a link to an IP right or an IP family, so who may see "
                      + $"this document could not be told. Load it without '{refused}'."
                    : $"Column '{refused}' of a {_table} is not taken from a source row; {RefusedColumnAdvice.For(_table, refused, row)}.",
                isLasting: true);
    }
}
