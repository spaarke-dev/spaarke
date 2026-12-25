using System.Collections.Frozen;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.FieldMapping;

namespace Spaarke.Dataverse.Invariants;

/// <summary>What a load knows of the record a row's values are mapped from (<see cref="MappingParent"/>).</summary>
public enum MappingParentState
{
    /// <summary>It could not be told: the record could not be read. The default.</summary>
    Undetermined,

    /// <summary>The record was read.</summary>
    Found,
}

/// <summary>
/// One filing parent as read for field mapping (contract row 3, invariant I-3; spaarke-data-onboarding-r1 task 015 slice 4d-4): the
/// mapped columns with their labels, its owner, secure flag and Access Permission, and the version they were read from. The value of
/// the <see cref="Fact"/> an onboarding load asks for.
/// </summary>
/// <remarks>
/// <para><b>What a loader must prove.</b></para>
/// <list type="number">
/// <item>Every key gets an entry. A read that failed is <see cref="Undetermined"/>. A record that does not exist gets none.</item>
/// <item>The row holds every column the target's rules may copy (<see cref="FilingParentMapping.PlanSource"/>), with the label of every
/// choice and the name of every lookup, and <c>ownerid</c>; also <see cref="RecordColumnSets.SecureFlagColumn"/> when the table is a
/// secure root, and <see cref="RecordColumnSets.AccessPermissionColumn"/> when it has the column. A rule that writes a choice or a lookup
/// as text is undecided without its label or name.</item>
/// <item><c>readableColumns</c> names a column only when the read asked for it AND the reading identity is proven able to read it. A
/// field-secured column it may not read comes back absent, as an empty one does, so each mapped field-secured source column needs its
/// own proof. Beside the mapped columns it names <c>ownerid</c>, the Secure flag when the table is a secure root, and the Access
/// Permission when the table has the column. A column that is not named is undecided, never empty.</item>
/// <item><c>rowVersion</c> is the version all of it was read from. The record's stamps
/// (<see cref="CoreAncestorStampCheck.IntermediateRow"/>) and its level (<see cref="InheritedPermission"/>) carry the same one where a
/// row takes them from the record, so one read serves all three.</item>
/// <item><c>secureOwnerTeam</c> is always supplied: the answer about the environment's Secure Record owner team, one that says there is
/// none or that it could not be told included. Null is "not asked", which is undecided where the copy rule needs it
/// (<see cref="MappingSourceCopyRule.NeedsSecureOwnerTeam"/>), and a loader cannot tell where that is.</item>
/// <item>For a key that names a record type, the row's table is the one <see cref="RegardingRecordUrlCheck.RecordTypeTable"/> gives.</item>
/// <item>The read is of this chunk, never kept from an earlier one.</item>
/// </list>
/// <para><b>Being able to read a record is no evidence that its values may be copied.</b> The judgment asks the owner answer and the
/// copy rule.</para>
/// <para><b>Value equality</b> over the columns, the labels, the names of the lookups, the readable columns, the team and the version. The
/// row is copied, so a later change to it changes nothing here.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="CoreAncestorRowDerivation"/> and
/// <see cref="InheritedPermission"/>, which hold one answer each about the same record. Extension: neither can hold a table's mapped
/// columns. Cost of doing nothing: a derivation could not read the values it copies.</para>
/// </remarks>
public sealed class MappingParent : IEquatable<MappingParent>
{
    private readonly Entity _row;
    private readonly FrozenSet<string> _readable;

    private MappingParent(
        MappingParentState state, Entity row, FrozenSet<string> readable, SecureOwnerTeamAnswer? secureOwnerTeam, string? rowVersion)
    {
        State = state;
        _row = row;
        _readable = readable;
        SecureOwnerTeam = secureOwnerTeam;
        RowVersion = rowVersion;
    }

    /// <summary>The fact, by target table and parent (<see cref="MappingParentKey"/>).</summary>
    public static readonly ReferenceFactKind<MappingParentKey, MappingParent> Fact =
        new("MappingParent", EqualityComparer<MappingParentKey>.Default);

    /// <summary>It could not be told.</summary>
    public static MappingParent Undetermined { get; } =
        new(MappingParentState.Undetermined, new Entity(), FrozenSet<string>.Empty, null, null);

