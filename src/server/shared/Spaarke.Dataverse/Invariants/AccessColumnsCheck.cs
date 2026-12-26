namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 2 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4b): a row whose source names a column only the
/// BFF's typed writers set (an access column, a secure root's columns, a document's narrowing, links and BFF-owned columns, a
/// communication's BFF-owned columns (NEW-3), a writer-only column, the owner or the creator) is rejected. It asks
/// <see cref="AppOnlyColumnRule.FirstRefusal"/>, the column arms the BFF's <c>InheritedAccessPermission.RefuseAppOnlyWrite</c>
/// asks, with the table's shared inputs.
/// </summary>
/// <remarks>
/// <para><b>App-only (bulk-only stricter, agreed with uac-r2).</b> The migration identity is app-only, so the rule is asked with
/// <c>appOnly: true</c>: the secure-root and access-column arms apply. The single path's system principal refuses only the
/// document code there; the bulk path refuses every arm.</para>
/// <para><b>Per-table inputs, shared data only.</b> The job cannot reference the BFF. Whether the table is a secure root is
/// <see cref="RecordColumnSets.R1SecureRootTables"/>; its access columns are <see cref="RecordColumnSets.R1TableAccessColumns"/>;
/// its writer-only columns are its row-1 policy's (<see cref="TableColumnPolicy.WriterOnlyColumns"/>). Each is pinned against
/// the BFF's own by <c>AccessColumnsCheckTests</c>. A table with no access-column entry answers
/// <see cref="AppOnlyColumnArm.Undecided"/> (fail closed).</para>
/// <para><b>What it judges.</b> The columns row 1 judges (<see cref="InvariantRow.JudgedColumns"/>, or
/// <see cref="ServerOwnedColumnsCheck.JudgedColumnsOf"/> outside the registry), so the Create seam's owner bind keeps its exemption
/// and an Update is judged on its payload. Each row key is passed as given (raw), in payload order, so the rule's malformed-key
/// check sees the key as the writer sent it; then each judged column the row does not carry, in ordinal order (as row 1). A blank
/// key names no column, so row 1 does not judge it; it is passed too, and the rule refuses it as malformed.</para>
/// <para><b>Order.</b> <see cref="Order"/> 210, after row 1 (200): a column both rows refuse keeps row 1's code.</para>
/// <para><b>Codes (contract §2.5).</b> The BFF's <c>sdap.access.*</c> codes (<see cref="AppOnlyColumnHit.Code"/>), with the column
/// at fault. The reason is short and names no row value.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="AppOnlyColumnRule"/> (the rule) and
/// <see cref="ServerOwnedColumnsCheck"/> (row 1, whose shape this copies). Extension: the rule is pure and takes no row; this is
/// the adapter that gives it a row and the table's inputs, as row 1's check does for its rule. Cost of doing nothing: the bulk path
/// would write access, narrowing, owner and creator columns the single path refuses.</para>
/// </remarks>
public sealed class AccessColumnsCheck : IRowCheck
{
    /// <summary>The invariant's name (contract §4 row 2, "a generic writer never names a column only the typed writers set").</summary>
    public const string InvariantName = "AccessColumnsServerOnly";

    /// <summary>Its position among a table's checks: after row 1 (<see cref="ServerOwnedColumnsCheck.Order"/>).</summary>
    public const int Order = 210;

    private readonly string _table;
    private readonly bool _isSecureRoot;
    private readonly IReadOnlySet<string>? _accessColumns;
    private readonly IReadOnlySet<string> _writerOnlyColumns;

    /// <summary>The check for <paramref name="table"/>, with that table's row-1 policy (for its writer-only columns).</summary>
    /// <param name="table">The table the check is registered for.</param>
    /// <param name="policy">The table's column policy.</param>
    public AccessColumnsCheck(string table, TableColumnPolicy policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(policy);
        _table = table;
        _isSecureRoot = RecordColumnSets.R1SecureRootTables.Contains(table);
        _accessColumns = RecordColumnSets.R1TableAccessColumns.TryGetValue(table, out var access) ? access : null;
        _writerOnlyColumns = policy.WriterOnlyColumns;
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (FirstRefusal(SourceKeys(row)) is not { } hit)
        {
            return CheckResult.Accept;
        }

        return hit.Arm switch
        {
            AppOnlyColumnArm.Undecided => CheckResult.Reject(hit.Code, null,
                $"Spaarke could not decide whether this {_table} row names a column only Spaarke sets, so it is not written."),
            AppOnlyColumnArm.Malformed => CheckResult.Reject(hit.Code, hit.Column,
                $"A column key of this {_table} row is not a well-formed column name, so it is not written.", isLasting: true),
            _ => CheckResult.Reject(hit.Code, hit.Column,
                $"Column '{hit.Column}' of a {_table} is set only by Spaarke's own writers; {RefusedColumnAdvice.For(_table, hit.Column, row)}.", isLasting: true),
        };
    }

    /// <summary>
    /// The first arm of <see cref="AppOnlyColumnRule"/> that refuses <paramref name="keys"/> on this check's table, app-only, with the
    /// table's shared inputs. The one place those inputs are put together for the bulk path: <see cref="Check"/> asks it for the
    /// row's keys, and <see cref="RecordInvariantRegistry"/> for each key a derivation proposed (slice 4d-1).
    /// </summary>
    internal AppOnlyColumnHit? FirstRefusal(IEnumerable<string> keys) =>
        AppOnlyColumnRule.FirstRefusal(_table, keys, appOnly: true, _isSecureRoot, _accessColumns, _writerOnlyColumns);

    /// <summary>
    /// The keys to judge, in order: each row key whose trimmed form is judged (<see cref="InvariantRow.JudgedColumns"/>, or
    /// <see cref="ServerOwnedColumnsCheck.JudgedColumnsOf"/> outside the registry), as given, in payload order, and each blank key;
    /// then each judged column the row does not carry, in ordinal order.
    /// </summary>
    private static List<string> SourceKeys(InvariantRow row)
    {
        var judged = row.JudgedColumns ?? ServerOwnedColumnsCheck.JudgedColumnsOf(row);
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in row.Row.Attributes.Keys)
        {
            var trimmed = key?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                keys.Add(key ?? string.Empty);
            }
            else if (judged.Contains(trimmed))
            {
                keys.Add(key!);
                seen.Add(trimmed);
            }
        }

        keys.AddRange(judged.Where(column => !seen.Contains(column)).Order(StringComparer.Ordinal));
        return keys;
    }
}
