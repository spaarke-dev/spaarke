using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 1, "server-owned columns are never named by the payload" (spaarke-data-onboarding-r1 task 015 step 4a;
/// contract <c>notes/invariant-registry-contract.md</c> §4 row 1), as ONE pure function that both write paths call: the BFF's
/// single-record create (<c>RecordCreationService.CallerBlockedColumnRefusal</c>, step 2) and the onboarding bulk path
/// (<see cref="ServerOwnedColumnsCheck"/>, through <see cref="RecordInvariantRegistry"/>).
/// </summary>
/// <remarks>
/// <para><b>The BFF's order and comparisons, unchanged.</b> <see cref="FirstServerOwnedColumn"/> asks, in this order: the
/// table's own server-owned columns or its autonumber column; then <see cref="RecordColumnSets.CommonServerOwnedColumns"/> or
/// the creator person column; then the BFF-owned communication columns
/// (<see cref="RecordColumnSets.BffOwnedCommunicationColumns"/>), except a column the server set itself; then the table's
/// writer-only columns. The first two match the payload key as given (any case); the last two match its normalised logical
/// name (<see cref="NormalizeColumn"/>). Each answers the first payload key that matches, in payload order.</para>
/// <para><b>The one stated difference is a parameter.</b> The bulk path keeps legacy record numbers (Q-F3, owner 2026-12-10),
/// so it passes <c>numberAllowed: true</c>; the BFF passes <c>false</c> and refuses the autonumber column. Nothing else
/// differs between the paths.</para>
/// <para><b>Reason codes (contract §2.5 parity).</b> Both paths refuse with the same code: <see cref="BlockedColumnCode"/>, and
/// <see cref="WriterOnlyColumnCode"/> for a writer-only column. The BFF's constants
/// (<c>RecordCreationRefusal.BlockedColumnCode</c>, <c>RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode</c>) stay where
/// they are; a BFF test pins them equal to these.</para>
/// <para><b>One implementation of three helpers.</b> <see cref="NormalizeColumn"/>, <see cref="NamesCreatorPersonColumn"/> and
/// <see cref="BffOwnedCommunicationColumnIn"/> live here because this library cannot be referenced the other way round. uac-r2's
/// originals (<c>SecureRootInheritance.NormalizeColumn</c>, <c>RecordCreatorPerson.NamesColumn</c>,
/// <c>InheritedAccessPermission.BffOwnedCommunicationColumnIn</c>) keep their signatures and delegate here, so there is one
/// body of each. BFF tests still pin each original over every key form.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>RecordCreationService.CallerBlockedColumnRefusal</c>, the
/// BFF's step 2, which the onboarding job cannot reach. Extension: <c>Spaarke.Dataverse</c> cannot reference the BFF, so the
/// decision moves here and the BFF method becomes its first caller; it keeps its signature, messages and codes. Cost of doing
/// nothing: the bulk path would need a second copy of the rule (contract §1, WP-1), and the two copies would drift.</para>
/// </remarks>
public static class ServerOwnedColumnRule
{
    /// <summary>
    /// The refusal code for a payload naming a server-owned column (every reason but <see cref="ServerOwnedColumnReason.WriterOnly"/>).
    /// Equal to the BFF's <c>RecordCreationRefusal.BlockedColumnCode</c> (contract §2.5: the same code on both paths).
    /// </summary>
    public const string BlockedColumnCode = "record_creation.blocked_column";

    /// <summary>
    /// The refusal code for a payload naming a writer-only column (<see cref="ServerOwnedColumnReason.WriterOnly"/>). Equal to the
    /// BFF's <c>RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode</c>.
    /// </summary>
    public const string WriterOnlyColumnCode = "record_update.changed_only_by_its_writer.column";

    /// <summary>The read form of the creator person lookup (<c>_sprk_createdbyperson_value</c>).</summary>
    private const string CreatorPersonValueColumn = "_" + RecordCreatorPersonColumn.LogicalName + "_value";

    /// <summary>
    /// The first server-owned column that <paramref name="columns"/> names on <paramref name="table"/>, with why it is
    /// server-owned, or <see langword="null"/> when the payload names none. Pure: it reads nothing.
    /// </summary>
    /// <param name="table">The table the payload targets (matched trimmed and in any case for the communication columns).</param>
    /// <param name="policy">The table's column policy.</param>
    /// <param name="columns">The payload's keys, in payload order, in any form a writer sends.</param>
    /// <param name="numberAllowed">True when the payload may name the table's autonumber column (the bulk path, Q-F3); false on
    /// the BFF.</param>
    /// <param name="serverSet">Columns the server set on the payload itself (the BFF's "for" person); they are not refused as
    /// BFF-owned communication columns. Matched on the normalised key.</param>
    public static ServerOwnedColumnHit? FirstServerOwnedColumn(
        string? table,
        TableColumnPolicy policy,
        IEnumerable<string> columns,
        bool numberAllowed,
        IReadOnlySet<string>? serverSet = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(columns);

        var named = columns as IReadOnlyCollection<string> ?? columns.ToList();

        if (named.FirstOrDefault(c => policy.TableOwnedColumns.Contains(c)
                                      || (!numberAllowed && NamesAutonumberColumn(policy.AutonumberColumn, c))) is { } tableColumn)
        {
            return new ServerOwnedColumnHit(tableColumn, policy.TableOwnedColumns.Contains(tableColumn)
                ? ServerOwnedColumnReason.TableOwned
                : ServerOwnedColumnReason.Number);
        }

        if (named.FirstOrDefault(c => RecordColumnSets.CommonServerOwnedColumns.Contains(c) || NamesCreatorPersonColumn(c))
            is { } serverColumn)
        {
            return new ServerOwnedColumnHit(serverColumn, RecordColumnSets.CommonServerOwnedColumns.Contains(serverColumn)
                ? ServerOwnedColumnReason.Common
                : ServerOwnedColumnReason.CreatorPerson);
        }

        if (BffOwnedCommunicationColumnIn(table, named.Where(c => serverSet?.Contains(NormalizeColumn(c).Trim()) != true))
            is { } bffColumn)
        {
            return new ServerOwnedColumnHit(bffColumn, ServerOwnedColumnReason.BffOwnedCommunication);
        }

        if (policy.WriterOnlyColumns.Count > 0
            && named.Select(c => NormalizeColumn(c).Trim()).FirstOrDefault(policy.WriterOnlyColumns.Contains) is { } writerOnly)
        {
            return new ServerOwnedColumnHit(writerOnly, ServerOwnedColumnReason.WriterOnly);
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="column"/> is the table's autonumber column <paramref name="autonumberColumn"/> (any case, as
    /// given). False when the table has none.
    /// </summary>
    public static bool NamesAutonumberColumn(string? autonumberColumn, string column) =>
        autonumberColumn is { } number && string.Equals(column, number, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="key"/> names the creator person column or its read form: trimmed, any case,
    /// <c>sprk_createdbyperson</c>, <c>_sprk_createdbyperson_value</c> or <c>sprk_createdbyperson@…</c>. The shared copy of the
    /// BFF's <c>RecordCreatorPerson.NamesColumn</c>.
    /// </summary>
    public static bool NamesCreatorPersonColumn(string? key)
    {
        var trimmed = key?.Trim();
        return string.Equals(trimmed, RecordCreatorPersonColumn.LogicalName, StringComparison.OrdinalIgnoreCase)
               || string.Equals(trimmed, CreatorPersonValueColumn, StringComparison.OrdinalIgnoreCase)
               || (trimmed?.StartsWith(RecordCreatorPersonColumn.LogicalName + "@", StringComparison.OrdinalIgnoreCase) ?? false);
    }

    /// <summary>
    /// The first BFF-owned communication column of <paramref name="table"/> (<see cref="RecordColumnSets.BffOwnedCommunicationColumns"/>)
    /// that <paramref name="keys"/> names, normalised, or <see langword="null"/>. The table is matched trimmed and in any case. The
    /// shared copy of the BFF's <c>InheritedAccessPermission.BffOwnedCommunicationColumnIn</c>.
    /// </summary>
    public static string? BffOwnedCommunicationColumnIn(string? table, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (table is null || !RecordColumnSets.BffOwnedCommunicationColumns.TryGetValue(table.Trim(), out var owned))
        {
            return null;
        }

        return keys.Select(k => NormalizeColumn(k).Trim()).FirstOrDefault(owned.Contains);
    }

    /// <summary>
    /// A write key's logical column: <c>sprk_RegardingMatter@odata.bind</c> → <c>sprk_regardingmatter</c>,
    /// <c>_sprk_regardingmatter_value</c> → <c>sprk_regardingmatter</c>, any case → lower. The shared copy of the BFF's
    /// <c>SecureRootInheritance.NormalizeColumn</c>.
    /// </summary>
    public static string NormalizeColumn(string key)
    {
        var name = (key ?? string.Empty).Trim();
        var at = name.IndexOf('@');
        if (at >= 0)
        {
            name = name[..at];
        }

        // A key of exactly "_value" has no column inside it.
        if (name.Length > "_value".Length && name.StartsWith('_') && name.EndsWith("_value", StringComparison.OrdinalIgnoreCase))
        {
            name = name[1..^"_value".Length];
        }

        return name.ToLowerInvariant();
    }

    /// <summary>The one write-key suffix <see cref="TryNormalizeWellFormedColumn"/> accepts (matched in any case).</summary>
    public const string ODataBindSuffix = "@odata.bind";

    /// <summary>
    /// Data-onboarding task 015 slice 4b commit 3 (uac-r2): whether <paramref name="key"/> is a WELL-FORMED write key and, when it
    /// is, its logical column, exactly as <see cref="NormalizeColumn"/> maps it. Well-formed is one of three forms, nothing else:
    /// a plain logical name (<see cref="DataverseIdentifier.IsColumnName"/>: <c>^[A-Za-z_][A-Za-z0-9_]*$</c>, ASCII), that name
    /// followed by exactly <see cref="ODataBindSuffix"/> (any case; every BFF writer sends it in lower case), or the read form
    /// <c>_{column}_value</c> (a plain name too). Malformed (false): null or empty; any whitespace, leading, trailing or inner
    /// (<c>"x @odata.bind"</c> included); any non-ASCII character (a fullwidth <c>＠</c>, a non-breaking space); any other
    /// <c>@</c> suffix (<c>@odata.type</c>, <c>@OData.Community.Display.V1.FormattedValue</c>); and a key with no column in it
    /// (a bare <c>_value</c>, or <c>__value</c>, which <see cref="NormalizeColumn"/> maps to the empty name). Pure.
    /// </summary>
    public static bool TryNormalizeWellFormedColumn(string? key, [NotNullWhen(true)] out string? column)
    {
        column = null;
        if (key is null)
        {
            return false;
        }

        var name = key.EndsWith(ODataBindSuffix, StringComparison.OrdinalIgnoreCase) ? key[..^ODataBindSuffix.Length] : key;
        if (!DataverseIdentifier.IsColumnName(name))
        {
            return false;
        }

        var normalized = NormalizeColumn(key);
        if (normalized.Length == 0 || string.Equals(normalized, "_value", StringComparison.Ordinal))
        {
            return false;
        }

        column = normalized;
        return true;
    }
}

/// <summary>
/// One table's server-owned column policy (contract row 1): the columns of THIS table a payload may not name, its platform
/// autonumber column, and the columns only the table's typed writer sets. The policies of the R1 tables are
/// <see cref="RecordColumnSets.R1TableColumnPolicies"/>; the BFF builds one from its <c>RecordTableRule</c>.
/// </summary>
/// <remarks>
/// Immutable (uac-r2 condition iv): each set is held as a <see cref="FrozenSet{T}"/>. A frozen set is kept as passed; a
/// <see cref="HashSet{T}"/> or <see cref="System.Collections.Immutable.ImmutableHashSet{T}"/> is copied into one with ITS OWN
/// comparer, so membership answers exactly as the set passed in did. Any other set is refused: its comparer cannot be read, and
/// a copy in a guessed comparer could answer differently.
/// </remarks>
public sealed record TableColumnPolicy
{
    /// <param name="tableOwnedColumns">The table's own server-owned columns, beyond
    /// <see cref="RecordColumnSets.CommonServerOwnedColumns"/>; matched as given, in the set's comparer.</param>
    /// <param name="autonumberColumn">The column the platform autonumber fills; null when the table has none.</param>
    /// <param name="writerOnlyColumns">The columns only the table's typed writer sets; matched on the normalised key.</param>
    /// <exception cref="ArgumentException">A set is neither frozen, a hash set nor an immutable hash set.</exception>
    public TableColumnPolicy(
        IReadOnlySet<string> tableOwnedColumns, string? autonumberColumn, IReadOnlySet<string> writerOnlyColumns)
    {
        TableOwnedColumns = Freeze(tableOwnedColumns, nameof(tableOwnedColumns));
        AutonumberColumn = autonumberColumn;
        WriterOnlyColumns = Freeze(writerOnlyColumns, nameof(writerOnlyColumns));
    }

    /// <summary>A table with no server-owned columns of its own, no autonumber and no writer-only columns.</summary>
    public static TableColumnPolicy None { get; } =
        new(FrozenSet<string>.Empty, null, FrozenSet<string>.Empty);

    /// <summary>The table's own server-owned columns (the BFF's <c>RecordTableRule.TableServerOwnedColumns</c>).</summary>
    public FrozenSet<string> TableOwnedColumns { get; }

    /// <summary>The platform autonumber column (the BFF's <c>RecordTableRule.AutonumberColumn</c>); null when none.</summary>
    public string? AutonumberColumn { get; }

    /// <summary>The writer-only columns (the BFF's <c>RecordTableRule.WriterOnlyColumns</c>).</summary>
    public FrozenSet<string> WriterOnlyColumns { get; }

    private static FrozenSet<string> Freeze(IReadOnlySet<string> columns, string parameter) =>
        columns switch
        {
            null => throw new ArgumentNullException(parameter),
            FrozenSet<string> frozen => frozen,
            HashSet<string> hash => hash.ToFrozenSet(hash.Comparer),
            System.Collections.Immutable.ImmutableHashSet<string> immutable => immutable.ToFrozenSet(immutable.KeyComparer),
            _ => throw new ArgumentException(
                $"Pass a FrozenSet, HashSet or ImmutableHashSet, so the copy keeps the set's comparer (got {columns.GetType().Name}).",
                parameter),
        };
}

/// <summary>Why a column is server-owned (<see cref="ServerOwnedColumnRule.FirstServerOwnedColumn"/>).</summary>
public enum ServerOwnedColumnReason
{
    /// <summary>One of the table's own server-owned columns (<see cref="TableColumnPolicy.TableOwnedColumns"/>).</summary>
    TableOwned,

    /// <summary>The table's autonumber column, when the path does not allow it.</summary>
    Number,

    /// <summary>A column the server owns on every table (<see cref="RecordColumnSets.CommonServerOwnedColumns"/>).</summary>
    Common,

    /// <summary>The creator person column, in any form (<see cref="ServerOwnedColumnRule.NamesCreatorPersonColumn"/>).</summary>
    CreatorPerson,

    /// <summary>A BFF-owned communication column (<see cref="RecordColumnSets.BffOwnedCommunicationColumns"/>).</summary>
    BffOwnedCommunication,

    /// <summary>A column only the table's typed writer sets (<see cref="TableColumnPolicy.WriterOnlyColumns"/>).</summary>
    WriterOnly,
}

/// <summary>The first server-owned column a payload names, and why.</summary>
/// <param name="Column">The column: the payload key as given for <see cref="ServerOwnedColumnReason.TableOwned"/>,
/// <see cref="ServerOwnedColumnReason.Number"/>, <see cref="ServerOwnedColumnReason.Common"/> and
/// <see cref="ServerOwnedColumnReason.CreatorPerson"/>; the normalised logical name otherwise.</param>
/// <param name="Reason">Why it is server-owned.</param>
public sealed record ServerOwnedColumnHit(string Column, ServerOwnedColumnReason Reason)
{
    /// <summary>The refusal code both paths use for this hit (contract §2.5).</summary>
    public string Code => Reason == ServerOwnedColumnReason.WriterOnly
        ? ServerOwnedColumnRule.WriterOnlyColumnCode
        : ServerOwnedColumnRule.BlockedColumnCode;
}
