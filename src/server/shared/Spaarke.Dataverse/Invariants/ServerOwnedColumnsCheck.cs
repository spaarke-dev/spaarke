namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 1 on the bulk path (spaarke-data-onboarding-r1 task 015 step 4a): a row whose SOURCE names a server-owned
/// column of its table is rejected. It asks <see cref="ServerOwnedColumnRule.FirstServerOwnedColumn"/>, the same function the
/// BFF's single-record create asks, with the table's shared policy (<see cref="RecordColumnSets.R1TableColumnPolicies"/>).
/// </summary>
/// <remarks>
/// <para><b>The one stated difference.</b> The autonumber column is allowed (<c>numberAllowed: true</c>): the bulk path keeps
/// legacy record numbers (Q-F3, owner 2026-12-10; contract row 10 checks them). No server-set columns are excused: no column of a
/// migrated row is the server's own stamp.</para>
/// <para><b>Judged by provenance, not by name.</b> It judges exactly <see cref="InvariantRow.SuppliedColumns"/>, the columns the
/// source supplied, whatever their values, as the BFF judges every key a caller's payload names. No column name is excused: a
/// column is skipped only because the source did not supply it. The writer declares that set BEFORE it binds the owner, so the
/// Create seam's own <c>ownerid</c> bind is not in it and is not judged, while a source that names <c>ownerid</c> is refused,
/// on Create and on Update alike. A value a derivation proposed is not in it either. The columns are judged in payload order
/// (the rule answers the first that matches); a declared column the row does not carry is judged after them.</para>
/// <para><b>Fail closed when undeclared.</b> When a caller leaves <see cref="InvariantRow.SuppliedColumns"/> null, the registry
/// fills it from every key of the row as handed in, the writer's own <c>ownerid</c> bind included, so a Create whose writer did
/// not declare its source columns is refused (<see cref="ServerOwnedColumnRule.BlockedColumnCode"/> on <c>ownerid</c>). The bulk
/// writer must set it. Called outside the registry with it null, the check judges every key of the row.</para>
/// <para><b>Update.</b> It judges the payload only: the stored row always holds server-owned columns (its owner, its
/// created-on), and the payload is what this write would set.</para>
/// <para><b>Code (contract §2.5).</b> The BFF's: <see cref="ServerOwnedColumnRule.BlockedColumnCode"/>, or
/// <see cref="ServerOwnedColumnRule.WriterOnlyColumnCode"/> for a writer-only column, with the column at fault.</para>
/// </remarks>
public sealed class ServerOwnedColumnsCheck : IRowCheck
{
    /// <summary>The invariant's name (contract §4 row 1, "server-owned columns are never caller-named").</summary>
    public const string InvariantName = "ServerOwnedColumnsNeverCallerNamed";

    /// <summary>Its position among a table's checks: <c>RecordCreationService</c> step 2 (contract §2.3 pipeline order).</summary>
    public const int Order = 200;

    private readonly string _table;
    private readonly TableColumnPolicy _policy;

    /// <summary>The check for <paramref name="table"/>, with that table's column policy.</summary>
    /// <param name="table">The table the check is registered for.</param>
    /// <param name="policy">The table's column policy.</param>
    public ServerOwnedColumnsCheck(string table, TableColumnPolicy policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        _table = table;
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);

        return ServerOwnedColumnRule.FirstServerOwnedColumn(_table, _policy, SourceColumns(row), numberAllowed: true)
            is { } hit
            ? CheckResult.Reject(hit.Code, hit.Column,
                $"Column '{hit.Column}' of a {_table} is set by Spaarke ({hit.Reason}); omit it from the source row.")
            : CheckResult.Accept;
    }

    /// <summary>
    /// The columns to judge: every column in <see cref="InvariantRow.SuppliedColumns"/>, those the row carries first in payload
    /// order, then any it does not carry (ordinal order, so the answer is stable). Every key of the row when it is null.
    /// </summary>
    private static List<string> SourceColumns(InvariantRow row)
    {
        if (row.SuppliedColumns is not { } supplied)
        {
            return [.. row.Row.Attributes.Keys];
        }

        var named = row.Row.Attributes.Keys.Where(supplied.Contains).ToList();
        var carried = named.ToHashSet(StringComparer.OrdinalIgnoreCase);
        named.AddRange(supplied.Where(column => !carried.Contains(column)).Order(StringComparer.Ordinal));
        return named;
    }
}
