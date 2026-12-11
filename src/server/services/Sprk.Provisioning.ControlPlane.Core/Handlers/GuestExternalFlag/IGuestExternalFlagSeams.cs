// -----------------------------------------------------------------------------
// IGuestExternalFlagSeams.cs
//
// P2 B (H11b) — the two collaborator seams of the Model 1 guest external flag step:
//   IGuestSystemUserStore    the customer environment's systemusers (Dataverse Web API, as the L2 Worker — the identity
//                            H11 makes the guests' systemusers with);
//   IDomainTenantResolver    a guest's home directory from its email domain (Microsoft Graph
//                            findTenantInformationByDomainName, as the L2 Worker: CrossTenantInformation.ReadBasic.All).
// Outcomes are closed unions; a failure is a value, never "absent" (fail closed).
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <summary>One systemuser row as H11b reads it.</summary>
/// <param name="SystemUserId">The row id.</param>
/// <param name="AzureObjectId">azureactivedirectoryobjectid (the guest's Entra object id in the stamp's directory).</param>
/// <param name="DomainName">domainname — a B2B guest's user principal name (<c>name_domain#EXT#@host</c>).</param>
/// <param name="InternalEmailAddress">internalemailaddress.</param>
/// <param name="IsExternal">sprk_isexternal (null = blank).</param>
/// <param name="IsDisabled">isdisabled.</param>
/// <param name="ETag">The row's <c>@odata.etag</c>; a write sends it as If-Match (never <c>*</c>).</param>
public sealed record GuestSystemUser(
    Guid SystemUserId,
    Guid? AzureObjectId,
    string? DomainName,
    string? InternalEmailAddress,
    bool? IsExternal,
    bool IsDisabled,
    string? ETag);

/// <summary>Result of listing the environment's B2B guest systemusers.</summary>
public abstract record GuestSystemUserListOutcome
{
    private GuestSystemUserListOutcome()
    {
    }

    /// <summary>Every systemuser whose domainname contains <c>#EXT#</c>.</summary>
    public sealed record Listed(IReadOnlyList<GuestSystemUser> Users) : GuestSystemUserListOutcome;

    /// <summary>The read failed (never treated as "no guests").</summary>
    public sealed record Failure(string Diagnostic) : GuestSystemUserListOutcome;
}

/// <summary>P3 (H11c): a systemuser flagged external, by id and business unit only (D15: never a name or email).</summary>
/// <param name="SystemUserId">The row id.</param>
/// <param name="BusinessUnitId">_businessunitid_value (null when the row carries none).</param>
public sealed record FlaggedExternalSystemUser(Guid SystemUserId, Guid? BusinessUnitId);

/// <summary>P3 (H11c): result of listing the systemusers flagged external.</summary>
public abstract record FlaggedExternalSystemUserListOutcome
{
    private FlaggedExternalSystemUserListOutcome()
    {
    }

    /// <summary>Every systemuser whose flag is true (all pages; disabled users included). May be empty.</summary>
    public sealed record Listed(IReadOnlyList<FlaggedExternalSystemUser> Users) : FlaggedExternalSystemUserListOutcome;

    /// <summary>The read failed (never treated as "no flagged user").</summary>
    public sealed record Failure(string Diagnostic) : FlaggedExternalSystemUserListOutcome;
}

/// <summary>Result of reading one systemuser.</summary>
public abstract record GuestSystemUserLookupOutcome
{
    private GuestSystemUserLookupOutcome()
    {
    }

    /// <summary>The row.</summary>
    public sealed record Found(GuestSystemUser User) : GuestSystemUserLookupOutcome;

    /// <summary>No such systemuser.</summary>
    public sealed record NotFound : GuestSystemUserLookupOutcome;

    /// <summary>The read failed (never treated as "not found").</summary>
    public sealed record Failure(string Diagnostic) : GuestSystemUserLookupOutcome;
}

