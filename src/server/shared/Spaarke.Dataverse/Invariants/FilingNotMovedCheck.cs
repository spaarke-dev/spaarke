using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 6 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4e): a load never moves a stored row from one record to
/// another. An Update that supplies an ownership lookup, or a half of the regarding pair, whose stored value is another one is refused
/// and goes to the re-file pass.
/// </summary>
/// <remarks>
/// Judged on the payload as handed in. Filling an empty one goes on to the owner rule (<see cref="OwnerCheck"/>); one that was not
/// read, or that cannot be compared, is undecided.
/// </remarks>
public sealed class FilingNotMovedCheck : IRowCheck
{
    /// <summary>The invariant's name.</summary>
    public const string InvariantName = "FilingNotMoved";

    /// <summary>Its position among a table's checks.</summary>
    public const int Order = 209;

    /// <summary>The row is already filed under another record.</summary>
    public const string ReparentCode = "invariant.I-2.reparent_single_path";

    /// <summary>What the row is filed under, or whether it is Secure, could not be told.</summary>
    public const string UndecidedCode = "invariant.I-2.undecided";

    private readonly OwnerJudgment _judgment;

    /// <summary>The check for <paramref name="table"/>, a key of <see cref="OwnershipLookups.ByTable"/>.</summary>
    /// <exception cref="ArgumentException">The table is no R1 table, or has no ownership lookup.</exception>
    public FilingNotMovedCheck(string table)
    {
        _judgment = new OwnerJudgment(table);
        if (_judgment.Lookups.Count == 0)
        {
            throw new ArgumentException($"'{table}' has no lookup that decides its owner.", nameof(table));
        }
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Operation.Kind == InvariantOperationKind.Create)
        {
            return CheckResult.Accept;
        }

        var handed = OwnerJudgment.AsHandedIn(row);
        return OwnerJudgment.DefiniteFirst(ReparentCode, _judgment.FilingColumns
            .Where(column => InheritedAccessPermissionJudgment.Supplies(handed, column))
            .Select(column => Judge(column, handed.Row[column], handed.Operation.ReadStored(column))));
    }

    private CheckResult Judge(string column, object supplied, StoredValue stored)
    {
        if (stored.State == StoredValueState.KnownEmpty)
        {
            return CheckResult.Accept;
        }

        if (stored.State == StoredValueState.Unread)
        {
            return _judgment.SecureUndecided(column, $"the stored value of '{column}' was not read");
        }

        if (IdOf(column, supplied) is not { } next || IdOf(column, stored.Value) is not { } held)
        {
            return _judgment.SecureUndecided(column, $"'{column}' does not name its record by id");
        }

        return next == held
            ? CheckResult.Accept
            : CheckResult.Reject(ReparentCode, column,
                $"This {_judgment.Table} is already filed under another record than '{column}' names, and a load moves no record. The re-file "
                + "pass takes the row.");
    }

    /// <summary>The id a lookup, or the pair's id half, names; null when it names none by id alone.</summary>
    private static Guid? IdOf(string column, object? value) =>
        column == RecordColumnSets.RegardingPairIdColumn
            ? RegardingPair.TryReadId(value, out var id) ? id : null
            : value is EntityReference reference && RegardingPair.NamesById(reference) ? reference.Id : null;
}
