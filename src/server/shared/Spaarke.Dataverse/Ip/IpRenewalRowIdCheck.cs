using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1: a renewal row is created at the id computed from its own right, design item and period
/// (<see cref="IpRenewalRowId.RowIdOf"/>), and those three never change afterwards. Reads no fact.
/// </summary>
/// <remarks>
/// <para><b>Create.</b> The row names a right and a period from 1 to <see cref="IpRenewalRowId.MaxPeriod"/>
/// (<see cref="IpRefusalCodes.RenewalIdentityIncomplete"/>), and its id is the computed one; a supplied <see cref="IdColumn"/> is the same
/// id (<see cref="IpRefusalCodes.RenewalRowIdInvalid"/>). A right or design item supplied without an id is undecided
/// (<see cref="IpRefusalCodes.CheckFailed"/>, as <see cref="IpLookupIdCheck"/>).</para>
/// <para><b>Update.</b> A payload that names the right, design item or period is refused
/// (<see cref="IpRefusalCodes.RenewalIdentityFixed"/>) unless the stored row carries that column with the same value. A stored row that does
/// not carry the column does not show whether it is empty or was not read, so the payload is refused.</para>
/// <para><b>Imports are closed</b> (uac-r2, 2026-12-22). A create or update that passes the rules above is still refused
/// (<see cref="IpRefusalCodes.RenewalImportNotOpen"/>), whoever the principal is and whatever the row holds. The registry's hosts are import
/// hosts, and the write context says who writes, not what kind of host it is, so every host counts as one. The BFF's renewal writers do not run the registry.
/// Slice 4 of the one renewal history replaces this refusal with the evidence that identifies the importing application.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="IpLookupIdCheck"/> requires an id of a lookup and knows
/// nothing of a row's own id. (2) Extension: the rule belongs to one table and needs three columns and the row id together, so it is that
/// table's own check. (3) Cost of doing nothing: each host states the requirement for itself.</para>
/// </remarks>
public sealed class IpRenewalRowIdCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-renewal-row-id";

    /// <summary>The renewal table.</summary>
    public const string Table = "sprk_iprenewal";

    /// <summary>The row's own id as a column.</summary>
    public const string IdColumn = "sprk_iprenewalid";

    /// <summary>The right the renewal belongs to.</summary>
    public const string RightColumn = "sprk_rightid";

    /// <summary>The design item the renewal is for; empty for a right that renews as a whole.</summary>
    public const string DesignItemColumn = "sprk_designitemid";

    /// <summary>The period number.</summary>
    public const string PeriodColumn = "sprk_periodnumber";

    /// <summary>The one instance (stateless).</summary>
    public static IpRenewalRowIdCheck Instance { get; } = new();

    private IpRenewalRowIdCheck()
    {
    }

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Operation.Kind == InvariantOperationKind.Update ? CheckUpdate(row) : CheckCreate(row);
    }

    private static CheckResult CheckCreate(InvariantRow row)
    {
        foreach (var column in new[] { RightColumn, DesignItemColumn })
        {
            if (IpNumberingRowValues.SuppliedWithoutId(row, column))
                return WithoutId(column);
        }

        if (IpNumberingRowValues.Id(row.GetMergedValue(RightColumn)) is not { } right)
            return CheckResult.Reject(IpRefusalCodes.RenewalIdentityIncomplete, RightColumn, "A renewal names the right it belongs to.");

        if (IpNumberingRowValues.WholeNumber(row.GetMergedValue(PeriodColumn)) is not { } period || period is < 1 or > IpRenewalRowId.MaxPeriod)
        {
            return CheckResult.Reject(IpRefusalCodes.RenewalIdentityIncomplete, PeriodColumn,
                $"A renewal names a period from 1 to {IpRenewalRowId.MaxPeriod}.");
        }

        var expected = IpRenewalRowId.RowIdOf(right, IpNumberingRowValues.Id(row.GetMergedValue(DesignItemColumn)), (int)period);
        if (row.Row.Id != expected || (row.Row.Attributes.TryGetValue(IdColumn, out var supplied) && !Equals(supplied, expected)))
        {
            return CheckResult.Reject(IpRefusalCodes.RenewalRowIdInvalid, IdColumn,
                "A renewal is created at the id computed from its right, design item and period.");
        }

        return ImportNotOpen();
    }

    private static CheckResult CheckUpdate(InvariantRow row)
    {
        foreach (var column in new[] { RightColumn, DesignItemColumn, PeriodColumn })
        {
            if (!row.Row.Attributes.TryGetValue(column, out var named))
                continue;

            if (column != PeriodColumn && IpNumberingRowValues.SuppliedWithoutId(row, column))
                return WithoutId(column);

            object? stored = null;
            var unchanged = row.Operation.StoredRow?.Attributes.TryGetValue(column, out stored) == true
                            && (column == PeriodColumn
                                ? Same(named, stored, IpNumberingRowValues.WholeNumber)
                                : Same(named, stored, IpNumberingRowValues.Id));
            if (!unchanged)
            {
                return CheckResult.Reject(IpRefusalCodes.RenewalIdentityFixed, column,
                    $"{column} is fixed when a renewal is created, so an update does not change it.");
            }
        }

        return ImportNotOpen();
    }

    private static CheckResult ImportNotOpen() =>
        CheckResult.Reject(IpRefusalCodes.RenewalImportNotOpen, null, "Importing renewals is not open yet, so nothing was written.");

    /// <summary>Whether both values read as the same value, or neither is supplied. A supplied value that cannot be read is not the same.</summary>
    private static bool Same<T>(object? named, object? stored, Func<object?, T?> read)
        where T : struct =>
        read(named) is { } value ? value.Equals(read(stored)) : !RowSupply.IsSupplied(named) && !RowSupply.IsSupplied(stored);

    private static CheckResult WithoutId(string column) => CheckResult.Reject(IpRefusalCodes.CheckFailed, column,
        $"The lookup {column} is given without an id, so the row could not be decided.");
}
