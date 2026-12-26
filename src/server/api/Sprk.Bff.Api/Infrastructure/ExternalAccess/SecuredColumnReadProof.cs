// Readability proof for a set of field-secured columns of one table, read app-only by the BFF.
//
// A field-secured column the BFF cannot read comes back EMPTY, exactly like a column that holds no value, so an empty read
// cannot be trusted on its own. The rule (docs/data-model/access-inheritance.md, "When a record is trusted"): an EMPTY value
// is decided on only once the BFF's read of the column is proven, by any one of
//   - the BFF's own user holds the System Administrator role (matched by its platform role template id, never by name);
//   - a field security profile the BFF's user belongs to — directly or through a team — grants Read on the column.
// A non-empty value read from one row is NOT proof: a field share can grant one record without the column. Without proof the
// value is undetermined, and every caller fails closed. A proof holds for ProofLifetime, then it is made again.
//
// Broker-only (ADR-028): every read is app-only. The SDK source reads through the already-registered IGenericEntityService
// (Spaarke.Dataverse's SdkColumnReadPermissionSource, the BFF's own environment); the identity-binding store brings a Web API source for the environment it targets. No OBO.

using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>How a readability proof ended.</summary>
public enum ColumnReadProofOutcome
{
    /// <summary>The BFF's read of every column is proven: an empty value means "not set".</summary>
    Proven,

    /// <summary>No leg proves the read of at least one column: an empty value is undetermined (fail closed).</summary>
    Unproven,

    /// <summary>The proof's own reads faulted (a throttle, a 5xx, a network fault, a refused read): fail closed, retryable.</summary>
    Faulted,
}

/// <summary>
/// Proves that the BFF's own Dataverse user can READ every one of a set of field-secured columns, so that an EMPTY value
/// read from one of them may be taken as "not set" rather than "hidden". A proof holds for <see cref="ProofLifetime"/>
/// (one lifetime for every column), then it is made again; a failed proof is not remembered and is attempted again at the
/// next use. A fault is <see cref="ColumnReadProofOutcome.Faulted"/> (fail closed); cancellation propagates.
/// </summary>
internal sealed class SecuredColumnReadProof
{
    /// <summary>How long a proof holds before it is made again. The one lifetime for every proven column.</summary>
    internal static readonly TimeSpan ProofLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The platform's role template id of the System Administrator role, whose holders read every field-secured column. It is
    /// the same in every environment and is carried by each business unit's copy of the role. The role is matched by this id,
    /// never by its display name, which an administrator can change or give to another role.
    /// </summary>
    internal static readonly Guid SystemAdministratorRoleTemplateId = SdkColumnReadPermissionSource.SystemAdministratorRoleTemplateId;

    /// <summary>Field-permission value for "allowed".</summary>
    internal const int FieldPermissionAllowed = SdkColumnReadPermissionSource.FieldPermissionAllowed;

    /// <summary>
    /// Every platform table the proof reads. The BFF's application user must be able to read each of them, or every proof
    /// fails closed (scripts/Set-ExternalAccessContactSecuritySchema.ps1 -Verify asserts it).
    /// </summary>
    internal static readonly IReadOnlyList<string> PlatformTablesRead =
    [
        "systemuser", "role", "systemuserroles", "fieldpermission", "systemuserprofiles", "teamprofiles", "teammembership",
    ];

    private readonly IColumnReadPermissionSource _source;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private long _provenUntilUtcTicks;

    public SecuredColumnReadProof(
        IColumnReadPermissionSource source, string table, IReadOnlyCollection<string> columns, ILogger logger,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(logger);
        var distinct = columns.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (distinct.Length == 0)
        {
            throw new ArgumentException("A readability proof needs at least one column.", nameof(columns));
        }

        _source = source;
        Table = table;
        Columns = distinct;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The proof for one column, read through the SDK (the BFF's own environment).</summary>
    public SecuredColumnReadProof(
        IGenericEntityService dataverse, string table, string column, ILogger logger, TimeProvider? time = null)
        : this(new SdkColumnReadPermissionSource(dataverse), table, new[] { column }, logger, time)
    {
    }

    /// <summary>The columns' table.</summary>
    public string Table { get; }

    /// <summary>The columns' logical names.</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>Whether the BFF's read of every column is proven. <c>false</c> unless proven (fail closed).</summary>
    public async Task<bool> IsProvenAsync(CancellationToken ct)
        => await ProveAsync(ct).ConfigureAwait(false) == ColumnReadProofOutcome.Proven;

    /// <summary>The proof: held while within <see cref="ProofLifetime"/>, otherwise made (again).</summary>
    public async Task<ColumnReadProofOutcome> ProveAsync(CancellationToken ct)
    {
        if (_time.GetUtcNow().UtcTicks < Volatile.Read(ref _provenUntilUtcTicks))
        {
            return ColumnReadProofOutcome.Proven;
        }

        try
        {
            var me = await _source.ReadOwnUserIdAsync(ct).ConfigureAwait(false);
            if (me is not { } user)
            {
                return Unproven(ColumnReadProofOutcome.Faulted, "the BFF's own user could not be read");
            }

            if (await _source.HoldsSystemAdministratorAsync(user, ct).ConfigureAwait(false))
            {
                return Proven("the BFF's user holds the System Administrator role");
            }

            var remaining = new HashSet<string>(Columns, StringComparer.OrdinalIgnoreCase);
            remaining.ExceptWith(await _source.ColumnsGrantingReadAsync(user, Table, Columns, throughTeam: false, ct)
                .ConfigureAwait(false));
            if (remaining.Count > 0)
            {
                remaining.ExceptWith(await _source.ColumnsGrantingReadAsync(user, Table, remaining.ToArray(), throughTeam: true, ct)
                    .ConfigureAwait(false));
            }

            return remaining.Count == 0
                ? Proven("a field security profile of the BFF's user, direct or through a team, grants Read on every column")
                : Unproven(ColumnReadProofOutcome.Unproven,
                    $"no field security profile of the BFF's user, direct or through a team, grants Read on "
                    + string.Join(", ", remaining.Order(StringComparer.OrdinalIgnoreCase)));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _provenUntilUtcTicks, 0);
            _logger.LogWarning(ex,
                "[FLS-READ] Whether the BFF can read {Table}.{Columns} could not be established; an empty value is not trusted.",
                Table, string.Join(",", Columns));
            return ColumnReadProofOutcome.Faulted;
        }
    }

    private ColumnReadProofOutcome Proven(string how)
    {
        Volatile.Write(ref _provenUntilUtcTicks, (_time.GetUtcNow() + ProofLifetime).UtcTicks);
        _logger.LogInformation("[FLS-READ] The BFF's read of {Table}.{Columns} is proven: {How}.",
            Table, string.Join(",", Columns), how);
        return ColumnReadProofOutcome.Proven;
    }

    private ColumnReadProofOutcome Unproven(ColumnReadProofOutcome outcome, string why)
    {
        Volatile.Write(ref _provenUntilUtcTicks, 0);
        _logger.LogWarning(
            "[FLS-READ] The BFF's read of {Table}.{Columns} is not proven: {Why}. An empty value is not trusted.",
            Table, string.Join(",", Columns), why);
        return outcome;
    }
}
