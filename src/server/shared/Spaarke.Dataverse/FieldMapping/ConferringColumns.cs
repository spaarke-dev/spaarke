using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>
/// What a caller of <see cref="FilingParentMapping.PlanFill"/> did about the columns that give somebody access (the assigned people and
/// firms): <see cref="FilingParentMappingInput.AlsoNeverFill"/> holds them, or why it does not have to. The member refuses to run when
/// the statement does not fit the table and the operation (uac-r2 rulings 0a.2 and 0c, 2026-12-24).
/// </summary>
/// <remarks>
/// <para><b>Who may leave them out.</b> Only a caller that fills an event, a communication or a document, on which such a column gives
/// nobody access, and only on a create, or on an update that <see cref="SameBatchRefill"/> proves.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="FilingParentMappingInput.AlsoNeverFill"/>, from which
/// nobody can tell an empty list from a forgotten one. Extension: a flag there would have a value a caller did not choose. Cost of doing
/// nothing: the member could not hold a caller to the rule.</para>
/// </remarks>
public sealed class ConferringColumns
{
    private readonly MappedValueOperation? _onlyFor;

    private ConferringColumns(MappedValueOperation? onlyFor) => _onlyFor = onlyFor;

    /// <summary>The table's access-conferring columns are in <see cref="FilingParentMappingInput.AlsoNeverFill"/>. Fits every table and
    /// operation.</summary>
    public static ConferringColumns Added { get; } = new((MappedValueOperation?)null);

    /// <summary>They are not: the row is new.</summary>
    public static ConferringColumns NoneOnCreate { get; } = new(MappedValueOperation.Create);

    /// <summary>They are, except the empty ones <paramref name="proof"/> allows.</summary>
    public static ConferringColumns AddedUnlessRefilled(SameBatchRefill proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        return new ConferringColumns(MappedValueOperation.Update);
    }

    /// <summary>Whether the statement fits a row of <paramref name="table"/> written with <paramref name="operation"/>.</summary>
    internal bool Fits(string table, MappedValueOperation operation) =>
        _onlyFor is not { } only || (only == operation && GivesNobodyAccess(table));

    /// <summary>The tables on which an assigned person or firm gives nobody access.</summary>
    private static bool GivesNobodyAccess(string table) =>
        table.Trim().ToLowerInvariant() is "sprk_event" or "sprk_communication" or RecordColumnSets.DocumentTable;
}
