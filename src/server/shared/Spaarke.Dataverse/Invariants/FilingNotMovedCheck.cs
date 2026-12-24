using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 6 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4e): a load never moves a stored row from one record to
/// another. An Update that supplies an ownership lookup, or a half of the regarding pair, whose stored value is another one is refused
/// and goes to the re-file pass.
/// </summary>
/// <remarks>
/// Judged on the payload as handed in. Two references name the same record when both their table and their id are the same. Filling
/// an empty one goes on to the owner rule (<see cref="OwnerCheck"/>); one that was not read, or that cannot be compared, is undecided.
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

        if (RecordOf(column, supplied) is not { } next || RecordOf(column, stored.Value) is not { } held)
        {
            return _judgment.SecureUndecided(column, $"'{column}' does not name its record by table and id");
        }

        return next == held
            ? CheckResult.Accept
            : CheckResult.Reject(ReparentCode, column,
                $"This {_judgment.Table} is already filed under another record than '{column}' names, and a load moves no record. The re-file "
                + "pass takes the row.");
    }

    /// <summary>The record a lookup names, its table lower case, or the id the pair's id half names, with no table; null when it names
    /// none by table and id alone.</summary>
    private static (string Table, Guid Id)? RecordOf(string column, object? value)
    {
        if (column == RecordColumnSets.RegardingPairIdColumn)
        {
            return RegardingPair.TryReadId(value, out var id) ? (string.Empty, id) : null;
        }

        return value is EntityReference reference && RegardingPair.NamesById(reference) && !string.IsNullOrWhiteSpace(reference.LogicalName)
            ? (reference.LogicalName.ToLowerInvariant(), reference.Id)
            : null;
    }
}
