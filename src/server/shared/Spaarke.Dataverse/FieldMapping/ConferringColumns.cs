using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>
/// What a caller of <see cref="FilingParentMapping.PlanFill"/> did about the columns that give somebody access (the assigned people and
/// firms): <see cref="FilingParentMappingInput.AlsoNeverFill"/> holds them, or why it does not have to. The member refuses to run when
/// the statement does not fit the table and the operation (uac-r2 rulings 0a.2 and 0c, 2026-12-24), or when a column it speaks for is
/// missing (<see cref="MissingFrom"/>).
/// </summary>
/// <remarks>
/// <para><b>Who may leave them out.</b> Only a caller that fills an event, a communication or a document, on which such a column gives
/// nobody access, and only on a create, or on an update that <see cref="SameBatchRefill"/> proves.</para>
/// <para><b>What the check covers.</b> The canonical list, <see cref="RecordColumnSets.AccessConferringColumns"/>, and nothing else. An
/// environment can add columns in the BFF's <c>Membership</c> options, which this library cannot see. A caller adds those itself:
/// Repair does (<c>RecordCreationService.ColumnsRepairNeverMaps</c>) and must keep doing so, and a load takes them from
/// <see cref="MappingPlan.ConferringColumns"/>.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="FilingParentMappingInput.AlsoNeverFill"/>, from which
/// nobody can tell an empty list from a forgotten one. Extension: a flag there would have a value a caller did not choose. Cost of doing
/// nothing: the member could not hold a caller to the rule.</para>
/// </remarks>
public sealed class ConferringColumns
{
    private readonly MappedValueOperation? _onlyFor;

    /// <summary>What allows an empty column to be missing; null when nothing does.</summary>
    private readonly SameBatchRefill? _proof;

    private ConferringColumns(MappedValueOperation? onlyFor, SameBatchRefill? proof = null) => (_onlyFor, _proof) = (onlyFor, proof);

    /// <summary>The table's access-conferring columns are in <see cref="FilingParentMappingInput.AlsoNeverFill"/>. Fits every table and
    /// operation.</summary>
    public static ConferringColumns Added { get; } = new(null);

    /// <summary>They are not: the row is new.</summary>
    public static ConferringColumns NoneOnCreate { get; } = new(MappedValueOperation.Create);

    /// <summary>They are, except the empty ones <paramref name="proof"/> allows.</summary>
    public static ConferringColumns AddedUnlessRefilled(SameBatchRefill proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        return new ConferringColumns(MappedValueOperation.Update, proof);
    }

    /// <summary>Whether the statement fits a row of <paramref name="table"/> written with <paramref name="operation"/>.</summary>
    internal bool Fits(string table, MappedValueOperation operation) =>
        _onlyFor is not { } only || (only == operation && GivesNobodyAccess(table));

    /// <summary>The columns of <paramref name="table"/>'s canonical list that <paramref name="neverFill"/> should hold and does not,
    /// compared in any case: every one when they are stated to be added, and those the proof does not allow when it is one that may leave
    /// some out. None for a table without an entry, and for a new row, which leaves them all out.</summary>
    internal IReadOnlyList<string> MissingFrom(string table, IEnumerable<string> neverFill)
    {
        if (_onlyFor == MappedValueOperation.Create
            || !RecordColumnSets.AccessConferringColumns.TryGetValue(table, out var conferring))
        {
            return [];
        }

        var held = neverFill.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. conferring.Select(c => c.Column).Where(column => !held.Contains(column) && _proof?.Allows(column) != true)];
    }

    /// <summary>The tables on which an assigned person or firm gives nobody access.</summary>
    private static bool GivesNobodyAccess(string table) =>
        table.Trim().ToLowerInvariant() is "sprk_event" or "sprk_communication" or RecordColumnSets.DocumentTable;
}
