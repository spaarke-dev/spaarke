using System.Collections.Immutable;

namespace Spaarke.Dataverse.Invariants;

/// <summary>One ownership parent a row names: the lookup, the table it names and the record's id.</summary>
/// <param name="Column">The lookup (<see cref="OwnershipLookups"/>), lower case.</param>
/// <param name="Table">The table it names, lower case.</param>
/// <param name="Id">The record's id.</param>
public readonly record struct OwnerQuestionParent(string Column, string Table, Guid Id);

/// <summary>
/// The question "who owns this row", which only the BFF answers (contract row 5; <see cref="OwnerAnswer"/>): the table, the records
/// the row is filed under and, when none of its lookups decides the owner, the person it is created for. Two rows with the same
/// question have the same owner.
/// </summary>
/// <remarks>
/// <para><b>Built from the row as supplied</b>, merged with the stored row: facts are asked before any derivation. A regarding pair
/// whose lookup is empty is therefore in it as a pair, and whoever answers fills the lookup first; a project has no lookup, so its
/// pair is all that names the record. The pair may name a party, which owns nothing, so the acting user stands beside it.</para>
/// <para><b>Value equality</b>, whatever order the parents are given in.</para>
/// </remarks>
public sealed class OwnerQuestion : IEquatable<OwnerQuestion>
{
    /// <summary>Builds the question.</summary>
    /// <param name="table">The row's table.</param>
    /// <param name="parents">The ownership parents the row names.</param>
    /// <param name="pairTypeId">The regarding pair's <c>sprk_recordtype_ref</c> id, when the row holds a pair.</param>
    /// <param name="pairRecordId">The regarding pair's record id, when the row holds a pair.</param>
    /// <param name="actingUserId">The <c>systemuser</c> the row is created for: only for a row that names no parent, or only
    /// Secure-only ones (<see cref="OwnershipLookups.IsSecureOnly"/>).</param>
    /// <exception cref="ArgumentException">Half a pair, an all-zero id, or an acting user beside a parent that decides the owner.</exception>
    public OwnerQuestion(
        string table,
        IEnumerable<OwnerQuestionParent> parents,
        Guid? pairTypeId = null,
        Guid? pairRecordId = null,
        Guid? actingUserId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(parents);
        Table = table.Trim().ToLowerInvariant();
        Parents =
        [
            .. parents
                .Select(p => new OwnerQuestionParent(p.Column.Trim().ToLowerInvariant(), p.Table.Trim().ToLowerInvariant(), p.Id))
                .Distinct()
                .OrderBy(p => p.Column, StringComparer.Ordinal).ThenBy(p => p.Table, StringComparer.Ordinal).ThenBy(p => p.Id),
        ];
        PairTypeId = pairTypeId;
        PairRecordId = pairRecordId;
        ActingUserId = actingUserId;

        if (pairTypeId.HasValue != pairRecordId.HasValue)
        {
            throw new ArgumentException("A regarding pair has a type and a record.", nameof(pairTypeId));
        }

        if (Parents.Any(p => p.Id == Guid.Empty) || pairTypeId == Guid.Empty || pairRecordId == Guid.Empty || actingUserId == Guid.Empty)
        {
            throw new ArgumentException("An all-zero id names no record.");
        }

        if (actingUserId.HasValue && Parents.Any(p => !OwnershipLookups.IsSecureOnly(Table, p.Column)))
        {
            throw new ArgumentException("The acting user is given only when no parent decides the owner.", nameof(actingUserId));
        }
    }

    /// <summary>The row's table, lower case.</summary>
    public string Table { get; }

    /// <summary>The ownership parents the row names, distinct, in column order.</summary>
    public ImmutableArray<OwnerQuestionParent> Parents { get; }

    /// <summary>The regarding pair's record type; null when the row holds no pair.</summary>
    public Guid? PairTypeId { get; }

    /// <summary>The regarding pair's record; null when the row holds no pair.</summary>
    public Guid? PairRecordId { get; }

    /// <summary>Whether the row names a record, as a parent or by its pair. One that names none belongs to the team of the person it is
    /// created for, to the customer's own team (a contact), or to the batch's fallback team.</summary>
    public bool NamesARecord => !Parents.IsEmpty || PairRecordId is not null;

    /// <summary>The person the row is created for; null when a parent decides the owner, or when none was mapped.</summary>
    public Guid? ActingUserId { get; }

    /// <inheritdoc />
    public bool Equals(OwnerQuestion? other) =>
        other is not null
        && Table == other.Table
        && Parents.SequenceEqual(other.Parents)
        && PairTypeId == other.PairTypeId
        && PairRecordId == other.PairRecordId
        && ActingUserId == other.ActingUserId;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as OwnerQuestion);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Table);
        foreach (var parent in Parents)
        {
            hash.Add(parent);
        }

        hash.Add(PairTypeId);
        hash.Add(PairRecordId);
        hash.Add(ActingUserId);
        return hash.ToHashCode();
    }
}
