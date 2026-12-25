namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row NEW-7 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4d-1): a row that writes the ADR-024 regarding
/// pair writes it whole. A payload that names a type (<see cref="RecordColumnSets.RegardingPairTypeColumn"/>) and no id
/// (<see cref="RecordColumnSets.RegardingPairIdColumn"/>), an id and no type, or a pair that names no record is rejected, on the
/// tables of <see cref="RecordColumnSets.R1RegardingPairTables"/>.
/// </summary>
/// <remarks>
/// <para><b>What it judges.</b> The PAYLOAD only (<see cref="InvariantRow.Row"/>, derived values applied), the same way on Create
/// and Update; the stored row is never read. The bulk writer omits a null or blank value from an Update and never sends it as a
/// clear, so a new type with a blank id would be written beside the stored row's old id. Whoever names one half brings both, even
/// when the other half is stored; and an Update that names neither half is not judged, even when the stored row holds a type and no
/// id. "Supplied" is <see cref="RowSupply.IsSupplied"/>.</para>
/// <para><b>Codes.</b> <see cref="TypeOnlyPairCode"/> (the type column), <see cref="IdOnlyPairCode"/> (the id column),
/// <see cref="UnusablePairCode"/> (the column at fault: an id that is not one or is all zeros, or a type that is not a reference to
/// a <c>sprk_recordtype_ref</c> row) and <see cref="UndecidedCode"/> (the type column: a type bound by alternate key). The reading
/// is <c>RegardingPair</c>, which row NEW-8 shares. A reason names columns, never a value.</para>
/// <para><b>Refuse, where the single path repairs or admits (stated differences, outside the parity corpus).</b></para>
/// <list type="bullet">
/// <item>A type with no id: the BFF's caller create FILLS the id when exactly one of the row's agreeing lookups names a record of
/// that type, and otherwise clears the type with a warning (<c>RecordCreationService</c> step 4½); the system-principal create
/// always clears. A derivation cannot clear a supplied value and a check never changes a row, and on a load a half pair is a
/// mapping error, so the refusal tells the customer.</item>
/// <item>An id with no type: the BFF's caller create refuses it (<c>CallerWriteAuthorization.PairTargetAsync</c>) UNLESS a lookup
/// the create writes, in one of the table's agreement columns (<c>OwnedChildWrite.PairAgreementColumns</c>), names the same id; the
/// system-principal create skips that check. The bulk path refuses it even beside such a lookup: it reads no lookup here.</item>
/// <item>An Update: the BFF judges the stored row with the write applied, and can clear a half. The bulk path judges the payload,
/// because it cannot send a clear.</item>
/// </list>
/// <para><b>Tables.</b> <c>sprk_event</c>, <c>sprk_communication</c> and <c>sprk_project</c>: the BFF's
/// <c>OwnedChildWrite.RegardingPairTables</c>, restricted to the R1 tables. A matter is not a pair table (its regarding type stands
/// alone, with no id column), so it is never registered.</para>
/// <para><b>Order.</b> <see cref="Order"/> 240, after rows 1, 2, 9 and 10, and before the record URL (250), which reads the pair.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>IsTypeOnlyRegardingPair</c> and its step 4½, which
/// repair the caller's mapped item. Extension: they live in the BFF, which the job cannot reference, and they change the row; rows 1
/// and 2 judge column names, never whether two columns agree. Cost of doing nothing: the bulk path would write a regarding type that
/// names no record, or half a new pair over half of an old one, which the single path never stores.</para>
/// </remarks>
public sealed class TypeOnlyRegardingPairCheck : IRowCheck
{
    /// <summary>The invariant's name (contract row NEW-7: a regarding type is never written without its id, and the pair is
    /// written whole).</summary>
    public const string InvariantName = "RegardingPairNotTypeOnly";

    /// <summary>Its position among a table's checks: after row 10 (<see cref="RecordNumberCheck.Order"/>).</summary>
    public const int Order = 240;

    /// <summary>The refusal code for a regarding type with no regarding id.</summary>
    public const string TypeOnlyPairCode = "invariant.NEW-7.type_only_pair";

    /// <summary>The refusal code for a regarding id with no regarding type.</summary>
    public const string IdOnlyPairCode = "invariant.NEW-7.id_only_pair";

    /// <summary>The refusal code for a pair with a half that names nothing.</summary>
    public const string UnusablePairCode = "invariant.NEW-7.unusable_pair";

    /// <summary>The check cannot decide which record type the pair names (bound by alternate key): refused.</summary>
    public const string UndecidedCode = "invariant.NEW-7.undecided";

    private readonly string _table;

    /// <summary>The check for <paramref name="table"/>, a regarding-pair table.</summary>
    /// <param name="table">The table the check is registered for: one of <see cref="RecordColumnSets.R1RegardingPairTables"/>.</param>
    /// <exception cref="ArgumentException">The table does not hold the whole regarding pair.</exception>
    public TypeOnlyRegardingPairCheck(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        if (!RecordColumnSets.R1RegardingPairTables.Contains(table))
        {
            throw new ArgumentException($"'{table}' is not an R1 table that holds the regarding pair.", nameof(table));
        }

        _table = table;
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <summary>What to do about half a pair, on every table: the pair is what a row is filed by, so it is completed, never dropped.</summary>
    private const string CompleteThePair =
        "complete the pair from the source record and do not drop it; a person decides when the source has only half.";

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);

        const string typeColumn = RecordColumnSets.RegardingPairTypeColumn;
        const string idColumn = RecordColumnSets.RegardingPairIdColumn;
        var pair = RegardingPair.Of(
            row.Row.Attributes.TryGetValue(typeColumn, out var type) ? type : null,
            row.Row.Attributes.TryGetValue(idColumn, out var id) ? id : null);

        return pair.Shape switch
        {
            RegardingPairShape.None or RegardingPairShape.Whole => CheckResult.Accept,
            RegardingPairShape.TypeOnly => CheckResult.Reject(TypeOnlyPairCode, typeColumn,
                $"A {_table} names what kind of record it is regarding ('{typeColumn}') but not which one ('{idColumn}'); "
                + CompleteThePair, isLasting: true),
            RegardingPairShape.IdOnly => CheckResult.Reject(IdOnlyPairCode, idColumn,
                $"A {_table} names which record it is regarding ('{idColumn}') but not what kind ('{typeColumn}'); "
                + CompleteThePair, isLasting: true),
            RegardingPairShape.Undecided => CheckResult.Reject(UndecidedCode, typeColumn,
                $"A {_table} does not name its record type ('{typeColumn}') by its id alone, so which record type it is cannot be told; "
                + "send the record type's id and no alternate key."),
            _ => CheckResult.Reject(UnusablePairCode, pair.FaultColumn,
                pair.FaultColumn == idColumn
                    ? $"The regarding id ('{idColumn}') of a {_table} is not a record id."
                    : $"The regarding type ('{typeColumn}') of a {_table} is not a reference to a record type.", isLasting: true),
        };
    }
}
