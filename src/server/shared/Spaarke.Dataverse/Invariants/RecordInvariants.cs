using System.Collections.Frozen;
using System.Collections.Immutable;
using Spaarke.Dataverse.Ip;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The registered invariants of the onboarding R1 tables (spaarke-data-onboarding-r1 task 015, contract §2.4): the entries
/// <see cref="RecordInvariantRegistry"/> runs for the bulk path. Step 4a registers contract row 1
/// (<see cref="ServerOwnedColumnsCheck"/>) for each table in <see cref="RecordColumnSets.R1TableColumnPolicies"/> (six tables;
/// <c>sprk_organization</c> waits for its <c>RecordTableRule</c>, Q-F5); slice 4b registers contract row 2
/// (<see cref="AccessColumnsCheck"/>) for the same tables, after row 1; slice 4c registers contract row 9
/// (<see cref="SearchIndexColumnsCheck"/>) for <see cref="RecordColumnSets.R1SearchIndexedTables"/> and contract row 10
/// (<see cref="RecordNumberCheck"/>) for the tables in <see cref="RecordColumnSets.R1RecordNumberPrefixes"/>, after row 2; slice
/// 4d-1 registers contract row NEW-7 (<see cref="TypeOnlyRegardingPairCheck"/>) for
/// <see cref="RecordColumnSets.R1RegardingPairTables"/> and contract row NEW-8 (<see cref="RegardingRecordUrlCheck"/>) for
/// <see cref="RecordColumnSets.R1RegardingRecordUrlTables"/>, after row 10; slice 4d-2 registers contract row 4
/// (<see cref="CoreAncestorStampDerivation"/> and <see cref="CoreAncestorStampCheck"/>) for
/// <see cref="RecordColumnSets.R1CoreAncestorColumns"/>, after row NEW-8, and the private message rule
/// (<see cref="PrivateMessageNeverFiledCheck"/>) for the communication; slice 4d-3 registers the column-supply check
/// (<see cref="ColumnSupplyCheck"/>) for every table, after row 2, and contract row 7 (<see cref="InheritedAccessPermissionDerivation"/>
/// and <see cref="InheritedAccessPermissionCheck"/>) for the tables in <see cref="RecordFilingLookups"/>, after the private message rule, and the email
/// document rule (<see cref="EmailDocumentLinkCheck"/>) for the document, before row 1; slice 4e registers the owner and Secure rules
/// (contract rows 5, 6 and 15, and NEW-5 for the project): <see cref="ParentByIdCheck"/>, <see cref="UnchangedSinceLoadCheck"/>,
/// <see cref="FilingNotMovedCheck"/>, <see cref="SecureSinglePathCheck"/>, <see cref="ProjectPairCheck"/>,
/// <see cref="OwnerCheck"/> and <see cref="OwnerScopeCheck"/>; slice 4d-4 registers contract row 3
/// (<see cref="FieldMappingFromFilingParentDerivation"/> and <see cref="FieldMappingFromFilingParentCheck"/>) for the tables in
/// <see cref="RecordFilingLookups"/>, last; later slices add their rows here.
/// </summary>
/// <remarks>
/// The BFF does not register these: its single path calls each extracted pure function itself (row 1:
/// <c>RecordCreationService.CallerBlockedColumnRefusal</c> calls <see cref="ServerOwnedColumnRule.FirstServerOwnedColumn"/>).
/// No DI registration yet (ADR-010): nothing on master consumes the registry. The onboarding job host registers
/// <c>new RecordInvariantRegistry(RecordInvariants.Entries, loaders)</c> when it lands with the onboarding branch.
/// </remarks>
public static class RecordInvariants
{
    /// <summary>
    /// The tables no load may write yet: their contract rows are not all registered (row 11), and the owner answers and the mapping
    /// facts have no loader yet. The registry answers <see cref="RecordTableAdmission.RulesIncomplete"/> for them. A table
    /// leaves the set with its last required row, and none before slice 4d-4 (uac-r2, 2026-12-23).
    /// </summary>
    public static FrozenSet<string> ClosedToLoads { get; } =
        RecordColumnSets.R1TableColumnPolicies.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The IP module's tables, which no load may write either, whatever entries a registry is built from (uac-r2, 2026-12-25). They open
    /// with slice 4f, which registers their rules for a load. Until then the bulk path does not know their import batch column
    /// (<c>sprk_importbatchid</c>, where every other landing table has <c>sprk_importbatch</c>). Every table with an IP rule and every
    /// table that carries the IP landing columns: one of those has no entry yet (<c>sprk_ipinventor</c>), and a first one may come from
    /// elsewhere.
    /// </summary>
    public static FrozenSet<string> IpTablesClosedToLoads { get; } =
        IpInvariants.Entries.Select(entry => entry.TableLogicalName).Concat(IpLanding.Tables).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The tables whose stored records a load never updates because a row matches them (<c>againstDataverse: update</c> of a mapping): a
    /// captured message is the record of what was sent. <c>skip</c> and a question to a person stay possible, for both leave the record as it is.
    /// </summary>
    public static FrozenSet<string> NeverUpdatedByAMatch { get; } =
        new[] { PrivateMessageNeverFiledCheck.TableName }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every entry: per R1 table, in ordinal table order, the email document check (the document only), the row-1 check, the owner rules' first three checks (205, 207, 209, where the table has them), the row-2 check, the column-supply check, then (where
    /// the table has them) the row-9, row-10, row-NEW-7 and row-NEW-8 checks, the row-4 derivation and check, the private message
    /// check, the Secure check, the project's pair check, the row-7 derivation and check, the row-3 derivation, the owner and owner-scope checks, and the row-3 check, in their
    /// order (190, 200, 205, 207, 209, 210, 215, 220, 230, 240, 250, 260, 260, 270, 275, 276, 280, 280, 290, 300, 310, 320). Immutable (uac-r2 condition iv):
    /// an <see cref="ImmutableArray{T}"/>, so no caller can cast it back to a list and add, remove or replace an entry.
    /// </summary>
    public static IReadOnlyList<InvariantEntry> Entries { get; } =
        RecordColumnSets.R1TableColumnPolicies
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .SelectMany(pair => EntriesOf(pair.Key, pair.Value))
            .ToImmutableArray();

