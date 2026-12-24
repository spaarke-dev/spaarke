using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>What <see cref="MappingSourcePrecedence.Decide"/> answered.</summary>
public enum MappingSourceAnswerKind
{
    /// <summary>No source: nothing was named and the row is filed under no parent.</summary>
    None,

    /// <summary>The caller named the source.</summary>
    Explicit,

    /// <summary>Inferred from the row's ADR-024 regarding pair.</summary>
    RegardingPair,

    /// <summary>Inferred from the row's single typed parent lookup.</summary>
    TypedParent,

    /// <summary>Definite: something was named, and no one source can be told from it (several parents, a pair id that is no record
    /// id, a pair type that is missing or names no table). Asking again gives the same answer.</summary>
    Unclear,

    /// <summary>Undecided: the pair's record type was needed and could not be read. Asking again may answer.</summary>
    Undecided,
}

/// <summary>A record a row can take its mapped values from.</summary>
public readonly record struct MappingSourceRecord(string Table, Guid RecordId);

/// <summary>The precedence's answer; <see cref="Source"/> is set for the three kinds that name one.</summary>
public readonly record struct MappingSourceAnswer(MappingSourceAnswerKind Kind, MappingSourceRecord? Source = null);

/// <summary>What the caller's read of the pair's record type said: the table it names (or none), or that the read failed.</summary>
public readonly record struct RecordTypeAnswer(string? Table, bool Faulted)
{
    /// <summary>The read faulted.</summary>
    public static RecordTypeAnswer Fault { get; } = new(null, true);
}

/// <summary>
/// Which record a row takes its mapped values from (field-mapping-server-write-path-r1 task 003, FR-03). The pure half of the BFF's
/// <c>MappingSourceResolver</c>, which reads the record-type catalog and passes the answer in.
/// </summary>
/// <remarks>
/// <para><b>Precedence</b> (spec FR-03, owner Q7, ADR-024): the explicit source, whole or not at all; else the regarding pair, which
/// never falls through to a typed lookup that may name a different record; else the row's single typed parent lookup.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>MappingSourceResolver</c>, which the onboarding load cannot
/// reference. Extension: its rule moves here and it calls it. Cost of doing nothing: a second precedence, and a load that cannot tell
/// a failed read from a row whose source is unclear.</para>
/// </remarks>
public static class MappingSourcePrecedence
{
    private static readonly Regex LogicalName = new(@"^[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant);

    private static readonly MappingSourceAnswer Unclear = new(MappingSourceAnswerKind.Unclear);

    /// <summary>The <c>sprk_recordtype_ref</c> id <see cref="Decide"/> needs the table of, or null when it needs none.</summary>
    /// <param name="explicitTable">The caller's named source table, if any.</param>
    /// <param name="explicitRecordId">The caller's named source id, if any.</param>
    /// <param name="row">The row's columns.</param>
    public static Guid? RecordTypeToRead(string? explicitTable, Guid? explicitRecordId, IEnumerable<KeyValuePair<string, object>> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return NamesSource(explicitTable, explicitRecordId) || PairOf(row) is not { Names: true, Id: not null } pair ? null : pair.TypeId;
    }

    /// <summary>Decides the source. Pure: the caller read everything it needs.</summary>
    /// <param name="explicitTable">The caller's named source table, if any.</param>
    /// <param name="explicitRecordId">The caller's named source id, if any.</param>
    /// <param name="row">The row's columns: lookups as <see cref="EntityReference"/>, the pair id as text.</param>
    /// <param name="parents">The distinct records the row's lookups file it under (citations and Secure-only lookups left out).</param>
    /// <param name="recordType">The answer for <see cref="RecordTypeToRead"/>'s id; null when it was not read. Needed and not read is
    /// <see cref="MappingSourceAnswerKind.Undecided"/>.</param>
    public static MappingSourceAnswer Decide(
        string? explicitTable,
        Guid? explicitRecordId,
        IEnumerable<KeyValuePair<string, object>> row,
        IReadOnlyList<MappingSourceRecord> parents,
        RecordTypeAnswer? recordType)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(parents);

        // 1 — explicit wins, whole or not at all.
        if (NamesSource(explicitTable, explicitRecordId))
        {
            return Normalize(explicitTable) is { } table && explicitRecordId is { } id && id != Guid.Empty
                ? Of(MappingSourceAnswerKind.Explicit, table, id)
                : Unclear;
        }

        // 2 — the ADR-024 regarding pair.
        var pair = PairOf(row);
        if (pair.Names)
        {
            if (pair.Id is not { } pairId)
                return Unclear;

            if (pair.TypeId is null)
            {
                // No type: only a typed parent lookup with the same id says what it names.
                var agreeing = parents.Where(p => p.RecordId == pairId).ToArray();
                return agreeing.Length == 1
                    ? Of(MappingSourceAnswerKind.RegardingPair, agreeing[0].Table.ToLowerInvariant(), pairId)
                    : Unclear;
            }

            if (recordType is not { Faulted: false } answered)
                return new MappingSourceAnswer(MappingSourceAnswerKind.Undecided);

            return Normalize(answered.Table) is { } pairTable
                ? Of(MappingSourceAnswerKind.RegardingPair, pairTable, pairId)
                : Unclear;
        }

        // 3 — the single typed parent lookup.
        return parents.Count switch
        {
            0 => new MappingSourceAnswer(MappingSourceAnswerKind.None),
            1 => Of(MappingSourceAnswerKind.TypedParent, parents[0].Table.ToLowerInvariant(), parents[0].RecordId),
            _ => Unclear,
        };
    }

    private static MappingSourceAnswer Of(MappingSourceAnswerKind kind, string table, Guid id) => new(kind, new MappingSourceRecord(table, id));

    private static bool NamesSource(string? table, Guid? id) =>
        !string.IsNullOrWhiteSpace(table) || (id is { } given && given != Guid.Empty);

    /// <summary>What the row's pair columns say: whether it names a record, its id (null when not a record id) and its type.</summary>
    private readonly record struct Pair(bool Names, Guid? Id, Guid? TypeId);

    private static Pair PairOf(IEnumerable<KeyValuePair<string, object>> row)
    {
        bool names = false;
        Guid? id = null;
        Guid? typeId = null;
        foreach (var (column, value) in row)
        {
            if (string.Equals(column, RecordColumnSets.RegardingPairIdColumn, StringComparison.OrdinalIgnoreCase))
            {
                switch (value)
                {
                    case null:
                        break;
                    case string text when string.IsNullOrWhiteSpace(text):
                        break;
                    case string text:
                        names = true;
                        id = Guid.TryParse(text.Trim(), out var parsed) && parsed != Guid.Empty ? parsed : null;
                        break;
                    case Guid guid:
                        names = true;
                        id = guid == Guid.Empty ? null : guid;
                        break;
                    default:
                        names = true; // a value that is not a record id is read as invalid, never as absent
                        id = null;
                        break;
                }
            }
            else if (string.Equals(column, RecordColumnSets.RegardingPairTypeColumn, StringComparison.OrdinalIgnoreCase)
                     && value is EntityReference type && type.Id != Guid.Empty)
            {
                typeId = type.Id;
            }
        }

        return new Pair(names, id, typeId);
    }

    /// <summary>A trimmed, lower-case logical name, or <see langword="null"/> when it is not one.</summary>
    private static string? Normalize(string? logicalName)
    {
        var name = logicalName?.Trim().ToLowerInvariant();
        return !string.IsNullOrEmpty(name) && LogicalName.IsMatch(name) ? name : null;
    }
}
