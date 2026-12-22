namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row NEW-7 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4d-1): a row whose ADR-024 regarding pair names
/// a type (<see cref="RecordColumnSets.RegardingPairTypeColumn"/>) and no id (<see cref="RecordColumnSets.RegardingPairIdColumn"/>)
/// is rejected, on the tables of <see cref="RecordColumnSets.R1RegardingPairTables"/>.
/// </summary>
/// <remarks>
/// <para><b>Refuse, where the single path repairs (stated difference, outside the parity corpus).</b> The BFF's caller create first
/// FILLS the id when exactly one of the row's agreeing lookups names a record of that type, and otherwise clears the type with a
/// warning (<c>RecordCreationService</c> step 4½); only the system-principal create always clears. The bulk path refuses: a
/// derivation cannot clear a supplied value, a check never changes a row, and on a load a half pair is a mapping error, so the
/// refusal tells the customer.</para>
/// <para><b>What it judges.</b> The merged row (<see cref="InvariantRow.GetMergedValue"/>), on Create and Update alike: "supplied" is
/// <see cref="RowSupply.IsSupplied"/>, so a null, empty or whitespace id is no id, and a null type is no type. An Update that adds
/// a type to a row whose stored id is set is a whole pair; one that leaves a stored type without an id is refused. A pair with an id
/// and no type is not this row's case and is accepted.</para>
/// <para><b>Tables.</b> <c>sprk_event</c>, <c>sprk_communication</c> and <c>sprk_project</c>: the BFF's
/// <c>OwnedChildWrite.RegardingPairTables</c>, restricted to the R1 tables. A matter is not a pair table (its regarding type stands
/// alone, with no id column), so it is never registered.</para>
/// <para><b>Order.</b> <see cref="Order"/> 240, after rows 1, 2, 9 and 10, and before the record URL (250), which reads the pair.</para>
/// <para><b>Code.</b> <see cref="TypeOnlyPairCode"/>, with the type column. The reason names the columns, never a value.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>IsTypeOnlyRegardingPair</c> and its step 4½, which
/// repair the caller's mapped item. Extension: they live in the BFF, which the job cannot reference, and they change the row; rows 1
/// and 2 judge column names, never whether two columns agree. Cost of doing nothing: the bulk path would write a regarding type that
/// names no record, which the single path never stores.</para>
/// </remarks>
public sealed class TypeOnlyRegardingPairCheck : IRowCheck
{
    /// <summary>The invariant's name (contract row NEW-7, "a regarding type is never written without its id").</summary>
    public const string InvariantName = "RegardingPairNotTypeOnly";

    /// <summary>Its position among a table's checks: after row 10 (<see cref="RecordNumberCheck.Order"/>).</summary>
    public const int Order = 240;

    /// <summary>The refusal code for a regarding type with no regarding id.</summary>
    public const string TypeOnlyPairCode = "invariant.NEW-7.type_only_pair";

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

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);

        return row.GetMergedValue(RecordColumnSets.RegardingPairTypeColumn) is not null
               && row.GetMergedValue(RecordColumnSets.RegardingPairIdColumn) is null
            ? CheckResult.Reject(TypeOnlyPairCode, RecordColumnSets.RegardingPairTypeColumn,
                $"A {_table} names what kind of record it is regarding ('{RecordColumnSets.RegardingPairTypeColumn}') but not which one "
                + $"('{RecordColumnSets.RegardingPairIdColumn}'); map both or neither.")
            : CheckResult.Accept;
    }
}