    /// <summary>One table's entries, in order: the email document rule on the document; rows 1 and 2 and the column supply always; row 9 on a search-indexed table; row 10 on a number table; row
    /// NEW-7 on a regarding-pair table; row NEW-8 on a table the record URL rule applies to; row 4 on a stamped table; the private
    /// message rule on the communication; row 7 on a table that inherits its Access Permission; the owner rules always, their
    /// filing checks on a table with ownership lookups, and the project's own on the project; row 3 on a table that is filed. A matter
    /// and a project have no filing parent on this path, so nothing is mapped into them.</summary>
    private static IEnumerable<InvariantEntry> EntriesOf(string table, TableColumnPolicy policy)
    {
        if (string.Equals(table, RecordColumnSets.DocumentTable, StringComparison.OrdinalIgnoreCase))
        {
            yield return new InvariantEntry(table, EmailDocumentLinkCheck.Order, new EmailDocumentLinkCheck());
        }

        yield return new InvariantEntry(table, ServerOwnedColumnsCheck.Order, new ServerOwnedColumnsCheck(table, policy));
        var isFiled = OwnershipLookups.ByTable[table].Count > 0;
        if (isFiled)
        {
            yield return new InvariantEntry(table, ParentByIdCheck.Order, new ParentByIdCheck(table));
        }

        yield return new InvariantEntry(table, UnchangedSinceLoadCheck.Order, new UnchangedSinceLoadCheck());
        if (isFiled)
        {
            yield return new InvariantEntry(table, FilingNotMovedCheck.Order, new FilingNotMovedCheck(table));
        }

        yield return new InvariantEntry(table, AccessColumnsCheck.Order, new AccessColumnsCheck(table, policy));
        yield return new InvariantEntry(table, ColumnSupplyCheck.Order, new ColumnSupplyCheck(table));
        if (RecordColumnSets.R1SearchIndexedTables.Contains(table))
        {
            yield return new InvariantEntry(table, SearchIndexColumnsCheck.Order, new SearchIndexColumnsCheck(table));
        }

        if (RecordColumnSets.R1RecordNumberPrefixes.ContainsKey(table))
        {
            yield return new InvariantEntry(table, RecordNumberCheck.Order, new RecordNumberCheck(table, policy));
        }

        if (RecordColumnSets.R1RegardingPairTables.Contains(table))
        {
            yield return new InvariantEntry(table, TypeOnlyRegardingPairCheck.Order, new TypeOnlyRegardingPairCheck(table));
        }

        if (RecordColumnSets.R1RegardingRecordUrlTables.Contains(table))
        {
            yield return new InvariantEntry(table, RegardingRecordUrlCheck.Order, new RegardingRecordUrlCheck(table));
        }

        if (RecordColumnSets.R1CoreAncestorColumns.ContainsKey(table))
        {
            yield return new InvariantEntry(table, CoreAncestorStampDerivation.Order, new CoreAncestorStampDerivation(table));
            yield return new InvariantEntry(table, CoreAncestorStampCheck.Order, new CoreAncestorStampCheck(table));
        }

        if (string.Equals(table, PrivateMessageNeverFiledCheck.TableName, StringComparison.OrdinalIgnoreCase))
        {
            yield return new InvariantEntry(table, PrivateMessageNeverFiledCheck.Order, new PrivateMessageNeverFiledCheck());
        }

        yield return new InvariantEntry(table, SecureSinglePathCheck.Order, new SecureSinglePathCheck(table));
        if (string.Equals(table, ProjectPairCheck.TableName, StringComparison.OrdinalIgnoreCase))
        {
            yield return new InvariantEntry(table, ProjectPairCheck.Order, new ProjectPairCheck());
        }

        if (RecordFilingLookups.ByTable.ContainsKey(table))
        {
            yield return new InvariantEntry(
                table, InheritedAccessPermissionDerivation.Order, new InheritedAccessPermissionDerivation(table));
            yield return new InvariantEntry(table, InheritedAccessPermissionCheck.Order, new InheritedAccessPermissionCheck(table));
            yield return new InvariantEntry(
                table, FieldMappingFromFilingParentDerivation.Order, new FieldMappingFromFilingParentDerivation(table));
        }

        yield return new InvariantEntry(table, OwnerCheck.Order, new OwnerCheck(table));
        yield return new InvariantEntry(table, OwnerScopeCheck.Order, new OwnerScopeCheck(table));
        if (RecordFilingLookups.ByTable.ContainsKey(table))
        {
            yield return new InvariantEntry(
                table, FieldMappingFromFilingParentCheck.Order, new FieldMappingFromFilingParentCheck(table));
        }
    }
}
