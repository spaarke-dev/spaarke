// -----------------------------------------------------------------------------
// IBillingAdminRoleDataverse.cs
//
// P3 (H11c) — the Dataverse reads and the two privilege writes the Billing Administrator role step makes, one member per
// call. Implemented by DataverseWebApiSecureRecordSetup (H7b's Web API session: the same identity, BffAppRegId, and the
// same record types); 14 members are H7b's own, three reads are new (GetRoleAsync, ListGroupTeamsAsync,
// ListPrivilegeRoleHoldersAsync).
//
// DELIBERATELY ABSENT: any member that creates a role, a team or a business unit, or edits solution membership. L2 never
// creates the Billing Administrator role (P3 build decision 5: it arrives with the managed SpaarkeMaster import, H6); the
// type is the guard (BillingAdminRoleEmbeddedFilesTests.TheRoleStepsSeam_HasNoCreateMember; TheRoleStepsSource_NamesNoCreateCall checks the folder names no such call either).
// Failures throw SecureRecordSetupDataverseException (Auth / RateLimited / Other), as H7b's seam does.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

namespace Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;

/// <summary>Dataverse reads and privilege writes of the Billing Administrator role step (H11c).</summary>
public interface IBillingAdminRoleDataverse
{
    // ---------------- reads ----------------

    /// <summary>Business units without a parent (a healthy environment has one).</summary>
    Task<IReadOnlyList<SecureSetupBusinessUnit>> FindRootBusinessUnitsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken);

    /// <summary>Every business unit with this exact name (all pages).</summary>
    Task<IReadOnlyList<SecureSetupBusinessUnit>> FindAllBusinessUnitsByNameAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken);

    /// <summary>Default teams, of one business unit or of all (all pages).</summary>
    Task<IReadOnlyList<SecureSetupTeam>> FindDefaultTeamsAsync(SecureRecordSetupTarget target, Guid? businessUnitId, CancellationToken cancellationToken);

    /// <summary>A table's ownership and every privilege on it with its type and grantable depths; null when no such table.</summary>
    Task<SecureSetupTableMetadata?> GetTableMetadataAsync(SecureRecordSetupTarget target, string logicalName, CancellationToken cancellationToken);

    /// <summary>P3: the role with this id (root role or business-unit copy); null when there is none (404).</summary>
    Task<SecureSetupRole?> GetRoleAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken);

    /// <summary>Every role (root and copies) with this exact name.</summary>
    Task<IReadOnlyList<SecureSetupRole>> FindRoleCopiesAsync(SecureRecordSetupTarget target, string name, CancellationToken cancellationToken);

    /// <summary>Every role whose parent root role is <paramref name="rootRoleId"/> (the root role itself included).</summary>
    Task<IReadOnlyList<SecureSetupRole>> ListRoleCopiesAsync(SecureRecordSetupTarget target, Guid rootRoleId, CancellationToken cancellationToken);

    /// <summary>The teams holding this role (this copy only).</summary>
    Task<IReadOnlyList<SecureSetupTeam>> ListRoleTeamsAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken);

    /// <summary>P3: every Entra group team (teamtype 2 = AAD security group, 3 = AAD office group), all pages.</summary>
    Task<IReadOnlyList<SecureSetupTypedTeam>> ListGroupTeamsAsync(SecureRecordSetupTarget target, CancellationToken cancellationToken);

    /// <summary>The roles a team holds.</summary>
    Task<IReadOnlyList<SecureSetupRole>> ListTeamRolesAsync(SecureRecordSetupTarget target, Guid teamId, CancellationToken cancellationToken);

    /// <summary>The roles a systemuser holds directly.</summary>
    Task<IReadOnlyList<SecureSetupRole>> ListUserRolesAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken);

    /// <summary>The teams a systemuser is a member of.</summary>
    Task<IReadOnlyList<SecureSetupTeam>> ListUserTeamsAsync(SecureRecordSetupTarget target, Guid systemUserId, CancellationToken cancellationToken);

    /// <summary><c>RetrieveRolePrivilegesRole</c>: every privilege the role holds, with its depth.</summary>
    Task<IReadOnlyList<SecureSetupHeldPrivilege>> GetRolePrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, CancellationToken cancellationToken);

    /// <summary>P3: the ids of every role (root or copy) holding this privilege at any depth (<c>roleprivilegescollection</c>, all pages).</summary>
    Task<IReadOnlyList<Guid>> ListPrivilegeRoleHoldersAsync(SecureRecordSetupTarget target, Guid privilegeId, CancellationToken cancellationToken);

    // ---------------- writes (the script's own planned changes only) ----------------

    /// <summary><c>AddPrivilegesRole</c> at <paramref name="depth"/> (Basic, Local, Deep, Global).</summary>
    Task AddPrivilegesAsync(SecureRecordSetupTarget target, Guid roleId, Guid businessUnitId, IReadOnlyList<SecureSetupPrivilege> privileges, string depth, CancellationToken cancellationToken);

    /// <summary><c>RemovePrivilegeRole</c> (parameter: the entity reference <c>Privilege</c>).</summary>
    Task RemovePrivilegeAsync(SecureRecordSetupTarget target, Guid roleId, Guid privilegeId, CancellationToken cancellationToken);
}
