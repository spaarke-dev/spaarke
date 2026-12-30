using System.Collections.Frozen;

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
/// <para><b>What it judges (uac-r2 pass 2, F1).</b> Exactly <see cref="InvariantRow.JudgedColumns"/>, which the registry computes
/// from the row as handed in, before any derivation runs (<see cref="JudgedColumnsOf"/>): the writer's declaration
/// (<see cref="InvariantRow.SuppliedColumns"/>) UNION every key of the row, each trimmed and matched in any case. A declaration
/// can add columns, never hide one the row carries: an undeclared <c>owningbusinessunit</c>, a declaration that leaves out the
/// row's <c>sprk_securitybu</c>, and <c>"createdon "</c> declared against a <c>createdon</c> key are all judged.</para>
/// <para><b>The one exemption: the Create seam's owner bind.</b> On a Create whose declaration is present and names no form of
/// <c>ownerid</c> (matched on <see cref="ServerOwnedColumnRule.NormalizeColumn"/>, trimmed), the row key <c>ownerid</c> (ordinal)
/// is the writer's own bind, which contract row 5 proves, and it is not judged, provided no OTHER row key names the owner in any
/// form (uac-r2 pass 3: <c>OwnerId</c> or <c>" ownerid "</c> beside the bind keeps the owner judged). A declaration that names <c>ownerid</c> keeps it judged (refused).
/// An undeclared Create (null) keeps it judged too (fail closed). An Update has no exemption: the Update builder binds no
/// owner, so a payload carrying <c>ownerid</c> is refused whatever is declared.</para>
/// <para><b>Order.</b> The rule answers the first column that matches, so the judged columns are given in payload order
/// (trimmed), then any judged column the row does not carry (ordinal order, so the answer is stable).</para>
/// <para><b>Derived values.</b> Not judged here: <see cref="RecordInvariantRegistry"/> judges every derived key against the
/// same rule, and accepts a server-owned one only from the derivation that declares it
/// (<see cref="IRowDerivation.DerivesServerOwnedColumns"/>).</para>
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

    /// <summary>The owner column, the Create seam's own bind.</summary>
    private const string OwnerColumn = "ownerid";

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

    /// <summary>The table's row-1 answer for one column a writer other than a caller proposes, its record number included (a load may
    /// name a number, a mapping rule never does): the shared mapping member's fixed floor asks this check, so no second reader of the
    /// table's policy exists.</summary>
    internal ServerOwnedColumnHit? FirstRefusal(string column) =>
        ServerOwnedColumnRule.FirstServerOwnedColumn(_table, _policy, [column], numberAllowed: false);

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);

        return ServerOwnedColumnRule.FirstServerOwnedColumn(_table, _policy, SourceColumns(row), numberAllowed: true)
            is { } hit
            ? CheckResult.Reject(hit.Code, hit.Column,
                $"Column '{hit.Column}' of a {_table} is set by Spaarke ({hit.Reason}); {RefusedColumnAdvice.For(_table, hit.Column, row)}.", isLasting: true)
            : CheckResult.Accept;
    }

    /// <summary>
    /// The columns contract row 1 judges on <paramref name="row"/>, as handed in (before any derivation): every declared column
    /// (<see cref="InvariantRow.SuppliedColumns"/>) and every key of <see cref="InvariantRow.Row"/>, trimmed, blank ones dropped,
    /// in <see cref="StringComparer.OrdinalIgnoreCase"/>; less <c>ownerid</c> on a Create whose declaration is present and names
    /// no form of it, when the row's only key naming the owner is the ordinal key <c>ownerid</c> (the seam's own bind). The
    /// registry calls this once per row, before it runs any derivation.
    /// </summary>
    internal static FrozenSet<string> JudgedColumnsOf(InvariantRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var judged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in (row.SuppliedColumns ?? Enumerable.Empty<string>()).Concat(row.Row.Attributes.Keys))
        {
            if (column?.Trim() is { Length: > 0 } trimmed)
            {
                judged.Add(trimmed);
            }
        }

        // The seam's bind is the ordinal key "ownerid" and only it (uac-r2 pass 3, F2): no other row key may name the owner in
        // any form (another case, a space, a bind or read form), and the declaration may name no form of it.
        if (row.Operation.Kind == InvariantOperationKind.Create
            && row.SuppliedColumns is { } declared
            && !declared.Any(NamesOwner)
            && row.Row.Attributes.Keys.Any(key => string.Equals(key, OwnerColumn, StringComparison.Ordinal))
            && row.Row.Attributes.Keys.Count(NamesOwner) == 1)
        {
            judged.Remove(OwnerColumn);
        }

        return judged.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether <paramref name="column"/> names the owner in any form (normalised, trimmed).</summary>
    internal static bool NamesOwner(string? column) =>
        string.Equals(ServerOwnedColumnRule.NormalizeColumn(column!).Trim(), OwnerColumn, StringComparison.Ordinal);

    /// <summary>
    /// The columns to judge, in order: <see cref="InvariantRow.JudgedColumns"/> (or <see cref="JudgedColumnsOf"/> outside the
    /// registry), those the row carries first in payload order, then any it does not carry, in ordinal order.
    /// </summary>
    private static List<string> SourceColumns(InvariantRow row)
    {
        var judged = row.JudgedColumns ?? JudgedColumnsOf(row);
        var named = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in row.Row.Attributes.Keys)
        {
            if (key?.Trim() is { Length: > 0 } trimmed && judged.Contains(trimmed) && seen.Add(trimmed))
            {
                named.Add(trimmed);
            }
        }

        named.AddRange(judged.Where(column => !seen.Contains(column)).Order(StringComparer.Ordinal));
        return named;
    }
}