/// <summary>Result of writing <c>sprk_isexternal = true</c> on one systemuser.</summary>
public abstract record ExternalFlagWriteOutcome
{
    private ExternalFlagWriteOutcome()
    {
    }

    /// <summary>Written.</summary>
    public sealed record Written : ExternalFlagWriteOutcome;

    /// <summary>412: the row changed since it was listed; nothing was overwritten.</summary>
    public sealed record PreconditionFailed(string Diagnostic) : ExternalFlagWriteOutcome;

    /// <summary>Any other failure.</summary>
    public sealed record Failure(string Diagnostic) : ExternalFlagWriteOutcome;
}

/// <summary>The customer environment's systemusers, as H11b needs them.</summary>
public interface IGuestSystemUserStore
{
    /// <summary>Every systemuser whose domainname contains <c>#EXT#</c> (all pages).</summary>
    Task<GuestSystemUserListOutcome> ListGuestSystemUsersAsync(string environmentUrl, string tenantId, CancellationToken cancellationToken);

    /// <summary>The systemuser with this id.</summary>
    Task<GuestSystemUserLookupOutcome> GetAsync(string environmentUrl, string tenantId, Guid systemUserId, CancellationToken cancellationToken);

    /// <summary>
    /// The systemuser whose azureactivedirectoryobjectid is <paramref name="azureObjectId"/> — a <c>$filter</c> query,
    /// never the alternate-key read (which ADDS a security-group member as a user).
    /// </summary>
    Task<GuestSystemUserLookupOutcome> FindByAzureObjectIdAsync(
        string environmentUrl, string tenantId, Guid azureObjectId, CancellationToken cancellationToken);

    /// <summary>
    /// P3 (H11c): every systemuser whose external flag is true (all pages, disabled users included) — the users the
    /// Billing Administrator role step's placement walk checks (scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1 step P).
    /// Read-only.
    /// </summary>
    Task<FlaggedExternalSystemUserListOutcome> ListFlaggedExternalSystemUsersAsync(
        string environmentUrl, string tenantId, CancellationToken cancellationToken);

    /// <summary>PATCH <c>sprk_isexternal = true</c> with If-Match: <paramref name="etag"/> — nothing else, never an upsert.</summary>
    Task<ExternalFlagWriteOutcome> SetExternalAsync(
        string environmentUrl, string tenantId, Guid systemUserId, string etag, CancellationToken cancellationToken);
}

/// <summary>Result of resolving an email domain to its home directory.</summary>
public abstract record DomainTenantOutcome
{
    private DomainTenantOutcome()
    {
    }

    /// <summary>The domain belongs to this Entra directory.</summary>
    public sealed record Resolved(Guid TenantId) : DomainTenantOutcome;

    /// <summary>
    /// A real "no directory for this domain" answer (Graph 404 or another 4xx refusal of the domain, or an answer without
    /// a tenant id) — the guest is unresolved.
    /// </summary>
    public sealed record NotResolved(string Reason) : DomainTenantOutcome;

    /// <summary>
    /// The lookup did not get an answer: a throttle (429), a server error (5xx), a timeout or a network error. Never
    /// "unresolved": the step refuses Resumable and a resume looks it up again.
    /// </summary>
    public sealed record Transient(string Detail) : DomainTenantOutcome;

    /// <summary>Graph returned 403: the Worker lacks CrossTenantInformation.ReadBasic.All. The step fails closed.</summary>
    public sealed record Forbidden(string Detail) : DomainTenantOutcome;

    /// <summary>The Worker could not sign in to Graph (no token, or 401). The step fails closed.</summary>
    public sealed record AuthFailed(string Detail) : DomainTenantOutcome;
}

/// <summary>A guest's home directory from its email domain.</summary>
public interface IDomainTenantResolver
{
    /// <summary>Resolves <paramref name="domain"/> (a validated DNS name) signing in to <paramref name="tenantId"/>.</summary>
    Task<DomainTenantOutcome> ResolveAsync(string domain, string tenantId, CancellationToken cancellationToken);
}
