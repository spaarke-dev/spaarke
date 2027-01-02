using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Reading;
using Spaarke.Dataverse.Onboarding;

namespace Spaarke.Dataverse.Bulk;

/// <summary>
/// Which columns a later pass of a load may not fill (spaarke-data-onboarding-r1 task 037): those that decide, when the row is created, who
/// owns it, which container it takes, its Access Permission or its core record. They belong in the row's first pass; a parent in the same
/// table is loaded at an earlier <see cref="BulkWriteRequest.Level"/>.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: each list below, which this reads and never copies. Extension: no one
/// of them holds the others' columns, and each has readers that must not see more. Cost of doing nothing: the mapping loader and the writer
/// would each put their own list together. What a batch's trigger policy tests is asked apart, because it differs by batch.</remarks>
public static class DeferredColumnRule
{
    /// <summary>
    /// Whether a later pass may not fill <paramref name="column"/> of <paramref name="table"/>: what the writer, the owner and the creator rules
    /// set on every table, and what files the row (<see cref="FilingColumnsOf"/>). On an IP table every column is refused but the one
    /// <see cref="IpSecondPassColumns"/> names, and a column that files the row is refused even when it is that one. A name that is not a
    /// plain lower-case logical name is refused too.
    /// </summary>
    public static bool Refuses(string table, string column)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return !ServerOwnedColumnRule.TryNormalizeWellFormedColumn(column, out var plain)
            || !string.Equals(plain, column, StringComparison.Ordinal)
            || LandingColumns.WriterOwned.Contains(column)
            || BulkRecordWriter.OwnershipColumns.Contains(column)
            || RecordColumnSets.OwnerColumns.Contains(column)
            || RecordColumnSets.CreatorColumns.Contains(column)
            || DontMonitorStamp.Names(column)
            || FilingColumnsOf(table).Contains(column, StringComparer.OrdinalIgnoreCase)
            || (RecordInvariants.IpTablesClosedToLoads.Contains(table) && !IpSecondPassColumns.Allows(table, column));
    }

    /// <summary>The first of <paramref name="columns"/> that a rule of <paramref name="policy"/> for <paramref name="table"/> tests, or null. Every
    /// rule counts, also one that stamps nothing: each decides from the row as the first pass wrote it.</summary>
    public static string? FirstTestedBy(ImportTriggerPolicy policy, string table, IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(columns);
        var known = DontMonitorStamp.TableOf(policy, table);
        return policy.Tables.TryGetValue(known, out var rules)
            ? columns.FirstOrDefault(policy.ColumnsTestedBy(known, rules.LiveWhen.Concat(rules.DontMonitorWhen)).ContainsKey)
            : null;
    }

    /// <summary>The columns that file a row of <paramref name="table"/>: every lookup that its owner, its container, its Access Permission or
    /// its core ancestor stamp follows, the stamp itself, and the regarding columns read with them.</summary>
    private static IEnumerable<string> FilingColumnsOf(string table)
    {
        IEnumerable<string> columns =
        [
            RecordColumnSets.RegardingPairIdColumn,
            RecordColumnSets.RegardingPairTypeColumn,
            .. ColumnsOf(RecordFilingLookups.ByTable.GetValueOrDefault(table)),
            .. ColumnsOf(OwnershipLookups.ByTable.GetValueOrDefault(table)),
            .. ColumnsOf(CoreAncestorTaxonomy.StampSourceColumns.GetValueOrDefault(table)),
            .. ColumnsOf(CoreAncestorTaxonomy.IntermediateRootColumns.GetValueOrDefault(table)),
            .. CoreAncestorTaxonomy.PartyRegardingColumnNames(table),
            .. RecordColumnSets.R1CoreAncestorColumns.GetValueOrDefault(table) ?? [],
            .. RecordColumnSets.R1UnsupportedRegardingLookups.GetValueOrDefault(table) ?? [],
        ];
        if (Is(table, PrivateMessageNeverFiledCheck.TableName))
        {
            columns = columns.Concat(RecordColumnSets.CommunicationFilingColumns);
        }

        if (Is(table, RecordColumnSets.DocumentTable))
        {
            // Every record link of a document, those that file nothing for its Access Permission included: the container is resolved from them.
            columns = columns.Concat(DocumentLinkFields.All.Select(link => link.LogicalName)).Append(RecordFilingLookups.DocumentCurrentVersionColumn);
        }

        return Is(table, IpRightParents.RightTable) ? columns.Concat(ColumnsOf(IpRightParents.FilingLookups)) : columns;
    }

    private static IEnumerable<string> ColumnsOf(IEnumerable<(string Column, string Target)>? lookups) =>
        (lookups ?? []).Select(lookup => lookup.Column);

    private static bool Is(string table, string other) => string.Equals(table, other, StringComparison.OrdinalIgnoreCase);
}