    /// <summary>The record as read.</summary>
    /// <param name="row">The row, with its table, id, columns and labels.</param>
    /// <param name="readableColumns">The columns that were asked for and are proven readable: the mapped ones, the owner, the Secure flag
    /// and the Access Permission.</param>
    /// <param name="secureOwnerTeam">The answer about the Secure Record owner team, always given; null reads as not asked.</param>
    /// <param name="rowVersion">The version the row was read at.</param>
    public static MappingParent Found(
        Entity row, IEnumerable<string> readableColumns, SecureOwnerTeamAnswer? secureOwnerTeam, string? rowVersion)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(readableColumns);
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var (column, value) in row.Attributes)
        {
            copy[column] = value;
        }

        foreach (var (column, label) in row.FormattedValues)
        {
            copy.FormattedValues[column] = label;
        }

        return new MappingParent(
            MappingParentState.Found, copy, readableColumns.Select(c => c.Trim()).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            secureOwnerTeam, rowVersion);
    }

    /// <summary>Undetermined, or found.</summary>
    public MappingParentState State { get; }

    /// <summary>The Secure Record owner team; null when it was not asked.</summary>
    public SecureOwnerTeamAnswer? SecureOwnerTeam { get; }

    /// <summary>The version of the record all of this was read from.</summary>
    public string? RowVersion { get; }

    /// <summary>Whether <paramref name="column"/> was asked for and is proven readable, so that an absent value is an empty one.</summary>
    public bool IsReadable(string column) => _readable.Contains(column);

    /// <summary>The row, for the judgment only: read, never changed.</summary>
    internal Entity Row => _row;

    /// <inheritdoc />
    public bool Equals(MappingParent? other) =>
        other is not null
        && State == other.State
        && SecureOwnerTeam == other.SecureOwnerTeam
        && RowVersion == other.RowVersion
        && _row.LogicalName == other._row.LogicalName
        && _row.Id == other._row.Id
        && _readable.SetEquals(other._readable)
        && _row.Attributes.Count == other._row.Attributes.Count
        && _row.Attributes.All(a => other._row.Attributes.TryGetValue(a.Key, out var value) && SameValue(a.Value, value))
        && _row.FormattedValues.Count == other._row.FormattedValues.Count
        && _row.FormattedValues.All(l => other._row.FormattedValues.TryGetValue(l.Key, out var label) && label == l.Value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as MappingParent);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(State, _row.Id, RowVersion, _row.Attributes.Count, _readable.Count);

    /// <summary>The state. It holds no id and no value.</summary>
    public override string ToString() => State.ToString();

    /// <summary>The SDK's own equality, with the two kinds that have none compared by content, and a lookup's name, which the SDK leaves
    /// out, compared too: a rule may write it.</summary>
    private static bool SameValue(object? left, object? right) => (left, right) switch
    {
        (EntityReference a, EntityReference b) => a.Equals(b) && a.Name == b.Name,
        (OptionSetValueCollection a, OptionSetValueCollection b) => a.Select(o => o.Value).SequenceEqual(b.Select(o => o.Value)),
        (byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b),
        _ => Equals(left, right),
    };
}

/// <summary>
/// Which record a <see cref="MappingParent"/> is asked for, and for which target table, whose rules decide the columns to read: the
/// parent by its table and id, or the record a regarding pair names.
/// </summary>
public readonly record struct MappingParentKey
{
    private MappingParentKey(string targetTable, InheritedPermissionKey parent)
    {
        TargetTable = targetTable;
        Parent = parent;
    }

    /// <summary>The table whose rows are filled, lower case.</summary>
    public string TargetTable { get; }

    /// <summary>The parent, named as the inherited Access Permission names it.</summary>
    public InheritedPermissionKey Parent { get; }

    /// <summary>The parent a lookup names.</summary>
    public static MappingParentKey OfRecord(string targetTable, string table, Guid id) =>
        Of(targetTable, InheritedPermissionKey.OfRecord(table, id));

    /// <summary>The parent a regarding pair names.</summary>
    public static MappingParentKey OfPair(string targetTable, Guid recordTypeId, Guid recordId) =>
        Of(targetTable, InheritedPermissionKey.OfPair(recordTypeId, recordId));

    private static MappingParentKey Of(string targetTable, InheritedPermissionKey parent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetTable);
        return new MappingParentKey(targetTable.Trim().ToLowerInvariant(), parent);
    }
}
