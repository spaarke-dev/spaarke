using Spaarke.Dataverse;

namespace Spaarke.Rules.Data;

/// <summary>
/// The proof a run over the IP rights starts with (task 414c): its own user may read every column of <see cref="IpFactReadList"/>, and every row of its tables. Dataverse
/// reports no error for a column or a row an identity may not read: the column comes back empty and the row does not come back.
/// </summary>
/// <remarks>
/// <para><b>What is proven.</b> (1) Every column exists, and its table's metadata says whether it is field-secured. (2) A secured one is named by a field security profile of the
/// user or of one of its teams (<see cref="ColumnReadProof"/>); the System Administrator role is not taken for it. (3) The user holds Read on every table for the whole
/// organisation and without a filter (<see cref="HeldPrivilege.ReachesEveryRow"/>).</para>
/// <para><b>The proof is an object.</b> Only <see cref="ProveAsync"/> makes one, when everything is proven, and it holds the connection it was made for
/// (<see cref="Entities"/>). What reads for a run takes the proof and no connection, so nothing is read before it or over another connection.</para>
/// <para><b>One connection.</b> A run calls <see cref="ProveAsync"/>, which asks who the user is and what its profiles grant over the connection that it proves. Another source of these
/// answers is for tests only (<see cref="ProveWithAsync"/>, held by <c>RulesDataLibraryBoundaryGuardTests</c>): with one, the proof could be about another user than the one that reads.</para>
/// <para><b>Whatever is not proven or not answered</b> throws <see cref="IpRunCannotStartException"/> with the table and the columns. No row of a table of the list is read here, but
/// the user's own by <c>SdkColumnReadPermissionSource</c>.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="ColumnReadProof"/> (one table's secured columns), and the onboarding job's <c>RoleCheck</c>, which
/// compares a whole role with its plan. Extension: the first takes the columns that are secured as given; the second is that job's, which this library may not reference. Cost of
/// doing nothing: a run could judge a right by an empty value that is not empty.</para>
/// </remarks>
internal sealed class IpFactReadProof
{
    /// <summary>A question failed, or has no answer.</summary>
    internal const string NotAnsweredCode = "ip_run_read_proof.not_answered";

    /// <summary>The table's metadata does not have the column.</summary>
    internal const string ColumnNotFoundCode = "ip_run_read_proof.column_not_found";

    /// <summary>The table's metadata does not say whether the column is field-secured.</summary>
    internal const string SecuredNotToldCode = "ip_run_read_proof.secured_not_told";

    /// <summary>The column is field-secured, and no field security profile of the user is proven to grant Read.</summary>
    internal const string ColumnNotReadableCode = "ip_run_read_proof.column_not_readable";

    /// <summary>The user does not hold Read on the table for the whole organisation.</summary>
    internal const string NotWholeTableCode = "ip_run_read_proof.not_whole_table";

    /// <summary>The right to read, as <see cref="TablePrivilege.Right"/> names it.</summary>
    private const string ReadRight = "Read";

    private IpFactReadProof(IGenericEntityService entities) => Entities = WholeRead.Over(entities);

    /// <summary>The connection that was proven, for reads only and each of them to its end (<see cref="WholeReadService"/>).</summary>
    internal IGenericEntityService Entities { get; }

    /// <summary>The proof, when everything is proven.</summary>
    /// <param name="entities">The run's own connection.</param>
    /// <param name="ct">The caller's own cancellation; it ends the proof as such.</param>
    /// <exception cref="IpRunCannotStartException">Something is not proven, or not answered.</exception>
    internal static Task<IpFactReadProof> ProveAsync(IGenericEntityService entities, CancellationToken ct) =>
        ProveWithAsync(entities, new SdkColumnReadPermissionSource(entities), ct);

    /// <summary><see cref="ProveAsync"/> with the answers about the user from <paramref name="permissions"/>. For tests; no other code of <c>src/server</c> calls it.</summary>
    internal static async Task<IpFactReadProof> ProveWithAsync(IGenericEntityService entities, IColumnReadPermissionSource permissions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(permissions);
        var asked = "the run's own user";
        try
        {
            if (await permissions.ReadOwnUserIdAsync(ct).ConfigureAwait(false) is not { } me || me == Guid.Empty)
                throw NotAnswered(asked);

            var reads = new List<(string Table, TablePrivilege Privilege)>();
            foreach (var (table, columns) in IpFactReadList.ByTable)
            {
                asked = $"the columns of {table}";
                var metadata = await entities.GetColumnMetadataAsync(table, ct).ConfigureAwait(false) ?? throw NotAnswered(asked);
                Require([.. columns.Where(c => !metadata.ContainsKey(c))], table, ColumnNotFoundCode, "not found");
                Require([.. columns.Where(c => metadata[c]?.IsSecured is null)], table, SecuredNotToldCode, "not told whether secured");

                asked = $"the secured columns of {table}";
                List<string> secured = [.. columns.Where(c => metadata[c].IsSecured != false)];
                var proven = await ColumnReadProof.ProvenAsync(permissions, me, table, secured, orAdministrator: false, ct).ConfigureAwait(false);
                Require([.. secured.Where(c => !proven.Contains(c))], table, ColumnNotReadableCode, "secured and not proven readable");

                asked = $"the privileges of {table}";
                List<TablePrivilege> ofTable =
                    [.. (await entities.GetTablePrivilegesAsync(table, ct).ConfigureAwait(false) ?? throw NotAnswered(asked)).Where(p => p.Right == ReadRight && p.Id != Guid.Empty)];
                if (ofTable.Count == 0)
                    throw NotAnswered(asked);
                reads.AddRange(ofTable.Select(privilege => (table, privilege)));
            }

            asked = "the privileges of the run's own user";
            var held = await entities.GetHeldPrivilegesAsync(me, [.. reads.Select(read => read.Privilege.Name).Distinct()], ct).ConfigureAwait(false)
                ?? throw NotAnswered(asked);
            foreach (var (table, privilege) in reads)
            {
                if (!held.Any(line => line.Id == privilege.Id && line.ReachesEveryRow))
                    throw new IpRunCannotStartException(NotWholeTableCode, $"Read on {table} is not proven for the whole organisation.");
            }

            return new IpFactReadProof(entities);
        }
        catch (Exception ex) when (ex is not IpRunCannotStartException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            throw NotAnswered(asked, ex);
        }
    }

    /// <summary>Throws when one of <paramref name="failing"/> is there, and names them all.</summary>
    private static void Require(IReadOnlyList<string> failing, string table, string code, string what)
    {
        if (failing.Count > 0)
            throw new IpRunCannotStartException(code, $"{what}: {string.Join(", ", failing.Select(column => $"{table}.{column}"))}.");
    }

    private static IpRunCannotStartException NotAnswered(string asked, Exception? inner = null) =>
        new(NotAnsweredCode, $"no answer about {asked}{(inner is null ? string.Empty : $" ({inner.GetType().Name})")}.", inner);
}
